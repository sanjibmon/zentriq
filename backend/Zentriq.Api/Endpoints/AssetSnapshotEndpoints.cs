using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Snapshots;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Daily asset snapshots: state, history, missing dates, settings, and recovery by an administrator. Internal; the console does not use it
/// yet. Everything needs "System settings" and access to all devices: the figures are sums over the whole organisation.
/// </summary>
public static class AssetSnapshotEndpoints
{
    public sealed record SettingsBody(string? TimeZone, int? RetentionDays);
    public sealed record RecoverBody(string? Reason);

    public static void MapAssetSnapshotEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/asset-snapshots").WithTags("Asset snapshots").RequireModule(Modules.Inventory).RequireAuthorization(Permissions.SettingsManage)
            .AddEndpointFilter(async (ctx, next) => ctx.HttpContext.RequestServices.GetRequiredService<RequestContext>().Scoped
                ? Results.Problem(statusCode: 403, title: "Asset snapshots concern all devices. Your access is limited to part of them.")
                : await next(ctx));

        // ---- state ------------------------------------------------------------------------------------------------------------
        g.MapGet("/status", async (NpgsqlDataSource ds, AssetSnapshotStore store, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT jsonb_build_object('timeZone', z.zone, 'currentDate', (now() AT TIME ZONE z.zone)::date, 'currentDateEnds', ((now() AT TIME ZONE z.zone)::date + 1)::timestamp AT TIME ZONE z.zone,
                       'firstDate', (SELECT value #>> '{}' FROM zentriq.system_settings WHERE key = 'snapshots.first_day'), 'retentionDays', zentriq.asset_snapshot_retention_days(),
                       'lastRecorded', (SELECT max(day) FROM zentriq.asset_snapshot_runs WHERE status = 'completed'),
                       'recorded', (SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE classification = 'ORIGINAL'), 'recovered', (SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE classification = 'RECOVERED'),
                       'missed', (SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE status = 'missed'))::text
                  FROM (SELECT zentriq.reporting_time_zone() AS zone) z
                """);
            var state = JsonDocument.Parse((string)(await cmd.ExecuteScalarAsync(ct))!).RootElement;
            var open = await store.OpenDatesAsync(ct);
            return Results.Ok(new
            {
                state = open.Any(o => o.Status == "failed") ? "failing" : open.Any(o => o.Status == "running") ? "running" : open.Count > 0 ? "waiting" : "up to date",
                schedule = state,
                open = open.Select(o => new { day = o.Day, status = o.Status ?? "waiting", endedAt = o.EndedAt, deadlineAt = o.DeadlineAt, late = o.Late, recovery = o.Recovery }),
            });
        });

        g.MapPut("/settings", async (SettingsBody b, NpgsqlDataSource ds, AssetSnapshotStore store, RequestContext rc, CancellationToken ct) =>
        {
            if (b.TimeZone is null && b.RetentionDays is null) return Validation.Problem("timeZone", "Enter a time zone or a retention.");
            if (b.RetentionDays is < AssetSnapshotStore.RetentionMin or > AssetSnapshotStore.RetentionMax)
                return Validation.Problem("retentionDays", $"Enter {AssetSnapshotStore.RetentionMin} to {AssetSnapshotStore.RetentionMax} days.");
            if (b.TimeZone is { } zone)
                try { await store.SetTimeZoneAsync(zone.Trim(), rc.Actor, ct); }
                catch (SnapshotRuleException ex) { return Validation.Problem("timeZone", ex.Message); }
            if (b.RetentionDays is { } days)
            {
                await using var cmd = ds.CreateCommand("""
                    WITH old AS (SELECT zentriq.asset_snapshot_retention_days() AS days),
                    saved AS (INSERT INTO zentriq.system_settings (key, value, updated_by) VALUES (@k, to_jsonb(@v), @u) ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = now(), updated_by = EXCLUDED.updated_by RETURNING 1)
                    SELECT days FROM old, saved
                    """);
                cmd.Parameters.AddWithValue("k", AssetSnapshotStore.RetentionKey);
                cmd.Parameters.AddWithValue("v", days);
                cmd.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Uuid) { Value = (object?)rc.UserId ?? DBNull.Value });
                var old = await cmd.ExecuteScalarAsync(ct);
                await rc.AuditAsync("settings.update", AssetSnapshotStore.RetentionKey, detail: new { from = old, to = days });
            }
            return Results.Ok(new { ok = true });
        });

        // ---- history ----------------------------------------------------------------------------------------------------------
        g.MapGet("/runs", async (DateOnly? from, DateOnly? to, string? status, int? page, int? pageSize, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            if (status is not (null or "running" or "completed" or "failed" or "missed")) return Validation.Problem("status", "Use running, completed, failed or missed.");
            if (from is { } f && to is { } t && t < f) return Validation.Problem("to", "The end must not be before the start.");
            var (p, size) = Paging.Normalize(page, pageSize);
            await using var cmd = ds.CreateCommand($"""
                SELECT jsonb_build_object('items', COALESCE((SELECT jsonb_agg(x.j ORDER BY x.day DESC) FROM (
                           SELECT r.day, {RunJson} AS j FROM zentriq.asset_snapshot_runs r WHERE (@f::date IS NULL OR r.day >= @f) AND (@t::date IS NULL OR r.day <= @t) AND (@s::text IS NULL OR r.status = @s)
                            ORDER BY r.day DESC LIMIT @l OFFSET @o) x), '[]'),
                       'total', (SELECT count(*) FROM zentriq.asset_snapshot_runs r WHERE (@f::date IS NULL OR r.day >= @f) AND (@t::date IS NULL OR r.day <= @t) AND (@s::text IS NULL OR r.status = @s)),
                       'page', @p, 'pageSize', @l)::text
                """);
            cmd.Parameters.Add(new NpgsqlParameter("f", NpgsqlDbType.Date) { Value = (object?)from ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Date) { Value = (object?)to ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Text) { Value = (object?)status ?? DBNull.Value });
            cmd.Parameters.AddWithValue("p", p);
            cmd.Parameters.AddWithValue("l", size);
            cmd.Parameters.AddWithValue("o", (p - 1) * size);
            return Results.Text((string)(await cmd.ExecuteScalarAsync(ct))!, "application/json");
        });

        g.MapGet("/runs/{day}", async (DateOnly day, NpgsqlDataSource ds, AssetSnapshotStore store, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand($"SELECT {RunJson}::text, r.status, r.classification FROM zentriq.asset_snapshot_runs r WHERE r.day = @d");
            cmd.Parameters.AddWithValue("d", day);
            string json, status; string? kind;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Results.NotFound();
                (json, status, kind) = (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
            }
            return Results.Ok(new { run = JsonDocument.Parse(json).RootElement, figures = status == "completed" ? await store.TotalsAsync(day, ct) : null, notice = kind == "RECOVERED" ? AssetSnapshotStore.RecoveredNotice : null });
        });

        // ---- missing dates ------------------------------------------------------------------------------------------------------
        g.MapGet("/missing", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand($"""
                SELECT jsonb_build_object('items', COALESCE(jsonb_agg({RunJson} || jsonb_build_object(
                           'recoverable', r.day >= (now() AT TIME ZONE r.time_zone)::date - {AssetSnapshotStore.RecoveryDays},
                           'recoverableUntil', (r.day + {AssetSnapshotStore.RecoveryDays + 1})::timestamp AT TIME ZONE r.time_zone,
                           'recoveryPending', COALESCE(r.recovery_requested_at > now() - interval '24 hours', false)) ORDER BY r.day DESC), '[]'))::text
                  FROM zentriq.asset_snapshot_runs r WHERE r.status = 'missed'
                """);
            return Results.Text((string)(await cmd.ExecuteScalarAsync(ct))!, "application/json");
        });

        // ---- execution ----------------------------------------------------------------------------------------------------------
        g.MapPost("/run", async (AssetSnapshotStore store, RequestContext rc, CancellationToken ct) =>
        {
            var queued = await store.RunOpenAsync(rc.Actor, ct);
            return Results.Accepted(null, new { items = queued.Select(q => new { day = q.Day, jobId = q.Job }), message = queued.Count == 0 ? "No date is waiting. The current date is recorded after it has ended." : "Queued." });
        });

        g.MapPost("/runs/{day}/recover", async (DateOnly day, RecoverBody b, AssetSnapshotStore store, RequestContext rc, CancellationToken ct) =>
        {
            try
            {
                var job = await store.RecoverAsync(day, b.Reason ?? "", rc.Actor, ct);
                return Results.Accepted($"/api/v1/jobs/{job}", new { day, jobId = job, notice = AssetSnapshotStore.RecoveredNotice });
            }
            catch (SnapshotRuleException ex) { return Results.Problem(statusCode: 409, title: ex.Message); }
        });
    }

    /// <summary>One run. The administrator who asked for a recovery by name, when the account still exists.</summary>
    private const string RunJson = """
        jsonb_build_object('day', r.day, 'status', r.status, 'classification', r.classification, 'timeZone', r.time_zone, 'periodStart', r.period_start, 'periodEnd', r.period_end, 'deadlineAt', r.deadline_at,
               'isTransition', r.is_transition, 'movementsKnown', COALESCE(r.events_from <= r.period_start, false), 'attempts', r.attempts, 'startedAt', r.started_at, 'finishedAt', r.finished_at, 'durationMs', r.duration_ms,
               'lastError', r.last_error, 'missedAt', r.missed_at, 'takenAt', r.taken_at, 'devices', r.devices, 'rows', r.row_count, 'definition', r.definition,
               'vulnerabilitiesCheckedAt', r.vuln_checked_at, 'scoresCheckedAt', r.score_checked_at,
               'recovery', CASE WHEN r.recovery_requested_at IS NOT NULL THEN jsonb_build_object('requestedAt', r.recovery_requested_at, 'requestedBy', (SELECT u.display_name FROM zentriq.users u WHERE u.id = r.recovery_requested_by),
                                'requestedById', r.recovery_requested_by, 'reason', r.recovery_reason) END)
        """;
}
