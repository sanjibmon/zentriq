using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Auth;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Executive;
using Zentriq.Infrastructure.Patches;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Infrastructure.Vulnerabilities;

namespace Zentriq.Tests;

/// <summary>Build 166: remediation from Vulnerability Management (the updates that close findings, directly or through the
/// remediation server, "only through the remediation server"), the executive summary laid out per user, and Windows
/// single sign-on (SSO Login).</summary>
public sealed class Release166Tests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    // ---- rules ------------------------------------------------------------------------------------------------------------

    private static RemediationUpdate U(string title, string kind = "os", string platform = "windows", string? version = null) =>
        new("id", title, null, version, kind, platform, VulnRemediation.ServerCapable(platform, kind, "security"), null);

    [Fact]
    public void An_update_closes_findings_by_its_CVEs_the_cumulative_update_or_the_same_application()
    {
        string[] cves = ["CVE-2026-1001"];
        string[] names = ["Google Chrome"];
        // Windows: an update listing the CVE, or the missing cumulative update (not .NET).
        Assert.True(VulnRemediation.Closes("os", U("Security Update KB5040000"), ["CVE-2026-1001"], null, null, cves, names, null));
        Assert.True(VulnRemediation.Closes("os", U("2026-12 Cumulative Update for Windows Server 2022 (KB5048654)"), [], null, null, cves, names, null));
        Assert.False(VulnRemediation.Closes("os", U("2026-12 Cumulative Update for .NET Framework 4.8.1"), [], null, null, cves, names, null));
        Assert.False(VulnRemediation.Closes("os", U("Servicing Stack Update"), [], null, null, cves, names, null));
        // Applications: the winget update of the same application at the fixed version or later.
        Assert.True(VulnRemediation.Closes("software", U("Google Chrome 131.0", "thirdparty", version: "131.0.6778.86"), [], "Google Chrome", "Google.Chrome", cves, names, "131.0.6778.69"));
        Assert.False(VulnRemediation.Closes("software", U("Google Chrome 130.0", "thirdparty", version: "130.0.1"), [], "Google Chrome", "Google.Chrome", cves, names, "131.0.6778.69"));
        Assert.False(VulnRemediation.Closes("software", U("Mozilla Firefox", "thirdparty", version: "133.0"), [], "Mozilla Firefox", "Mozilla.Firefox", cves, names, null));
        // Linux: the package of the same name.
        Assert.True(VulnRemediation.Closes("software", U("openssl 3.0.13-0ubuntu3.4", "os", "linux", "3.0.13-0ubuntu3.4"), [], null, "openssl", cves, ["openssl"], "3.0.13-0ubuntu3.2"));
    }

    [Fact]
    public void Same_application_names_and_what_can_take_the_remediation_server()
    {
        Assert.True(VulnRemediation.SameSoftware("Notepad++ (64-bit x64)", "Notepad++"));
        Assert.True(VulnRemediation.SameSoftware("7-Zip 24.08 (x64)", "7-Zip"));
        Assert.True(VulnRemediation.SameSoftware("Google Chrome", "google chrome"));
        Assert.False(VulnRemediation.SameSoftware("Zoom Workplace", "Zoom Rooms"));
        Assert.False(VulnRemediation.SameSoftware("Git", "GitHub Desktop"));
        Assert.True(VulnRemediation.ServerCapable("windows", "os", "security"));
        Assert.True(VulnRemediation.ServerCapable("windows", "microsoft", "updates"));
        Assert.False(VulnRemediation.ServerCapable("windows", "os", "definition"));     // Defender definitions: several a day, from the device's source
        Assert.False(VulnRemediation.ServerCapable("windows", "thirdparty", "application")); // winget: the internet only
        Assert.True(VulnRemediation.ServerCapable("linux", "os", "security"));
        Assert.Equal("REM-000012", VulnRemediation.Number(12));
    }

    [Fact]
    public void Executive_layouts_are_checked()
    {
        var all = ExecLayout.Default;
        Assert.True(all.GroupByArea);
        Assert.Equal(ExecutiveSummary.All.Count, all.Items.Count);
        Assert.Null(ExecLayout.Validate(all, out _));
        Assert.NotNull(ExecLayout.Validate(all with { Months = 5 }, out _));
        Assert.NotNull(ExecLayout.Validate(all with { Items = [new("agent_coverage", false, "pie")] }, out _));
        Assert.NotNull(ExecLayout.Validate(all with { Items = [new("no_such_figure", false, "line")] }, out _));   // nothing left
        Assert.Null(ExecLayout.Validate(new ExecLayout(false, 6, [new("critical_vulns", true, "bar"), new("x", false, "line"), new("critical_vulns", false, "line")], []), out var clean));
        Assert.Equal(["critical_vulns"], clean.Items.Select(i => i.Key));
        Assert.True(clean.Items[0].Wide);
        Assert.Equal(ExecutiveSummary.All.Count, clean.Seen.Length);
    }

    [Fact]
    public void Only_domain_accounts_take_SSO_Login()
    {
        Assert.True(LdapSignIn.IsDomainSid("S-1-5-21-3623811015-3361044348-30300820-1013"));
        Assert.False(LdapSignIn.IsDomainSid("S-1-5-18"));            // SYSTEM
        Assert.False(LdapSignIn.IsDomainSid("S-1-5-32-544"));        // BUILTIN\Administrators
        Assert.False(LdapSignIn.IsDomainSid("S-1-5-21-1-2-3-500)(objectClass=*"));
        Assert.False(LdapSignIn.IsDomainSid(null));
        Assert.False(new LdapSignInSettings().WindowsSso);
    }

    // ---- PostgreSQL ----------------------------------------------------------------------------------------------------------

    private static async Task<object?> Scalar(NpgsqlDataSource ds, string sql, params (string, object)[] ps)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<Guid> Device(NpgsqlDataSource ds, string name, string family = "windows", bool agent = true)
    {
        var asset = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family) VALUES (@h, 'endpoint', 'active', @f) RETURNING id", ("h", name), ("f", family)))!;
        if (!agent) return asset;
        await using var cmd = ds.CreateCommand("INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, capabilities, platform, last_checkin_at) VALUES (@a, '1.1.1.166', 'active', @c, @p, now())");
        cmd.Parameters.AddWithValue("a", asset);
        cmd.Parameters.AddWithValue("c", new[] { PatchStore.Capability, StagingStore.Capability });
        cmd.Parameters.AddWithValue("p", family == "linux" ? "linux-x64" : "windows-x64");
        await cmd.ExecuteNonQueryAsync();
        return asset;
    }

    private static async Task<long> Finding(NpgsqlDataSource ds, Guid asset, string cve, string source, string vendor, string product, string software, string? fixedVersion, string? kb = null) =>
        (long)(await Scalar(ds, """
            INSERT INTO zentriq.vuln_findings (asset_id, cve_id, software_name, software_version, vendor, product, fixed_version, source, kb, priority, risk_score)
            VALUES (@a, @c, @s, '1.0', @v, @p, @fx, @src, @kb, 'P1', 90) RETURNING id
            """, ("a", asset), ("c", cve), ("s", software), ("v", vendor), ("p", product), ("fx", (object?)fixedVersion ?? DBNull.Value), ("src", source), ("kb", (object?)kb ?? DBNull.Value)))!;

    private static ScanUpdate Win(string id, string kb, string title, string[] cves) =>
        new(id, kb, title, "security", "Critical", "Windows Server 2022", null, null, "2026-12-09", 50_000_000, true, cves, null);

    [DbFact]
    public async Task A_remediation_finds_the_updates_sends_them_directly_or_waits_for_the_remediation_server()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var keys = new AppSecrets { CredentialKey = SecretStore.NewKey() };
        var protector = new CredentialProtector(() => keys);
        foreach (var c in new[] { "CVE-2026-2001", "CVE-2026-2002" })
            await Scalar(ds, "INSERT INTO zentriq.vuln_cves (cve_id, severity, cvss_score) VALUES (@c, 'critical', 9.8)", ("c", c));
        var srv1 = await Device(ds, "SRV-01");
        var srv2 = await Device(ds, "SRV-02");
        var noAgent = await Device(ds, "SRV-OLD", agent: false);
        var notScanned = await Device(ds, "SRV-NEW");
        var f1 = await Finding(ds, srv1, "CVE-2026-2001", "os", "microsoft", "windows_server_2022", "Windows Server 2022", "10.0.20348.2900", "5048654");
        var f2 = await Finding(ds, srv2, "CVE-2026-2002", "os", "microsoft", "windows_server_2022", "Windows Server 2022", "10.0.20348.2900", "5048654");
        await Finding(ds, noAgent, "CVE-2026-2001", "os", "microsoft", "windows_server_2022", "Windows Server 2022", "10.0.20348.2900", "5048654");
        await Finding(ds, notScanned, "CVE-2026-2001", "os", "microsoft", "windows_server_2022", "Windows Server 2022", "10.0.20348.2900", "5048654");
        const string cu = "cccccccc-0000-0000-0000-000000000001", other = "cccccccc-0000-0000-0000-000000000002";
        // SRV-01 misses the update that lists the CVE; SRV-02 the cumulative update (no CVE list) and an unrelated driver.
        await PatchStore.IngestAsync(ds, srv1, "windows", new ScanReport(true, null, "Windows Update", false, [Win(cu, "5048654", "Security Update for Windows Server 2022 (KB5048654)", ["CVE-2026-2001"])]), default);
        await PatchStore.IngestAsync(ds, srv2, "windows", new ScanReport(true, null, "Windows Update", false,
            [Win(cu, "5048654", "Security Update for Windows Server 2022 (KB5048654)", []), new(other, "5001111", "Intel - Display driver", "driver", null, "Windows Server 2022", null, null, "2026-12-01", 1, false, null, null)]), default);

        var devices = await VulnRemediation.DevicesAsync(ds, "os", "microsoft", "windows_server_2022", default);
        Assert.Equal(4, devices.Count);
        var d1 = devices.Single(d => d.AssetId == srv1);
        Assert.Null(d1.Reason);
        Assert.Equal([cu], d1.Updates.Select(u => u.Id));
        Assert.True(d1.Updates[0].ServerCapable);
        // The CU on SRV-02 is matched by its title rule only when it says "Cumulative Update"; this one does not, so it has none.
        Assert.Contains("offered no update", devices.Single(d => d.AssetId == srv2).Reason);
        Assert.Contains("No Zentriq Agent", devices.Single(d => d.AssetId == noAgent).Reason);
        Assert.Contains("Not scanned", devices.Single(d => d.AssetId == notScanned).Reason);

        // Directly: one patch deployment to SRV-01 with that update; the findings are in progress with the remediation in their history.
        var direct = await VulnRemediation.StartAsync(ds, protector, new RemediationRequest("os", "microsoft", "windows_server_2022", "direct", false, "never", "CHG-1", null),
            "Install the latest cumulative update for windows_server_2022", null, "admin@ci", false, default);
        Assert.Equal("deploying", direct.State);
        Assert.Equal(1, direct.Devices);
        Assert.Equal(3, direct.Skipped);
        Assert.Equal("in_progress", (string)(await Scalar(ds, "SELECT status FROM zentriq.vuln_findings WHERE id = @id", ("id", f1)))!);
        Assert.Equal("open", (string)(await Scalar(ds, "SELECT status FROM zentriq.vuln_findings WHERE id = @id", ("id", f2)))!);   // not sent: SRV-02 has no fixing update
        Assert.Contains(VulnRemediation.Number(direct.Number), (string)(await Scalar(ds, "SELECT text FROM zentriq.vuln_finding_events WHERE finding_id = @id ORDER BY id DESC LIMIT 1", ("id", f1)))!);
        var job = (Guid)(await Scalar(ds, "SELECT patch_job_id FROM zentriq.vuln_remediations WHERE id = @id", ("id", direct.Id)))!;
        Assert.Equal("direct", (string)(await Scalar(ds, "SELECT source FROM zentriq.patch_jobs WHERE id = @id", ("id", job)))!);
        var arg = (string)(await Scalar(ds, "SELECT x.argument FROM zentriq.patch_job_devices d JOIN zentriq.asset_actions x ON x.id = d.action_id WHERE d.job_id = @j AND d.asset_id = @a", ("j", job), ("a", srv1)))!;
        Assert.Contains(cu, arg);
        // The agent answers: the remediation is done.
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now() WHERE id IN (SELECT action_id FROM zentriq.patch_job_devices WHERE job_id = @j)", ("j", job));
        Assert.Equal(1, await VulnRemediation.AdvanceAllAsync(ds, protector, default));
        Assert.Equal("done", (string)(await Scalar(ds, "SELECT state FROM zentriq.vuln_remediations WHERE id = @id", ("id", direct.Id)))!);

        // Only through the remediation server: direct is refused, here and for patch deployments; policies take the server.
        await VulnRemediation.SaveRouteAsync(ds, new RemediationRoute { DefaultRoute = "direct", ServerOnly = true }, default);
        Assert.Equal("server", (await VulnRemediation.RouteAsync(ds, default)).DefaultRoute);
        var refused = await Assert.ThrowsAsync<RemediationException>(() => VulnRemediation.StartAsync(ds, protector,
            new RemediationRequest("os", "microsoft", "windows_server_2022", "direct", false, null, null, null), "x", null, "admin@ci", false, default));
        Assert.Contains("remediation server only", refused.Message);
        var pj = await Assert.ThrowsAsync<InvalidOperationException>(() => PatchStore.CreateJobAsync(ds,
            new PatchJobRequest("x", [cu], false, null, "never", new TargetSpec([srv1], null, null, false), "windows", null, null, "direct"), null, default, protector));
        Assert.Contains("remediation server only", pj.Message);
        // No remediation server yet: nothing can be sent through it.
        var none = await Assert.ThrowsAsync<RemediationException>(() => VulnRemediation.StartAsync(ds, protector,
            new RemediationRequest("os", "microsoft", "windows_server_2022", null, false, null, null, [srv1]), "x", null, "admin@ci", false, default));
        Assert.Contains("No Windows remediation server", none.Message);
        // Urgent needs the permission to approve updates.
        await Assert.ThrowsAsync<RemediationException>(() => VulnRemediation.StartAsync(ds, protector,
            new RemediationRequest("os", "microsoft", "windows_server_2022", "server", true, null, null, [srv1]), "x", null, "admin@ci", false, default));

        // With a remediation server: the update is queued there and the remediation waits until it is approved.
        var stage = await Device(ds, "PATCHSTAGE");
        await StagingStore.SaveServerAsync(ds, protector, new StagingStore.ServerBody(stage, "patchstage.corp.example", 8445, null, 60, "defender", null, null, null, null, null), null, default);
        await Scalar(ds, "UPDATE zentriq.patch_staging_servers SET state = 'ready', pin = @p WHERE asset_id = @a", ("p", new string('A', 44)), ("a", stage));
        var viaServer = await VulnRemediation.StartAsync(ds, protector, new RemediationRequest("os", "microsoft", "windows_server_2022", null, true, null, null, [srv1]),
            "Install the latest cumulative update", null, "admin@ci", true, default);
        Assert.Equal("waiting", viaServer.State);
        Assert.Equal("queued", (string)(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", cu)))!);
        // Downloaded, verified and scanned: urgent approves it at once (fast-track) and the deployment goes through the server.
        await Scalar(ds, """
            UPDATE zentriq.patch_stage SET state = 'ready', stored_at = now(), av_result = 'Microsoft Defender: no threats',
                   files = jsonb_build_array(jsonb_build_object('name', 'windows10.0-kb5048654-x64.msu', 'sha256', @sha, 'size', 100, 'signer', 'Microsoft Corporation', 'source', 'catalog'))
             WHERE patch_id = @id
            """, ("sha", new string('b', 64)), ("id", cu));
        await VulnRemediation.AdvanceAllAsync(ds, protector, default);
        Assert.Equal("approved", (string)(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", cu)))!);
        Assert.Equal("deploying", (string)(await Scalar(ds, "SELECT state FROM zentriq.vuln_remediations WHERE id = @id", ("id", viaServer.Id)))!);
        var job2 = (Guid)(await Scalar(ds, "SELECT patch_job_id FROM zentriq.vuln_remediations WHERE id = @id", ("id", viaServer.Id)))!;
        Assert.Equal("staging", (string)(await Scalar(ds, "SELECT source FROM zentriq.patch_jobs WHERE id = @id", ("id", job2)))!);
        var arg2 = (string)(await Scalar(ds, "SELECT x.argument FROM zentriq.patch_job_devices d JOIN zentriq.asset_actions x ON x.id = d.action_id WHERE d.job_id = @j", ("j", job2)))!;
        Assert.Contains("patchstage.corp.example", arg2);

        // The list shows both; a running one can be cancelled (the devices that have not started are stopped).
        var list = await VulnRemediation.ListAsync(ds, null, default);
        Assert.Equal(2, list.Count);
        Assert.True(await VulnRemediation.CancelAsync(ds, viaServer.Id, "admin@ci", default));
        Assert.Equal("expired", (string)(await Scalar(ds, "SELECT x.status FROM zentriq.patch_job_devices d JOIN zentriq.asset_actions x ON x.id = d.action_id WHERE d.job_id = @j", ("j", job2)))!);
        await Assert.ThrowsAsync<RemediationException>(() => VulnRemediation.CancelAsync(ds, viaServer.Id, "admin@ci", default));
    }

    [DbFact]
    public async Task Each_user_keeps_their_own_executive_layout_and_new_figures_appear()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var me = (Guid)(await Scalar(ds, "INSERT INTO zentriq.users (email, display_name, password_hash) VALUES ('ci-layout@example.test', 'CI', 'x') RETURNING id"))!;
        Assert.Null(await ExecutiveLayouts.GetAsync(ds, me, default));
        Assert.Null(ExecLayout.Validate(new ExecLayout(false, 3, [new("critical_vulns", true, "bar")], ["critical_vulns"]), out var mine));
        await ExecutiveLayouts.SaveAsync(ds, me, mine with { Seen = ["critical_vulns", "agent_coverage"] }, default);
        var back = await ExecutiveLayouts.GetAsync(ds, me, default);
        Assert.NotNull(back);
        Assert.Equal(3, back!.Months);
        Assert.False(back.GroupByArea);
        Assert.Equal("critical_vulns", back.Items[0].Key);
        // agent_coverage was seen and hidden: stays hidden; figures the user has not seen yet are added at the end.
        Assert.DoesNotContain(back.Items, i => i.Key == "agent_coverage");
        Assert.Contains(back.Items, i => i.Key == "patch_compliance");
        await ExecutiveLayouts.ResetAsync(ds, me, default);
        Assert.Null(await ExecutiveLayouts.GetAsync(ds, me, default));
    }
}
