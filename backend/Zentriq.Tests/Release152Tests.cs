using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Patches;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Inventory;

namespace Zentriq.Tests;

/// <summary>Build 152: patch staging — staging server, download tickets, antivirus and DISM helpers, the pipeline from
/// download to test machines, soak period and approval, and deployments that install the stored file.</summary>
public sealed class Release152Tests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    // ---- shared helpers -----------------------------------------------------------------------------------------------

    [Fact]
    public void Download_tickets_are_signed_per_device_and_expire()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var device = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var t = PatchStaging.CreateTicket(key, device, now.AddDays(8));
        Assert.True(PatchStaging.VerifyTicket(key, t, now, out var who));
        Assert.Equal(device, who);
        Assert.False(PatchStaging.VerifyTicket(key, t, now.AddDays(9), out _));                          // expired
        Assert.False(PatchStaging.VerifyTicket(RandomNumberGenerator.GetBytes(32), t, now, out _));       // another key
        var dot = t.IndexOf('.');
        var forged = PatchStaging.CreateTicket(key, Guid.NewGuid(), now.AddDays(8))[..dot] + t[dot..];
        Assert.False(PatchStaging.VerifyTicket(key, forged, now, out _));                                 // payload swapped
        Assert.False(PatchStaging.VerifyTicket(key, null, now, out _));
        Assert.False(PatchStaging.VerifyTicket(key, "not-a-ticket", now, out _));
        Assert.False(PatchStaging.VerifyTicket(key, "abc.%%%", now, out _));
    }

    [Fact]
    public void Catalog_answers_file_names_antivirus_commands_and_dism_codes_are_understood()
    {
        const string html = """
            var downloadInformation = new Array();
            downloadInformation[0] = new Object();
            downloadInformation[0].files[0].url = 'http://catalog.s.download.windowsupdate.com/c/msdownload/update/software/secu/2024/10/windows10.0-kb5044281-x64_0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c.msu';
            downloadInformation[0].files[1].url = 'https://evil.example.com/kb.msu';
            downloadInformation[0].files[2].url = 'https://catalog.s.download.windowsupdate.com/d/readme.txt';
            downloadInformation[0].files[3].url = 'https://catalog.s.download.windowsupdate.com/c/x/ssu-20348.2700-x64.cab';
            """;
        var urls = PatchStaging.ParseCatalogDownloads(html);
        Assert.Equal(2, urls.Count);
        Assert.StartsWith("https://catalog.s.download.windowsupdate.com/", urls[0]);   // upgraded to https
        Assert.EndsWith(".cab", urls[1]);
        Assert.Contains("updateIDs=", PatchStaging.CatalogDownloadForm("AAAAAAAA-0000-0000-0000-000000000001"));
        Assert.Contains("aaaaaaaa-0000-0000-0000-000000000001", Uri.UnescapeDataString(PatchStaging.CatalogDownloadForm("AAAAAAAA-0000-0000-0000-000000000001")));
        Assert.Equal("0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c", PatchStaging.Sha1FromFileName("windows10.0-kb5044281-x64_0F1E2D3C4B5A69788796A5B4C3D2E1F00F1E2D3C.msu"));
        Assert.Null(PatchStaging.Sha1FromFileName("ssu-20348.2700-x64.cab"));
        Assert.Equal("windows10.0-kb5044281-x64.msu", PatchStaging.SafeFileName("https://h/a/windows10.0-kb5044281-x64.msu?x=1"));
        Assert.Equal("evil.msu", PatchStaging.SafeFileName("https://h/..%5C..%5Cevil.msu"));
        Assert.True(PatchStaging.IsMicrosoftDownloadHost(new Uri("https://download.windowsupdate.com/x.cab")));
        Assert.False(PatchStaging.IsMicrosoftDownloadHost(new Uri("https://windowsupdate.com.evil.example/x.cab")));
        Assert.Equal("aaaaaaaa-0000-0000-0000-000000000001", PatchStaging.UpdateGuid(" AAAAAAAA-0000-0000-0000-000000000001 "));
        Assert.Null(PatchStaging.UpdateGuid("winget:Google.Chrome:1"));

        Assert.Equal("/scan \"C:\\s\\a.msu\" /quiet", PatchStaging.ExpandArguments("/scan {FILE} /quiet", @"C:\s\a.msu"));
        Assert.Equal("--x \"C:\\a.msu\"", PatchStaging.ExpandArguments("--x", @"C:\a.msu"));
        Assert.Equal(new HashSet<int> { 0, 1 }, PatchStaging.ParseExitCodes("0, 1"));
        Assert.Equal(new HashSet<int> { 0 }, PatchStaging.ParseExitCodes("abc"));

        Assert.Equal((true, false), (PatchStaging.DismOutcome(0).Ok, PatchStaging.DismOutcome(0).Reboot));
        Assert.Equal((true, true), (PatchStaging.DismOutcome(3010).Ok, PatchStaging.DismOutcome(3010).Reboot));
        var na = PatchStaging.DismOutcome(unchecked((int)0x800F081E));
        Assert.True(na.NotApplicable && !na.Ok);
        Assert.Contains("0x800F0823", PatchStaging.DismOutcome(unchecked((int)0x800F0823)).Message);
        Assert.Contains("0x80004005", PatchStaging.DismOutcome(unchecked((int)0x80004005)).Message);

        // Addresses a device's Windows Update Agent reported: Microsoft hosts, .msu / .cab only.
        Assert.Equal(new[] { "http://download.windowsupdate.com/d/a.cab" }, PatchStore.DownloadUrls(["http://download.windowsupdate.com/d/a.cab", "https://example.com/b.msu", "http://download.windowsupdate.com/d/c.psf", "ftp://x"]));
    }

    [Fact]
    public void Staging_server_and_settings_are_validated()
    {
        var a = Guid.NewGuid();
        Assert.Null(StagingStore.Validate(new StagingStore.ServerBody(a, "patchstage.corp.example", 8445, @"D:\ZentriqPatches", 90, "defender", null, null, null, null, null)));
        Assert.Equal("assetId", StagingStore.Validate(new StagingStore.ServerBody(Guid.Empty, null, null, null, null, null, null, null, null, null, null))!.Value.Field);
        Assert.Equal("address", StagingStore.Validate(new StagingStore.ServerBody(a, "bad host; rm", null, null, null, null, null, null, null, null, null))!.Value.Field);
        Assert.Equal("port", StagingStore.Validate(new StagingStore.ServerBody(a, null, 8444, null, null, null, null, null, null, null, null))!.Value.Field);
        Assert.Equal("storePath", StagingStore.Validate(new StagingStore.ServerBody(a, null, null, @"\\server\share", null, null, null, null, null, null, null))!.Value.Field);
        Assert.Equal("avCommand", StagingStore.Validate(new StagingStore.ServerBody(a, null, null, null, null, "command", "scan", null, "0", null, null))!.Value.Field);
        Assert.Equal("avArguments", StagingStore.Validate(new StagingStore.ServerBody(a, null, null, null, null, "command", @"C:\AV\scan.exe", "{file} & calc", "0", null, null))!.Value.Field);
        Assert.Equal("avCleanCodes", StagingStore.Validate(new StagingStore.ServerBody(a, null, null, null, null, "command", @"C:\AV\scan.exe", "{file}", "zero", null, null))!.Value.Field);
        Assert.Null(StagingStore.Validate(new StagingStore.ServerBody(a, null, null, null, null, "command", @"C:\Program Files\AV\scan.exe", "/scan {file}", "0,1", null, null)));
        Assert.Equal("avFolder", StagingStore.Validate(new StagingStore.ServerBody(a, null, null, null, null, "folder", null, null, null, null, 60))!.Value.Field);

        Assert.Null(StagingStore.Validate(new StagingSettings { Services = [" Spooler ", "spooler", "W3SVC"] }));
        Assert.Equal("classifications", StagingStore.Validate(new StagingSettings { Classifications = ["definition"] }));
        Assert.Equal("soakDays", StagingStore.Validate(new StagingSettings { SoakDays = 61 }));
        Assert.Equal("services", StagingStore.Validate(new StagingSettings { Services = ["a;b|c"] }));
        Assert.Equal("defaultSource", StagingStore.Validate(new StagingSettings { DefaultSource = "internet" }));
    }

    // ---- the pipeline (PostgreSQL) ------------------------------------------------------------------------------------

    private static async Task<object?> Scalar(NpgsqlDataSource ds, string sql, params (string, object)[] ps)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<Guid> Device(NpgsqlDataSource ds, string name, params string[] caps)
    {
        var asset = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family) VALUES (@h, 'endpoint', 'active', 'windows') RETURNING id", ("h", name)))!;
        await using var cmd = ds.CreateCommand("INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, capabilities, platform, last_checkin_at) VALUES (@a, '1.1.1.152', 'active', @c, 'windows-x64', now())");
        cmd.Parameters.AddWithValue("a", asset);
        cmd.Parameters.AddWithValue("c", caps);
        await cmd.ExecuteNonQueryAsync();
        return asset;
    }

    private static ScanUpdate Win(string id, string kb, string cls, string[]? files = null) =>
        new(id, kb, $"Update for Windows Server 2022 (KB{kb})", cls, cls == "security" ? "Critical" : null, "Windows Server 2022", null, null, "2026-11-10", 50_000_000, true, null, null, files);

    private static string State(object? s) => (string)s!;

    [DbFact]
    public async Task Updates_go_through_download_scan_test_soak_and_approval_before_production_installs_the_stored_file()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var keys = new AppSecrets { CredentialKey = SecretStore.NewKey() };
        var protector = new CredentialProtector(() => keys);
        string[] all = [PatchStore.Capability, StagingStore.Capability];
        var stage = await Device(ds, "PATCHSTAGE", all);
        var test = await Device(ds, "TEST-2022", all);
        var prod = await Device(ds, "PROD-01", all);
        var old = await Device(ds, "PROD-OLD", PatchStore.Capability);           // agent before build 152
        const string sec = "bbbbbbbb-0000-0000-0000-000000000001", def = "bbbbbbbb-0000-0000-0000-000000000002", bad = "bbbbbbbb-0000-0000-0000-000000000003";
        var sha = new string('a', 64);

        foreach (var d in new[] { test, prod, old })
            await PatchStore.IngestAsync(ds, d, "windows", new ScanReport(true, null, "Windows Update", false,
                [Win(sec, "5048654", "security", ["http://download.windowsupdate.com/c/msdownload/kb5048654.msu", "https://evil.example/x.msu"]), Win(def, "2267602", "definition")]), default);
        Assert.Equal(new[] { "http://download.windowsupdate.com/c/msdownload/kb5048654.msu" }, (string[])(await Scalar(ds, "SELECT download_urls FROM zentriq.patches WHERE id = @id", ("id", sec)))!);

        // Nothing happens until a staging server exists; deployments through it are refused.
        Assert.Null(await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PatchStore.CreateJobAsync(ds,
            new PatchJobRequest("x", [sec], false, null, "never", new TargetSpec([prod], null, null, false), "windows", null, null, "staging"), null, default, protector));

        await StagingStore.SaveSettingsAsync(ds, new StagingSettings { TestAssetIds = [test], SoakDays = 2, Services = ["Spooler"] }, default);
        await StagingStore.SaveServerAsync(ds, protector, new StagingStore.ServerBody(stage, "patchstage.corp.example", 8445, @"D:\ZentriqPatches", 60, "defender", null, null, null, null, null), null, default);
        Assert.Equal(1L, await StagingStore.RevisionAsync(ds, stage, default));
        Assert.Null(await StagingStore.RevisionAsync(ds, prod, default));
        var cfg = JsonSerializer.SerializeToElement(await StagingStore.ConfigForAgentAsync(ds, protector, stage, default));
        var key = Convert.FromBase64String(cfg.GetProperty("ticketKey").GetString()!);
        Assert.Equal(32, key.Length);
        Assert.Null(await StagingStore.ConfigForAgentAsync(ds, protector, prod, default));
        Assert.Null(await StagingStore.DeliveryAsync(ds, protector, "windows", default));                    // not ready yet
        Assert.True(await StagingStore.StatusAsync(ds, stage, new("ready", "Ready.", "pin-of-the-staging-certificate-0123456789=", "patchstage.corp.example", "Microsoft Defender 4.18", 500_000_000_000, 0, 0), default));
        var delivery = await StagingStore.DeliveryAsync(ds, protector, "windows", default);
        Assert.Equal("https://patchstage.corp.example:8445", delivery!.Url);

        // The round queues the security update (not the definition update) for the staging server.
        var r1 = await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal(1, r1!.Queued);
        Assert.Null(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", def)));

        // Before approval, a production deployment through staging sends only the definition update (from the device's own source).
        var early = await PatchStore.CreateJobAsync(ds, new PatchJobRequest("early", null, true, new PatchFilter(["security", "definition"], null, false, 0), "never",
            new TargetSpec([prod, old], null, null, false), "windows", null, null, "staging"), null, default, protector);
        Assert.Equal((1, 1), (early.Sent, early.Skipped));
        var earlyArg = (string)(await Scalar(ds, "SELECT argument FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'install'", ("a", prod)))!;
        Assert.Contains(def, earlyArg);
        Assert.DoesNotContain(sec, earlyArg);
        Assert.Contains("build 152", (string)(await Scalar(ds, "SELECT skipped FROM zentriq.patch_job_devices WHERE job_id = @j AND asset_id = @a", ("j", early.Id), ("a", old)))!);
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now()");

        // The staging server takes the work (only the staging server), downloads, scans and stores.
        Assert.Null(await StagingStore.WorkAsync(ds, prod, default));
        var work = JsonSerializer.SerializeToElement(await StagingStore.WorkAsync(ds, stage, default));
        var item = work.GetProperty("items")[0];
        Assert.Equal(sec, item.GetProperty("updateId").GetString());
        Assert.Equal("5048654", item.GetProperty("kb").GetString());
        Assert.Equal("downloading", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", sec))));
        Assert.Equal(0, JsonSerializer.SerializeToElement(await StagingStore.WorkAsync(ds, stage, default)).GetProperty("items").GetArrayLength());   // handed out once
        Assert.False((await StagingStore.ReportAsync(ds, stage, new(sec, "ready", null, [], null), default)).Ok);        // ready needs a file
        Assert.False((await StagingStore.ReportAsync(ds, prod, new(sec, "scanning", null, null, null), default)).Ok);    // only the staging server reports
        Assert.True((await StagingStore.ReportAsync(ds, stage, new(sec, "scanning", "Scanning.", null, null), default)).Ok);
        var file = new StagingStore.StagedFile("windows10.0-kb5048654-x64.msu", sha.ToUpperInvariant(), 52_000_000, "Microsoft Windows (Microsoft Corporation)", "https://catalog.s.download.windowsupdate.com/kb5048654.msu");
        Assert.True((await StagingStore.ReportAsync(ds, stage, new(sec, "ready", null, [file], "Microsoft Defender: no threats"), default)).Ok);
        Assert.Equal("ready", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", sec))));
        Assert.Contains(sha, JsonSerializer.SerializeToElement(await StagingStore.WorkAsync(ds, stage, default)).GetProperty("keep").GetRawText());

        // The next round installs it on the test machine: from the staging server, with a ticket for that device and the file's SHA-256.
        var r2 = await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal(1, r2!.TestsStarted);
        Assert.Equal("testing", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", sec))));
        Assert.Equal("test", State(await Scalar(ds, "SELECT j.purpose FROM zentriq.patch_jobs j JOIN zentriq.patch_stage s ON s.test_job_id = j.id WHERE s.patch_id = @id", ("id", sec))));
        var testArg = JsonDocument.Parse((string)(await Scalar(ds, "SELECT argument FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'install' AND status = 'queued'", ("a", test)))!).RootElement;
        Assert.Equal("https://patchstage.corp.example:8445", testArg.GetProperty("staging").GetProperty("url").GetString());
        Assert.Equal("pin-of-the-staging-certificate-0123456789=", testArg.GetProperty("staging").GetProperty("pin").GetString());
        Assert.True(PatchStaging.VerifyTicket(key, testArg.GetProperty("staging").GetProperty("ticket").GetString(), DateTimeOffset.UtcNow, out var ticketFor));
        Assert.Equal(test, ticketFor);
        Assert.Equal(sha, testArg.GetProperty("files").GetProperty(sec)[0].GetProperty("sha256").GetString());

        // Installed (the device needed a restart; after it, its scan no longer lists the update): a health check is asked for.
        await PatchStore.IngestAsync(ds, test, "windows", new ScanReport(true, null, "Windows Update", true, [Win(def, "2267602", "definition")], [new InstallResult(sec, true, true, "From the staging server: Installed.")]), default);
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal("installing", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage_tests WHERE patch_id = @p AND asset_id = @a", ("p", sec), ("a", test))));
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now() WHERE asset_id = @a", ("a", test));
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal(1L, await Scalar(ds, "SELECT count(*) FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'scan' AND status = 'queued'", ("a", test)));   // scan after the restart
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now() WHERE asset_id = @a", ("a", test));
        await PatchStore.IngestAsync(ds, test, "windows", new ScanReport(true, null, "Windows Update", false, [Win(def, "2267602", "definition")]), default);
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal("installed", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage_tests WHERE patch_id = @p AND asset_id = @a", ("p", sec), ("a", test))));
        var health = (string)(await Scalar(ds, "SELECT argument FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'health' AND status = 'queued'", ("a", test)))!;
        Assert.Contains("Spooler", health);
        Assert.Contains("maxCriticalEvents", health);

        // Healthy: the soak period starts; it ends with another check.
        await StagingStore.SaveHealthAsync(ds, test, true, "Healthy: no crash or unexpected shutdown.", JsonSerializer.SerializeToElement(new { crashes = 0, critical = 0 }), default);
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now() WHERE asset_id = @a", ("a", test));
        var r3 = await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal(1, r3!.Soaking);
        Assert.Equal("soaking", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", sec))));
        Assert.Equal(0, await StagingStore.DecideAsync(ds, [sec], "approve", false, null, default));       // not passed yet
        // The soak period ends (the earlier check was before its end).
        await Scalar(ds, "UPDATE zentriq.patch_stage SET soak_until = now() - interval '1 minute' WHERE patch_id = @id", ("id", sec));
        await Scalar(ds, "UPDATE zentriq.patch_health SET checked_at = now() - interval '1 hour'");
        await Scalar(ds, "UPDATE zentriq.patch_stage_tests SET checked_at = now() - interval '1 hour'");
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal(1L, await Scalar(ds, "SELECT count(*) FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'health' AND status = 'queued'", ("a", test)));
        Assert.Equal("soaking", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", sec))));
        await StagingStore.SaveHealthAsync(ds, test, true, "Healthy.", null, default);
        var r4 = await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal((1, 0), (r4!.Passed, r4.Approved));                                                    // automatic promotion is off
        Assert.Equal("passed", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", sec))));

        // Approved: production installs the stored file from the staging server; the older agent is skipped; direct stays direct.
        Assert.Equal(1, await StagingStore.DecideAsync(ds, [sec], "approve", false, null, default));
        var prodJob = await PatchStore.CreateJobAsync(ds, new PatchJobRequest("prod", [sec], false, null, "when-needed", new TargetSpec([prod, old], null, null, false), "windows", null, null, "staging"), null, default, protector);
        Assert.Equal((1, 1), (prodJob.Sent, prodJob.Skipped));
        var prodArg = JsonDocument.Parse((string)(await Scalar(ds, "SELECT argument FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'install' AND status = 'queued'", ("a", prod)))!).RootElement;
        Assert.Equal(sha, prodArg.GetProperty("files").GetProperty(sec)[0].GetProperty("sha256").GetString());
        Assert.Equal("staging", State(await Scalar(ds, "SELECT source FROM zentriq.patch_jobs WHERE id = @j", ("j", prodJob.Id))));
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now()");
        var direct = await PatchStore.CreateJobAsync(ds, new PatchJobRequest("direct", [sec], false, null, "never", new TargetSpec([old], null, null, false), "windows", null, null), null, default, protector);
        Assert.Equal(1, direct.Sent);
        var directArg = JsonDocument.Parse((string)(await Scalar(ds, "SELECT argument FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'install' AND status = 'queued'", ("a", old)))!).RootElement;
        Assert.Equal(JsonValueKind.Null, directArg.GetProperty("staging").ValueKind);

        // A policy through the staging server creates its deployment with that source.
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now()");
        await Scalar(ds, """
            INSERT INTO zentriq.patch_policies (name, platform, classifications, targets, days, start_time, window_hours, source)
            VALUES ('Staged security', 'windows', '{security}', @t::jsonb, '{0,1,2,3,4,5,6}', '00:00', 24, 'staging')
            """, ("t", new TargetSpec([prod], null, null, false).ToJson()));
        var ran = await PatchStore.RunDuePoliciesAsync(ds, DateTime.Now, default, protector);
        Assert.Single(ran);
        Assert.Equal("staging", State(await Scalar(ds, "SELECT source FROM zentriq.patch_jobs WHERE id = @j", ("j", ran[0].Result.Id))));

        // Blocked by the antivirus: reported for the audit log, retried from the download.
        await PatchStore.IngestAsync(ds, prod, "windows", new ScanReport(true, null, "Windows Update", false, [Win(bad, "5050000", "security"), Win(def, "2267602", "definition")]), default);
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        await StagingStore.WorkAsync(ds, stage, default);
        var blocked = await StagingStore.ReportAsync(ds, stage, new(bad, "blocked", "The antivirus reported kb5050000.msu: Trojan:Win32/Test.", null, "Microsoft Defender: Threat Trojan:Win32/Test"), default);
        Assert.Equal("Update for Windows Server 2022 (KB5050000)", blocked.Blocked);
        Assert.Equal(1, await StagingStore.DecideAsync(ds, [bad], "retry", false, null, default));
        Assert.Equal("queued", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", bad))));

        // It cannot be tested (no test machine misses it): not tested, then approved with fast-track.
        await StagingStore.WorkAsync(ds, stage, default);
        await StagingStore.ReportAsync(ds, stage, new(bad, "ready", null, [file with { Sha256 = new string('b', 64) }], "clean"), default);
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal("untested", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", bad))));
        Assert.Equal(0, await StagingStore.DecideAsync(ds, [bad], "approve", false, null, default));
        Assert.Equal(1, await StagingStore.DecideAsync(ds, [bad], "approve", true, null, default));
        Assert.Equal(true, await Scalar(ds, "SELECT fast_track FROM zentriq.patch_stage WHERE patch_id = @id", ("id", bad)));
        Assert.Equal(1, await StagingStore.DecideAsync(ds, [bad], "reject", false, null, default));
        Assert.Equal(2, (await StagingStore.ListAsync(ds, "", null, default)).Count);
        Assert.Single(await StagingStore.ListAsync(ds, "approved", null, default));
    }

    [DbFact]
    public async Task A_failure_on_a_test_machine_fails_the_test_and_an_unlisted_failed_installation_stays_failed()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var keys = new AppSecrets { CredentialKey = SecretStore.NewKey() };
        var protector = new CredentialProtector(() => keys);
        string[] all = [PatchStore.Capability, StagingStore.Capability];
        var stage = await Device(ds, "PATCHSTAGE", all);
        var test = await Device(ds, "TEST-2016", all);
        const string upd = "cccccccc-0000-0000-0000-000000000001";
        await PatchStore.IngestAsync(ds, test, "windows", new ScanReport(true, null, "Windows Update", false, [Win(upd, "5040000", "updates")]), default);
        await StagingStore.SaveSettingsAsync(ds, new StagingSettings { AutoStage = false, TestAssetIds = [test], SoakDays = 0 }, default);
        await StagingStore.SaveServerAsync(ds, protector, new StagingStore.ServerBody(stage, null, null, null, null, "folder", null, null, null, @"D:\AVScan", 30), null, default);
        await StagingStore.StatusAsync(ds, stage, new("ready", null, "pin-of-the-staging-certificate-0123456789=", "patchstage", null, null, null, null), default);

        Assert.Equal(0, (await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default))!.Queued);   // automatic staging off
        Assert.Equal(1, await StagingStore.QueueAsync(ds, [upd], null, default));
        await StagingStore.WorkAsync(ds, stage, default);
        await StagingStore.ReportAsync(ds, stage, new(upd, "ready", null, [new("kb5040000.msu", new string('c', 64), 1000, "Microsoft", null)], "watched folder: unchanged"), default);
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal("testing", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", upd))));

        // DISM: not applicable; Windows does not list it any more — it stays failed with the reason, and the test fails.
        await PatchStore.IngestAsync(ds, test, "windows", new ScanReport(true, null, "Windows Update", false, [], [new InstallResult(upd, false, false, "Not applicable to this device (0x800F081E).")]), default);
        Assert.Equal("failed", State(await Scalar(ds, "SELECT state FROM zentriq.asset_patches WHERE asset_id = @a AND patch_id = @p", ("a", test), ("p", upd))));
        var r = await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal(1, r!.Failed);
        var msg = (string)(await Scalar(ds, "SELECT message FROM zentriq.patch_stage WHERE patch_id = @id AND state = 'test_failed'", ("id", upd)))!;
        Assert.Contains("TEST-2016", msg);
        Assert.Contains("0x800F081E", msg);

        // Tested again: back to the test machines without downloading again.
        Assert.Equal(1, await StagingStore.DecideAsync(ds, [upd], "retry", false, null, default));
        Assert.Equal("ready", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", upd))));
        Assert.Equal(0L, await Scalar(ds, "SELECT count(*) FROM zentriq.patch_stage_tests WHERE patch_id = @id", ("id", upd)));

        // Health checks on request reach only agents that can run them.
        var plain = await Device(ds, "OLD-AGENT", PatchStore.Capability);
        Assert.Equal(1, await StagingStore.RequestHealthAsync(ds, [test, plain], new StagingSettings(), null, default));
        Assert.Equal(0, await StagingStore.RequestHealthAsync(ds, [test], new StagingSettings(), null, default));   // one at a time
    }
}
