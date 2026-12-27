using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Agents;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Database;
using Zentriq.Inventory;

namespace Zentriq.Tests;

/// <summary>
/// Build 177 (Phase 6): endpoint agent health, inventory synchronisation status, offline buffering and update orders
/// signed by the server's agent CA.
/// </summary>
public sealed class Release177Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    private static AgentHealthInput Ok() => new()
    {
        Status = "active", Online = true, LastCheckin = Now.AddMinutes(-1), LastInventory = Now.AddMinutes(-30), InventoryMinutes = 180, CheckinMinutes = 30,
        CertificateExpires = Now.AddDays(300), ReportAt = Now.AddMinutes(-1),
        Report = new AgentHealthReport { ClockUtc = Now.AddMinutes(-1).UtcDateTime, WorkingSetMb = 60, DataFreeMb = 40_000, LogErrors24h = 0 },
    };

    [Fact]
    public void Healthy_agent_in_sync()
    {
        var r = AgentHealth.Evaluate(Ok(), Now);
        Assert.Equal(("healthy", "synced"), (r.Status, r.Sync));
        Assert.Empty(r.Problems);
        Assert.Empty(r.Warnings);
    }

    [Theory]
    [InlineData(150, "synced", "healthy")]
    [InlineData(250, "due", "warning")]
    [InlineData(400, "stale", "unhealthy")]
    public void Sync_follows_the_inventory_interval(int minutesAgo, string sync, string status)
    {
        var a = Ok();
        a.LastInventory = Now.AddMinutes(-minutesAgo);
        var r = AgentHealth.Evaluate(a, Now);
        Assert.Equal((sync, status), (r.Sync, r.Status));
    }

    [Fact]
    public void Rejected_inventory_is_a_failed_sync()
    {
        var a = Ok();
        a.LastInventoryResult = "rejected"; a.LastInventoryError = "Agent licence limit reached"; a.LastInventoryResultAt = Now.AddMinutes(-5);
        var r = AgentHealth.Evaluate(a, Now);
        Assert.Equal(("unhealthy", "failed"), (r.Status, r.Sync));
        Assert.Contains(r.Problems, p => p.Contains("licence limit"));
        // A later successful inventory clears it.
        a.LastInventory = Now.AddMinutes(-1);
        Assert.Equal("synced", AgentHealth.Evaluate(a, Now).Sync);
    }

    [Fact]
    public void Inventory_buffered_on_the_device_is_queued()
    {
        var a = Ok();
        a.Report!.QueuedInventoryBytes = 180_000; a.Report.QueuedSinceUtc = Now.AddMinutes(-10).UtcDateTime;
        Assert.Equal("queued", AgentHealth.Evaluate(a, Now).Sync);
        // An older queue file (already superseded by a stored inventory) does not count.
        a.Report.QueuedSinceUtc = Now.AddHours(-2).UtcDateTime;
        Assert.Equal("synced", AgentHealth.Evaluate(a, Now).Sync);
    }

    [Fact]
    public void Offline_never_and_revoked()
    {
        var a = Ok(); a.Online = false; a.LastCheckin = Now.AddDays(-3);
        Assert.Equal("offline", AgentHealth.Evaluate(a, Now).Status);
        var n = Ok(); n.LastCheckin = null; n.LastInventory = null;
        Assert.Equal(("never", "never"), (AgentHealth.Evaluate(n, Now).Status, AgentHealth.Evaluate(n, Now).Sync));
        var v = Ok(); v.Status = "revoked";
        Assert.Equal("revoked", AgentHealth.Evaluate(v, Now).Status);
    }

    [Fact]
    public void Certificate_clock_and_collector_problems()
    {
        var a = Ok(); a.CertificateExpires = Now.AddDays(3);
        Assert.Equal("unhealthy", AgentHealth.Evaluate(a, Now).Status);
        a.CertificateExpires = Now.AddDays(20);
        Assert.Equal("warning", AgentHealth.Evaluate(a, Now).Status);

        var c = Ok(); c.Report!.ClockUtc = Now.AddMinutes(25).UtcDateTime;
        Assert.Contains(AgentHealth.Evaluate(c, Now).Problems, p => p.Contains("clock"));
        c.Report.ClockUtc = Now.AddMinutes(3).UtcDateTime;
        Assert.Equal("warning", AgentHealth.Evaluate(c, Now).Status);

        var e = Ok(); e.Report!.CollectorErrors = 1; e.Report.CollectorErrorSamples = ["printers: access denied"];
        Assert.Equal("warning", AgentHealth.Evaluate(e, Now).Status);
        e.Report.CollectorErrorSamples = ["operating system: WMI unavailable"];
        Assert.Equal("unhealthy", AgentHealth.Evaluate(e, Now).Status);

        var u = Ok(); u.Report!.LastUploadError = "HTTP 503"; u.Report.LastUploadErrorUtc = Now.AddMinutes(-2).UtcDateTime;
        Assert.Contains(AgentHealth.Evaluate(u, Now).Problems, p => p.Contains("HTTP 503"));

        var old = Ok(); old.Report = null;
        Assert.Contains(AgentHealth.Evaluate(old, Now).Warnings, w => w.Contains("1.1.1.177"));
    }

    // ---- signed update orders ---------------------------------------------------------------------------------

    /// <summary>A CA like the installation's agent CA (ECDSA P-384, see AgentCertificateAuthority) or an RSA one, and an agent certificate it issued.</summary>
    internal static (X509Certificate2 Ca, X509Certificate2 Leaf) Pki(string name = "Zentriq Agent CA", bool rsa = false)
    {
        using var caRsa = RSA.Create(2048);
        using var caEc = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var caReq = rsa ? new CertificateRequest($"CN={name}", caRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                        : new CertificateRequest($"CN={name}", caEc, HashAlgorithmName.SHA384);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var ca = caReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        using var leafKey = RSA.Create(2048);
        var leafReq = new CertificateRequest("CN=agent-0001", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var gen = rsa ? X509SignatureGenerator.CreateForRSA(caRsa, RSASignaturePadding.Pkcs1) : X509SignatureGenerator.CreateForECDsa(caEc);
        var leaf = leafReq.Create(ca.SubjectName, gen, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), [1, 2, 3, 4]);
        return (ca, leaf);
    }

    private const string Sha = "3F2A9C0E1B2D4F6A8C0E1B2D4F6A8C0E1B2D4F6A8C0E1B2D4F6A8C0E1B2D4F6A";

    [Fact]
    public void The_installations_agent_ca_signs_update_orders_its_agents_accept()
    {
        // The CA as setup creates it (ECDSA P-384) and an agent certificate it issues from a CSR, as at enrollment.
        var dir = Directory.CreateTempSubdirectory("zq177ca-").FullName;
        try
        {
            var pfx = Path.Combine(dir, "agent-ca.pfx");
            Assert.True(AgentCertificateAuthority.Ensure(pfx, "ci-test-pass", "CI"));
            using var ca = AgentCertificateAuthority.Load(pfx, "ci-test-pass");
            using var agentKey = RSA.Create(2048);
            var csr = new CertificateRequest("CN=agent", agentKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequest();
            using var leaf = AgentCertificateAuthority.Issue(ca, csr, Guid.NewGuid());
            var sig = UpdateSignature.Sign(ca, "1.1.1.177", Sha, "windows-x64");
            Assert.False(string.IsNullOrEmpty(sig));
            var der = ca.Export(X509ContentType.Cert);
            Assert.Null(UpdateSignature.Verify(der, leaf, "1.1.1.177", Sha, "windows-x64", sig));
            Assert.NotNull(UpdateSignature.Verify(der, leaf, "1.1.1.178", Sha, "windows-x64", sig));
            var (_, foreignLeaf) = Pki();
            Assert.NotNull(UpdateSignature.Verify(der, foreignLeaf, "1.1.1.177", Sha, "windows-x64", sig));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Update_signature_is_accepted_only_for_the_exact_order_from_the_agents_ca(bool rsa)
    {
        var (ca, leaf) = Pki(rsa: rsa);
        var sig = UpdateSignature.Sign(ca, "1.1.1.177", Sha, "windows-x64");
        var der = ca.Export(X509ContentType.Cert);
        Assert.Null(UpdateSignature.Verify(der, leaf, "1.1.1.177", Sha, "windows-x64", sig));
        Assert.Null(UpdateSignature.Verify(der, leaf, "1.1.1.177", Sha.ToLowerInvariant(), "WINDOWS-X64", sig));   // case-insensitive hash/platform

        Assert.NotNull(UpdateSignature.Verify(der, leaf, "1.1.1.178", Sha, "windows-x64", sig));                     // other version
        Assert.NotNull(UpdateSignature.Verify(der, leaf, "1.1.1.177", Sha.Replace('3', '4'), "windows-x64", sig));   // other file
        Assert.NotNull(UpdateSignature.Verify(der, leaf, "1.1.1.177", Sha, "linux-x64", sig));                       // other platform
        Assert.NotNull(UpdateSignature.Verify(der, leaf, "1.1.1.177", Sha, "windows-x64", null));                    // unsigned
        Assert.NotNull(UpdateSignature.Verify(der, leaf, "1.1.1.177", Sha, "windows-x64", "not-base64!"));

        // A different CA (an attacker's server) cannot sign for this agent, even with a valid-looking order.
        var (otherCa, _) = Pki("Zentriq Agent CA", rsa);
        var forged = UpdateSignature.Sign(otherCa, "1.1.1.177", Sha, "windows-x64");
        Assert.NotNull(UpdateSignature.Verify(der, leaf, "1.1.1.177", Sha, "windows-x64", forged));
        // ... nor by presenting its own CA certificate: the agent's certificate was not issued by it.
        Assert.NotNull(UpdateSignature.Verify(otherCa.Export(X509ContentType.Cert), leaf, "1.1.1.177", Sha, "windows-x64", forged));
        Assert.True(UpdateSignature.IssuedBy(leaf, ca));
        Assert.False(UpdateSignature.IssuedBy(leaf, otherCa));
    }

    [Fact]
    public void Health_tracker_counts_log_lines_and_reports_the_queue()
    {
        var dir = Directory.CreateTempSubdirectory("zq177-").FullName;
        try
        {
            var queue = Path.Combine(dir, "queued-inventory.json");
            AgentHealthTracker.Collected(1234, 98_765, ["printers: access denied", "bitlocker: not available"]);
            AgentHealthTracker.UploadFailed("server unreachable");
            AgentHealthTracker.Logged("ERROR");
            AgentHealthTracker.Logged("WARN");
            File.WriteAllText(queue, "{}");
            var r = AgentHealthTracker.Report(queue, dir);
            Assert.Equal((1234L, 98_765L, 2), (r.LastCollectMs!.Value, r.LastInventoryBytes!.Value, r.CollectorErrors));
            Assert.Equal(2, r.CollectorErrorSamples!.Count);
            Assert.Equal("server unreachable", r.LastUploadError);
            Assert.True(r.LogErrors24h >= 1 && r.LogWarnings24h >= 1);
            Assert.Equal(2L, r.QueuedInventoryBytes);
            Assert.NotNull(r.ClockUtc);
            AgentHealthTracker.Uploaded();
            File.Delete(queue);
            r = AgentHealthTracker.Report(queue, dir);
            Assert.Null(r.LastUploadError);
            Assert.Null(r.QueuedInventoryBytes);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>Health stored from check-ins, transitions audited, the result of each inventory upload, the dashboard list.</summary>
public sealed class Release177DatabaseTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    private static async Task<object?> Scalar(NpgsqlDataSource ds, string sql, params (string, object)[] ps)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return await cmd.ExecuteScalarAsync();
    }

    [DbFact]
    public async Task Health_is_stored_evaluated_audited_and_listed()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var audit = new AuditWriter(ds);
        var asset = (Guid)(await Scalar(ds, "INSERT INTO zentriq.assets (hostname, category, status, os_family, serial_number) VALUES ('PC-177', 'endpoint', 'active', 'windows', 'SN-177') RETURNING id"))!;
        await Scalar(ds, "INSERT INTO zentriq.asset_identifiers (asset_id, kind, value) VALUES (@a, 'smbios_uuid', '4C4C4544-0031-3710-8051-B7C04F443177')", ("a", asset));
        var agent = (Guid)(await Scalar(ds, """
            INSERT INTO zentriq.agent_registrations (asset_id, agent_version, status, platform, hostname, last_checkin_at, last_inventory_at, online_until, cert_thumbprint, cert_not_after)
            VALUES (@a, '1.1.1.177', 'active', 'windows-x64', 'PC-177', now(), now() - interval '20 minutes', now() + interval '5 minutes', 'AB177', now() + interval '300 days') RETURNING id
            """, ("a", asset)))!;

        var report = new AgentHealthReport { ClockUtc = DateTime.UtcNow, WorkingSetMb = 70, DataFreeMb = 50_000, LogErrors24h = 0, LogWarnings24h = 1 };
        await AgentHealthStore.RecordAsync(ds, audit, agent, report, "1.1.1.177", default);
        Assert.Equal("healthy", await Scalar(ds, "SELECT health_status FROM zentriq.agent_registrations WHERE id = @i", ("i", agent)));
        Assert.Equal(1, Convert.ToInt32(await Scalar(ds, "SELECT (health->>'logWarnings24h')::int FROM zentriq.agent_registrations WHERE id = @i", ("i", agent))));
        // First evaluation (no previous state) that is not unhealthy is not audited.
        Assert.Equal(0L, await Scalar(ds, "SELECT count(*) FROM zentriq.audit_events WHERE action = 'agent.health'"));

        // The server refuses an upload → failed sync → unhealthy, audited as a failure.
        await AgentHealthStore.InventoryResultAsync(ds, agent, "rejected", "Agent licence limit reached", default);
        await AgentHealthStore.RecordAsync(ds, audit, agent, report, "1.1.1.177", default);
        Assert.Equal("unhealthy", await Scalar(ds, "SELECT health_status FROM zentriq.agent_registrations WHERE id = @i", ("i", agent)));
        Assert.Equal("Failure", await Scalar(ds, "SELECT outcome FROM zentriq.audit_events WHERE action = 'agent.health' ORDER BY occurred_at DESC LIMIT 1"));
        Assert.Equal("PC-177", await Scalar(ds, "SELECT target FROM zentriq.audit_events WHERE action = 'agent.health' ORDER BY occurred_at DESC LIMIT 1"));

        // A stored inventory afterwards recovers it.
        await Scalar(ds, "UPDATE zentriq.agent_registrations SET last_inventory_at = now() + interval '1 second', last_inventory_result = 'ok' WHERE id = @i", ("i", agent));
        await AgentHealthStore.RecordAsync(ds, audit, agent, report, "1.1.1.177", default);
        Assert.Equal("healthy", await Scalar(ds, "SELECT health_status FROM zentriq.agent_registrations WHERE id = @i", ("i", agent)));
        Assert.Equal(2L, await Scalar(ds, "SELECT count(*) FROM zentriq.audit_events WHERE action = 'agent.health'"));

        // Dashboard list: evaluation and endpoint identity.
        var list = await AgentHealthStore.ListAsync(ds, new Dictionary<string, string?> { ["windows-x64"] = "1.1.1.178" }, default);
        var row = list[agent];
        Assert.Equal("warning", row.Result.Status);   // newer version on the server
        Assert.True(row.UpdateAvailable);
        Assert.Equal("synced", row.Result.Sync);
        var id = System.Text.Json.JsonSerializer.Serialize(row.Identity);
        Assert.Contains("SN-177", id);
        Assert.Contains("4C4C4544-0031-3710-8051-B7C04F443177", id);
        Assert.Contains("AB177", id);

        // Health from an old agent (no report) and a malformed stored report never break the list.
        await Scalar(ds, "UPDATE zentriq.agent_registrations SET health = '{\"collectorErrors\":\"x\"}'::jsonb WHERE id = @i", ("i", agent));
        Assert.Null((await AgentHealthStore.ListAsync(ds, new Dictionary<string, string?>(), default))[agent].Report);
    }
}
