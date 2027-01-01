using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Database;

namespace Zentriq.Tests;

/// <summary>Daily asset snapshots, milestone 1 (migration V0062): states, limits, totals, history, retention and who may read them.</summary>
public sealed class AssetSnapshotDbTests : IAsyncLifetime
{
    private const string Guard = "ZQ001", Denied = "42501", Check = "23514", Duplicate = "23505";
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
    private static string Row(string day, int devices = 5, string dep = "NULL, NULL", string loc = "NULL, NULL", string os = "windows", string vuln = "2, 1", string score = "3, 210") => $"""
        INSERT INTO zentriq.asset_daily_snapshots (day, department_id, department_name, location_id, location_name, category, os_family, devices, not_deployed, missing, with_agent,
            inventoried, seen_7d, first_seen, retired, patch_capable, patch_scanned, patch_compliant, vuln_assessable, vuln_open_findings, vuln_critical_devices, score_devices, score_sum,
            encryption_on, encryption_off, encryption_unknown)
        VALUES ('{day}', {dep}, {loc}, 'endpoint', '{os}', {devices}, 1, 0, 4, 4, 4, 1, 7, 4, 0, NULL, 4, {vuln}, {score}, 2, 1, 1);
        """;
    private static string Complete(string day, int rows, int devices, string vuln = "now()", string score = "now()") =>
        $"UPDATE zentriq.asset_snapshot_runs SET status = 'completed', row_count = {rows}, devices = {devices}, duration_ms = 10, vuln_checked_at = {vuln}, score_checked_at = {score} WHERE day = '{day}';";
    private static string Missed(string day, string zone = "UTC") =>
        $"INSERT INTO zentriq.asset_snapshot_runs (day, status, time_zone, period_start, period_end, deadline_at) VALUES ('{day}', 'missed', '{zone}', now(), now(), now());";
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
        Assert.Equal(true, await One(c, "SELECT status = 'completed' AND taken_at IS NOT NULL AND finished_at IS NOT NULL AND capture_kind = 'scheduled' FROM zentriq.asset_snapshot_runs"));

        await Refused(Duplicate, c, Start(day, zone));
        foreach (var sql in new[] { "UPDATE zentriq.asset_snapshot_runs SET status = 'running'", "UPDATE zentriq.asset_snapshot_runs SET devices = 11", "DELETE FROM zentriq.asset_snapshot_runs",
                     Row(day, os: "macos"), $"SELECT zentriq.request_asset_snapshot_recovery('{day}', NULL, 'Admin', 'Try to replace it')" })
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
        await Refused(Guard, c, Row(day));                                                     // rows without their completion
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
        string late = Past(5), today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        await Refused(Guard, c, Start(late, "UTC"));          // too late
        await Refused(Guard, c, Start(today, "UTC"));         // not over yet
        await Refused(Guard, c, Missed(day, zone));           // can still be recorded
        await Refused("22023", c, Start(day, "Mars/Base"));   // unknown time zone
        await Refused(Guard, c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', NULL, 'Admin', 'Never was due')");

        await TestDatabase.Exec(c, Missed(late));
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET status = 'running'");
        await Refused(Check, c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', NULL, 'Admin', '  no ')");   // a reason is needed
        await Refused(Check, c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', NULL, NULL, 'Server was off')");
        await TestDatabase.Exec(c, $"SELECT zentriq.request_asset_snapshot_recovery('{late}', '{Guid.NewGuid()}', 'Admin', 'Server was off')");
        Assert.Equal("missed", await One(c, "SELECT status FROM zentriq.asset_snapshot_runs"));   // a request records nothing
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET status = 'completed', row_count = 0, devices = 0");

        await TestDatabase.Exec(c, "UPDATE zentriq.asset_snapshot_runs SET status = 'running'");
        await Refused(Guard, c, "UPDATE zentriq.asset_snapshot_runs SET recovery_reason = 'Another reason'");
        await TestDatabase.Exec(c, Row(late) + Complete(late, 1, 5));
        // It stays recognisable: who, why, when it was missed, and that the state is from after the limit.
        Assert.Equal(true, await One(c, "SELECT capture_kind = 'recovery' AND taken_at > deadline_at AND missed_at IS NOT NULL AND recovery_requested_name = 'Admin' AND recovery_reason = 'Server was off' FROM zentriq.asset_snapshot_runs"));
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
        foreach (var d in new[] { 1099, 1102, 1500 })
        {
            await TestDatabase.Exec(c, Missed(Past(d)) + $"SELECT zentriq.request_asset_snapshot_recovery('{Past(d)}', NULL, 'Admin', 'Test of retention');");
            await TestDatabase.Exec(c, $"UPDATE zentriq.asset_snapshot_runs SET status = 'running' WHERE day = '{Past(d)}';" + Row(Past(d)) + Complete(Past(d), 1, 5));
        }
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
                     "SELECT count(*) FROM zentriq.asset_snapshot_runs", "SELECT count(*) FROM zentriq.asset_daily_snapshots", Missed(Past(5)), Row(day),
                     "UPDATE zentriq.asset_snapshot_runs SET last_error = 'x'", "UPDATE zentriq.asset_daily_snapshots SET devices = 0",
                     "DELETE FROM zentriq.asset_snapshot_runs", "DELETE FROM zentriq.asset_daily_snapshots", "TRUNCATE zentriq.asset_daily_snapshots",
                     "SELECT zentriq.purge_asset_snapshots()", $"SELECT zentriq.request_asset_snapshot_recovery('{day}', NULL, 'P', 'Let me see it')",
                 })
            await Refused(Denied, scoped, sql);

        // The second barrier on its own: even with the rights back, row-level security shows and accepts nothing.
        await using var owner = await Open(_db.OwnerConnection);
        await TestDatabase.Exec(owner, $"GRANT SELECT, INSERT, UPDATE, DELETE ON zentriq.asset_snapshot_runs, zentriq.asset_daily_snapshots TO {_db.App}_scoped");
        Assert.Equal(0L, await One(scoped, "SELECT (SELECT count(*) FROM zentriq.asset_snapshot_runs) + (SELECT count(*) FROM zentriq.asset_daily_snapshots)"));
        await Refused(Denied, scoped, Missed(Past(5)));
        // The next migrator run closes it again. Unrestricted users and the worker are not affected.
        await Migrate();
        await Refused(Denied, scoped, "SELECT count(*) FROM zentriq.asset_daily_snapshots");
        Assert.Equal(1L, await One(c, "SELECT count(*) FROM zentriq.asset_daily_snapshots"));
        Assert.Equal(true, await One(c, "SELECT bool_and(relrowsecurity) FROM pg_class WHERE oid IN ('zentriq.asset_snapshot_runs'::regclass, 'zentriq.asset_daily_snapshots'::regclass)"));
    }

