using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Security;
using Zentriq.Infrastructure.SecurityPack;

namespace Zentriq.Tests;

/// <summary>Build 188 (dashboards, phase 3.1): device filter, devices with security problems, USB policy coverage.</summary>
public sealed class Release188Tests
{
    private static DeviceFilter Filter(string? dep = null, string? loc = null, string? cat = null, string? os = null)
    {
        Assert.Null(DeviceFilter.Parse(dep, loc, cat, os, out var f));
        return f;
    }

    [Fact]
    public void Without_a_filter_the_query_is_not_touched()
    {
        const string sql = "SELECT count(*) FROM zentriq.assets WHERE status = 'active'";
        using var cmd = new NpgsqlCommand(sql);
        DeviceFilter.None.Apply(cmd);
        Filter("", " ", null, "").Apply(cmd);
        Assert.Equal(sql, cmd.CommandText);
        Assert.Empty(cmd.Parameters);
    }

    [Fact]
    public void Every_device_table_is_read_through_the_filter_and_keeps_its_name()
    {
        var f = Filter(cat: "server");
        const string a = "(SELECT a.* FROM zentriq.assets a WHERE a.category = @df_cat)";
        string T(string t) => $"(SELECT x.* FROM zentriq.{t} x WHERE x.asset_id IN (SELECT a.id FROM zentriq.assets a WHERE a.category = @df_cat))";
        Assert.Equal($"SELECT 1 FROM {a} AS a WHERE a.x", f.Rewrite("SELECT 1 FROM zentriq.assets a WHERE a.x"));
        Assert.Equal($"SELECT 1 FROM {a} AS b", f.Rewrite("SELECT 1 FROM zentriq.assets AS b"));
        // Without an alias the table keeps its own name, and the next word stays a keyword.
        Assert.Equal($"SELECT (SELECT 1 FROM {T("usb_events")} AS usb_events WHERE kind = 'x')", f.Rewrite("SELECT (SELECT 1 FROM zentriq.usb_events WHERE kind = 'x')"));
        Assert.Equal($"SELECT 1 FROM {T("scan_results")} AS scan_results)", f.Rewrite("SELECT 1 FROM zentriq.scan_results)"));
        Assert.Equal($"SELECT 1 FROM zentriq.patches p LEFT JOIN {T("asset_patches")} AS ap ON true, {a} AS z", f.Rewrite("SELECT 1 FROM zentriq.patches p LEFT JOIN zentriq.asset_patches ap ON true, zentriq.assets z"));
        // Functions, other tables and views without devices are not changed.
        const string same = "SELECT zentriq.asset_ipv4(x.id), zentriq.hw_value(x.y) FROM zentriq.webapps x JOIN zentriq.departments d ON true";
        Assert.Equal(same, f.Rewrite(same));
        Assert.Contains("FROM (SELECT x.* FROM zentriq.v_asset_lifecycle x WHERE x.asset_id IN", f.Rewrite("WITH v AS (SELECT * FROM zentriq.v_asset_lifecycle) SELECT 1 FROM v"));
        Assert.Throws<InvalidOperationException>(() => f.Rewrite("DELETE FROM zentriq.assets"));
    }

    [Fact]
    public void Values_are_parameters_or_refused()
    {
        var dep = Guid.NewGuid();
        var f = Filter(dep.ToString(), "none", "endpoint", "x' OR 1=1 --");
        using var cmd = new NpgsqlCommand("SELECT 1 FROM zentriq.assets a");
        f.Apply(cmd);
        Assert.DoesNotContain("1=1", cmd.CommandText);
        Assert.Contains("a.department_id = @df_dep AND a.location_id IS NULL AND a.category = @df_cat AND COALESCE(a.os_name", cmd.CommandText);
        Assert.Equal(["df_cat", "df_dep", "df_os"], cmd.Parameters.Select(p => p.ParameterName).Order());
        Assert.NotNull(DeviceFilter.Parse("x", null, null, null, out _));
        Assert.NotNull(DeviceFilter.Parse(null, "x", null, null, out _));
        Assert.NotNull(DeviceFilter.Parse(null, null, "x", null, out _));
        Assert.NotNull(DeviceFilter.Parse(null, null, null, new string('x', 201), out _));
    }
}

