using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Patches;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Inventory;

namespace Zentriq.Tests;

/// <summary>Build 158: patch staging for Linux — what apt and dnf say about the files of an upgrade, the checks the
/// devices make before installing a stored file, the Linux staging server next to the Windows one, and the pipeline from
/// the devices' scans to production.</summary>
public sealed class Release158Tests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    private static readonly string H1 = new('1', 64), H2 = new('2', 64), H3 = new('3', 64);

    // ---- shared helpers -----------------------------------------------------------------------------------------------

    [Fact]
    public void Apt_print_uris_and_dnf_locations_name_the_files_of_an_upgrade()
    {
        var apt = $"""
            'http://archive.ubuntu.com/ubuntu/pool/main/o/openssl/libssl3_3.0.2-0ubuntu1.15_amd64.deb' libssl3_3.0.2-0ubuntu1.15_amd64.deb 1905736 SHA256:{H1.ToUpperInvariant()}
            'http://archive.ubuntu.com/ubuntu/pool/main/o/openssl/openssl_3.0.2-0ubuntu1.15_amd64.deb' openssl_3.0.2-0ubuntu1.15_amd64.deb 1186022 SHA512:{new string('f', 128)}
            'http://archive.ubuntu.com/ubuntu/pool/main/t/tzdata/tzdata_2024a-0ubuntu0.22.04_all.deb' tzdata_2024a-0ubuntu0.22.04_all.deb 349000 MD5Sum:0123456789abcdef0123456789abcdef
            'ftp://mirror.example/pool/x_1_amd64.deb' x_1_amd64.deb 10 SHA256:{H2}
            'http://archive.ubuntu.com/ubuntu/pool/main/s/sudo/sudo_1.9.9-1ubuntu2.4_amd64.deb' sudo_1%3a1.9.9-1ubuntu2.4_amd64.deb 820000 SHA256:{H3}
            """;
        var files = LinuxStaging.ParseAptPrintUris(apt);
        Assert.Equal(3, files.Count);                                    // MD5-only and ftp are left out
        Assert.Equal("sha256:" + H1, files[0].Hash);
        Assert.Equal(1905736, files[0].Size);
        Assert.StartsWith("sha512:", files[1].Hash);
        Assert.Equal("sudo_1%3a1.9.9-1ubuntu2.4_amd64.deb", files[2].Name);
        Assert.Equal(("sudo", "1:1.9.9-1ubuntu2.4"), LinuxStaging.DebNameVersion(files[2].Name));
        Assert.Equal("amd64", LinuxStaging.ArchOf(files[0].Name));

        // An unsigned ([trusted=yes]) repository: apt prints no checksum, so it comes from the apt index (or the line is left out).
        var flat = "'http://127.0.0.1:8099/zq-ci-staged_1.1_all.deb' zq-ci-staged_1.1_all.deb 552\n'http://127.0.0.1:8099/other_2_all.deb' other_2_all.deb 10";
        Assert.Empty(LinuxStaging.ParseAptPrintUris(flat));
        var filled = LinuxStaging.ParseAptPrintUris(flat, n => n == "zq-ci-staged_1.1_all.deb" ? "SHA256:" + H2 : null);
        Assert.Equal("zq-ci-staged_1.1_all.deb", Assert.Single(filled).Name);
        Assert.Equal("sha256:" + H2, filled[0].Hash);
        Assert.Equal(552, filled[0].Size);

        var rpm = LinuxStaging.ParseRpmLocations("""
            https://dl.rockylinux.org/pub/rocky/9/BaseOS/x86_64/os/Packages/o/openssl-3.0.7-27.el9.x86_64.rpm
            http://mirror.example/Packages/o/openssl-libs-3.0.7-27.el9.x86_64.rpm
            Last metadata expiration check: 0:01:02 ago
            file:///mnt/repo/x.rpm
            """);
        Assert.Equal(new[] { "openssl-3.0.7-27.el9.x86_64.rpm", "openssl-libs-3.0.7-27.el9.x86_64.rpm" }, rpm.Select(f => f.Name));
        Assert.Null(rpm[0].Hash);
        Assert.Equal("x86_64", LinuxStaging.ArchOf(rpm[0].Name));
        Assert.Equal("noarch", LinuxStaging.ArchOf("python3-six-1.15.0-9.el9.noarch.rpm"));

        Assert.True(LinuxStaging.Fits("libssl3_3.0.2_amd64.deb", "deb", ["amd64"]));
        Assert.True(LinuxStaging.Fits("tzdata_2024a_all.deb", "deb", ["arm64"]));
        Assert.False(LinuxStaging.Fits("libssl3_3.0.2_arm64.deb", "deb", ["amd64"]));
        Assert.False(LinuxStaging.Fits("openssl-3.0.7-27.el9.x86_64.rpm", "deb", ["amd64"]));
        Assert.Contains("i686", LinuxStaging.Arches("rpm", "x86_64"));
        Assert.Equal(new[] { "amd64", "i386" }, LinuxStaging.Arches("deb", "amd64", new[] { "i386", "amd64" }));
        Assert.False(LinuxStaging.IsPackageUrl("http://user:pw@mirror.example/a.deb"));
        Assert.False(LinuxStaging.IsPackageUrl("https://mirror.example/a.tar.gz"));
        Assert.Null(LinuxStaging.NormalizeHash("SHA1:" + new string('a', 40)));
        Assert.Equal("libfoo_1.0+dfsg~1_amd64.deb", LinuxStaging.SafeName("../libfoo_1.0+dfsg~1_amd64.deb"));
    }

    [Fact]
    public void Device_side_checks_and_antivirus_output_are_understood()
    {
        Assert.Equal(H1, LinuxStaging.AptCacheSha256($"Package: libssl3\nVersion: 3.0.2-0ubuntu1.15\nSHA256: {H1}\nSHA512: {new string('f', 128)}\n\nPackage: libssl3\nSHA256: {H2}\n"));
        Assert.Null(LinuxStaging.AptCacheSha256("Package: libssl3\nVersion: 1\n\nSHA256: " + H1));   // not in the first stanza
        Assert.True(LinuxStaging.RpmSignatureOk("/tmp/openssl-3.0.7-27.el9.x86_64.rpm: digests signatures OK"));
        Assert.True(LinuxStaging.RpmSignatureOk("/tmp/a.rpm: rsa sha1 (md5) pgp md5 OK"));
        Assert.False(LinuxStaging.RpmSignatureOk("/tmp/a.rpm: digests SIGNATURES NOT OK"));
        Assert.False(LinuxStaging.RpmSignatureOk("/tmp/a.rpm: digests signatures OK (MISSING KEYS: RSA#350d275d)"));
        Assert.False(LinuxStaging.RpmSignatureOk("/tmp/a.rpm: digests OK"));                       // not signed
        Assert.Equal(0, LinuxStaging.MdatpThreatCount("Scan has finished\n\t1 file(s) scanned\n\t0 threat(s) detected"));
        Assert.Equal(2, LinuxStaging.MdatpThreatCount("2 threat(s) detected"));
        Assert.Null(LinuxStaging.MdatpThreatCount("Daemon is not running"));
        Assert.Equal("Eicar-Test-Signature", LinuxStaging.ClamAvFinding("/srv/zq/incoming/x-eicar.deb: Eicar-Test-Signature FOUND"));
        Assert.Null(LinuxStaging.ClamAvFinding("/srv/zq/incoming/x.deb: OK"));
    }

    [Fact]
    public void Linux_staging_server_settings_are_checked()
    {
        var a = Guid.NewGuid();
        StagingStore.ServerBody L(string? store = null, string? mode = null, string? cmd = null, string? args = null, string? folder = null) =>
            new(a, null, null, store, null, mode, cmd, args, "0", folder, null, "linux");
        Assert.Null(StagingStore.Validate(L("/srv/zentriq-patches", "clamav")));
        Assert.Null(StagingStore.Validate(L(null, "defender")));
        Assert.Equal("storePath", StagingStore.Validate(L(@"D:\ZentriqPatches"))!.Value.Field);
        Assert.Equal("storePath", StagingStore.Validate(L("relative/path"))!.Value.Field);
        Assert.Equal("avMode", StagingStore.Validate(new StagingStore.ServerBody(a, null, null, null, null, "clamav", null, null, null, null, null))!.Value.Field);   // ClamAV: Linux only
        Assert.Null(StagingStore.Validate(L(null, "command", "/opt/av/bin/scan", "--file {file}")));
        Assert.Equal("avCommand", StagingStore.Validate(L(null, "command", @"C:\AV\scan.exe"))!.Value.Field);
        Assert.Equal("avArguments", StagingStore.Validate(L(null, "command", "/opt/av/bin/scan", "{file}; rm -rf /"))!.Value.Field);
        Assert.Equal("avArguments", StagingStore.Validate(L(null, "command", "/opt/av/bin/scan", "$(id) {file}"))!.Value.Field);
        Assert.Null(StagingStore.Validate(L(null, "folder", folder: "/srv/avscan")));
        Assert.Equal("platform", StagingStore.Validate(new StagingStore.ServerBody(a, null, null, null, null, null, null, null, null, null, null, "macos"))!.Value.Field);
        Assert.Null(StagingStore.Validate(new StagingSettings { LinuxServices = ["nginx.service", "getty@tty1.service", " sshd "] }));
        Assert.Equal("linuxServices", StagingStore.Validate(new StagingSettings { LinuxServices = ["nginx;reboot"] }));
        Assert.Equal("linuxDefaultSource", StagingStore.Validate(new StagingSettings { LinuxDefaultSource = "internet" }));
        var kept = PatchStore.LinuxDownloads([
            new LinuxPackageFile { Url = "http://archive.ubuntu.com/a/libssl3_3_amd64.deb", Name = "libssl3_3_amd64.deb", Hash = "SHA256:" + H1, Size = 10 },
            new LinuxPackageFile { Url = "http://archive.ubuntu.com/a/nohash_1_amd64.deb", Name = "nohash_1_amd64.deb" },            // .deb without a checksum
            new LinuxPackageFile { Url = "https://dl.rockylinux.org/x/openssl-3.0.7-27.el9.x86_64.rpm", Name = "" },                // rpm: signed itself
            new LinuxPackageFile { Url = "file:///tmp/evil.deb", Name = "evil.deb", Hash = "sha256:" + H2 },
        ]);
        Assert.Equal(new[] { "libssl3_3_amd64.deb", "openssl-3.0.7-27.el9.x86_64.rpm" }, kept.Select(f => f.Name));
        Assert.Equal("sha256:" + H1, kept[0].Hash);
    }

    // ---- the pipeline (PostgreSQL) ------------------------------------------------------------------------------------

    private static async Task<object?> Scalar(NpgsqlDataSource ds, string sql, params (string, object)[] ps)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<Guid> Device(NpgsqlDataSource ds, string name, string family, params string[] caps)
    {
        var asset = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family) VALUES (@h, 'endpoint', 'active', @f) RETURNING id", ("h", name), ("f", family)))!;
        await using var cmd = ds.CreateCommand("INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, capabilities, platform, last_checkin_at) VALUES (@a, '1.1.1.158', 'active', @c, @p, now())");
        cmd.Parameters.AddWithValue("a", asset);
        cmd.Parameters.AddWithValue("c", caps);
        cmd.Parameters.AddWithValue("p", family == "linux" ? "linux-x64" : "windows-x64");
        await cmd.ExecuteNonQueryAsync();
        return asset;
    }

    private static ScanUpdate Pkg(string package, string version, string cls, params LinuxPackageFile[] files) =>
        new(null, null, $"{package} {version}", cls, null, "jammy-security", package, version, null, null, false, null, null, null, [.. files]);

    private static LinuxPackageFile Deb(string name, string hash, string arch = "amd64") =>
        new() { Url = $"http://archive.ubuntu.com/ubuntu/pool/main/o/openssl/{name}_3.0.2-0ubuntu1.15_{arch}.deb", Name = $"{name}_3.0.2-0ubuntu1.15_{arch}.deb", Size = 1_000_000, Hash = "SHA256:" + hash };

    private static string State(object? s) => (string)s!;

    [DbFact]
    public async Task Linux_packages_go_through_their_own_staging_server_and_test_machines_before_production()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var keys = new AppSecrets { CredentialKey = SecretStore.NewKey() };
        var protector = new CredentialProtector(() => keys);
        string[] all = [PatchStore.Capability, StagingStore.Capability];
        var winStage = await Device(ds, "PATCHSTAGE-WIN", "windows", all);
        var linStage = await Device(ds, "patchstage-lnx", "linux", all);
        var linTest = await Device(ds, "test-jammy", "linux", all);
        var winTest = await Device(ds, "TEST-2022", "windows", all);
        var prod = await Device(ds, "web-01", "linux", all);
        var suse = await Device(ds, "sles-01", "linux", PatchStore.Capability);    // zypper / older agent: cannot install from staging
        const string id = "linux:openssl:3.0.2-0ubuntu1.15", none = "linux:zypper-only:1.0-1";

        // Scans with the files apt named: kept per package (other devices add their architectures), bad entries left out.
        await PatchStore.IngestAsync(ds, linTest, "linux", new ScanReport(true, null, "apt", false,
            [Pkg("openssl", "3.0.2-0ubuntu1.15", "security", Deb("openssl", H1), Deb("libssl3", H2), new LinuxPackageFile { Url = "ftp://x/y.deb", Hash = "sha256:" + H3 })]), default);
        await PatchStore.IngestAsync(ds, prod, "linux", new ScanReport(true, null, "apt", false,
            [Pkg("openssl", "3.0.2-0ubuntu1.15", "security", Deb("openssl", H1), Deb("openssl", H3, "arm64")), Pkg("zypper-only", "1.0-1", "security")]), default);
        await PatchStore.IngestAsync(ds, suse, "linux", new ScanReport(true, null, "zypper", false, [Pkg("openssl", "3.0.2-0ubuntu1.15", "security")]), default);
        Assert.Equal(3, Convert.ToInt32(await Scalar(ds, "SELECT jsonb_array_length(linux_files) FROM zentriq.patches WHERE id = @id", ("id", id))));

        // A Windows staging server alone does not take Linux packages.
        await StagingStore.SaveSettingsAsync(ds, new StagingSettings { TestAssetIds = [linTest, winTest], SoakDays = 0, LinuxServices = ["ssh.service"] }, default);
        await StagingStore.SaveServerAsync(ds, protector, new StagingStore.ServerBody(winStage, null, null, null, null, "defender", null, null, null, null, null), null, default);
        Assert.Equal(0, (await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default))!.Queued);
        Assert.Equal(0, await StagingStore.QueueAsync(ds, [id], null, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PatchStore.CreateJobAsync(ds,
            new PatchJobRequest("x", [id], false, null, "never", new TargetSpec([prod], null, null, false), "linux", null, null, "staging"), null, default, protector));

        // The Linux staging server is a second one, next to the Windows one.
        await StagingStore.SaveServerAsync(ds, protector, new StagingStore.ServerBody(linStage, "patchstage-lnx.corp.example", null, "/srv/zentriq-patches", null, "clamav", null, null, null, null, null, "linux"), null, default);
        Assert.Equal(2L, await Scalar(ds, "SELECT count(*) FROM zentriq.patch_staging_servers"));
        Assert.Equal("linux", await StagingStore.PlatformOfAsync(ds, linStage, default));
        Assert.True(await StagingStore.HasServerAsync(ds, "linux", default));
        var cfg = JsonSerializer.SerializeToElement(await StagingStore.ConfigForAgentAsync(ds, protector, linStage, default));
        Assert.Equal("linux", cfg.GetProperty("platform").GetString());
        Assert.Equal("clamav", cfg.GetProperty("avMode").GetString());
        var key = Convert.FromBase64String(cfg.GetProperty("ticketKey").GetString()!);
        Assert.True(await StagingStore.StatusAsync(ds, linStage, new("ready", "Ready.", "pin-of-the-linux-staging-certificate-0123=", "patchstage-lnx.corp.example", "ClamAV 1.0.7", 300_000_000_000, 0, 0), default));
        Assert.Equal("https://patchstage-lnx.corp.example:8445", (await StagingStore.DeliveryAsync(ds, protector, "linux", default))!.Url);
        Assert.Null(await StagingStore.DeliveryAsync(ds, protector, "windows", default));                       // the Windows one has not reported yet
        Assert.NotNull(JsonSerializer.SerializeToElement(await StagingStore.ServerAsync(ds, "linux", default)).GetProperty("pin").GetString());

        // Queued automatically; the Windows staging server gets no Linux work, the Linux one gets the files the devices named.
        var r1 = await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal(2, r1!.Queued);
        Assert.Equal(0, JsonSerializer.SerializeToElement(await StagingStore.WorkAsync(ds, winStage, default)).GetProperty("items").GetArrayLength());
        var work = JsonSerializer.SerializeToElement(await StagingStore.WorkAsync(ds, linStage, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));   // as the API sends it
        var item = Assert.Single(work.GetProperty("items").EnumerateArray());
        Assert.Equal(id, item.GetProperty("patchId").GetString());
        Assert.Equal("openssl", item.GetProperty("package").GetString());
        Assert.Equal(3, item.GetProperty("files").GetArrayLength());
        Assert.StartsWith("sha256:", item.GetProperty("files")[0].GetProperty("hash").GetString());
        // A package no device reported files for waits for a scan (the devices that miss it are asked to scan) ...
        Assert.Equal("queued", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", none))));
        Assert.Equal(StagingStore.WaitingForScan, State(await Scalar(ds, "SELECT message FROM zentriq.patch_stage WHERE patch_id = @id", ("id", none))));
        // ... and fails with the reason after a day without one.
        await Scalar(ds, "UPDATE zentriq.patch_stage SET queued_at = now() - interval '25 hours' WHERE patch_id = @id", ("id", none));
        Assert.Equal(0, JsonSerializer.SerializeToElement(await StagingStore.WorkAsync(ds, linStage, default)).GetProperty("items").GetArrayLength());
        Assert.Equal("failed", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", none))));
        Assert.Contains("zypper", State(await Scalar(ds, "SELECT message FROM zentriq.patch_stage WHERE patch_id = @id", ("id", none))));

        // The Windows staging server cannot report Linux packages; the Linux one stores them.
        var stored = new List<StagingStore.StagedFile>
        {
            new("openssl_3.0.2-0ubuntu1.15_amd64.deb", H1, 1_000_000, "Repository index checksum (SHA256) matches", "http://archive.ubuntu.com/…"),
            new("libssl3_3.0.2-0ubuntu1.15_amd64.deb", H2, 2_000_000, "Repository index checksum (SHA256) matches", null),
            new("openssl_3.0.2-0ubuntu1.15_arm64.deb", H3, 1_000_000, "Repository index checksum (SHA256) matches", null),
            new("not-a-package.exe", new string('4', 64), 10, null, null),
        };
        Assert.False((await StagingStore.ReportAsync(ds, winStage, new(id, "ready", null, stored, "clean"), default)).Ok);
        Assert.True((await StagingStore.ReportAsync(ds, linStage, new(id, "ready", null, stored, "ClamAV: no threats"), default)).Ok);
        Assert.Equal(3, Convert.ToInt32(await Scalar(ds, "SELECT jsonb_array_length(files) FROM zentriq.patch_stage WHERE patch_id = @id", ("id", id))));
        Assert.Contains("checksum verified", State(await Scalar(ds, "SELECT message FROM zentriq.patch_stage WHERE patch_id = @id", ("id", id))));

        // Tested on the Linux test machine only, from the Linux staging server, with this device's ticket and the files.
        var r2 = await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal(1, r2!.TestsStarted);
        Assert.Equal(0L, await Scalar(ds, "SELECT count(*) FROM zentriq.asset_actions WHERE asset_id = @a", ("a", winTest)));
        var arg = JsonDocument.Parse((string)(await Scalar(ds, "SELECT argument FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'install'", ("a", linTest)))!).RootElement;
        Assert.Equal("https://patchstage-lnx.corp.example:8445", arg.GetProperty("staging").GetProperty("url").GetString());
        Assert.True(PatchStaging.VerifyTicket(key, arg.GetProperty("staging").GetProperty("ticket").GetString(), DateTimeOffset.UtcNow, out var who));
        Assert.Equal(linTest, who);
        Assert.Equal(3, arg.GetProperty("files").GetProperty(id).GetArrayLength());
        Assert.Equal("openssl", arg.GetProperty("packages")[0].GetString());

        // Installed (no longer listed by the next scan): the Linux health check with the Linux units, then passed.
        await PatchStore.IngestAsync(ds, linTest, "linux", new ScanReport(true, null, "apt", false, [], [new InstallResult(id, true, false, "Upgraded from the staging server.")]), default);
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now()");
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        var health = (string)(await Scalar(ds, "SELECT argument FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'health' AND status = 'queued'", ("a", linTest)))!;
        Assert.Contains("ssh.service", health);
        await StagingStore.SaveHealthAsync(ds, linTest, true, "Healthy: 0 critical journal entries.", JsonSerializer.SerializeToElement(new { platform = "linux", criticalEvents = 0 }), default);
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now()");
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        await StagingStore.RunAsync(ds, protector, DateTimeOffset.UtcNow, default);
        Assert.Equal("passed", State(await Scalar(ds, "SELECT state FROM zentriq.patch_stage WHERE patch_id = @id", ("id", id))));

        // Approved: production installs from the Linux staging server; a device without the capability is skipped.
        Assert.Equal(1, await StagingStore.DecideAsync(ds, [id], "approve", false, null, default));
        var job = await PatchStore.CreateJobAsync(ds, new PatchJobRequest("prod", [id], false, null, "when-needed", new TargetSpec([prod, suse], null, null, false), "linux", null, null, "staging"), null, default, protector);
        Assert.Equal((1, 1), (job.Sent, job.Skipped));
        Assert.Contains("zypper", State(await Scalar(ds, "SELECT skipped FROM zentriq.patch_job_devices WHERE job_id = @j AND asset_id = @a", ("j", job.Id), ("a", suse))));
        var prodArg = JsonDocument.Parse((string)(await Scalar(ds, "SELECT argument FROM zentriq.asset_actions WHERE asset_id = @a AND operation = 'install'", ("a", prod)))!).RootElement;
        Assert.Equal(H1, prodArg.GetProperty("files").GetProperty(id)[0].GetProperty("sha256").GetString());
        Assert.Single(await StagingStore.ListAsync(ds, "approved", null, default, "linux"));
        Assert.Empty(await StagingStore.ListAsync(ds, "approved", null, default, "windows"));
        Assert.Single(await StagingStore.ListAsync(ds, "", "openssl", default));

        // A Linux policy through staging, and removing the Linux staging server leaves the Windows one.
        await Scalar(ds, """
            INSERT INTO zentriq.patch_policies (name, platform, classifications, targets, days, start_time, window_hours, source)
            VALUES ('Staged Linux security', 'linux', '{security}', @t::jsonb, '{0,1,2,3,4,5,6}', '00:00', 24, 'staging')
            """, ("t", new TargetSpec([prod], null, null, false).ToJson()));
        await Scalar(ds, "UPDATE zentriq.asset_actions SET status = 'succeeded', completed_at = now()");
        var ran = await PatchStore.RunDuePoliciesAsync(ds, DateTime.Now, default, protector);
        Assert.Equal("staging", State(await Scalar(ds, "SELECT source FROM zentriq.patch_jobs WHERE id = @j", ("j", Assert.Single(ran).Result.Id))));
        Assert.True(await StagingStore.RemoveServerAsync(ds, "linux", default));
        Assert.Equal("windows", State(await Scalar(ds, "SELECT platform FROM zentriq.patch_staging_servers")));
        Assert.Null(await StagingStore.ServerAsync(ds, "linux", default));
    }
}
