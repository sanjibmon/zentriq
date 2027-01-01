using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Domain;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Executive;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Jobs;
using Zentriq.Infrastructure.Lifecycle;
using Zentriq.Infrastructure.Snapshots;

namespace Zentriq.Tests;

/// <summary>
/// Daily asset snapshots, milestone 2: time zone, schedule, recording, crash, missed dates, recovery, figures, retention and access, with the
/// real store and job queue on a real database. "Now" cannot be moved, so the tests choose a time zone in which it is a few hours
/// after midnight (the last date is inside its 12 hours) or in the evening (it is late).
/// </summary>
public sealed class AssetSnapshotEngineTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    private NpgsqlDataSource _ds = null!;
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is not { Length: > 0 }) return;
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.1-test");
        _ds = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_db.AppConnection) { Pooling = true, MaxPoolSize = 20 }.ConnectionString);
    }
    public async Task DisposeAsync()
    {
        if (_ds is not null) await _ds.DisposeAsync();
        await _db.DisposeAsync();
    }

    private AssetSnapshotStore Store(NpgsqlDataSource? ds = null) => new(ds ?? _ds, new JobQueue(ds ?? _ds), new AuditWriter(ds ?? _ds));
    private async Task<object?> One(string sql) { await using var c = _ds.CreateCommand(sql); return await c.ExecuteScalarAsync(); }
    private async Task Exec(string sql) { await using var c = _ds.CreateCommand(sql); await c.ExecuteNonQueryAsync(); }
    /// <summary>As the owner and without the guards: to build a past that cannot be waited for.</summary>
    private async Task Past(string sql)
    {
        string[] tables = ["asset_snapshot_runs", "asset_daily_snapshots", "asset_inventory_events", "inventory_event_holds"];
        await using var owner = new NpgsqlConnection(_db.OwnerConnection);
        await owner.OpenAsync();
        await TestDatabase.Exec(owner, string.Concat(tables.Select(t => $"ALTER TABLE zentriq.{t} DISABLE TRIGGER USER;")) + sql + "; SET CONSTRAINTS ALL IMMEDIATE;" + string.Concat(tables.Select(t => $"ALTER TABLE zentriq.{t} ENABLE TRIGGER USER;")));
    }

    /// <summary>A time zone in which it is that hour now.</summary>
    private static string ZoneAt(int hour)
    {
        var offset = (hour - DateTime.UtcNow.Hour + 36) % 24 - 12;
        return offset == 0 ? "UTC" : $"Etc/GMT{(offset > 0 ? "-" : "+")}{Math.Abs(offset)}";   // POSIX: the sign is turned round
    }
    /// <summary>The feature has been in use for some days in this zone; nothing is recorded yet.</summary>
    private async Task<DateOnly> Begin(string zone, int daysAgo = 1)
    {
        await Exec($"SELECT zentriq.set_reporting_time_zone('{zone}', NULL)");
        await Exec($"UPDATE zentriq.system_settings SET value = to_jsonb(((now() AT TIME ZONE '{zone}')::date - {daysAgo})::text) WHERE key = 'snapshots.first_day'");
        return (DateOnly)(await Day(1))!;
    }
    private async Task<DateOnly> Day(int ago) { await using var c = _ds.CreateCommand($"SELECT (now() AT TIME ZONE zentriq.reporting_time_zone())::date - {ago}"); await using var r = await c.ExecuteReaderAsync(); await r.ReadAsync(); return r.GetFieldValue<DateOnly>(0); }
    private async Task<AuditActor> Anna() => new((Guid)(await One("INSERT INTO zentriq.users (email, display_name, password_hash) VALUES ('anna@example.test', 'Anna', 'x') RETURNING id"))!, "anna@example.test", null);
    private Task<object?> Run(DateOnly day, string columns) => One($"SELECT concat_ws(' ', {columns}) FROM zentriq.asset_snapshot_runs WHERE day = '{day:yyyy-MM-dd}'");
    private Task<object?> Audit(string prefix) => One($"SELECT COALESCE(string_agg(action || ':' || outcome, ' ' ORDER BY id), '') FROM zentriq.audit_events WHERE action LIKE '{prefix}%'");
    private async Task<JsonElement> Figures(DateOnly day) => (await Store().TotalsAsync(day, default))!.Value;
    private static string Get(JsonElement e, string name) => e.GetProperty(name).ValueKind == JsonValueKind.Null ? "null" : e.GetProperty(name).ToString();

    // ---- time zone ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Server_time_zones_get_their_international_names()
    {
        Assert.Equal("Asia/Kolkata", AssetSnapshotStore.IanaName(TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")));
        Assert.Equal("UTC", AssetSnapshotStore.IanaName(TimeZoneInfo.Utc));
        // A Windows server in India. Built here, because not every Linux has the zone under its Windows name.
        Assert.Equal("Asia/Kolkata", AssetSnapshotStore.IanaName(TimeZoneInfo.CreateCustomTimeZone("India Standard Time", TimeSpan.FromMinutes(330), "India", "India")));
        Assert.Null(AssetSnapshotStore.IanaName(TimeZoneInfo.CreateCustomTimeZone("House Time", TimeSpan.FromMinutes(77), "House Time", "House Time")));
    }

    [DbFact]
    public async Task The_server_zone_is_written_once_and_then_only_the_setting_counts()
    {
        Assert.Equal("Asia/Kolkata", await Store().EnsureTimeZoneAsync(TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"), default));
        Assert.Equal("Asia/Kolkata", await Store().EnsureTimeZoneAsync(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"), default));   // the server moved: no effect
        Assert.Equal("settings.update:Success", await Audit("settings"));
        Assert.Equal(true, await One("SELECT (value #>> '{}')::date = (now() AT TIME ZONE 'Asia/Kolkata')::date FROM zentriq.system_settings WHERE key = 'snapshots.first_day'"));
        // Nothing has ended since: nothing to do, and nothing is called missed that was never due.
        Assert.Equal(0, (await Store().TickAsync(default)).Queued);
        Assert.Equal(0L, await One("SELECT count(*) FROM zentriq.asset_snapshot_runs"));
    }

    [DbFact]
    public async Task A_server_zone_without_an_international_name_gives_UTC_and_a_notification()
    {
        Assert.Equal("UTC", await Store().EnsureTimeZoneAsync(TimeZoneInfo.CreateCustomTimeZone("House Time", TimeSpan.FromMinutes(77), "House Time", "House Time"), default));
        Assert.Equal("Reporting time zone set to UTC", await One("SELECT title FROM zentriq.notifications"));
    }

    [DbFact]
    public async Task A_new_time_zone_is_checked_audited_and_leaves_recorded_dates_alone()
    {
        var anna = await Anna();
        var zone = ZoneAt(3);
        var day = await Begin(zone);
        foreach (var bad in new[] { "IST", "", "Asia/Nowhere", "+05:30", "asia/kolkata" }) await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().SetTimeZoneAsync(bad, anna, default));
        // While a date is waiting to be recorded, its limits must not move.
        Assert.Contains("not finished yet", (await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().SetTimeZoneAsync(ZoneAt(5), anna, default))).Message);
        await Store().RecordAsync(day, default);
        var before = await One("SELECT r::text FROM zentriq.asset_snapshot_runs r");

        Assert.Equal(zone, await Store().SetTimeZoneAsync(ZoneAt(5), anna, default));
        Assert.Equal(before, await One("SELECT r::text FROM zentriq.asset_snapshot_runs r"));
        Assert.Equal("anna@example.test settings.update reporting.time_zone " + zone + " " + ZoneAt(5), await One("SELECT concat_ws(' ', actor_name, action, target, detail ->> 'from', detail ->> 'to') FROM zentriq.audit_events WHERE action = 'settings.update'"));
        // The running date is the first in the new zone: it begins where the last one ended, is two hours shorter, and says so.
        await Past($"UPDATE zentriq.asset_snapshot_runs SET day = day - 1, period_start = period_start - interval '1 day', period_end = period_end - interval '1 day', deadline_at = deadline_at - interval '1 day'");
        var next = (await Store().RecordAsync(day, default)).Day;
        Assert.Equal("22.0 t", await Run(next, "round(extract(epoch FROM period_end - period_start) / 3600, 1), is_transition"));
        Assert.Equal(true, await One("SELECT (SELECT period_end FROM zentriq.asset_snapshot_runs ORDER BY day LIMIT 1) = (SELECT period_start FROM zentriq.asset_snapshot_runs ORDER BY day DESC LIMIT 1)"));
    }

    [DbFact]
    public async Task Zones_a_day_apart_are_refused()
    {
        var anna = await Anna();
        await Exec("SELECT zentriq.set_reporting_time_zone('Pacific/Kiritimati', NULL)");   // UTC+14
        var day = await Day(1);
        await Past($"INSERT INTO zentriq.asset_snapshot_runs (day, status, time_zone, period_start, period_end, deadline_at, missed_at) SELECT d, 'missed', z, d::timestamp AT TIME ZONE z, (d + 1)::timestamp AT TIME ZONE z, (d + 1)::timestamp AT TIME ZONE z + interval '12 hours', now() FROM (SELECT '{day:yyyy-MM-dd}'::date AS d, 'Pacific/Kiritimati' AS z) x");
        Assert.Contains("24 hours or more apart", (await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().SetTimeZoneAsync("Pacific/Honolulu", anna, default))).Message);   // UTC-10
        Assert.Equal("Pacific/Kiritimati", await One("SELECT zentriq.reporting_time_zone()"));
        Assert.Equal("Pacific/Kiritimati", await Store().SetTimeZoneAsync("Asia/Kolkata", anna, default));
    }

    /// <summary>A year without a worker, in zones that change to and from summer time at night and at midnight itself.</summary>
    [DbFact]
    public async Task Summer_time_gives_dates_of_23_and_25_hours_without_gap_or_overlap()
    {
        foreach (var zone in new[] { "America/New_York", "Asia/Beirut", "America/Havana", "Australia/Lord_Howe", "Asia/Kolkata" })
        {
            await Past("DELETE FROM zentriq.asset_snapshot_runs");
            await Exec("DELETE FROM zentriq.system_settings WHERE key IN ('reporting.time_zone', 'snapshots.first_day')");
            await Begin(zone, 366);
            var (_, missed) = await Store().TickAsync(default);
            Assert.True(missed.Count is 365 or 366);   // yesterday may still be inside its 12 hours
            var hours = (string)(await One("SELECT string_agg(DISTINCT (extract(epoch FROM period_end - period_start) / 3600)::numeric(4,1)::text, ' ') FROM zentriq.asset_snapshot_runs"))!;
            // Only rules that have been the same for decades are named; politics may change the others.
            if (zone == "America/New_York") Assert.Equal("23.0 24.0 25.0", hours);
            if (zone == "Asia/Kolkata") Assert.Equal("24.0", hours);
            Assert.True(hours.Split(' ').All(h => h is "23.0" or "23.5" or "24.0" or "24.5" or "25.0"));
            Assert.Equal(0L, await One("SELECT count(*) FROM (SELECT period_start, lag(period_end) OVER (ORDER BY day) AS before FROM zentriq.asset_snapshot_runs) x WHERE period_start <> before"));
            Assert.Equal(0L, await One("SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE is_transition"));
        }
    }

    // ---- schedule -------------------------------------------------------------------------------------------------------------

    [DbFact]
    public async Task The_schedule_queues_a_date_once_however_often_it_runs()
    {
        var day = await Begin(ZoneAt(3));
        var ticks = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Store().TickAsync(default)));
        Assert.True(ticks.All(t => t.Queued == 1 && t.Missed.Count == 0));
        Assert.Equal($"1 asset-snapshot:{day:yyyy-MM-dd} {day:yyyy-MM-dd} 6", await One("SELECT concat_ws(' ', count(*), min(idempotency_key), min(payload ->> 'day'), min(max_attempts)) FROM zentriq.jobs WHERE job_type = 'assets.snapshot'"));
        Assert.Equal(true, await One("SELECT j.run_after = o.ended_at + interval '2 minutes' FROM zentriq.jobs j, zentriq.asset_snapshot_open_dates() o"));
        // Recorded: nothing left. The current date is never taken before it has ended.
        await Store().RecordAsync(day, default);
        Assert.Equal(0, (await Store().TickAsync(default)).Queued);
        Assert.Contains("not ended yet", (await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecordAsync(day.AddDays(1), default))).Message);
        Assert.Contains("before the snapshots were introduced", (await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecordAsync(day.AddDays(-1), default))).Message);
        Assert.Equal(1L, await One("SELECT count(*) FROM zentriq.asset_snapshot_runs"));
    }

    [DbFact]
    public async Task An_administrator_starts_a_date_again_whose_job_gave_up()
    {
        var anna = await Anna();
        await Begin(ZoneAt(3));
        await Store().TickAsync(default);
        var first = (Guid)(await One("SELECT id FROM zentriq.jobs"))!;
        Assert.Equal(first, (await Store().RunOpenAsync(anna, default)).Single().Job);   // waiting already
        await Exec("UPDATE zentriq.jobs SET status = 'failed'");
        await Store().TickAsync(default);
        Assert.Equal(1L, await One("SELECT count(*) FROM zentriq.jobs"));                 // the schedule does not try for ever
        var second = (await Store().RunOpenAsync(anna, default)).Single().Job;
        Assert.True(second != first);
        Assert.Equal(second, (await Store().RunOpenAsync(anna, default)).Single().Job);
        Assert.Equal(2L, await One("SELECT count(*) FROM zentriq.jobs"));
        Assert.Equal("snapshot.run_request:Success snapshot.run_request:Success snapshot.run_request:Success", await Audit("snapshot"));
    }

    /// <summary>In the evening of the next day the 12 hours are over: reported once, never recorded as an original.</summary>
    [DbFact]
    public async Task After_twelve_hours_a_date_is_missed_and_reported_once()
    {
        var day = await Begin(ZoneAt(18), 3);
        await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecordAsync(day, default));
        var ticks = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Store().TickAsync(default)));
        Assert.Equal(3, ticks.Sum(t => t.Missed.Count));
        Assert.Equal(0, ticks.Sum(t => t.Queued));
        Assert.Equal("missed missed missed", await One("SELECT string_agg(status, ' ') FROM zentriq.asset_snapshot_runs"));
        Assert.Equal("snapshot.missed:Failure snapshot.missed:Failure snapshot.missed:Failure", await Audit("snapshot"));
        Assert.Equal($"3 daily asset snapshots missed: {day.AddDays(-2):yyyy-MM-dd} to {day:yyyy-MM-dd}", await One("SELECT title FROM zentriq.notifications"));
        await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecordAsync(day, default));
        Assert.Equal(0L, await One("SELECT count(*) FROM zentriq.asset_daily_snapshots"));
    }

    // ---- recording ------------------------------------------------------------------------------------------------------------

    [DbFact]
    public async Task Several_workers_record_a_date_once()
    {
        await Exec("INSERT INTO zentriq.assets (hostname, category, source, os_family) SELECT 'PC-' || i, 'endpoint', 'manual', 'windows' FROM generate_series(1, 50) i");
        var day = await Begin(ZoneAt(3));
        for (var round = 0; round < 6; round++)
        {
            var all = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Store().RecordAsync(day, default)));
            Assert.Equal(1, all.Count(r => r.Outcome == "recorded"));
            Assert.Equal(8, all.Count(r => r is { Devices: 50, Rows: 1, Classification: "ORIGINAL" }));
            Assert.Equal("1 50", await One("SELECT count(*) || ' ' || sum(devices) FROM zentriq.asset_daily_snapshots"));
            await Past("DELETE FROM zentriq.asset_snapshot_runs");
        }
    }

    /// <summary>The worker is gone in the middle of writing. Nothing half-written remains, and the next one finishes the date.</summary>
    [DbFact]
    public async Task A_crash_leaves_no_figures_and_the_next_worker_finishes_the_date()
    {
        await Exec("INSERT INTO zentriq.assets (hostname, category, source, os_family) VALUES ('PC', 'endpoint', 'manual', 'windows')");
        var day = await Begin(ZoneAt(3));
        var queue = new JobQueue(_ds);
        await Store().TickAsync(default);
        await Exec("UPDATE zentriq.jobs SET run_after = now()");
        var job = (await queue.LeaseNextAsync("worker-1", TimeSpan.FromSeconds(60), maintenance: false))!;
        await using (var dying = new NpgsqlConnection(_db.AppConnection))
        {
            await dying.OpenAsync();
            await TestDatabase.Exec(dying, $"SELECT zentriq.start_asset_snapshot('{day:yyyy-MM-dd}')");
            await TestDatabase.Exec(dying, $"""
                BEGIN; INSERT INTO zentriq.asset_daily_snapshots (day, category, os_family, devices, not_deployed, missing, with_agent, inventoried, seen_7d, patch_capable, patch_scanned, vuln_assessable, encryption_on, encryption_off, encryption_unknown, retired_population)
                VALUES ('{day:yyyy-MM-dd}', 'endpoint', 'windows', 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
                """);
            await One($"SELECT pg_terminate_backend({dying.ProcessID})");
        }
        Assert.Equal("running 1", await Run(day, "status, attempts"));
        Assert.Equal(0L, await One("SELECT count(*) FROM zentriq.asset_daily_snapshots"));
        // Its lease runs out; the job goes back to the queue with one attempt used.
        Assert.Equal(0, await queue.RecoverExpiredLeasesAsync());
        await Exec("UPDATE zentriq.jobs SET lease_expires_at = now() - interval '1 second'");
        Assert.Equal(1, await queue.RecoverExpiredLeasesAsync());
        var again = (await queue.LeaseNextAsync("worker-2", TimeSpan.FromSeconds(60), maintenance: false))!;
        Assert.Equal((job.Id, 2), (again.Id, again.Attempts));
        Assert.Equal("recorded", (await Store().RecordAsync(day, default)).Outcome);
        Assert.Equal("completed 2 ORIGINAL 1", await Run(day, "status, attempts, classification, devices"));
        // The first worker was only slow and comes back: the date is as it was.
        Assert.Equal("already recorded", (await Store().RecordAsync(day, default)).Outcome);
        Assert.Equal("completed 2 ORIGINAL 1", await Run(day, "status, attempts, classification, devices"));
    }

    [DbFact]
    public async Task A_failed_attempt_is_noted_and_tried_again()
    {
        var day = await Begin(ZoneAt(3));
        await Past("CREATE FUNCTION zentriq.broken() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''disk full''; END'; CREATE TRIGGER a_broken BEFORE INSERT ON zentriq.asset_daily_snapshots FOR EACH STATEMENT EXECUTE FUNCTION zentriq.broken()");
        for (var i = 0; i < 2; i++) await Assert.ThrowsAsync<PostgresException>(() => Store().RecordAsync(day, default));
        Assert.Equal("failed 2 disk full", await Run(day, "status, attempts, last_error"));
        Assert.Equal(1, (await Store().OpenDatesAsync(default)).Count);          // still due
        await Store().ReportFailureAsync(day, "disk full", default);
        Assert.Equal("snapshot.failed:Failure", await Audit("snapshot"));
        Assert.Equal($"Daily asset snapshot failed: {day:yyyy-MM-dd}", await One("SELECT title FROM zentriq.notifications"));
        await Past("DROP TRIGGER a_broken ON zentriq.asset_daily_snapshots; DROP FUNCTION zentriq.broken()");
        Assert.Equal("recorded", (await Store().RecordAsync(day, default)).Outcome);
        Assert.Equal("completed 3 0 0", await Run(day, "status, attempts, devices, row_count"));   // an empty inventory is a valid result
    }

    // ---- recovery -------------------------------------------------------------------------------------------------------------

    [DbFact]
    public async Task Missed_dates_of_seven_days_are_recovered_by_an_administrator_and_marked()
    {
        var anna = await Anna();
        await Exec("INSERT INTO zentriq.assets (hostname, category, source, os_family) VALUES ('PC', 'endpoint', 'manual', 'windows')");
        var day = await Begin(ZoneAt(18), 9);
        await Store().TickAsync(default);
        Assert.Equal(9L, await One("SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE status = 'missed'"));
        var (oldest, tooOld) = (await Day(7), await Day(8));

        foreach (var (d, reason, actor, message) in new[]
                 {
                     (tooOld, "Server was off", anna, "more than 7 days old"), (day.AddDays(1), "Server was off", anna, "not marked as missed"), (day, " x ", anna, "reason of the recovery"),
                     (day, "Server was off", AuditActor.System("test"), "signed-in administrator"),
                 })
            Assert.Contains(message, (await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecoverAsync(d, reason, actor, default))).Message);
        Assert.Equal(0L, await One("SELECT count(*) FROM zentriq.jobs"));
        await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecordAsync(day, default));   // not without a request

        foreach (var d in new[] { oldest, day })
        {
            await Store().RecoverAsync(d, " Server was off ", anna, default);
            await Store().TickAsync(default);                                                        // the schedule leaves it alone
            var r = await Store().RecordAsync(d, default);
            Assert.Equal(("recorded", "RECOVERED", 1), (r.Outcome, r.Classification, r.Devices));
            Assert.Equal("completed RECOVERED Server was off t t", await Run(d, $"status, classification, recovery_reason, recovery_requested_by = '{anna.Id}', taken_at > deadline_at"));
            Assert.Equal("RECOVERED", await One($"SELECT classification FROM zentriq.asset_daily_snapshots WHERE day = '{d:yyyy-MM-dd}'"));
        }
        // Once recovered it is final as well.
        Assert.Contains("not marked as missed", (await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecoverAsync(day, "Again please", anna, default))).Message);
        Assert.Equal("4 2 2 1", await One("SELECT concat_ws(' ', count(*) FILTER (WHERE action = 'snapshot.recovery_denied') - 1, count(*) FILTER (WHERE action = 'snapshot.recovery_request'), count(*) FILTER (WHERE action = 'snapshot.recovered'), count(*) FILTER (WHERE action = 'snapshot.missed') / 9) FROM zentriq.audit_events"));
    }

    [DbFact]
    public async Task An_original_is_never_overwritten()
    {
        var anna = await Anna();
        await Exec("INSERT INTO zentriq.assets (hostname, category, source, os_family) VALUES ('PC', 'endpoint', 'manual', 'windows')");
        var day = await Begin(ZoneAt(3));
        await Store().RecordAsync(day, default);
        var before = await One("SELECT (SELECT r::text FROM zentriq.asset_snapshot_runs r) || (SELECT s::text FROM zentriq.asset_daily_snapshots s)");
        await Exec("INSERT INTO zentriq.assets (hostname, category, source, os_family) VALUES ('PC2', 'endpoint', 'manual', 'windows')");
        Assert.Equal("already recorded", (await Store().RecordAsync(day, default)).Outcome);
        await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecoverAsync(day, "I want other figures", anna, default));
        Assert.Equal(0, (await Store().RunOpenAsync(anna, default)).Count);
        foreach (var sql in new[] { "UPDATE zentriq.asset_snapshot_runs SET status = 'running'", "UPDATE zentriq.asset_snapshot_runs SET classification = 'RECOVERED'", "DELETE FROM zentriq.asset_snapshot_runs", "UPDATE zentriq.asset_daily_snapshots SET devices = 9", "DELETE FROM zentriq.asset_daily_snapshots" })
            await Assert.ThrowsAsync<PostgresException>(() => Exec(sql));
        Assert.Equal(before, await One("SELECT (SELECT r::text FROM zentriq.asset_snapshot_runs r) || (SELECT s::text FROM zentriq.asset_daily_snapshots s)"));
    }

    [DbFact]
    public async Task A_failed_recovery_is_tried_for_a_day_and_a_forgotten_request_expires()
    {
        var anna = await Anna();
        var day = await Begin(ZoneAt(18));
        await Store().TickAsync(default);
        await Store().RecoverAsync(day, "Server was off", anna, default);
        await Exec($"SELECT zentriq.start_asset_snapshot('{day:yyyy-MM-dd}'); UPDATE zentriq.asset_snapshot_runs SET status = 'failed', last_error = 'x'");
        Assert.Equal(0, (await Store().TickAsync(default)).Missed.Count);
        Assert.Equal("failed", await Run(day, "status"));
        await Past("UPDATE zentriq.asset_snapshot_runs SET recovery_requested_at = now() - interval '25 hours'");
        Assert.Equal(0, (await Store().TickAsync(default)).Missed.Count);      // missed again, but reported the first time
        Assert.Equal("missed", await Run(day, "status"));
        Assert.Contains("more than 24 hours old", (await Assert.ThrowsAsync<SnapshotRuleException>(() => Store().RecordAsync(day, default))).Message);
        await Store().RecoverAsync(day, "Server was off", anna, default);
        Assert.Equal("RECOVERED", (await Store().RecordAsync(day, default)).Classification);
    }

    // ---- figures --------------------------------------------------------------------------------------------------------------

    /// <summary>Every figure against a small inventory counted by hand, and against the key figures of the Executive Summary.</summary>
    [DbFact]
    public async Task Figures_follow_their_definitions_and_agree_with_the_dashboards()
    {
        var day = await Begin(ZoneAt(3));
        // 1 used: agent, scanned, clean, encrypted. 2 used: agent, scanned, misses a security update, not encrypted, critical finding. 3 agent, scan failed. 4 no agent, seen 20 days ago, unknown encryption.
        // 5 in stock. 6 missing. 7 Linux server with a high finding only. 8 retired. 9 disposed, 10 duplicate, 11 excluded. 12 printer without a system.
        await Exec("""
            SET search_path = zentriq, public;
            INSERT INTO departments (id, name) VALUES ('00000000-0000-0000-0000-00000000000d', 'Finance');
            INSERT INTO assets (id, hostname, category, source, os_family, status, inventory_status, last_seen_at, department_id, merged_into)
            SELECT ('00000000-0000-0000-0000-0000000000' || lpad(i::text, 2, '0'))::uuid, 'D' || i, CASE i WHEN 7 THEN 'server' WHEN 12 THEN 'printer' ELSE 'endpoint' END, 'manual',
                   CASE i WHEN 7 THEN 'linux' WHEN 12 THEN NULL ELSE 'windows' END, CASE WHEN i IN (8, 9) THEN 'retired' WHEN i = 10 THEN 'duplicate' WHEN i = 11 THEN 'excluded' ELSE 'active' END,
                   CASE WHEN i IN (1, 2, 3, 4, 7, 8) THEN 'success' ELSE 'not_collected' END, now() - CASE WHEN i = 4 THEN interval '20 days' ELSE interval '1 day' END,
                   CASE WHEN i IN (1, 2, 8) THEN '00000000-0000-0000-0000-00000000000d'::uuid END, CASE WHEN i = 10 THEN '00000000-0000-0000-0000-000000000001'::uuid END FROM generate_series(1, 12) i;
            UPDATE asset_lifecycle SET stage = 'in_stock', status = 'new' WHERE asset_id = '00000000-0000-0000-0000-000000000005';
            UPDATE asset_lifecycle SET stage = 'missing', status = 'lost' WHERE asset_id = '00000000-0000-0000-0000-000000000006';
            INSERT INTO agent_registrations (id, asset_id, agent_version, cert_thumbprint, status, hostname, capabilities, enrolled_at, last_checkin_at)
            SELECT gen_random_uuid(), ('00000000-0000-0000-0000-0000000000' || lpad(i::text, 2, '0'))::uuid, '1', md5(i::text || s), s, 'D' || i, CASE WHEN i = 7 THEN ARRAY[]::text[] ELSE ARRAY['patch-management'] END, now(), now()
              FROM (VALUES (1, 'active'), (1, 'replaced'), (2, 'active'), (3, 'active'), (4, 'revoked'), (7, 'active'), (8, 'active')) v(i, s);
            INSERT INTO asset_patch_scans (asset_id, scanned_at, ok, missing) SELECT ('00000000-0000-0000-0000-0000000000' || lpad(i::text, 2, '0'))::uuid, now(), i <> 3, 0 FROM unnest(ARRAY[1, 2, 3, 8]) i;
            INSERT INTO asset_inventory_documents (asset_id, source, collected_at, document) SELECT ('00000000-0000-0000-0000-0000000000' || lpad(i::text, 2, '0'))::uuid, 'agent', now(), d::jsonb
              FROM (VALUES (1, '{"security":{"diskEncryption":true}}'), (2, '{"security":{"diskEncryption":false}}'), (3, '{"security":{"diskEncryption":true}}'), (4, '{"security":{}}'), (7, '{"security":{"diskEncryption":true}}'), (8, '{"security":{"diskEncryption":false}}')) v(i, d);
            INSERT INTO software_inventory (asset_id, name) SELECT ('00000000-0000-0000-0000-0000000000' || lpad(i::text, 2, '0'))::uuid, 'App' FROM unnest(ARRAY[1, 2, 3, 7, 8]) i, generate_series(1, 2);
            """);
        await One("SELECT 1");
        // Before any evaluation: unknown is null, and never 0.
        var empty = await Store().RecordAsync(day, default);
        Assert.Equal("ORIGINAL", empty.Classification);
        var f = await Figures(day);
        foreach (var name in new[] { "openFindings", "devicesWithCriticalFindings", "scoredDevices", "scoreSum", "newAssets", "reactivatedAssets", "retiredAssets", "removedAssets" }) Assert.Equal(name + " null", name + " " + Get(f, name));
        await Past("DELETE FROM zentriq.asset_snapshot_runs");

        // The evaluation ran, but without CVE data it cannot have found anything: still not known.
        await Exec("UPDATE zentriq.vuln_feed_status SET last_ok_at = now() WHERE source = 'evaluate'");
        await Store().RecordAsync(day, default);
        Assert.Equal("null", Get(await Figures(day), "openFindings"));
        await Past("DELETE FROM zentriq.asset_snapshot_runs");
        await Exec("UPDATE zentriq.vuln_feed_status SET last_ok_at = NULL WHERE source = 'evaluate'");

        await Exec("""
            SET search_path = zentriq, public;
            INSERT INTO vuln_cves (cve_id, severity) VALUES ('CVE-1', 'critical'), ('CVE-2', 'high');
            INSERT INTO vuln_findings (asset_id, cve_id, software_name, vendor, product, status) SELECT ('00000000-0000-0000-0000-0000000000' || lpad(i::text, 2, '0'))::uuid, c, 'App', 'v', 'p', s
              FROM (VALUES (2, 'CVE-1', 'open'), (2, 'CVE-2', 'in_progress'), (7, 'CVE-2', 'open'), (1, 'CVE-1', 'fixed'), (3, 'CVE-1', 'accepted'), (8, 'CVE-1', 'open')) v(i, c, s);
            """);
        await Store().RecordAsync(day, default);
        Assert.Equal("null", Get(await Figures(day), "openFindings"));          // findings, but no completed evaluation
        await Past("DELETE FROM zentriq.asset_snapshot_runs");

        await Exec("""
            SET search_path = zentriq, public;
            UPDATE vuln_feed_status SET last_ok_at = now() WHERE source = 'evaluate';
            INSERT INTO patches (id, title, classification, platform) VALUES ('00000000-0000-0000-0000-0000000000f1', 'Fix', 'security', 'windows'), ('00000000-0000-0000-0000-0000000000f2', 'Tool', 'tools', 'windows');
            INSERT INTO asset_patches (asset_id, patch_id, state) VALUES ('00000000-0000-0000-0000-000000000002', '00000000-0000-0000-0000-0000000000f1', 'missing'), ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-0000000000f2', 'missing');
            INSERT INTO sec_scores (baseline_id, asset_id, score, evaluated_at) SELECT (SELECT id FROM sec_baselines ORDER BY built_in DESC, enabled DESC, name LIMIT 1), ('00000000-0000-0000-0000-0000000000' || lpad(i::text, 2, '0'))::uuid, s, now()
              FROM (VALUES (1, 90), (2, 41), (3, NULL::int), (8, 10)) v(i, s);
            """);
        await Store().RecordAsync(day, default);
        f = await Figures(day);
        foreach (var (name, expected) in new[]
                 {
                     ("totalAssets", 10), ("activeAssets", 8), ("retiredPopulation", 2), ("notDeployed", 1), ("missing", 1), ("managedAssets", 4), ("inventoriedAssets", 5), ("recentlySeenAssets", 7),
                     ("patchCapable", 3), ("patchScanned", 2), ("patchCompliant", 1), ("vulnerabilityAssessable", 4), ("openFindings", 3), ("devicesWithCriticalFindings", 1),
                     ("scoredDevices", 2), ("scoreSum", 131), ("encryptionOn", 2), ("encryptionOff", 1), ("encryptionUnknown", 1),
                 })
            Assert.Equal($"{name} {expected}", $"{name} {Get(f, name)}");
        // Finance: devices 1 and 2, and the retired 8. Names are as on the date, also after the department is renamed.
        await Exec("UPDATE zentriq.departments SET name = 'Accounts'");
        Assert.Equal("Finance 2 1", await One("SELECT concat_ws(' ', department_name, sum(devices), sum(retired_population)) FROM zentriq.asset_daily_snapshots WHERE department_id IS NOT NULL GROUP BY department_name"));
        Assert.Equal("unknown 1", await One("SELECT os_family || ' ' || devices FROM zentriq.asset_daily_snapshots WHERE category = 'printer'"));

        // The same questions to the code of the Executive Summary.
        await using var conn = await _ds.OpenConnectionAsync();
        var kpi = await ExecutiveSummary.MeasureAsync(conn, ExecutiveSummary.All.Where(k => k.Key is "patch_compliance" or "critical_vulns" or "security_score" or "missing_assets"), default);
        Assert.Equal(50m, kpi["patch_compliance"].Value);                       // 1 of 2
        Assert.Equal(65.5m, kpi["security_score"].Value);                       // 131 / 2
        Assert.Equal(1m, kpi["critical_vulns"].Value);
        Assert.Equal(1m, kpi["missing_assets"].Value);
        Assert.Equal(0L, await One("SELECT count(*) FROM zentriq.kpi_snapshots"));   // nothing was written there
    }

    /// <summary>Arrivals and departures through the real code, moved into the date: each device once, in its own class.</summary>
    [DbFact]
    public async Task New_reactivated_retired_and_removed_devices_are_counted_from_their_events()
    {
        var day = await Begin(ZoneAt(3));
        await Past($"UPDATE zentriq.schema_migrations SET applied_at = now() - interval '9 days' WHERE version = 62");
        await using var c = await _ds.OpenConnectionAsync();
        var d = new Dictionary<string, Guid>();
        async Task Add(params string[] names)
        {
            foreach (var n in names) { await using var cmd = new NpgsqlCommand($"INSERT INTO zentriq.assets (hostname, category, source, os_family) VALUES ('{n}', 'endpoint', 'manual', 'windows') RETURNING id", c); d[n] = (Guid)(await cmd.ExecuteScalarAsync())!; }
        }
        async Task Stage(string n, string stage) { await using var tx = await c.BeginTransactionAsync(); await LifecycleStore.ChangeAsync(c, tx, d[n], new StageChange(stage, null, "Test of the figures"), "anna@example.test", default, reactivation: (_, _, _, _, _) => Task.CompletedTask); await tx.CommitAsync(); }
        Task Move(string interval) => Past($"UPDATE zentriq.asset_inventory_events SET occurred_at = (SELECT ended_at FROM zentriq.asset_snapshot_open_dates() LIMIT 1) - interval '{interval}' WHERE occurred_at > now() - interval '1 minute'");

        // The day before: 7 devices, one of them already retired.
        await Add("stays", "retires", "merged", "keeps", "deleted", "bounces", "returns");
        await Stage("returns", "retired");
        await Move("30 hours");
        // On the date: 2 new (one is deleted again), 1 back, 1 retired, 1 merged, 1 deleted, 1 retired and back, 1 new and retired.
        await Add("new", "short", "newretired");
        await DuplicateAssets.DeleteAsync(c, [d["short"], d["deleted"]], default);
        await Stage("returns", "in_use"); await Stage("retires", "retired"); await Stage("bounces", "retired"); await Stage("bounces", "in_stock"); await Stage("newretired", "retired");
        await DuplicateAssets.MergeAsync(c, d["keeps"], [d["merged"]], default);
        await Move("5 hours");

        // The day before was recorded with 6 devices, so the balance can be checked: 6 + 1 + 1 - 1 - 2 = 5.
        await Past($"""
            INSERT INTO zentriq.asset_snapshot_runs (day, status, classification, time_zone, period_start, period_end, deadline_at, taken_at, finished_at, devices, row_count)
            SELECT o.day - 1, 'completed', 'ORIGINAL', zentriq.reporting_time_zone(), o.ended_at - interval '48 hours', o.ended_at - interval '24 hours', o.ended_at - interval '12 hours', now(), now(), 6, 0 FROM zentriq.asset_snapshot_open_dates() o
            """);
        var r = await Store().RecordAsync(day, default);
        var f = await Figures(day);
        Assert.Equal("new 1, reactivated 1, retired 1, removed 2 (merged 1, deleted 1, other 0), active 5, population 2",
            $"new {Get(f, "newAssets")}, reactivated {Get(f, "reactivatedAssets")}, retired {Get(f, "retiredAssets")}, removed {Get(f, "removedAssets")} (merged {Get(f, "removedMerged")}, deleted {Get(f, "removedDeleted")}, other {Get(f, "removedOther")}), active {Get(f, "activeAssets")}, population {Get(f, "retiredPopulation")}");
        Assert.Equal(0, r.Difference);
        Assert.Equal(1, await One("SELECT definition::int FROM zentriq.asset_snapshot_runs ORDER BY day DESC LIMIT 1"));
    }

    [DbFact]
    public async Task A_device_that_no_event_explains_is_reported()
    {
        var day = await Begin(ZoneAt(3));
        await Past($"UPDATE zentriq.schema_migrations SET applied_at = now() - interval '9 days' WHERE version = 62");
        await Exec("INSERT INTO zentriq.assets (hostname, category, source) VALUES ('after midnight', 'endpoint', 'manual')");
        await Past($"INSERT INTO zentriq.asset_snapshot_runs (day, status, classification, time_zone, period_start, period_end, deadline_at, taken_at, finished_at, devices, row_count) SELECT o.day - 1, 'completed', 'ORIGINAL', zentriq.reporting_time_zone(), o.ended_at - interval '48 hours', o.ended_at - interval '24 hours', o.ended_at - interval '12 hours', now(), now(), 0, 0 FROM zentriq.asset_snapshot_open_dates() o");
        Assert.Equal(1, (await Store().RecordAsync(day, default)).Difference);
    }

    // ---- retention and access ---------------------------------------------------------------------------------------------------

    [DbFact]
    public async Task The_retention_keeps_unfinished_dates_and_dates_under_a_hold()
    {
        var anna = await Anna();
        await Begin(ZoneAt(3));
        Assert.Equal(1100, await One("SELECT zentriq.asset_snapshot_retention_days()"));
        await Past("""
            INSERT INTO zentriq.asset_snapshot_runs (day, status, classification, time_zone, period_start, period_end, deadline_at, taken_at, finished_at, devices, row_count, last_error, missed_at)
            SELECT d, s, CASE WHEN s = 'completed' THEN 'ORIGINAL' END, 'UTC', d::timestamp AT TIME ZONE 'UTC', (d + 1)::timestamp AT TIME ZONE 'UTC', (d + 1)::timestamp AT TIME ZONE 'UTC' + interval '12 hours',
                   CASE WHEN s = 'completed' THEN now() END, now(), CASE WHEN s = 'completed' THEN 0 END, CASE WHEN s = 'completed' THEN 0 END, CASE WHEN s = 'failed' THEN 'x' END, CASE WHEN s = 'missed' THEN now() END
              FROM (SELECT (now() AT TIME ZONE 'UTC')::date - a AS d, s FROM (VALUES (1099, 'completed'), (1200, 'completed'), (1201, 'missed'), (1202, 'failed'), (1203, 'running'), (1300, 'completed'), (1301, 'completed')) v(a, s)) x
            """);
        var held = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1300);
        await Exec($"INSERT INTO zentriq.inventory_event_holds (kind, reason, event_from, event_to, created_by) VALUES ('legal_hold', 'Court case', '{held:yyyy-MM-dd} 10:00Z', '{held:yyyy-MM-dd} 11:00Z', '{anna.Id}')");
        await Exec($"INSERT INTO zentriq.inventory_event_holds (kind, reason, device_id, created_by) VALUES ('legal_hold', 'One device', gen_random_uuid(), '{anna.Id}')");   // the figures name no device
        Assert.Equal(3, await Store().PurgeAsync(default));
        const string left = "SELECT string_agg(((now() AT TIME ZONE 'UTC')::date - day)::text, ' ' ORDER BY day DESC) FROM zentriq.asset_snapshot_runs";
        Assert.Equal("1099 1202 1203 1300", await One(left));
        Assert.Equal("snapshot.purged:Success", await Audit("snapshot"));
        Assert.Equal("ZQ002", (await Assert.ThrowsAsync<PostgresException>(() => Exec($"DELETE FROM zentriq.asset_snapshot_runs WHERE day = '{held:yyyy-MM-dd}'"))).SqlState);
        await Exec($"UPDATE zentriq.inventory_event_holds SET released_at = now(), released_by = '{anna.Id}', release_reason = 'Case closed' WHERE device_id IS NULL");
        Assert.Equal(1, await Store().PurgeAsync(default));
        Assert.Equal("1099 1202 1203", await One(left));
        Assert.Equal(0, await Store().PurgeAsync(default));
    }

    [DbFact]
    public async Task Limited_users_can_neither_run_nor_read_nor_recover()
    {
        var day = await Begin(ZoneAt(3));
        await Store().RecordAsync(day, default);
        var user = (await Anna()).Id!.Value;
        await using var scoped = NpgsqlDataSource.Create(ScopedDataSources.ConnectionStringFor(_db.AppConnection, user));
        var s = Store(scoped);
        foreach (var f in new Func<Task>[]
                 {
                     () => s.TickAsync(default), () => s.OpenDatesAsync(default), () => s.RecordAsync(day, default), () => s.RecoverAsync(day, "Let me see it", new AuditActor(user, "anna@example.test", null), default), () => s.TotalsAsync(day, default),
                     () => s.PurgeAsync(default), () => s.SetTimeZoneAsync("Asia/Kolkata", new AuditActor(user, "anna@example.test", null), default),
                 })
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(f)).SqlState);
        Assert.Equal("completed", await Run(day, "status"));
    }
}