/// <summary>On PostgreSQL: the same rules against real tables.</summary>
public sealed class Release188DbTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.1-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    private async Task<NpgsqlConnection> Open() { var c = new NpgsqlConnection(_db.AppConnection); await c.OpenAsync(); return c; }
    private static DeviceFilter Department(Guid id) { Assert.Null(DeviceFilter.Parse(id.ToString(), null, null, null, out var f)); return f; }

    private static async Task<object?> Run(NpgsqlConnection c, string sql, params (string, object)[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v);
        return await cmd.ExecuteScalarAsync();
    }
    private static async Task<Guid> Asset(NpgsqlConnection c, string name, Guid? dep = null, string os = "windows") =>
        (Guid)(await Run(c, "INSERT INTO zentriq.assets (hostname, category, status, source, os_family, department_id) VALUES (@n, 'endpoint', 'active', 'agent', @o, @d) RETURNING id", ("n", name), ("o", os), ("d", (object?)dep ?? DBNull.Value)))!;

    [DbFact]
    public async Task The_filter_knows_every_device_table()
    {
        await using var c = await Open();
        var tables = (string[])(await Run(c, """
            SELECT array_agg(c.table_name::text ORDER BY 1) FROM information_schema.columns c JOIN information_schema.tables t USING (table_schema, table_name)
             WHERE c.table_schema = 'zentriq' AND c.column_name = 'asset_id' AND c.data_type = 'uuid' AND t.table_type = 'BASE TABLE'
            """))!;
        // A table added later must be added to DeviceFilter.DeviceTables, otherwise its figures would ignore the filter.
        Assert.Equal(tables.Order(StringComparer.Ordinal), DeviceFilter.DeviceTables.Order(StringComparer.Ordinal));
    }

    [DbFact]
    public async Task A_device_with_several_problems_counts_once()
    {
        await using var c = await Open();
        var it = (Guid)(await Run(c, "INSERT INTO zentriq.departments (name) VALUES ('IT') RETURNING id"))!;
        var both = await Asset(c, "BOTH", it); var crit = await Asset(c, "CRIT"); var admin = await Asset(c, "ADMIN"); await Asset(c, "CLEAN");
        var retired = await Asset(c, "RETIRED");
        await Run(c, "INSERT INTO zentriq.vuln_cves (cve_id, severity, kev) VALUES ('CVE-2026-1', 'critical', true), ('CVE-2026-2', 'critical', false), ('CVE-2026-3', 'low', false)");
        async Task Finding(Guid asset, string cve, string status) =>
            await Run(c, "INSERT INTO zentriq.vuln_findings (asset_id, cve_id, software_name, vendor, product, status, priority, risk_score, source) VALUES (@a, @c, @c, 'v', 'p', @s, 'P2', 50, 'software')", ("a", asset), ("c", cve), ("s", status));
        await Finding(both, "CVE-2026-1", "open"); await Finding(both, "CVE-2026-2", "in_progress"); await Finding(crit, "CVE-2026-2", "open");
        await Finding(crit, "CVE-2026-1", "fixed"); await Finding(admin, "CVE-2026-3", "open"); await Finding(retired, "CVE-2026-1", "open");
        await Run(c, "UPDATE zentriq.assets SET status = 'retired' WHERE id = @a", ("a", retired));
        await Run(c, "INSERT INTO zentriq.device_local_admins (asset_id, member, status) VALUES (@a, 'X\\a', 'to_remove'), (@a, 'X\\b', 'to_remove'), (@b, 'X\\a', 'to_remove')", ("a", both), ("b", admin));

        var s = await SecurityProblems.LoadAsync(c, [.. SecurityProblems.All], DeviceFilter.None, default);
        Assert.Equal((4L, 3L), (s.Checked, s.Affected));
        long Of(string k) => s.Reasons.Single(r => r.Key == k).Devices;
        Assert.Equal((2L, 0L, 1L, 2L), (Of("vuln_critical"), Of("vuln_high"), Of("vuln_exploited"), Of("admins")));
        Assert.Equal([2L, 0L, 1L], s.ByReasons);   // two devices with one reason, one with three
        Assert.Equal((1L, 1L), (s.Reasons.Single(r => r.Key == "vuln_critical").OnlyReason, s.Reasons.Single(r => r.Key == "admins").OnlyReason));

        // Only the areas the user may see are counted, and the filter applies.
        Assert.Equal(2, (await SecurityProblems.LoadAsync(c, [SecurityProblems.Find("vuln_critical")!], DeviceFilter.None, default)).Affected);
        var ofIt = await SecurityProblems.LoadAsync(c, [.. SecurityProblems.All], Department(it), default);
        Assert.Equal((1L, 1L), (ofIt.Checked, ofIt.Affected));
    }

    [DbFact]
    public async Task Usb_coverage_gives_each_device_the_policy_that_the_agent_gets()
    {
        await using var c = await Open();
        async Task<Guid> Dep(string n) => (Guid)(await Run(c, "INSERT INTO zentriq.departments (name) VALUES (@n) RETURNING id", ("n", n)))!;
        var (d1, d2, d3) = (await Dep("One"), await Dep("Two"), await Dep("Three"));
        var devices = new List<Guid>();
        foreach (var (dep, i) in new Guid?[] { d1, d1, d2, d3, null, null }.Select((d, i) => (d, i)))
        {
            var id = await Asset(c, $"PC-{i}", dep);
            await Run(c, "INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, hostname, platform, capabilities) VALUES (@a, '1.1.1.188', 'active', @h, 'windows-x64', ARRAY['security-pack'])", ("a", id), ("h", $"PC-{i}"));
            devices.Add(id);
        }
        var old = await Asset(c, "OLD-AGENT");   // its agent cannot control USB drives
        await Run(c, "INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, hostname, platform, capabilities) VALUES (@a, '1.1.1.50', 'active', 'OLD-AGENT', 'windows-x64', ARRAY['presence'])", ("a", old));

        async Task Same()
        {
            var coverage = await UsbCoverage.DevicesAsync(c, default);
            Assert.Equal(devices.Order(), coverage.Keys.Order());
            foreach (var id in devices) Assert.Equal((await SecurityPackStore.PolicyForAsync(c, id, licensed: true, default)).Usb.Mode, coverage[id].Mode ?? "off");
        }
        await Same();
        var none = await UsbCoverage.LoadAsync(c, DeviceFilter.None, default);
        Assert.Equal((6L, 0L, 0L, 6L, 1L), (none.Devices, none.Enabled, none.Disabled, none.NotConfigured, none.Unsupported));

        async Task<Guid> Group(string n, params Guid[] deps) => (Guid)(await Run(c, "INSERT INTO zentriq.device_groups (name, department_ids) VALUES (@n, @d) RETURNING id", ("n", n), ("d", deps)))!;
        var (g1, g2, g3) = (await Group("Strict", d1), await Group("Loose", d1, d2), await Group("Off", d3));
        await SecurityPackStore.SavePolicyAsync(c, "usb", g1, new { mode = "block" }, "test", default);
        await SecurityPackStore.SavePolicyAsync(c, "usb", g2, new { mode = "readonly" }, "test", default);
        await SecurityPackStore.SavePolicyAsync(c, "usb", g3, new { mode = "off" }, "test", default);
        await Same();
        var groups = await UsbCoverage.LoadAsync(c, DeviceFilter.None, default);
        Assert.Equal((2L, 1L, 1L, 2L, 3L), (groups.Block, groups.Readonly, groups.Disabled, groups.NotConfigured, groups.Waiting));
        await SecurityPackStore.SavePolicyAsync(c, "usb", null, new { mode = "audit" }, "test", default);
        await Same();

        // A fetched policy is not proof. Only what the device reports after the policy was set is.
        await Run(c, "UPDATE zentriq.agent_registrations SET secpack_revision = (SELECT (value ->> 'revision')::bigint FROM zentriq.system_settings WHERE key = 'securitypack.revision') WHERE asset_id <> @a", ("a", devices[4]));
        async Task Event(Guid a, string kind, string when) => await Run(c, $"INSERT INTO zentriq.usb_events (asset_id, at, kind) VALUES (@a, now() {when}, @k)", ("a", a), ("k", kind));
        await Event(devices[0], "blocked", "+ interval '1 minute'");
        await Event(devices[1], "blocked", "+ interval '1 minute'"); await Event(devices[1], "failed", "+ interval '2 minutes'");
        await Event(devices[2], "readonly", "- interval '1 day'");   // before the policy
        await Event(devices[5], "file_written", "+ interval '1 minute'");
        var proof = await UsbCoverage.DevicesAsync(c, default);
        Assert.Equal(["enforced", "failed", "unproven", null, "waiting", "monitoring"], devices.Select(d => proof[d].Proof));
        var all = await UsbCoverage.LoadAsync(c, DeviceFilter.None, default);
        Assert.Equal(all.Devices, all.Enabled + all.Disabled + all.NotConfigured);
        Assert.Equal(all.Enabled, all.Enforced + all.Failed + all.Unproven + all.Monitoring + all.Waiting);
        Assert.Equal((2L, 1L), ((await UsbCoverage.LoadAsync(c, Department(d1), default)).Devices, (await UsbCoverage.LoadAsync(c, Department(d2), default)).Devices));
    }
}
