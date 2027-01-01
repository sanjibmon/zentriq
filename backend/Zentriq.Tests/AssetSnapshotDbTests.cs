using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Identity;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Lifecycle;

namespace Zentriq.Tests;

/// <summary>Daily asset snapshots, milestone 1 (migration V0062): inventory events, states, limits, totals, history, retention and who may read them.</summary>
public sealed class AssetSnapshotDbTests : IAsyncLifetime
{
    private const string Guard = "ZQ001", Denied = "42501", Check = "23514", Duplicate = "23505", NoDate = "23503";
    private static readonly Guid Admin = Guid.NewGuid();   // a user ID; no name is stored
    private readonly TestDatabase _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<int> Migrate() => new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.1-test");

    private static async Task<NpgsqlConnection> Open(string cs)
    {
        var c = new NpgsqlConnection(cs);
        await c.OpenAsync();
        return c;
    }
    private static async Task<object?> One(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        return await cmd.ExecuteScalarAsync();
    }
    private static async Task Refused(string state, NpgsqlConnection c, string sql)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => TestDatabase.Exec(c, sql));
        Assert.Equal(state + ": " + sql, ex.SqlState + ": " + sql);
    }

    /// <summary>A time zone in which it is a few hours after midnight now, and the date that ended there: inside the 12 hours at any time of the day.</summary>
    private static (string Day, string Zone) Due()
    {
        var offset = (3 - DateTime.UtcNow.Hour + 36) % 24 - 12;   // -12 … +11
        var zone = offset == 0 ? "Etc/GMT" : $"Etc/GMT{(offset > 0 ? "-" : "+")}{Math.Abs(offset)}";   // POSIX: the sign is turned round
        return (DateTime.UtcNow.AddHours(offset).Date.AddDays(-1).ToString("yyyy-MM-dd"), zone);
    }

    private static string Start(string day, string zone) =>
        $"INSERT INTO zentriq.asset_snapshot_runs (day, status, time_zone, period_start, period_end, deadline_at) VALUES ('{day}', 'running', '{zone}', now(), now(), now());";
    private static string Row(string day, int devices = 5, string dep = "NULL, NULL", string loc = "NULL, NULL", string os = "windows", string vuln = "2, 1", string score = "3, 210", string moves = "NULL, NULL, NULL, NULL, NULL, NULL") => $"""
        INSERT INTO zentriq.asset_daily_snapshots (day, department_id, department_name, location_id, location_name, category, os_family, devices, not_deployed, missing, with_agent,
            inventoried, seen_7d, patch_capable, patch_scanned, patch_compliant, vuln_assessable, vuln_open_findings, vuln_critical_devices, score_devices, score_sum,
            encryption_on, encryption_off, encryption_unknown, retired_population, added, reactivated, newly_retired, removed_merged, removed_deleted, removed_other)
        VALUES ('{day}', {dep}, {loc}, 'endpoint', '{os}', {devices}, 1, 0, 4, 4, 4, 4, 0, NULL, 4, {vuln}, {score}, 2, 1, 1, 7, {moves});
        """;
    private static string Complete(string day, int rows, int devices, string vuln = "now()", string score = "now()") =>
        $"UPDATE zentriq.asset_snapshot_runs SET status = 'completed', row_count = {rows}, devices = {devices}, duration_ms = 10, vuln_checked_at = {vuln}, score_checked_at = {score} WHERE day = '{day}';";
    private static string Missed(string day, string zone = "UTC") =>
        $"INSERT INTO zentriq.asset_snapshot_runs (day, status, time_zone, period_start, period_end, deadline_at) VALUES ('{day}', 'missed', '{zone}', now(), now(), now());";
    /// <summary>As the owner, without the guards: to build a past that cannot be waited for.</summary>
    private static Task Unguarded(NpgsqlConnection owner, string sql) => TestDatabase.Exec(owner,
        "ALTER TABLE zentriq.asset_snapshot_runs DISABLE TRIGGER USER; ALTER TABLE zentriq.asset_daily_snapshots DISABLE TRIGGER USER;" + sql
        + "; SET CONSTRAINTS ALL IMMEDIATE; ALTER TABLE zentriq.asset_snapshot_runs ENABLE TRIGGER USER; ALTER TABLE zentriq.asset_daily_snapshots ENABLE TRIGGER USER;");
    private static string Past(int days) => DateTime.UtcNow.Date.AddDays(-days).ToString("yyyy-MM-dd");

    [DbFact]
    public async Task A_date_is_recorded_once_and_is_final()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        var (day, zone) = Due();
        await TestDatabase.Exec(c, Start(day, zone));
        // The limits come from the date and the zone, not from the caller.
        Assert.Equal(true, await One(c, $"SELECT period_start = '{day}'::timestamp AT TIME ZONE '{zone}' AND period_end - period_start = interval '24 hours' AND deadline_at = period_end + interval '12 hours' AND attempts = 1 FROM zentriq.asset_snapshot_runs"));
        // A worker that stopped is tried again; the attempts and the error stay visible.
        await TestDatabase.Exec(c, "UPDATE zentriq.asset_snapshot_runs SET status = 'failed', last_error = 'connection lost'");
        await TestDatabase.Exec(c, "UPDATE zentriq.asset_snapshot_runs SET status = 'running'");
        Assert.Equal("2 connection lost", await One(c, "SELECT attempts || ' ' || last_error FROM zentriq.asset_snapshot_runs"));
        await TestDatabase.Exec(c, Row(day) + Row(day, os: "linux") + Complete(day, 2, 10));
        Assert.Equal(true, await One(c, "SELECT status = 'completed' AND taken_at IS NOT NULL AND finished_at IS NOT NULL AND classification = 'ORIGINAL' AND NOT EXISTS (SELECT 1 FROM zentriq.asset_daily_snapshots WHERE classification <> 'ORIGINAL') FROM zentriq.asset_snapshot_runs"));

        await Refused(Duplicate, c, Start(day, zone));
        foreach (var sql in new[] { "UPDATE zentriq.asset_snapshot_runs SET status = 'running'", "UPDATE zentriq.asset_snapshot_runs SET devices = 11", "DELETE FROM zentriq.asset_snapshot_runs",
                     Row(day, os: "macos"), $"SELECT zentriq.request_asset_snapshot_recovery('{day}', '{Admin}', 'Try to replace it')" })
            await Refused(Guard, c, sql);
        foreach (var sql in new[] { "UPDATE zentriq.asset_daily_snapshots SET devices = 6", "DELETE FROM zentriq.asset_daily_snapshots" }) await Refused(Denied, c, sql);
        // Not even the owner changes a finished date.
        await using var owner = await Open(_db.OwnerConnection);
        await Refused(Guard, owner, "UPDATE zentriq.asset_daily_snapshots SET devices = 6");
        await Refused(Guard, owner, "DELETE FROM zentriq.asset_daily_snapshots");
        Assert.Equal(10L, await One(c, "SELECT sum(devices) FROM zentriq.asset_daily_snapshots"));
    }

    [DbFact]
    public async Task A_half_written_or_wrong_snapshot_is_never_saved()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        var (day, zone) = Due();
        await TestDatabase.Exec(c, Start(day, zone));
        await Refused(NoDate, c, Row(day));                                                    // rows without their completion
        await Refused(Guard, c, Row(day) + Complete(day, 2, 5));                               // wrong number of rows
        await Refused(Guard, c, Row(day) + Complete(day, 1, 6));                               // wrong number of devices
        await Refused(Guard, c, Row(day) + Complete(day, 1, 5, vuln: "NULL"));                 // never evaluated, but with figures
        await Refused(Guard, c, Row(day, vuln: "NULL, NULL") + Complete(day, 1, 5));           // evaluated, but without
        await Refused(Guard, c, Row(day, score: "NULL, NULL") + Complete(day, 1, 5));
        await Refused(Duplicate, c, Row(day) + Row(day) + Complete(day, 2, 10));               // "not assigned" counts as a value
        await Refused(Check, c, Row(day, devices: 3) + Complete(day, 1, 3));                   // more agents than devices
        await Refused(Check, c, Row(day, vuln: "2, NULL") + Complete(day, 1, 5));
        await Refused(Check, c, Row(day, score: "0, 0") + Complete(day, 1, 5));                // no score is null, not 0
        await Refused(Check, c, Row(day, dep: $"'{Guid.NewGuid()}', NULL") + Complete(day, 1, 5));
        await Refused(Check, c, Row(day, os: "Windows 11 Pro") + Complete(day, 1, 5));         // system families only
        Assert.Equal("running 0", await One(c, "SELECT status || ' ' || (SELECT count(*) FROM zentriq.asset_daily_snapshots) FROM zentriq.asset_snapshot_runs"));
        // Not measured is null all the way.
        await TestDatabase.Exec(c, Row(day, vuln: "NULL, NULL", score: "NULL, NULL") + Complete(day, 1, 5, "NULL", "NULL"));
        Assert.Equal(DBNull.Value, await One(c, "SELECT sum(vuln_open_findings) FROM zentriq.asset_daily_snapshots"));
    }

    [DbFact]
    public async Task Two_workers_cannot_record_the_same_date()
    {
        await Migrate();
        await using var a = await Open(_db.AppConnection);
        await using var b = await Open(_db.AppConnection);
        var (day, zone) = Due();
        await TestDatabase.Exec(a, "BEGIN;" + Start(day, zone));
        var second = Refused(Duplicate, b, Start(day, zone));
        await Task.Delay(300);
        Assert.False(second.IsCompleted);   // waits for the first
        await TestDatabase.Exec(a, Row(day) + Complete(day, 1, 5) + "COMMIT;");
        await second;
        Assert.Equal(1L, await One(b, "SELECT count(*) FROM zentriq.asset_daily_snapshots"));
    }

    [DbFact]
    public async Task After_twelve_hours_a_date_is_missed_and_only_an_administrator_brings_it_back()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        var (day, zone) = Due();
        string late = Past(7), tooLate = Past(9), today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        await Refused(Guard, c, Start(late, "UTC"));          // too late
        await Refused(Guard, c, Start(today, "UTC"));         // not over yet
        await Refused(Guard, c, Missed(day, zone));           // can still be recorded
        await Refused("22023", c, Start(day, "Mars/Base"));   // unknown time zone
        await Refused(Guard, c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', '{Admin}', 'Never was due')");

        await TestDatabase.Exec(c, Missed(tooLate) + Missed(late));
        await Refused(Guard, c, $"SELECT zentriq.request_asset_snapshot_recovery('{tooLate}', '{Admin}', 'More than a week ago')");
        await using (var owner = await Open(_db.OwnerConnection)) await Unguarded(owner, $"DELETE FROM zentriq.asset_snapshot_runs WHERE day = '{tooLate}'");
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET status = 'running'");
        await Refused(Check, c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', '{Admin}', '  no ')");   // a reason is needed
        await Refused(Check, c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', NULL, 'Server was off')");
        await TestDatabase.Exec(c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', '{Admin}', 'Server was off')");
        Assert.Equal("missed", await One(c, "SELECT status FROM zentriq.asset_snapshot_runs"));   // a request records nothing
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET status = 'completed', row_count = 0, devices = 0");

        // A request is good for 24 hours: a later state must not end up under this date because of an old request.
        await using (var owner = await Open(_db.OwnerConnection)) await Unguarded(owner, "UPDATE zentriq.asset_snapshot_runs SET recovery_requested_at = now() - interval '25 hours'");
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET status = 'running'");
        await TestDatabase.Exec(c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', '{Admin}', 'Server was off')");

        await TestDatabase.Exec(c, "UPDATE zentriq.asset_snapshot_runs SET status = 'running'");
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET recovery_reason = 'Another reason'");
        // The caller cannot pass it off as an original, neither in the run nor in a row.
        await TestDatabase.Exec(c, Row(late).Replace("(day, ", "(classification, day, ").Replace($"VALUES ('{late}'", $"VALUES ('ORIGINAL', '{late}'")
            + Complete(late, 1, 5).Replace("SET status", "SET classification = 'ORIGINAL', status"));
        // It stays recognisable: who, why, when it was missed, and that the state is from after the limit.
        Assert.Equal(true, await One(c, $"SELECT classification = 'RECOVERED' AND (SELECT min(classification) = 'RECOVERED' AND max(classification) = 'RECOVERED' FROM zentriq.asset_daily_snapshots) AND taken_at > deadline_at AND missed_at IS NOT NULL AND recovery_requested_by = '{Admin}' AND recovery_reason = 'Server was off' FROM zentriq.asset_snapshot_runs"));
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET status = 'running'");
    }

    [DbFact]
    public async Task Names_stay_as_they_were_when_a_department_is_renamed_or_deleted()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        var (day, zone) = Due();
        var dep = await One(c, "INSERT INTO zentriq.departments (name) VALUES ('Finance') RETURNING id");
        var loc = await One(c, "INSERT INTO zentriq.locations (name) VALUES ('Pune') RETURNING id");
        await TestDatabase.Exec(c, Start(day, zone) + Row(day, dep: $"'{dep}', 'Finance'", loc: $"'{loc}', 'Pune'") + Row(day) + Complete(day, 2, 10));
        await TestDatabase.Exec(c, $"UPDATE zentriq.departments SET name = 'Accounts' WHERE id = '{dep}'; DELETE FROM zentriq.departments WHERE id = '{dep}'; DELETE FROM zentriq.locations WHERE id = '{loc}'");
        Assert.Equal("Finance, Pune", await One(c, $"SELECT department_name || ', ' || location_name FROM zentriq.asset_daily_snapshots WHERE department_id = '{dep}'"));
    }

    [DbFact]
    public async Task Retention_removes_old_dates_with_their_rows_and_nothing_else()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        await using (var owner = await Open(_db.OwnerConnection))
            foreach (var d in new[] { 1099, 1102, 1500 })   // completed in time, back then
                await Unguarded(owner, $"""
                    INSERT INTO zentriq.asset_snapshot_runs (day, status, classification, time_zone, period_start, period_end, deadline_at, taken_at, finished_at, devices, row_count)
                    SELECT d, 'completed', 'ORIGINAL', 'UTC', d, d + 1, d + interval '36 hours', d + 1, d + 1, 5, 1 FROM (VALUES ('{Past(d)}'::date)) v(d);
                    """ + Row(Past(d)).Replace("(day, ", "(classification, day, ").Replace($"VALUES ('{Past(d)}'", $"VALUES ('ORIGINAL', '{Past(d)}'"));
        await TestDatabase.Exec(c, "INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC1', 'endpoint', 'manual')");
        await TestDatabase.Exec(c, Missed(Past(80)) + Missed(Past(100)));
        Assert.Equal(1100, await One(c, "SELECT zentriq.asset_snapshot_retention_days()"));
        Assert.Equal(2, await One(c, "SELECT zentriq.purge_asset_snapshots()"));
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.asset_daily_snapshots"));
        Assert.Equal(0, await One(c, "SELECT zentriq.purge_asset_snapshots()"));
        // A setting can shorten it, but never below 90 days, and nonsense falls back to the default.
        await TestDatabase.Exec(c, "INSERT INTO zentriq.system_settings (key, value) VALUES ('snapshots.retention_days', '\"abc\"')");
        Assert.Equal(1100, await One(c, "SELECT zentriq.asset_snapshot_retention_days()"));
        await TestDatabase.Exec(c, "UPDATE zentriq.system_settings SET value = '1' WHERE key = 'snapshots.retention_days'");
        Assert.Equal(90, await One(c, "SELECT zentriq.asset_snapshot_retention_days()"));
        Assert.Equal(2, await One(c, "SELECT zentriq.purge_asset_snapshots()"));
        Assert.Equal(1L, await One(c, $"SELECT count(*) FROM zentriq.asset_snapshot_runs WHERE day = '{Past(80)}'"));
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.asset_inventory_events"));
    }

    [DbFact]
    public async Task Users_limited_to_part_of_the_devices_reach_nothing()
    {
        await Migrate();
        await Migrate();   // an update grants every table to both roles again; the snapshots must stay closed
        await using var c = await Open(_db.AppConnection);
        var (day, zone) = Due();
        await TestDatabase.Exec(c, Start(day, zone) + Row(day) + Complete(day, 1, 5));
        var loc = await One(c, "INSERT INTO zentriq.locations (name) VALUES ('Pune') RETURNING id");
        var user = (Guid)(await One(c, $"""
            INSERT INTO zentriq.roles (id, name, description, built_in, scope_location_ids) VALUES ('pune', 'Pune', '', false, ARRAY['{loc}']::uuid[]);
            INSERT INTO zentriq.users (email, display_name, password_hash) VALUES ('p@example.test', 'P', 'x') RETURNING id
            """))!;
        await TestDatabase.Exec(c, $"INSERT INTO zentriq.user_roles (user_id, role_id) VALUES ('{user}', 'pune'); INSERT INTO zentriq.assets (hostname, category, source, location_id) VALUES ('PC1', 'endpoint', 'manual', '{loc}')");

        await using var scoped = await Open(ScopedDataSources.ConnectionStringFor(_db.AppConnection, user));
        Assert.Equal(1L, await One(scoped, "SELECT count(*) FROM zentriq.assets"));   // the connection works, and sees its own device
        foreach (var sql in new[]
                 {
                     "SELECT count(*) FROM zentriq.asset_snapshot_runs", "SELECT count(*) FROM zentriq.asset_daily_snapshots", "SELECT count(*) FROM zentriq.asset_inventory_events", "SELECT count(*) FROM zentriq.inventory_event_holds",
                     $"INSERT INTO zentriq.inventory_event_holds (kind, reason, created_by) VALUES ('legal_hold', 'Let me hold it', '{user}')", "SELECT zentriq.purge_inventory_events()",
                     "SELECT * FROM zentriq.asset_inventory_movements(now() - interval '1 day', now())", Missed(Past(5)), Row(day),
                     "UPDATE zentriq.asset_snapshot_runs SET last_error = 'x'", "UPDATE zentriq.asset_daily_snapshots SET devices = 0",
                     "DELETE FROM zentriq.asset_snapshot_runs", "DELETE FROM zentriq.asset_daily_snapshots", "TRUNCATE zentriq.asset_daily_snapshots",
                     "SELECT zentriq.purge_asset_snapshots()", $"SELECT zentriq.request_asset_snapshot_recovery('{day}', '{Admin}', 'Let me see it')",
                 })
            await Refused(Denied, scoped, sql);

        // The second barrier on its own: even with the rights back, row-level security shows and accepts nothing.
        await using var owner = await Open(_db.OwnerConnection);
        await TestDatabase.Exec(owner, $"GRANT SELECT, INSERT, UPDATE, DELETE ON zentriq.asset_snapshot_runs, zentriq.asset_daily_snapshots, zentriq.asset_inventory_events, zentriq.inventory_event_holds TO {_db.App}_scoped");
        Assert.Equal(0L, await One(scoped, "SELECT (SELECT count(*) FROM zentriq.asset_snapshot_runs) + (SELECT count(*) FROM zentriq.asset_daily_snapshots) + (SELECT count(*) FROM zentriq.asset_inventory_events) + (SELECT count(*) FROM zentriq.inventory_event_holds)"));
        await Refused(Denied, scoped, Missed(Past(5)));
        // The next migrator run closes it again. Unrestricted users and the worker are not affected.
        await Migrate();
        await Refused(Denied, scoped, "SELECT count(*) FROM zentriq.asset_daily_snapshots");
        await Refused(Denied, scoped, "SELECT count(*) FROM zentriq.asset_inventory_events");
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.asset_daily_snapshots"));
        Assert.Equal(true, await One(c, "SELECT bool_and(relrowsecurity) FROM pg_class WHERE oid IN ('zentriq.asset_snapshot_runs'::regclass, 'zentriq.asset_daily_snapshots'::regclass, 'zentriq.asset_inventory_events'::regclass)"));
    }

    // ---- Inventory events ---------------------------------------------------------------------------------------------------
    private static async Task<Guid> Anna(NpgsqlConnection c) =>
        (Guid)(await One(c, "INSERT INTO zentriq.users (email, display_name, password_hash) VALUES ('Anna@example.test', 'Anna', 'x') RETURNING id"))!;
    private static async Task<Guid> Device(NpgsqlConnection c, string name, string extra = "NULL") =>
        (Guid)(await One(c, $"INSERT INTO zentriq.assets (hostname, category, source, os_family, department_id) VALUES ('{name}', 'endpoint', 'manual', 'windows', {extra}) RETURNING id"))!;
    private static async Task<string> Events(NpgsqlConnection c, Guid id) =>
        (string)(await One(c, $"SELECT COALESCE(string_agg(event_type || ':' || CASE actor_kind WHEN 'user' THEN 'user' WHEN 'system' THEN 'system' ELSE '-' END, ' ' ORDER BY id), '') FROM zentriq.asset_inventory_events WHERE device_id = '{id}'"))!;
    private static async Task<DateTime> Now(NpgsqlConnection c) => (DateTime)(await One(c, "SELECT clock_timestamp()"))!;
    /// <summary>added, reactivated, newly retired, merged, deleted, other since a moment.</summary>
    private static async Task<string> Moves(NpgsqlConnection c, DateTime from) => (string)(await One(c, $"""
        SELECT concat_ws(' ', COALESCE(sum(added), 0), COALESCE(sum(reactivated), 0), COALESCE(sum(newly_retired), 0), COALESCE(sum(removed_merged), 0), COALESCE(sum(removed_deleted), 0), COALESCE(sum(removed_other), 0))
          FROM zentriq.asset_inventory_movements('{from:O}', clock_timestamp())
        """))!;
    private static async Task Stage(NpgsqlConnection c, Guid id, StageChange change, string actor = "anna@example.test")
    {
        await using var tx = await c.BeginTransactionAsync();
        await LifecycleStore.ChangeAsync(c, tx, id, change, actor, default, reactivation: (_, _, _, _, _) => Task.CompletedTask);
        await tx.CommitAsync();
    }
    /// <summary>The same statement as POST /assets/{id}/retire.</summary>
    private static string Retire(Guid id) => $"UPDATE zentriq.assets SET status = 'retired', retired_at = now(), updated_at = now(), row_version = row_version + 1 WHERE id = '{id}'";

    /// <summary>Every way a device leaves or comes back, through the real code: one event each, the right kind, and counted once.</summary>
    [DbFact]
    public async Task Every_way_out_is_recorded_once_and_counted_once()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        var annaId = await Anna(c);
        var dep = (Guid)(await One(c, "INSERT INTO zentriq.departments (name) VALUES ('Finance') RETURNING id"))!;
        var d = new Dictionary<string, Guid>();
        foreach (var n in new[] { "stage", "disposed", "list", "old", "new", "dup", "keep", "chain1", "chain2", "chain3", "gone", "bulk1", "bulk2", "retdel", "back", "early", "other", "stays" })
            d[n] = await Device(c, n, $"'{dep}'");
        await TestDatabase.Exec(c, Retire(d["early"]));
        Assert.Equal("created:- retired:-", await Events(c, d["early"]));
        var start = await Now(c);
        var before = (long)(await One(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'active'"))!;

        await Stage(c, d["stage"], new StageChange("retired", null, "Too old"));
        await Stage(c, d["disposed"], new StageChange("retired", null, "Broken"));
        await Stage(c, d["disposed"], new StageChange("disposed", null, null, DisposedOn: new DateOnly(2026, 1, 2), SanitizationMethod: "not_required"));   // already gone: no second event
        await TestDatabase.Exec(c, Retire(d["list"]));
        // Replacement, decided in Asset Reconciliation: the older device is retired.
        await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET last_seen_at = now() - interval '30 days' WHERE id = '{d["old"]}'");
        await AssetIdentityStore.AddReviewAsync(c, null, "duplicate_candidate", d["old"], d["new"], "test", null, "test", default);
        var review = (long)(await One(c, "SELECT max(id) FROM zentriq.asset_identity_reviews"))!;
        Assert.True((await ReconciliationStore.DecideAsync(c, review, "replacement", null, null, "anna@example.test", null, default)).Ok);
        Assert.Equal("retired 1", await One(c, $"SELECT stage || ' ' || (SELECT count(*) FROM zentriq.asset_lifecycle_events WHERE asset_id = '{d["old"]}' AND to_stage = 'retired') FROM zentriq.asset_lifecycle WHERE asset_id = '{d["old"]}'"));
        await DuplicateAssets.MergeAsync(c, d["keep"], [d["dup"]], default, "system:duplicates");
        await DuplicateAssets.MergeAsync(c, d["chain2"], [d["chain1"]], default, "anna@example.test");
        await DuplicateAssets.MergeAsync(c, d["chain3"], [d["chain2"]], default, "anna@example.test");
        await DuplicateAssets.DeleteAsync(c, [d["gone"]], default, "anna@example.test");
        Assert.Equal(2, await DuplicateAssets.DeleteAsync(c, [d["bulk1"], d["bulk2"]], default, "anna@example.test"));
        await Stage(c, d["retdel"], new StageChange("retired", null, "Too old"));
        await DuplicateAssets.DeleteAsync(c, [d["retdel"]], default, "anna@example.test");
        await Stage(c, d["back"], new StageChange("retired", null, "By mistake"));
        await Stage(c, d["back"], new StageChange("in_stock", null, "Retired by mistake"));
        await DuplicateAssets.DeleteAsync(c, [d["early"]], default, "anna@example.test");
        await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET status = 'excluded' WHERE id = '{d["other"]}'");
        var late = await Device(c, "late");
        var shortLived = await Device(c, "short");
        await DuplicateAssets.DeleteAsync(c, [shortLived], default);

        const string anna = "user";
        foreach (var (n, expected) in new[]
                 {
                     ("stage", $"retired:{anna}"), ("disposed", $"retired:{anna}"), ("list", "retired:-"), ("old", $"replaced:{anna}"), ("new", ""), ("dup", "merged:system"), ("keep", ""),
                     ("chain1", $"merged:{anna}"), ("chain2", $"merged:{anna}"), ("chain3", ""), ("gone", $"deleted:{anna}"), ("bulk1", $"deleted:{anna}"), ("bulk2", $"deleted:{anna}"),
                     ("retdel", $"retired:{anna} deleted:{anna}"), ("back", $"retired:{anna} reactivated:{anna}"), ("early", $"retired:- deleted:{anna}"), ("other", "excluded:-"), ("stays", ""),
                 })
            Assert.Equal(n + "=" + $"created:- {expected}".TrimEnd(), n + "=" + await Events(c, d[n]));
        // The user is stored as an ID; no sign-in name anywhere in the table. The application itself cannot read even the ID.
        await using (var owner = await Open(_db.OwnerConnection))
        {
            Assert.Equal(annaId, await One(owner, $"SELECT actor_id FROM zentriq.asset_inventory_events WHERE device_id = '{d["gone"]}' AND event_type = 'deleted'"));
            Assert.Equal(0L, await One(owner, "SELECT count(*) FROM zentriq.asset_inventory_events e WHERE e::text ILIKE '%example%' OR e::text ILIKE '%anna%'"));
        }
        await Refused(Denied, c, "SELECT actor_id FROM zentriq.asset_inventory_events");
        // Retired: stage, disposed, list, old, retdel. Merged: dup, chain1, chain2. Deleted: gone, bulk1, bulk2. The rest is no movement.
        Assert.Equal("1 0 5 3 3 1", await Moves(c, start));
        var after = (long)(await One(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'active'"))!;
        Assert.Equal(after, before + 1 + 0 - 5 - 3 - 3 - 1);
        Assert.Equal($"{d["new"]} {d["keep"]}", await One(c, $"SELECT (SELECT related_id FROM zentriq.asset_inventory_events WHERE device_id = '{d["old"]}' AND event_type = 'replaced') || ' ' || (SELECT related_id FROM zentriq.asset_inventory_events WHERE device_id = '{d["dup"]}' AND event_type = 'merged')"));

        // Deleting the kept record takes the two merged ones with it: three records, one device.
        start = await Now(c);
        Assert.Equal(3, await DuplicateAssets.DeleteAsync(c, [d["chain3"]], default));
        Assert.Equal("0 0 0 0 1 0", await Moves(c, start));
        // A device that is already retired and is linked to its replacement later: recorded, not retired a second time.
        start = await Now(c);
        await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET replaced_by = '{late}' WHERE id = '{d["list"]}'");
        Assert.Equal("created:- retired:- replaced:-", await Events(c, d["list"]));
        Assert.Equal("0 0 0 0 0 0", await Moves(c, start));
        // The replacement is deleted: the link goes, and that is no event of the old device.
        await DuplicateAssets.DeleteAsync(c, [late], default);
        Assert.Equal("created:- retired:- replaced:-", await Events(c, d["list"]));
        // Population and movements are different figures: 4 records are retired, one of them was linked, none was retired now.
        Assert.Equal(4L, await One(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'retired'"));
        // Names and department survive the department and the device.
        await TestDatabase.Exec(c, $"DELETE FROM zentriq.departments WHERE id = '{dep}'");
        Assert.Equal("Finance endpoint windows manual", await One(c, $"SELECT concat_ws(' ', department_name, category, os_family, asset_source) FROM zentriq.asset_inventory_events WHERE device_id = '{d["gone"]}' AND event_type = 'deleted'"));
    }

    [DbFact]
    public async Task Ordinary_changes_make_no_events_and_a_rollback_takes_its_events_with_it()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        var annaId = await Anna(c);
        var id = await Device(c, "PC1");
        foreach (var sql in new[] { "hostname = 'PC2'", "status = status", "status = 'active'", "last_seen_at = now() + interval '1 hour'", "replaced_by = NULL", "merged_into = NULL", "category = 'server'" })
            await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET {sql} WHERE id = '{id}'");
        await TestDatabase.Exec(c, $"INSERT INTO zentriq.assets (id, hostname, category, source) VALUES ('{id}', 'PC1', 'endpoint', 'manual') ON CONFLICT DO NOTHING");
        Assert.Equal("created:-", await Events(c, id));

        await TestDatabase.Exec(c, $"BEGIN; {Retire(id)}; INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC9', 'endpoint', 'manual'); DELETE FROM zentriq.assets WHERE id = '{id}'; ROLLBACK");
        Assert.Equal("created:-", await Events(c, id));
        await TestDatabase.Exec(c, $"BEGIN; SELECT set_config('zentriq.actor', 'anna@example.test', true); SAVEPOINT s; {Retire(id)}; ROLLBACK TO s; DELETE FROM zentriq.assets WHERE id = '{id}'; COMMIT");
        Assert.Equal("created:- deleted:user", await Events(c, id));
        Assert.Equal(annaId, await One(await Open(_db.OwnerConnection), $"SELECT actor_id FROM zentriq.asset_inventory_events WHERE device_id = '{id}' AND event_type = 'deleted'"));
        // The name belongs to its transaction. The next one on the same connection starts without.
        Assert.Equal("created:-", await Events(c, await Device(c, "PC3")));
        // A refused statement leaves neither device nor event.
        await Refused(Check, c, "INSERT INTO zentriq.assets (hostname, category, source) VALUES ('ok', 'endpoint', 'manual'), ('bad', 'nonsense', 'manual')");
        Assert.Equal(3L, await One(c, "SELECT count(*) FROM zentriq.asset_inventory_events"));
        // And the other way round: if the event cannot be written, the device is not changed.
        await using var owner = await Open(_db.OwnerConnection);
        await TestDatabase.Exec(owner, "ALTER TABLE zentriq.asset_inventory_events ADD CONSTRAINT test_refuse CHECK (category <> 'iot')");
        await Refused(Check, c, "INSERT INTO zentriq.assets (hostname, category, source) VALUES ('camera', 'iot', 'manual')");
        Assert.Equal(0L, await One(c, "SELECT count(*) FROM zentriq.assets WHERE hostname = 'camera'"));
    }

    [DbFact]
    public async Task Concurrent_and_bulk_changes_keep_the_balance()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        // Two administrators retire the same device: the second waits, finds it retired and changes nothing.
        var id = await Device(c, "PC1");
        await using (var b = await Open(_db.AppConnection))
        {
            await TestDatabase.Exec(c, "BEGIN; " + Retire(id) + " AND status = 'active'");
            var second = TestDatabase.Exec(b, Retire(id) + " AND status = 'active'");
            await Task.Delay(300);
            Assert.False(second.IsCompleted);
            await TestDatabase.Exec(c, "COMMIT");
            await second;
        }
        Assert.Equal("created:- retired:-", await Events(c, id));

        await TestDatabase.Exec(c, "INSERT INTO zentriq.assets (hostname, category, source) SELECT 'B' || i, 'endpoint', 'discovery' FROM generate_series(1, 300) i");
        Assert.Equal(300L, await One(c, "SELECT count(*) FROM zentriq.asset_inventory_events WHERE asset_source = 'discovery'"));
        var start = await Now(c);
        var before = (long)(await One(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'active'"))!;
        // 1,000 random changes from four connections, some of them rolled back.
        await Task.WhenAll(Enumerable.Range(1, 4).Select(async w =>
        {
            await using var x = await Open(_db.AppConnection);
            var rnd = new Random(w);
            const string any = "(SELECT id FROM zentriq.assets WHERE status {0} ORDER BY random() LIMIT 1 FOR UPDATE SKIP LOCKED)";
            for (var i = 0; i < 250; i++)
            {
                var sql = rnd.Next(5) switch
                {
                    0 => $"INSERT INTO zentriq.assets (hostname, category, source, status) VALUES ('W{w}-{i}', 'endpoint', 'manual', '{(rnd.Next(4) == 0 ? "retired" : "active")}')",
                    1 => "UPDATE zentriq.assets SET status = 'retired' WHERE id = " + string.Format(any, "= 'active'"),
                    2 => "UPDATE zentriq.assets SET status = 'active' WHERE id = " + string.Format(any, "= 'retired'"),
                    3 => "UPDATE zentriq.assets SET status = 'excluded' WHERE id = " + string.Format(any, "= 'active'"),
                    _ => "DELETE FROM zentriq.assets WHERE id = " + string.Format(any, "<> 'duplicate'"),
                };
                await TestDatabase.Exec(x, rnd.Next(8) == 0 ? $"BEGIN; {sql}; ROLLBACK" : sql);
            }
        }));
        var m = (await Moves(c, start)).Split(' ').Select(long.Parse).ToArray();
        Assert.True(m[0] > 0 && m[2] > 0 && m[4] > 0 && m[5] > 0);
        Assert.Equal((long)(await One(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'active'"))!, before + m[0] + m[1] - m[2] - m[3] - m[4] - m[5]);
        // No gap and no double: each event starts with the status the one before ended with, and the last one is the status now.
        Assert.Equal(0L, await One(c, """
            SELECT count(*) FROM (SELECT e.id, e.device_id, e.occurred_at, e.from_status, e.to_status, lag(to_status) OVER w AS prev, lag(occurred_at) OVER w AS prev_at, lead(id) OVER w AS next
                                    FROM zentriq.asset_inventory_events e WINDOW w AS (PARTITION BY device_id ORDER BY id)) e
              LEFT JOIN zentriq.assets a ON a.id = e.device_id
             WHERE e.from_status IS DISTINCT FROM e.prev OR e.occurred_at < e.prev_at OR (e.next IS NULL AND e.to_status IS DISTINCT FROM a.status)
            """));
    }

    [DbFact]
    public async Task Events_cannot_be_forged_changed_or_deleted()
    {
        await Migrate();
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        var loc = await One(c, "INSERT INTO zentriq.locations (name) VALUES ('Pune') RETURNING id");
        var user = (Guid)(await One(c, $"""
            INSERT INTO zentriq.roles (id, name, description, built_in, scope_location_ids) VALUES ('pune', 'Pune', '', false, ARRAY['{loc}']::uuid[]);
            INSERT INTO zentriq.users (email, display_name, password_hash) VALUES ('p@example.test', 'P', 'x') RETURNING id
            """))!;
        await TestDatabase.Exec(c, $"INSERT INTO zentriq.user_roles (user_id, role_id) VALUES ('{user}', 'pune')");
        var id = await Device(c, "PC1");
        await TestDatabase.Exec(c, $"UPDATE zentriq.assets SET location_id = '{loc}' WHERE id = '{id}'");
        await using var scoped = await Open(ScopedDataSources.ConnectionStringFor(_db.AppConnection, user));
        foreach (var x in new[] { c, scoped })
        {
            foreach (var sql in new[]
                     {
                         $"INSERT INTO zentriq.asset_inventory_events (event_type, device_id, to_status, category, os_family, actor_kind) VALUES ('created', '{id}', 'active', 'endpoint', 'windows', 'unknown')",
                         $"INSERT INTO zentriq.asset_inventory_events (id, event_type, device_id, to_status, category, os_family, actor_kind) VALUES (900000, 'created', '{id}', 'active', 'endpoint', 'windows', 'unknown')",
                         "UPDATE zentriq.asset_inventory_events SET actor_kind = 'x'", "DELETE FROM zentriq.asset_inventory_events", "TRUNCATE zentriq.asset_inventory_events",
                         "SELECT nextval('zentriq.asset_inventory_events_id_seq')", "ALTER TABLE zentriq.assets DISABLE TRIGGER tr_assets_inventory_event", "SET session_replication_role = replica",
                     })
                await Refused(Denied, x, sql);
        }
        // The function runs with the rights of the owner: it must not serve another table.
        await TestDatabase.Exec(c, "CREATE TEMP TABLE fake AS SELECT * FROM zentriq.assets WITH NO DATA");
        await TestDatabase.Exec(c, "CREATE TRIGGER t AFTER INSERT ON fake FOR EACH ROW EXECUTE FUNCTION zentriq.asset_inventory_event()");
        await Refused(Denied, c, $"INSERT INTO fake (id, category, status) VALUES ('{id}', 'endpoint', 'active')");
        await Refused(Denied, scoped, "CREATE TEMP TABLE fake2 (id uuid)");
        // Not even the owner, without taking the protection away first.
        await using var owner = await Open(_db.OwnerConnection);
        foreach (var sql in new[] { "UPDATE zentriq.asset_inventory_events SET actor_kind = 'x'", "DELETE FROM zentriq.asset_inventory_events", "TRUNCATE zentriq.asset_inventory_events" }) await Refused(Denied, owner, sql);

        // A limited user retires a device as before. It is recorded with the name, and the user still cannot read the log.
        await TestDatabase.Exec(scoped, Retire(id));
        await Refused(Denied, scoped, "SELECT count(*) FROM zentriq.asset_inventory_events");
        Assert.Equal("created:- retired:user", await Events(c, id));
        Assert.Equal("Pune", await One(c, "SELECT location_name FROM zentriq.asset_inventory_events ORDER BY id DESC LIMIT 1"));
    }

    [DbFact]
    public async Task Events_are_deleted_after_their_retention_but_never_under_a_hold()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        await using var owner = await Open(_db.OwnerConnection);
        var anna = await Anna(c);
        Guid held = Guid.NewGuid(), excepted = Guid.NewGuid(), plain = Guid.NewGuid();
        string Old(Guid id, int days) => $"INSERT INTO zentriq.asset_inventory_events (occurred_at, event_type, device_id, to_status, category, os_family, actor_kind) VALUES (now() - interval '{days} days', 'created', '{id}', 'active', 'endpoint', 'windows', 'unknown');";
        foreach (var id in new[] { held, excepted, plain }) await TestDatabase.Exec(owner, Old(id, 390) + Old(id, 402) + Old(id, 900));
        string Count(Guid id) => $"SELECT count(*) FROM zentriq.asset_inventory_events WHERE device_id = '{id}'";
        string Hold(string kind, Guid? id, string until = "NULL", string from = "NULL") =>
            $"INSERT INTO zentriq.inventory_event_holds (kind, reason, reference, device_id, keep_until, event_from, created_by) VALUES ('{kind}', 'Court case', '12/2026', {(id is null ? "NULL" : $"'{id}'")}, {until}, {from}, '{anna}')";

        await Refused(Check, c, Hold("exception", excepted));                                  // needs an end
        await Refused(Guard, c, Hold("exception", excepted, "current_date - 1"));
        await Refused(Check, c, Hold("legal_hold", held).Replace("'Court case'", "'  x '"));    // needs a reason
        await TestDatabase.Exec(c, Hold("legal_hold", held) + ";" + Hold("exception", excepted, "current_date + 30", "now() - interval '500 days'"));
        // A hold cannot be changed, deleted or brought back, not even by the owner.
        foreach (var x in new[] { c, owner }) await Refused(Guard, x, "UPDATE zentriq.inventory_event_holds SET reason = 'Something else'");
        await Refused(Denied, c, "DELETE FROM zentriq.inventory_event_holds");
        await Refused(Guard, owner, "DELETE FROM zentriq.inventory_event_holds");
        await Refused(Denied, owner, "TRUNCATE zentriq.inventory_event_holds");

        // Only the maintenance task deletes, and the table itself refuses what is not due or is held.
        await Refused(Denied, c, "SELECT zentriq.purge_inventory_events()");
        await Refused(Denied, owner, $"DELETE FROM zentriq.asset_inventory_events WHERE device_id = '{held}' AND occurred_at < now() - interval '800 days'");
        await Refused(Denied, owner, $"DELETE FROM zentriq.asset_inventory_events WHERE device_id = '{plain}'");
        // plain: 402 and 900 days. excepted: only 900, because the exception covers the last 500 days.
        Assert.Equal(3L, await One(owner, "SELECT zentriq.purge_inventory_events()"));
        Assert.Equal("3 2 1", await One(c, $"SELECT concat_ws(' ', ({Count(held)}), ({Count(excepted)}), ({Count(plain)}))"));
        Assert.Equal(true, await One(c, "SELECT (detail ->> 'rows')::int = 3 AND (detail ->> 'keptByHold')::int = 3 AND (detail ->> 'retentionDays')::int = 400 FROM zentriq.audit_events WHERE action = 'inventory_events.purged'"));
        Assert.Equal(0L, await One(owner, "SELECT zentriq.purge_inventory_events()"));          // nothing to do: no second entry
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.audit_events WHERE action = 'inventory_events.purged'"));

        // Nor can it be changed while it is released.
        await Refused(Guard, c, $"UPDATE zentriq.inventory_event_holds SET released_at = now(), released_by = '{anna}', release_reason = 'Case closed', reason = 'Something else' WHERE device_id = '{held}'");
        // Released, with a reason: now it is due.
        await Refused(Check, c, $"UPDATE zentriq.inventory_event_holds SET released_at = now() WHERE device_id = '{held}'");
        await TestDatabase.Exec(c, $"UPDATE zentriq.inventory_event_holds SET released_at = now(), released_by = '{anna}', release_reason = 'Case closed' WHERE device_id = '{held}'");
        await Refused(Guard, c, $"UPDATE zentriq.inventory_event_holds SET released_at = now(), release_reason = 'Again please' WHERE device_id = '{held}'");
        Assert.Equal(2L, await One(owner, "SELECT zentriq.purge_inventory_events()"));

        // A hold on all devices stops everything.
        await TestDatabase.Exec(owner, Old(plain, 700));
        await TestDatabase.Exec(c, Hold("legal_hold", null));
        Assert.Equal(0L, await One(owner, "SELECT zentriq.purge_inventory_events()"));

        // The setting: longer works, shorter than 366 days does not, nonsense is the default.
        foreach (var (json, days) in new[] { ("{\"inventoryRetentionDays\": 800}", 800), ("{\"inventoryRetentionDays\": 30}", 366), ("{\"inventoryRetentionDays\": 99999}", 3650), ("{\"inventoryRetentionDays\": \"x\"}", 400), ("{}", 400) })
        {
            await TestDatabase.Exec(c, $"UPDATE zentriq.system_settings SET value = '{json}' WHERE key = 'logs.settings'");
            Assert.Equal(days, await One(c, "SELECT zentriq.inventory_event_retention_days()"));
        }
    }

    [DbFact]
    public async Task A_hold_that_is_being_saved_counts_and_a_held_device_is_not_deleted()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        await using var owner = await Open(_db.OwnerConnection);
        var anna = await Anna(c);
        Guid a = await Device(c, "A"), b = await Device(c, "B");
        await TestDatabase.Exec(owner, $"INSERT INTO zentriq.asset_inventory_events (occurred_at, event_type, device_id, to_status, category, os_family, actor_kind) VALUES (now() - interval '500 days', 'created', '{a}', 'active', 'endpoint', 'windows', 'unknown')");
        await TestDatabase.Exec(c, $"BEGIN; INSERT INTO zentriq.inventory_event_holds (kind, reason, device_id, created_by) VALUES ('legal_hold', 'Court case', '{a}', '{anna}')");
        var purge = One(owner, "SELECT zentriq.purge_inventory_events()");
        await Task.Delay(300);
        Assert.False(purge.IsCompleted);   // waits until the hold is saved or given up
        await TestDatabase.Exec(c, "COMMIT");
        Assert.Equal(0L, await purge);

        // The device and its lifecycle history stay as well; nothing of a mixed deletion happens.
        var ex = await Assert.ThrowsAsync<PostgresException>(() => DuplicateAssets.DeleteAsync(c, [a, b], default, "anna@example.test"));
        Assert.Equal("ZQ002", ex.SqlState);
        Assert.Equal(2L, await One(c, "SELECT count(*) FROM zentriq.assets"));
        // Also not by deleting the record it was merged into.
        await DuplicateAssets.MergeAsync(c, b, [a], default);
        Assert.Equal("ZQ002", (await Assert.ThrowsAsync<PostgresException>(() => DuplicateAssets.DeleteAsync(c, [b], default))).SqlState);
        await TestDatabase.Exec(c, $"UPDATE zentriq.inventory_event_holds SET released_at = now(), released_by = '{anna}', release_reason = 'Case closed'");
        Assert.Equal(2, await DuplicateAssets.DeleteAsync(c, [b], default));
    }

    [DbFact]
    public async Task Movements_of_a_snapshot_come_from_the_events_or_are_unknown()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        await using var owner = await Open(_db.OwnerConnection);
        var (day, zone) = Due();
        // The log started after this date: no figure, and no 0 either.
        await TestDatabase.Exec(c, Start(day, zone));
        await Refused(Guard, c, Row(day, moves: "0, 0, 0, 0, 0, 0") + Complete(day, 1, 5));
        await Unguarded(owner, "DELETE FROM zentriq.asset_snapshot_runs");

        // The log covers the date: one device added, one retired in it. One more on either side does not count.
        await TestDatabase.Exec(owner, $"""
            UPDATE zentriq.schema_migrations SET applied_at = now() - interval '5 days' WHERE version = 62;
            INSERT INTO zentriq.asset_inventory_events (occurred_at, event_type, device_id, from_status, to_status, category, os_family, actor_kind)
            SELECT '{day}'::timestamp AT TIME ZONE '{zone}' + t::interval, k, gen_random_uuid(), f, s, 'endpoint', 'windows', 'unknown'
              FROM (VALUES ('0', 'created', NULL, 'active'), ('12 hours', 'retired', 'active', 'retired'), ('-1 second', 'retired', 'active', 'retired'), ('24 hours', 'deleted', 'active', NULL)) v(t, k, f, s);
            """);
        await TestDatabase.Exec(c, Start(day, zone));
        await Refused(Guard, c, Row(day) + Complete(day, 1, 5));
        await Refused(Guard, c, Row(day, moves: "1, 0, 2, 0, 0, 0") + Complete(day, 1, 5));
        await Refused(Check, c, Row(day, moves: "1, 0, 1, 0, 0, NULL") + Complete(day, 1, 5));
        await TestDatabase.Exec(c, Row(day, moves: "1, 0, 1, 0, 0, 0") + Complete(day, 1, 5));
        Assert.Equal("7 1", await One(c, "SELECT retired_population || ' ' || newly_retired FROM zentriq.asset_daily_snapshots"));
    }

    [DbFact]
    public async Task A_change_of_the_time_zone_leaves_no_gap_and_changes_no_recorded_date()
    {
        await Migrate();
        await using var c = await Open(_db.AppConnection);
        foreach (var zone in new[] { "IST", "ist", "+05:30", "localtime", "posix/Asia/Kolkata", "asia/kolkata", "Asia/Nowhere" }) await Refused("22023", c, Missed("2026-01-10", zone));
        async Task<string> Hours(string day) => (string)(await One(c, $"SELECT (extract(epoch FROM period_end - period_start) / 3600)::numeric(5,1) || ' ' || is_transition FROM zentriq.asset_snapshot_runs WHERE day = '{day}'"))!;

        await TestDatabase.Exec(c, Missed("2026-01-10", "Asia/Kolkata"));
        var old = await One(c, "SELECT r::text FROM zentriq.asset_snapshot_runs r");
        await TestDatabase.Exec(c, "SET TIME ZONE 'Pacific/Auckland'");   // the session does not matter
        await TestDatabase.Exec(c, Missed("2026-01-11", "America/New_York") + Missed("2026-01-12", "America/New_York") + Missed("2026-01-13", "Pacific/Fiji"));
        await TestDatabase.Exec(c, "RESET TIME ZONE");
        Assert.Equal("24.0 false", await Hours("2026-01-10"));
        Assert.Equal("34.5 true", await Hours("2026-01-11"));
        Assert.Equal("24.0 false", await Hours("2026-01-12"));
        Assert.Equal("7.0 true", await Hours("2026-01-13"));
        Assert.Equal(0L, await One(c, "SELECT count(*) FROM (SELECT period_start, lag(period_end) OVER (ORDER BY day) AS e FROM zentriq.asset_snapshot_runs) x WHERE period_start <> e"));
        Assert.Equal(old, await One(c, "SELECT r::text FROM zentriq.asset_snapshot_runs r WHERE day = '2026-01-10'"));
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET time_zone = 'UTC' WHERE day = '2026-01-10'");
        await Refused(Guard, c, Missed("2026-01-09", "UTC"));   // would overlap the recorded day after it

        // 24 hours apart or more, in both directions: one date would be empty or hold two.
        await TestDatabase.Exec(c, Missed("2026-02-10", "Pacific/Kiritimati") + Missed("2026-02-20", "Pacific/Pago_Pago"));
        await Refused(Guard, c, Missed("2026-02-11", "Pacific/Honolulu"));
        await Refused(Guard, c, Missed("2026-02-21", "Pacific/Kiritimati"));
        // Summer time: 23 and 25 hours are normal dates.
        await TestDatabase.Exec(c, Missed("2026-03-07", "America/New_York") + Missed("2026-03-08", "America/New_York") + Missed("2025-11-02", "America/New_York"));
        Assert.Equal("23.0 false", await Hours("2026-03-08"));
        Assert.Equal("25.0 false", await Hours("2025-11-02"));
    }

    private const string Fingerprint = """
        SELECT md5(string_agg(x, E'\n' ORDER BY x)) FROM (
            SELECT 'c ' || c.table_name || '.' || c.column_name || ' ' || c.data_type || ' ' || c.is_nullable || ' ' || COALESCE(c.column_default, '') FROM information_schema.columns c
             WHERE c.table_schema = 'zentriq' AND c.table_name NOT IN ('asset_snapshot_runs', 'asset_daily_snapshots', 'asset_inventory_events', 'inventory_event_holds', 'service_outages', 'retired_device_contacts', 'asset_lifecycle_events', 'audit_events')
            UNION ALL SELECT 'i ' || indexdef FROM pg_indexes WHERE schemaname = 'zentriq' AND indexname NOT IN ('ix_assets_merged_into', 'ix_assets_replaced_by', 'ix_asset_identifiers_asset') AND tablename NOT IN ('asset_snapshot_runs', 'asset_daily_snapshots', 'asset_inventory_events', 'inventory_event_holds', 'service_outages', 'retired_device_contacts', 'asset_lifecycle_events', 'audit_events')
            UNION ALL SELECT 'k ' || conrelid::regclass || ' ' || conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint
             WHERE connamespace = 'zentriq'::regnamespace AND conrelid NOT IN (COALESCE(to_regclass('zentriq.asset_snapshot_runs'), 0), COALESCE(to_regclass('zentriq.asset_daily_snapshots'), 0), COALESCE(to_regclass('zentriq.asset_inventory_events'), 0), COALESCE(to_regclass('zentriq.inventory_event_holds'), 0), COALESCE(to_regclass('zentriq.retired_device_contacts'), 0), COALESCE(to_regclass('zentriq.service_outages'), 0), 'zentriq.asset_lifecycle_events'::regclass)
            UNION ALL SELECT 'p ' || tablename || ' ' || policyname || ' ' || roles::text || ' ' || cmd || ' ' || COALESCE(qual, '') || ' ' || COALESCE(with_check, '') FROM pg_policies
             WHERE schemaname = 'zentriq' AND tablename NOT IN ('asset_snapshot_runs', 'asset_daily_snapshots', 'asset_inventory_events', 'inventory_event_holds', 'service_outages', 'retired_device_contacts', 'asset_lifecycle_events', 'audit_events')
            UNION ALL SELECT 'g ' || table_name || ' ' || grantee || ' ' || privilege_type FROM information_schema.role_table_grants
             WHERE table_schema = 'zentriq' AND table_name NOT IN ('asset_snapshot_runs', 'asset_daily_snapshots', 'asset_inventory_events', 'inventory_event_holds', 'service_outages', 'retired_device_contacts', 'asset_lifecycle_events', 'audit_events', 'asset_lifecycle', 'log_archives')
            UNION ALL SELECT 'f ' || p.proname || ' ' || md5(p.prosrc) FROM pg_proc p WHERE pronamespace = 'zentriq'::regnamespace AND proname !~ 'snapshot|inventory_event|asset_inventory|reactivate_after|retired_contact|agent_contact|device_absence|lifecycle_(event_guard|merge)|dispos|evidence|reporting_time_zone'
            UNION ALL SELECT 't ' || pg_get_triggerdef(oid) FROM pg_trigger WHERE NOT tgisinternal AND tgname !~ 'asset_(daily|snapshot)|assets?_inventory|inventory_event_holds|registrations_contact|lifecycle_(events|disposal|merge)|disposed_guard'
        ) t(x)
        """;
    private static string Document([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        var start = File.Exists(source) ? Path.GetDirectoryName(source)! : AppContext.BaseDirectory;   // a build server may hide the source path
        for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
            if (Path.Combine(d.FullName, "docs", "modernization", "phase3.1-snapshot-engine.md") is var f && File.Exists(f)) return f;
        throw new FileNotFoundException("phase3.1-snapshot-engine.md");
    }

    /// <summary>The way back to schema 61, as in docs/modernization/phase3.1-snapshot-engine.md.</summary>
    private static string Remove => System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Document()), "```sql\\s*(BEGIN;.*?COMMIT;)\\s*```", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;

    /// <summary>A database of schema 61 with data is updated; everything that existed stays the same, and the tables can be removed again.</summary>
    [DbFact]
    public async Task The_update_adds_only_its_own_objects_and_can_be_removed()
    {
        await Migrate();
        await using var owner = await Open(_db.OwnerConnection);
        await TestDatabase.Exec(owner, Remove);
        Assert.Equal(61, await One(owner, "SELECT max(version) FROM zentriq.schema_migrations"));
        var before = await One(owner, Fingerprint);
        await TestDatabase.Exec(owner, """
            INSERT INTO zentriq.kpi_snapshots (kpi, day, value) VALUES ('agent_coverage', current_date - 1, 50); INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC1', 'endpoint', 'manual');
            -- Retired the old way, without the stage.
            INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC2', 'endpoint', 'manual'); UPDATE zentriq.assets SET status = 'retired', retired_at = '2026-05-01Z' WHERE hostname = 'PC2';
            """);

        Assert.Equal(3, await Migrate());
        Assert.Equal(before, await One(owner, Fingerprint));
        Assert.Equal("1 2 0", await One(owner, "SELECT (SELECT count(*) FROM zentriq.kpi_snapshots) || ' ' || (SELECT count(*) FROM zentriq.assets) || ' ' || (SELECT count(*) FROM zentriq.asset_snapshot_runs) + (SELECT count(*) FROM zentriq.asset_inventory_events)"));   // nothing is made up for the past
        // The stage follows; the date of the correction is today, and the real date of the retirement is not touched.
        Assert.Equal("retired updated in_use retired t 2026-05-01", await One(owner, """
            SELECT concat_ws(' ', l.stage, e.kind, e.from_stage, e.to_stage, e.at > now() - interval '1 minute' AND l.stage_changed_at > now() - interval '1 minute', (a.retired_at AT TIME ZONE 'UTC')::date)
              FROM zentriq.assets a JOIN zentriq.asset_lifecycle l ON l.asset_id = a.id JOIN zentriq.asset_lifecycle_events e ON e.asset_id = a.id WHERE a.hostname = 'PC2'
            """));
        Assert.Equal(0, await Migrate());
        Assert.Equal(before, await One(owner, Fingerprint));

        await TestDatabase.Exec(owner, Remove);
        Assert.Equal(before, await One(owner, Fingerprint));
        Assert.Equal(0L, await One(owner, "SELECT count(*) FROM pg_class WHERE relnamespace = 'zentriq'::regnamespace AND relname ~ 'asset_(daily|snapshot|inventory_event)|inventory_event_holds|retired_device|service_outages'"));
        // The history is complete, belongs to its devices again, and the older program can work with it.
        Assert.Equal("1 1 false", await One(owner, "SELECT (SELECT count(*) FROM zentriq.asset_lifecycle_events) || ' ' || (SELECT count(*) FROM pg_constraint WHERE conname = 'asset_lifecycle_events_asset_id_fkey') || ' ' || (SELECT relrowsecurity FROM pg_class WHERE oid = 'zentriq.audit_events'::regclass)"));
    }
}