    private const string Fingerprint = """
        SELECT md5(string_agg(x, E'\n' ORDER BY x)) FROM (
            SELECT 'c ' || c.table_name || '.' || c.column_name || ' ' || c.data_type || ' ' || c.is_nullable || ' ' || COALESCE(c.column_default, '') FROM information_schema.columns c
             WHERE c.table_schema = 'zentriq' AND c.table_name NOT IN ('asset_snapshot_runs', 'asset_daily_snapshots')
            UNION ALL SELECT 'i ' || indexdef FROM pg_indexes WHERE schemaname = 'zentriq' AND tablename NOT IN ('asset_snapshot_runs', 'asset_daily_snapshots')
            UNION ALL SELECT 'k ' || conrelid::regclass || ' ' || conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint
             WHERE connamespace = 'zentriq'::regnamespace AND conrelid NOT IN (COALESCE(to_regclass('zentriq.asset_snapshot_runs'), 0), COALESCE(to_regclass('zentriq.asset_daily_snapshots'), 0))
            UNION ALL SELECT 'p ' || tablename || ' ' || policyname || ' ' || roles::text || ' ' || cmd || ' ' || COALESCE(qual, '') || ' ' || COALESCE(with_check, '') FROM pg_policies
             WHERE schemaname = 'zentriq' AND tablename NOT IN ('asset_snapshot_runs', 'asset_daily_snapshots')
            UNION ALL SELECT 'g ' || table_name || ' ' || grantee || ' ' || privilege_type FROM information_schema.role_table_grants
             WHERE table_schema = 'zentriq' AND table_name NOT IN ('asset_snapshot_runs', 'asset_daily_snapshots')
            UNION ALL SELECT 'f ' || p.proname || ' ' || md5(p.prosrc) FROM pg_proc p WHERE pronamespace = 'zentriq'::regnamespace AND proname !~ 'snapshot'
        ) t(x)
        """;
    private const string Remove = """
        DROP TABLE zentriq.asset_daily_snapshots, zentriq.asset_snapshot_runs;
        DROP FUNCTION zentriq.apply_snapshot_policies(text), zentriq.asset_snapshot_run_guard(), zentriq.asset_daily_snapshot_guard(), zentriq.asset_daily_snapshot_complete(),
            zentriq.request_asset_snapshot_recovery(date, uuid, text, text), zentriq.purge_asset_snapshots(), zentriq.asset_snapshot_retention_days();
        """;

    /// <summary>A database of schema 61 with data is updated; everything that existed stays the same, and the tables can be removed again.</summary>
    [DbFact]
    public async Task The_update_adds_only_its_own_objects_and_can_be_removed()
    {
        await Migrate();
        await using var owner = await Open(_db.OwnerConnection);
        await TestDatabase.Exec(owner, Remove + "DELETE FROM zentriq.schema_migrations WHERE version = 62;");
        var before = await One(owner, Fingerprint);
        await TestDatabase.Exec(owner, "INSERT INTO zentriq.kpi_snapshots (kpi, day, value) VALUES ('agent_coverage', current_date - 1, 50); INSERT INTO zentriq.assets (hostname, category, source) VALUES ('PC1', 'endpoint', 'manual');");

        Assert.Equal(1, await Migrate());
        Assert.Equal(before, await One(owner, Fingerprint));
        Assert.Equal("1 1 0", await One(owner, "SELECT (SELECT count(*) FROM zentriq.kpi_snapshots) || ' ' || (SELECT count(*) FROM zentriq.assets) || ' ' || (SELECT count(*) FROM zentriq.asset_snapshot_runs)"));
        Assert.Equal(0, await Migrate());
        Assert.Equal(before, await One(owner, Fingerprint));

        await TestDatabase.Exec(owner, Remove);
        Assert.Equal(before, await One(owner, Fingerprint));
        Assert.Equal(0L, await One(owner, "SELECT count(*) FROM pg_class WHERE relnamespace = 'zentriq'::regnamespace AND relname ~ 'asset_(daily|snapshot)'"));
    }
}
