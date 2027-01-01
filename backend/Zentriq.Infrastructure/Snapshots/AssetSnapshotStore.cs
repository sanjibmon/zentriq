using System.Diagnostics;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Domain;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Jobs;
using Zentriq.Infrastructure.Patches;

namespace Zentriq.Infrastructure.Snapshots;

/// <summary>A recorded date. <paramref name="Difference"/>: devices that the movements since the day before do not explain; null when that cannot be checked.</summary>
public sealed record SnapshotResult(DateOnly Day, string Outcome, string? Classification = null, int Devices = 0, int Rows = 0, int DurationMs = 0, int? Difference = null);

/// <summary>A rule of the snapshots was broken (a date that is not over, too late, too old ...). Trying again does not help.</summary>
public sealed class SnapshotRuleException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Daily asset snapshots (migrations V0062 and V0064): one final set of figures for each reporting date, in one explicit time zone.
/// The database enforces the rules (limits of a date, 12 hours, one result, no change afterwards, recovered dates marked); this class
/// decides when to run, calculates the figures and reports what went wrong. Nothing here reads or writes kpi_snapshots.
/// </summary>
public sealed class AssetSnapshotStore(NpgsqlDataSource ds, JobQueue jobs, AuditWriter audit)
{
    public const string TimeZoneKey = "reporting.time_zone", RetentionKey = "snapshots.retention_days";
    public const int RetentionMin = 90, RetentionMax = 3650, RetentionDefault = 1100, RecoveryDays = 7;
    /// <summary>A date is read a little after its end, so that changes that were being saved at midnight are in.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMinutes(2);
    /// <summary>Attempts after 30 s, 2, 8, 32 minutes and 2 hours: all within the 12 hours.</summary>
    public const int Attempts = 6;
    public const string RecoveredNotice = "Recovered: the daily snapshot of this date was missed. Devices, agents, updates, vulnerabilities, scores and encryption show the state when it was recovered, "
        + "not necessarily the state on this date. Devices added, reactivated, retired and removed are those of the date itself.";

    // ---- time zone ------------------------------------------------------------------------------------------------------------

    /// <summary>The IANA name of a time zone of this machine; Windows names are converted. Null when it has none.</summary>
    public static string? IanaName(TimeZoneInfo zone)
    {
        var id = zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : null;
        return id switch { null => null, "Asia/Calcutta" => "Asia/Kolkata", "Etc/UTC" or "Etc/GMT" or "GMT" or "UCT" or "Zulu" => "UTC", _ => id };
    }

    /// <summary>At the first start: writes the time zone of the server into the setting. From then on only the setting counts.</summary>
    public async Task<string> EnsureTimeZoneAsync(TimeZoneInfo server, CancellationToken ct)
    {
        if (await ScalarAsync("SELECT zentriq.reporting_time_zone()", ct) is string set) return set;
        var name = IanaName(server);
        if (name is null || await ScalarAsync("SELECT zentriq.is_reporting_time_zone(@p)", ct, name) is not true)
        {
            await NotifyAsync("warn", "Reporting time zone set to UTC", $"The time zone of the server ({server.Id}) has no international name. Daily asset snapshots use UTC until an administrator chooses a time zone.", ct);
            name = "UTC";
        }
        await ScalarAsync("SELECT zentriq.set_reporting_time_zone(@p, NULL)", ct, name);
        await audit.WriteAsync(AuditActor.System("snapshots"), "settings.update", TimeZoneKey, detail: new { from = (string?)null, to = name, reason = "Time zone of the server at the first start" }, ct: ct);
        return name;
    }

    /// <summary>A change by an administrator. Recorded dates keep their zone; the running date is the first one in the new zone.</summary>
    public async Task<string?> SetTimeZoneAsync(string zone, AuditActor actor, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT zentriq.set_reporting_time_zone(@z, @u)", conn, tx);
        cmd.Parameters.AddWithValue("z", zone);
        cmd.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Uuid) { Value = (object?)actor.Id ?? DBNull.Value });
        string? old;
        try { old = await cmd.ExecuteScalarAsync(ct) as string; }
        catch (PostgresException ex) when (ex.SqlState is "ZQ001" or "22023") { throw new SnapshotRuleException(ex.MessageText, ex); }
        if (old != zone) await audit.WriteAsync(actor, "settings.update", TimeZoneKey, "Success", new { from = old, to = zone }, conn, tx, ct);
        await tx.CommitAsync(ct);
        return old;
    }

    // ---- schedule -------------------------------------------------------------------------------------------------------------

    public sealed record OpenDate(DateOnly Day, string? Status, DateTimeOffset EndedAt, DateTimeOffset DeadlineAt, bool Late, bool Recovery);

    public async Task<List<OpenDate>> OpenDatesAsync(CancellationToken ct)
    {
        var list = new List<OpenDate>();
        await using var cmd = ds.CreateCommand("SELECT day, run_status, ended_at, deadline_at, late, recovery FROM zentriq.asset_snapshot_open_dates()");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new(r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), r.GetFieldValue<DateTimeOffset>(3), r.GetBoolean(4), r.GetBoolean(5)));
        return list;
    }

    /// <summary>
    /// Once a minute in the worker: queues the dates that have ended and marks those whose 12 hours are over. Safe to call as often
    /// and from as many workers as one likes: the key of the job and the primary key of the run exist once for each date.
    /// </summary>
    public async Task<(int Queued, IReadOnlyList<DateOnly> Missed)> TickAsync(CancellationToken ct)
    {
        var missed = new List<(DateOnly Day, string? Error)>();
        await using (var cmd = ds.CreateCommand("SELECT missed_day, last_error FROM zentriq.mark_missed_asset_snapshots()"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) missed.Add((r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? null : r.GetString(1)));
        foreach (var (day, error) in missed)
            await audit.WriteAsync(AuditActor.System("snapshots"), "snapshot.missed", Name(day), "Failure", new { day, lastError = error }, ct: ct);
        if (missed.Count > 0)
            await NotifyAsync("warn", missed.Count == 1 ? $"Daily asset snapshot missed: {Name(missed[0].Day)}" : $"{missed.Count} daily asset snapshots missed: {Name(missed[0].Day)} to {Name(missed[^1].Day)}",
                $"The snapshot could not be recorded within 12 hours after the end of the date. An administrator can recover the last {RecoveryDays} dates; the figures then show the state at the recovery.", ct);

        var queued = 0;
        foreach (var d in await OpenDatesAsync(ct))
            if (!d.Late)
            {
                await jobs.EnqueueAsync(Job(d.Day, $"asset-snapshot:{Name(d.Day)}", d.EndedAt + Delay), ct: ct);
                queued++;
            }
        return (queued, missed.Select(m => m.Day).ToList());
    }

    private static EnqueueRequest Job(DateOnly day, string key, DateTimeOffset? runAfter = null, Guid? by = null) =>
        new(JobTypes.AssetSnapshot, new { day = Name(day) }, key, Priority: 60, MaxAttempts: Attempts, TimeoutSeconds: 900, RunAfter: runAfter, CreatedBy: by);

    /// <summary>
    /// Asked for by an administrator: dates within their 12 hours whose job has used up its attempts or was cancelled get a new one.
    /// Dates that are waiting or running are left alone.
    /// </summary>
    public async Task<List<(DateOnly Day, Guid Job)>> RunOpenAsync(AuditActor actor, CancellationToken ct)
    {
        var result = new List<(DateOnly, Guid)>();
        foreach (var d in (await OpenDatesAsync(ct)).Where(d => !d.Late))
        {
            await using var cmd = ds.CreateCommand("""
                SELECT (SELECT id FROM zentriq.jobs WHERE job_type = @t AND payload ->> 'day' = @d AND status IN ('queued','running') LIMIT 1),
                       (SELECT count(*) FROM zentriq.jobs WHERE job_type = @t AND payload ->> 'day' = @d)
                """);
            cmd.Parameters.AddWithValue("t", JobTypes.AssetSnapshot);
            cmd.Parameters.AddWithValue("d", Name(d.Day));
            Guid? waiting; long count;
            await using (var r = await cmd.ExecuteReaderAsync(ct)) { await r.ReadAsync(ct); waiting = r.IsDBNull(0) ? null : r.GetGuid(0); count = r.GetInt64(1); }
            result.Add((d.Day, waiting ?? await jobs.EnqueueAsync(Job(d.Day, count == 0 ? $"asset-snapshot:{Name(d.Day)}" : $"asset-snapshot:{Name(d.Day)}:{count + 1}", by: actor.Id), ct: ct)));
        }
        await audit.WriteAsync(actor, "snapshot.run_request", "asset snapshots", detail: new { days = result.Select(x => Name(x.Item1)) }, ct: ct);
        return result;
    }

    // ---- recovery -------------------------------------------------------------------------------------------------------------

    /// <summary>Request, audit entry and job in one transaction. The database checks: missed, one of the last 7 dates, a user and a reason.</summary>
    public async Task<Guid> RecoverAsync(DateOnly day, string reason, AuditActor actor, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT zentriq.request_asset_snapshot_recovery(@d, @u, @r)", conn, tx);
            cmd.Parameters.AddWithValue("d", day);
            cmd.Parameters.AddWithValue("u", actor.Id ?? throw new SnapshotRuleException("A recovery needs a signed-in administrator."));
            cmd.Parameters.AddWithValue("r", reason);
            await cmd.ExecuteNonQueryAsync(ct);
            await audit.WriteAsync(actor, "snapshot.recovery_request", Name(day), "Success", new { day, reason = reason.Trim() }, conn, tx, ct);
            var id = await jobs.EnqueueAsync(Job(day, $"asset-snapshot:{Name(day)}:recovery:{Guid.NewGuid():N}", by: actor.Id), conn, tx, ct);
            await tx.CommitAsync(ct);
            return id;
        }
        catch (Exception ex) when (ex is SnapshotRuleException or PostgresException { SqlState: "ZQ001" or "23514" })
        {
            await tx.RollbackAsync(ct);
            var message = ex is PostgresException { SqlState: "ZQ001" } p ? p.MessageText : ex is SnapshotRuleException ? ex.Message : "Enter the reason of the recovery (5 to 500 characters).";
            await audit.WriteAsync(actor, "snapshot.recovery_denied", Name(day), "Denied", new { day, reason, message }, ct: ct);
            throw new SnapshotRuleException(message, ex);
        }
    }

    // ---- recording ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Records a date. First the attempt is saved, so that a crash leaves a trace; then the figures and the completion together in one
    /// transaction with one view of the data. One worker at a time for each date: a second one waits, and finds the date complete.
    /// </summary>
    public async Task<SnapshotResult> RecordAsync(DateOnly day, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        // For the connection, not a transaction: it covers both transactions, and is gone when the worker is.
        await using (var mine = new NpgsqlCommand("SELECT pg_advisory_lock(hashtext('zentriq.asset_snapshot'), @d - '2000-01-01'::date)", conn) { CommandTimeout = 900 })
        {
            mine.Parameters.AddWithValue("d", day);
            await mine.ExecuteNonQueryAsync(ct);
        }
        try
        {
            await using (var start = new NpgsqlCommand("SELECT zentriq.start_asset_snapshot(@d)", conn))
            {
                start.Parameters.AddWithValue("d", day);
                if (await start.ExecuteScalarAsync(ct) is not true) return await ReadAsync(conn, day, "already recorded", ct);
            }
            return await CalculateAsync(conn, day, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await FailAsync(day, ex is PostgresException p ? p.MessageText : ex.Message);
            if (ex is PostgresException { SqlState: "ZQ001" } rule) throw new SnapshotRuleException(rule.MessageText, rule);
            throw;
        }
        finally
        {
            if (conn.State == System.Data.ConnectionState.Open)
                try
                {
                    await using var free = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtext('zentriq.asset_snapshot'), @d - '2000-01-01'::date)", conn);
                    free.Parameters.AddWithValue("d", day);
                    await free.ExecuteNonQueryAsync(CancellationToken.None);
                }
                catch (NpgsqlException) { NpgsqlConnection.ClearPool(conn); }   // never back into the pool with the lock
        }
    }

    private async Task<SnapshotResult> CalculateAsync(NpgsqlConnection conn, DateOnly day, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        int rows;
        await using (var cmd = new NpgsqlCommand(FiguresSql, conn, tx) { CommandTimeout = 600 })
        {
            cmd.Parameters.AddWithValue("day", day);
            rows = await cmd.ExecuteNonQueryAsync(ct);
        }
        int devices, duration = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds); string classification; int? difference;
        await using (var done = new NpgsqlCommand($"""
            UPDATE zentriq.asset_snapshot_runs r
               SET status = 'completed', row_count = @rows, duration_ms = @ms, devices = (SELECT COALESCE(sum(s.devices), 0) FROM zentriq.asset_daily_snapshots s WHERE s.day = r.day),
                   baseline_id = ({Baseline}), vuln_checked_at = ({VulnerabilitiesChecked}), score_checked_at = ({ScoresChecked})
             WHERE r.day = @day RETURNING devices, classification
            """, conn, tx) { CommandTimeout = 600 })
        {
            done.Parameters.AddWithValue("day", day);
            done.Parameters.AddWithValue("rows", rows);
            done.Parameters.AddWithValue("ms", duration);
            await using var r = await done.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            (devices, classification) = (r.GetInt32(0), r.GetString(1));
        }
        await using (var balance = new NpgsqlCommand("""
            SELECT t.devices - y.devices - s.change FROM zentriq.asset_snapshot_runs t
              JOIN zentriq.asset_snapshot_runs y ON y.day = t.day - 1 AND y.classification = 'ORIGINAL' AND y.period_end = t.period_start
             CROSS JOIN LATERAL (SELECT COALESCE(sum(added + reactivated - newly_retired - removed_merged - removed_deleted - removed_other), 0)::integer AS change FROM zentriq.asset_daily_snapshots WHERE day = t.day) s
             WHERE t.day = @day AND t.classification = 'ORIGINAL' AND t.events_from <= t.period_start
            """, conn, tx))
        {
            balance.Parameters.AddWithValue("day", day);
            difference = await balance.ExecuteScalarAsync(ct) as int?;
        }
        await tx.CommitAsync(ct);
        if (classification == "RECOVERED")
            await audit.WriteAsync(AuditActor.System("snapshots"), "snapshot.recovered", Name(day), detail: new { day, devices, rows }, ct: ct);
        return new(day, "recorded", classification, devices, rows, duration, difference);
    }

    private static async Task<SnapshotResult> ReadAsync(NpgsqlConnection conn, DateOnly day, string outcome, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT classification, devices, row_count, duration_ms FROM zentriq.asset_snapshot_runs WHERE day = @d", conn);
        cmd.Parameters.AddWithValue("d", day);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new(day, outcome, r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.IsDBNull(3) ? 0 : r.GetInt32(3));
    }

    /// <summary>The attempt failed. On a connection of its own, because the first one may be the problem; best effort, the job keeps the error as well.</summary>
    private async Task FailAsync(DateOnly day, string error)
    {
        try
        {
            await using var cmd = ds.CreateCommand("UPDATE zentriq.asset_snapshot_runs SET status = 'failed', last_error = @e WHERE day = @d AND status = 'running'");
            cmd.Parameters.AddWithValue("d", day);
            error = Application.Security.Redactor.Redact(error);
            cmd.Parameters.AddWithValue("e", error.Length == 0 ? "Unknown error" : error[..Math.Min(4000, error.Length)]);
            await cmd.ExecuteNonQueryAsync(CancellationToken.None);
        }
        catch (NpgsqlException) { }
    }

    /// <summary>The last attempt of the job failed: an entry in the audit log and a notification, while there is still time to act.</summary>
    public async Task ReportFailureAsync(DateOnly day, string error, CancellationToken ct)
    {
        await audit.WriteAsync(AuditActor.System("snapshots"), "snapshot.failed", Name(day), "Failure", new { day, error }, ct: ct);
        await NotifyAsync("crit", $"Daily asset snapshot failed: {Name(day)}", "All attempts failed. It can be started again until 12 hours after the end of the date. Last error: " + error[..Math.Min(300, error.Length)], ct);
    }

    /// <summary>Dates past the retention, with their figures. The database keeps unfinished dates and dates under a hold.</summary>
    public async Task<int> PurgeAsync(CancellationToken ct)
    {
        var n = await ScalarAsync("SELECT zentriq.purge_asset_snapshots()", ct) as int? ?? 0;
        if (n > 0) await audit.WriteAsync(AuditActor.System("snapshots"), "snapshot.purged", "asset snapshots", detail: new { dates = n, retentionDays = await ScalarAsync("SELECT zentriq.asset_snapshot_retention_days()", ct) }, ct: ct);
        return n;
    }

    // ---- figures --------------------------------------------------------------------------------------------------------------
    // The same definitions as the dashboards: docs/asset-snapshots.md, "Figures". A figure without reliable data is null, never 0.

    /// <summary>The default security baseline, as on the Security page.</summary>
    private const string Baseline = "SELECT id FROM zentriq.sec_baselines ORDER BY built_in DESC, enabled DESC, name LIMIT 1";
    /// <summary>Last evaluation. Without any CVE data the evaluation finds nothing, which says nothing about the devices.</summary>
    private const string VulnerabilitiesChecked = "SELECT last_ok_at FROM zentriq.vuln_feed_status WHERE source = 'evaluate' AND EXISTS (SELECT 1 FROM zentriq.vuln_cves)";
    private const string ScoresChecked = $"SELECT max(evaluated_at) FROM zentriq.sec_scores WHERE baseline_id = ({Baseline})";

    private const string FiguresSql = $$"""
        WITH run AS (
            SELECT r.day, r.period_start, r.period_end, COALESCE(r.events_from <= r.period_start, false) AS known,
                   ({{VulnerabilitiesChecked}}) IS NOT NULL AS vuln_known, ({{ScoresChecked}}) IS NOT NULL AS score_known
              FROM zentriq.asset_snapshot_runs r WHERE r.day = @day),
        agent AS (
            SELECT asset_id, max(last_checkin_at) AS seen, bool_or('{{PatchStore.Capability}}' = ANY(capabilities)) AS patch
              FROM zentriq.agent_registrations WHERE status = 'active' AND asset_id IS NOT NULL GROUP BY asset_id),
        urgent AS (
            SELECT DISTINCT ap.asset_id FROM zentriq.asset_patches ap JOIN zentriq.patches p ON p.id = ap.patch_id
             WHERE ap.state IN ('missing','failed') AND (p.classification IN ('critical','security') OR p.severity IN ('critical','important'))),
        vuln AS (
            SELECT f.asset_id, count(*) AS n, bool_or(c.severity = 'critical') AS critical
              FROM zentriq.vuln_findings f JOIN zentriq.vuln_cves c ON c.cve_id = f.cve_id WHERE f.status IN ('open','in_progress') GROUP BY f.asset_id),
        device AS (
            SELECT a.department_id, a.location_id, a.category, COALESCE(a.os_family, 'unknown') AS os_family, a.status = 'active' AS active,
                   l.stage, g.asset_id IS NOT NULL AS agent, a.inventory_status = 'success' AS inventoried,
                   GREATEST(a.last_seen_at, g.seen) > now() - interval '7 days' AS seen,
                   COALESCE(g.patch, false) AS patch, ps.asset_id IS NOT NULL AS scanned, u.asset_id IS NOT NULL AS urgent,
                   a.status = 'active' AND EXISTS (SELECT 1 FROM zentriq.software_inventory s WHERE s.asset_id = a.id) AS assessable,
                   COALESCE(v.n, 0) AS findings, COALESCE(v.critical, false) AS critical, sc.score,
                   CASE WHEN a.os_family = 'windows' AND d.asset_id IS NOT NULL THEN COALESCE(d.document #>> '{security,diskEncryption}', 'unknown') END AS encryption
              FROM zentriq.assets a
              LEFT JOIN zentriq.asset_lifecycle l ON l.asset_id = a.id
              LEFT JOIN agent g ON g.asset_id = a.id
              LEFT JOIN zentriq.asset_patch_scans ps ON ps.asset_id = a.id AND ps.ok
              LEFT JOIN urgent u ON u.asset_id = a.id
              LEFT JOIN vuln v ON v.asset_id = a.id
              LEFT JOIN zentriq.sec_scores sc ON sc.asset_id = a.id AND sc.score IS NOT NULL AND sc.baseline_id = ({{Baseline}})
              LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = a.id AND a.status = 'active'
             WHERE a.status IN ('active','retired')),
        part AS (
            SELECT department_id, NULL::text AS department_name, location_id, NULL::text AS location_name, category, os_family,
                   count(*) FILTER (WHERE active) AS devices, count(*) FILTER (WHERE active AND stage IN ('planned','on_order','in_stock')) AS not_deployed,
                   count(*) FILTER (WHERE active AND stage = 'missing') AS missing, count(*) FILTER (WHERE active AND agent) AS with_agent,
                   count(*) FILTER (WHERE active AND inventoried) AS inventoried, count(*) FILTER (WHERE active AND seen) AS seen_7d,
                   count(*) FILTER (WHERE active AND patch) AS patch_capable, count(*) FILTER (WHERE active AND patch AND scanned) AS patch_scanned,
                   count(*) FILTER (WHERE active AND patch AND scanned AND NOT urgent) AS patch_compliant,
                   count(*) FILTER (WHERE assessable) AS assessable, COALESCE(sum(findings) FILTER (WHERE active), 0) AS findings, count(*) FILTER (WHERE active AND critical) AS critical,
                   count(*) FILTER (WHERE active AND score IS NOT NULL) AS score_devices, sum(score) FILTER (WHERE active) AS score_sum,
                   count(*) FILTER (WHERE encryption = 'true') AS enc_on, count(*) FILTER (WHERE encryption = 'false') AS enc_off, count(*) FILTER (WHERE encryption NOT IN ('true','false')) AS enc_unknown,
                   count(*) FILTER (WHERE NOT active) AS retired, 0 AS added, 0 AS reactivated, 0 AS newly_retired, 0 AS merged, 0 AS deleted, 0 AS other
              FROM device GROUP BY department_id, location_id, category, os_family
            UNION ALL
            -- Movements of the date. Their department and location may have been renamed or deleted since.
            SELECT m.department_id, m.department_name, m.location_id, m.location_name, m.category, m.os_family, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, NULL, 0, 0, 0, 0,
                   m.added, m.reactivated, m.newly_retired, m.removed_merged, m.removed_deleted, m.removed_other
              FROM run CROSS JOIN LATERAL zentriq.asset_inventory_movements(run.period_start, run.period_end) m WHERE run.known)
        INSERT INTO zentriq.asset_daily_snapshots (day, department_id, department_name, location_id, location_name, category, os_family,
               devices, not_deployed, missing, with_agent, inventoried, seen_7d, patch_capable, patch_scanned, patch_compliant,
               vuln_assessable, vuln_open_findings, vuln_critical_devices, score_devices, score_sum, encryption_on, encryption_off, encryption_unknown, retired_population,
               added, reactivated, newly_retired, removed_merged, removed_deleted, removed_other)
        SELECT run.day, p.department_id, COALESCE(min(dep.name), max(p.department_name)), p.location_id, COALESCE(min(loc.name), max(p.location_name)), p.category, p.os_family,
               sum(p.devices), sum(p.not_deployed), sum(p.missing), sum(p.with_agent), sum(p.inventoried), sum(p.seen_7d), sum(p.patch_capable), sum(p.patch_scanned),
               CASE WHEN sum(p.patch_scanned) > 0 THEN sum(p.patch_compliant) END, sum(p.assessable),
               CASE WHEN run.vuln_known THEN sum(p.findings) END, CASE WHEN run.vuln_known THEN sum(p.critical) END,
               CASE WHEN run.score_known THEN sum(p.score_devices) END, CASE WHEN run.score_known THEN sum(p.score_sum) END,
               sum(p.enc_on), sum(p.enc_off), sum(p.enc_unknown), sum(p.retired),
               CASE WHEN run.known THEN sum(p.added) END, CASE WHEN run.known THEN sum(p.reactivated) END, CASE WHEN run.known THEN sum(p.newly_retired) END,
               CASE WHEN run.known THEN sum(p.merged) END, CASE WHEN run.known THEN sum(p.deleted) END, CASE WHEN run.known THEN sum(p.other) END
          FROM part p CROSS JOIN run
          LEFT JOIN zentriq.departments dep ON dep.id = p.department_id
          LEFT JOIN zentriq.locations loc ON loc.id = p.location_id
         GROUP BY run.day, run.known, run.vuln_known, run.score_known, p.department_id, p.location_id, p.category, p.os_family
        """;

    // ---- reading --------------------------------------------------------------------------------------------------------------

    /// <summary>Sums of a date over all rows, as JSON: what the API returns for one date. Percentages are left to the reader, with both parts.</summary>
    public async Task<JsonElement?> TotalsAsync(DateOnly day, CancellationToken ct)
    {
        var json = await ScalarAsync("""
            SELECT jsonb_build_object('totalAssets', COALESCE(sum(devices + retired_population), 0), 'activeAssets', COALESCE(sum(devices), 0), 'notDeployed', COALESCE(sum(not_deployed), 0), 'missing', COALESCE(sum(missing), 0),
                   'managedAssets', COALESCE(sum(with_agent), 0), 'inventoriedAssets', COALESCE(sum(inventoried), 0), 'recentlySeenAssets', COALESCE(sum(seen_7d), 0), 'retiredPopulation', COALESCE(sum(retired_population), 0),
                   'newAssets', sum(added), 'reactivatedAssets', sum(reactivated), 'retiredAssets', sum(newly_retired), 'removedAssets', sum(removed_merged + removed_deleted + removed_other),
                   'removedMerged', sum(removed_merged), 'removedDeleted', sum(removed_deleted), 'removedOther', sum(removed_other),
                   'patchCapable', COALESCE(sum(patch_capable), 0), 'patchScanned', COALESCE(sum(patch_scanned), 0), 'patchCompliant', sum(patch_compliant),
                   'vulnerabilityAssessable', COALESCE(sum(vuln_assessable), 0), 'openFindings', sum(vuln_open_findings), 'devicesWithCriticalFindings', sum(vuln_critical_devices),
                   'scoredDevices', sum(score_devices), 'scoreSum', sum(score_sum), 'encryptionOn', COALESCE(sum(encryption_on), 0), 'encryptionOff', COALESCE(sum(encryption_off), 0), 'encryptionUnknown', COALESCE(sum(encryption_unknown), 0))::text
              FROM zentriq.asset_daily_snapshots WHERE day = @p
            """, ct, day) as string;
        return json is null ? null : JsonDocument.Parse(json).RootElement;
    }

    public static string Name(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<object?> ScalarAsync(string sql, CancellationToken ct, object? p = null)
    {
        await using var cmd = ds.CreateCommand(sql);
        if (p is not null) cmd.Parameters.AddWithValue("p", p);
        return await cmd.ExecuteScalarAsync(ct);
    }

    /// <summary>To the administrators; not a second time with the same title on the same day.</summary>
    private async Task NotifyAsync(string kind, string title, string body, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.notifications (user_id, kind, title, body) SELECT NULL, @k, @t, @b
             WHERE NOT EXISTS (SELECT 1 FROM zentriq.notifications WHERE title = @t AND created_at > now() - interval '1 day')
            """);
        cmd.Parameters.AddWithValue("k", kind);
        cmd.Parameters.AddWithValue("t", title);
        cmd.Parameters.AddWithValue("b", body);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
