using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Application.Licensing;
using Zentriq.Domain.Licensing;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Identity;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Inventory;
using Zentriq.Worker.Discovery;

namespace Zentriq.Tests;

/// <summary>Build 181 (Phase 7): asset identity, deduplication, history, relationships, scores and reconciliation.</summary>
public sealed class Release181Tests
{
    private static readonly Guid A = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid B = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid C = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private const string UuidA = "4C4C4544-0042-3510-8051-B4C04F4B3332";
    private const string UuidB = "4C4C4544-0099-3510-8051-B4C04F4B9999";
    private static IPAddress Ip(string s) => IPAddress.Parse(s);

    private static IdentityCandidate Pc(Guid id, string name, string? uuid = UuidA, string? serial = "dell inc.|5CG1234XYZ", string[]? macs = null, string[]? ips = null,
        Guid[]? agents = null, Guid[]? live = null, string[]? freshIps = null, bool pending = false) => new()
    {
        AssetId = id, Hostname = name, SmbiosUuids = uuid is null ? [] : [uuid], SerialKeys = serial is null ? [] : [serial], Macs = macs ?? ["3C:52:82:11:22:33"],
        CurrentIps = (ips ?? ["10.0.0.20"]).Select(Ip).ToArray(), FreshInventoryIps = (freshIps ?? []).Select(Ip).ToArray(), AgentIds = agents ?? [], LiveAgentIds = live ?? [],
        Manufacturer = "Dell Inc.", Model = "OptiPlex 7010", Inventoried = true, PendingReview = pending, LastSeen = DateTimeOffset.UtcNow,
    };

    private static IdentityEvidence Inv(string name, string? uuid = UuidA, string? serial = "5CG1234XYZ", string[]? macs = null, string? ip = "10.0.0.20", Guid? agent = null) => new()
    {
        Hostname = name, SmbiosUuid = uuid, Serial = serial, Manufacturer = "Dell Inc.", Model = "OptiPlex 7010", Macs = macs ?? ["3C:52:82:11:22:33"],
        Ip = ip is null ? null : Ip(ip), AgentId = agent, Inventoried = true,
    };

    private static IdentityEvidence Scan(string? name, string ip, string? mac = null) => new() { Hostname = name, Ip = Ip(ip), Macs = mac is null ? [] : [mac] };

    [Fact]
    public void Repeated_inventory_of_one_device_updates_it()
    {
        var agent = Guid.NewGuid();
        var d = AssetIdentity.Resolve(Inv("PC-7", agent: agent), [Pc(A, "PC-7", agents: [agent], live: [agent])]);
        Assert.Equal(("matched", (Guid?)A, 100), (d.Outcome, d.AssetId, d.Confidence));
        Assert.Contains("same endpoint agent", d.Reasons);
        Assert.Empty(d.Review);
    }

    [Fact]
    public void An_address_is_never_the_identity_of_a_known_device()
    {
        // A scan sees only an address that an inventoried device used: not enough to say it is that device.
        var stale = AssetIdentity.Resolve(Scan(null, "10.0.0.20"), [Pc(A, "PC-7")]);
        Assert.Equal("new", stale.Outcome);
        Assert.Contains(stale.Review, r => r.Kind == "possible_match" && r.OtherAssetId == A);
        // ... unless the device's own inventory reported the address within the last day (several adapters).
        var fresh = AssetIdentity.Resolve(Scan(null, "10.0.5.9"), [Pc(A, "PC-7", ips: ["10.0.0.20", "10.0.5.9"], freshIps: ["10.0.0.20", "10.0.5.9"])]);
        Assert.Equal(("matched", (Guid?)A), (fresh.Outcome, fresh.AssetId));
        // A device known only by its address is found again by that address.
        var unknown = new IdentityCandidate { AssetId = B, CurrentIps = [Ip("10.0.9.9")], LastSeen = DateTimeOffset.UtcNow };
        Assert.Equal(B, AssetIdentity.Resolve(Scan(null, "10.0.9.9"), [unknown]).AssetId);
        // Another adapter at the address (DHCP gave it to another device): a new device, nothing to review.
        var taken = AssetIdentity.Resolve(Scan(null, "10.0.0.20", "00:1A:2B:3C:4D:5E"), [Pc(A, "PC-7")]);
        Assert.Equal("new", taken.Outcome);
        Assert.Empty(taken.Review);
    }

    [Fact]
    public void Dhcp_change_multiple_addresses_and_adapters()
    {
        // New address, same name (no MAC: another subnet): the one device with that name.
        var dhcp = AssetIdentity.Resolve(Scan("pc-7.corp.example.com", "10.0.3.44"), [Pc(A, "PC-7")]);
        Assert.Equal(("matched", (Guid?)A), (dhcp.Outcome, dhcp.AssetId));
        // New address, same adapter (local subnet).
        var mac = AssetIdentity.Resolve(Scan(null, "10.0.3.45", "3C-52-82-11-22-33"), [Pc(A, "PC-7")]);
        Assert.Equal(A, mac.AssetId);
        // An inventory that reports a Wi-Fi adapter too still matches by the hardware.
        var wifi = AssetIdentity.Resolve(Inv("PC-7", macs: ["3C:52:82:11:22:33", "A4:5E:60:01:02:03"], ip: "10.0.8.8"), [Pc(A, "PC-7")]);
        Assert.Equal(A, wifi.AssetId);
    }

    [Fact]
    public void Duplicate_host_names_are_never_merged_on_the_name()
    {
        var kioskA = Pc(A, "KIOSK", uuid: UuidA, serial: "dell inc.|SERIAL-AAAA1", macs: ["3C:52:82:00:00:0A"], ips: ["10.0.2.1"]);
        var kioskB = Pc(B, "KIOSK", uuid: UuidB, serial: "dell inc.|SERIAL-BBBB2", macs: ["3C:52:82:00:00:0B"], ips: ["10.0.2.2"]);
        // Hardware decides.
        Assert.Equal(B, AssetIdentity.Resolve(Inv("KIOSK", uuid: UuidB, serial: "SERIAL-BBBB2", macs: ["3C:52:82:00:00:0B"], ip: "10.0.2.9"), [kioskA, kioskB]).AssetId);
        // Name and the current address of one of them.
        Assert.Equal(A, AssetIdentity.Resolve(Scan("KIOSK", "10.0.2.1"), [kioskA, kioskB]).AssetId);
        // Name only, new address: ambiguous, for review, not merged.
        var amb = AssetIdentity.Resolve(Scan("KIOSK", "10.0.2.50"), [kioskA, kioskB]);
        Assert.Equal("ambiguous", amb.Outcome);
        Assert.Null(amb.AssetId);
        Assert.Equal(2, amb.Review.Count(r => r.Kind == "ambiguous_match"));
        // The record created from that unclear evidence takes the next identical observation (no third record).
        var pending = new IdentityCandidate { AssetId = C, Hostname = "KIOSK", CurrentIps = [Ip("10.0.2.50")], PendingReview = true, LastSeen = DateTimeOffset.UtcNow };
        Assert.Equal(C, AssetIdentity.Resolve(Scan("KIOSK", "10.0.2.50"), [kioskA, kioskB, pending]).AssetId);
    }

    [Fact]
    public void Mac_change_and_agent_reinstall_keep_the_device()
    {
        var oldAgent = Guid.NewGuid();
        var newAgent = Guid.NewGuid();
        // A new network card: the agent and the hardware still match.
        var nic = AssetIdentity.Resolve(Inv("PC-7", macs: ["3C:52:82:99:99:99"], agent: oldAgent), [Pc(A, "PC-7", agents: [oldAgent], live: [oldAgent])]);
        Assert.Equal(A, nic.AssetId);
        // Agent reinstalled: new agent identity, same hardware and adapters, the old registration still looks live.
        var re = AssetIdentity.Resolve(Inv("PC-7", agent: newAgent), [Pc(A, "PC-7", agents: [oldAgent], live: [oldAgent])]);
        Assert.Equal(("matched", (Guid?)A), (re.Outcome, re.AssetId));
        Assert.Contains(re.Reasons, r => r.StartsWith("same hardware UUID"));
    }

    [Fact]
    public void Cloned_virtual_machines_get_their_own_record()
    {
        var agent = Guid.NewGuid();
        var vm = Pc(A, "APP-01", uuid: "564D1F2B-89AB-4C3E-9D10-AABBCCDDEE01", serial: "vmware, inc.|VMWARE-56 4D 1F 2B", macs: ["00:50:56:A1:00:01"], agents: [agent], live: [agent]);
        // Clone keeps UUID and serial (VM "moved"), gets a new adapter and a new name: a new device, flagged.
        var clone = AssetIdentity.Resolve(new IdentityEvidence
        {
            Hostname = "APP-02", SmbiosUuid = "564D1F2B-89AB-4C3E-9D10-AABBCCDDEE01", Serial = "VMWARE-56 4D 1F 2B", Manufacturer = "VMware, Inc.", Model = "VMware7,1",
            Macs = ["00:50:56:A1:00:77"], Ip = Ip("10.0.0.77"), Inventoried = true,
        }, [vm]);
        Assert.Equal("new", clone.Outcome);
        Assert.Contains(clone.Review, r => r.Kind == "possible_clone" && r.OtherAssetId == A);
        // Clone that also carries the original's agent identity, with a new UUID: never written onto the original.
        var copied = AssetIdentity.Resolve(new IdentityEvidence
        {
            AgentId = agent, Hostname = "APP-03", SmbiosUuid = "564D1F2B-89AB-4C3E-9D10-AABBCCDDEE03", Macs = ["00:50:56:A1:00:03"], Ip = Ip("10.0.0.78"), Inventoried = true,
        }, [vm]);
        Assert.Equal("new", copied.Outcome);
        Assert.Contains(copied.Review, r => r.Kind == "agent_identity_reused" && r.OtherAssetId == A);
    }

    [Fact]
    public void A_replacement_device_with_the_same_name_is_a_new_asset_for_review()
    {
        var d = AssetIdentity.Resolve(Inv("PC-7", uuid: UuidB, serial: "NEW9876", macs: ["3C:52:82:44:55:66"], ip: "10.0.0.21"), [Pc(A, "PC-7")]);
        Assert.Equal("new", d.Outcome);
        var r = Assert.Single(d.Review);
        Assert.Equal(("same_name_different_hardware", A), (r.Kind, r.OtherAssetId));
        Assert.Contains("replacement", r.Reason);
        // Mainboard replaced under the same agent and name: kept as the same device, flagged.
        var agent = Guid.NewGuid();
        var board = AssetIdentity.Resolve(Inv("PC-7", uuid: UuidB, serial: "NEW9876", macs: ["3C:52:82:44:55:66"], agent: agent), [Pc(A, "PC-7", agents: [agent])]);
        Assert.Equal(A, board.AssetId);
        Assert.Contains(board.Review, x => x.Kind == "hardware_identity_changed");
    }

    [Fact]
    public void Weak_or_placeholder_evidence_is_ignored()
    {
        Assert.Null(AssetIdentity.UuidKey("03000200-0400-0500-0006-000700080009"));
        Assert.Null(AssetIdentity.UuidKey("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF"));
        Assert.Null(AssetIdentity.SerialKey("ASUS", "To be filled by O.E.M."));
        Assert.Null(AssetIdentity.SerialKey("x", "0000000000"));
        Assert.Null(AssetIdentity.MacKey("02:00:4C:4F:4F:50"));              // locally administered (VPN / Npcap)
        Assert.Null(AssetIdentity.MacKey("01:00:5E:00:00:FB"));              // multicast
        Assert.Equal("3C:52:82:11:22:33", AssetIdentity.MacKey("3c-52-82-11-22-33"));
        Assert.Null(AssetIdentity.NameKey("localhost"));
        Assert.Equal("pc-7", AssetIdentity.NameKey("PC-7.corp.example.com."));
        // Two white-box PCs with placeholder UUID and serial and a shared VPN adapter are two devices.
        var a = new IdentityCandidate { AssetId = A, Hostname = "WS-01", SmbiosUuids = ["03000200-0400-0500-0006-000700080009"], Macs = ["02:00:4C:4F:4F:50"], LastSeen = DateTimeOffset.UtcNow };
        var d = AssetIdentity.Resolve(new IdentityEvidence { Hostname = "WS-02", SmbiosUuid = "03000200-0400-0500-0006-000700080009", Serial = "Default string", Macs = ["02:00:4C:4F:4F:50"] }, [a]);
        Assert.Equal("new", d.Outcome);
    }

    [Fact]
    public void A_container_is_not_identified_by_its_hosts_hardware()
    {
        var doc = new InventoryDocument();
        doc.Device.Hostname = "a8416a2c0da1"; doc.Device.SmbiosUuid = UuidA; doc.Device.SerialNumber = "HOST-SERIAL-1"; doc.Hardware.VirtualPlatform = "docker";
        Assert.True(InventoryStore.WithoutHostIdentity(doc));
        Assert.Null(doc.Device.SmbiosUuid);
        Assert.Null(doc.Device.SerialNumber);
        // ... so it does not take over the host's record (found live: Docker targets report the runner's UUID).
        var d = AssetIdentity.Resolve(InventoryStore.Evidence(doc, new MatchHints(Ip: Ip("127.0.0.1"))), [Pc(A, "runner-host", ips: ["127.0.0.1"])]);
        Assert.Equal("new", d.Outcome);
        var vm = new InventoryDocument();
        vm.Device.SmbiosUuid = UuidA; vm.Hardware.VirtualPlatform = "kvm";
        Assert.False(InventoryStore.WithoutHostIdentity(vm));
        Assert.Equal(UuidA, vm.Device.SmbiosUuid);
    }

    [Fact]
    public void The_scan_target_or_agent_registration_is_kept_unless_the_hardware_disagrees()
    {
        var bare = new IdentityCandidate { AssetId = A, LastSeen = DateTimeOffset.UtcNow };
        Assert.Equal(A, AssetIdentity.Resolve(Inv("NEW-NAME"), [bare], preferred: A).AssetId);
        Assert.NotEqual(A, AssetIdentity.Resolve(Inv("PC-7", uuid: UuidB, serial: "OTHER1"), [Pc(A, "PC-7")], preferred: A).AssetId);
    }

    [Fact]
    public void Each_score_explains_itself()
    {
        var now = DateTimeOffset.UtcNow;
        var full = new AssetScoreInput
        {
            Category = "endpoint", OsFamily = "windows", InventoryStatus = "success", AgentId = true, Uuid = true, Serial = true, GlobalMacs = 1, Hostname = true, Ip = true,
            MakeModel = true, Os = true, CpuMemory = true, Disks = true, Software = 120, Adapters = 2, Services = 180, Processes = true,
            LastSeen = now.AddMinutes(-2), LastInventory = now.AddMinutes(-30), AgentInventoryMinutes = 180, HasAgent = true, AgentOnline = true, AgentHealth = "healthy",
        };
        var s = AssetScores.Evaluate(full, now);
        Assert.Equal((100, 100, 100, 100), (s.Identification.Value!.Value, s.Completeness.Value!.Value, s.Freshness.Value!.Value, s.AgentHealth.Value!.Value));
        Assert.All(new[] { s.Identification, s.Completeness, s.Freshness, s.AgentHealth }, x => Assert.NotEmpty(x.Reasons));

        var scanned = new AssetScoreInput { Category = "other", Ip = true, LastSeen = now.AddDays(-40) };
        var t = AssetScores.Evaluate(scanned, now);
        Assert.Equal(10, t.Identification.Value);
        Assert.Contains(t.Identification.Reasons, r => r.Contains("not a lasting identity"));
        Assert.Contains(t.Completeness.Reasons, r => r.StartsWith("missing:"));
        Assert.Equal(0, t.Freshness.Value);
        Assert.Contains(t.Freshness.Reasons, r => r.Contains("stale"));
        Assert.Null(t.AgentHealth.Value);
        Assert.Equal("n/a", t.AgentHealth.Level);

        var reviewed = AssetScores.Identification(full with { OpenReviews = 1 });
        Assert.Equal(85, reviewed.Value);
        Assert.Contains(reviewed.Reasons, r => r.Contains("open identity review"));
        var offline = AssetScores.Agent(full with { AgentOnline = false, AgentLastCheckin = now.AddDays(-3) }, now);
        Assert.Equal(20, offline.Value);
    }
}

/// <summary>Repeated scans and inventories against PostgreSQL: one record per device, history kept, reviews and decisions.</summary>
public sealed class Release181DatabaseTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    private static LicenseStatus Trial() => new(LicenseMode.Trial, "trial", null, 14, ["*"], new Dictionary<string, int> { ["devices"] = 500 }, null, null);
    private static LicensingService Lic() => new(null!, null!, null!, null!, null!);
    private static readonly Fingerprint None = new();

    private static async Task<long> Count(NpgsqlConnection c, string sql, params (string, object)[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static InventoryDocument Doc(string host, string uuid, string serial, string mac, string ip)
    {
        var d = new InventoryDocument { Source = "agent", CollectorVersion = "test" };
        d.Device.Hostname = host; d.Device.Manufacturer = "Dell Inc."; d.Device.Model = "OptiPlex 7010"; d.Device.SmbiosUuid = uuid; d.Device.SerialNumber = serial;
        d.Device.Category = "endpoint"; d.Os.Family = "windows"; d.Os.Name = "Windows 11 Pro";
        d.Network.Add(new NetworkAdapter { Name = "Ethernet", Mac = mac, Ipv4 = [ip] });
        d.Software.Add(new SoftwareItem { Name = "7-Zip", Version = "23.01", Publisher = "Igor Pavlov", Source = "registry" });
        return d;
    }

    [DbFact]
    public async Task Repeated_scans_update_the_existing_asset_and_keep_its_history()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var discovery = new DiscoveryAssets(ds, Lic());
        var store = new InventoryStore(Lic());
        var agent = Guid.NewGuid();

        // The agent inventories the PC; then three discovery scans see it: by adapter, by name after a DHCP change, by
        // its current address only.
        var inv = await store.ApplyAsync(c, Doc("PC-181", "4C4C4544-0181-3510-8051-B4C04F4B0181", "5CG181XYZ", "3C:52:82:18:10:01", "10.18.1.10"),
            new MatchHints(Ip: IPAddress.Parse("10.18.1.10"), AgentId: agent), Trial(), default);
        var id = inv.AssetId!.Value;
        var s1 = await discovery.ReconcileAsync(IPAddress.Parse("10.18.1.10"), "pc-181.corp.example.com", "3C:52:82:18:10:01", [135, 445], None, Trial(), true, default);
        var s2 = await discovery.ReconcileAsync(IPAddress.Parse("10.18.7.33"), "PC-181", null, [135, 445], None, Trial(), true, default);
        var s3 = await discovery.ReconcileAsync(IPAddress.Parse("10.18.7.33"), "PC-181", null, [135, 445], None, Trial(), true, default);
        Assert.All(new[] { s1, s2, s3 }, s => Assert.Equal((id, false), (s.Id!.Value, s.Created)));
        var again = await store.ApplyAsync(c, Doc("PC-181", "4C4C4544-0181-3510-8051-B4C04F4B0181", "5CG181XYZ", "3C:52:82:18:10:01", "10.18.7.33"),
            new MatchHints(Ip: IPAddress.Parse("10.18.7.33"), AgentId: agent), Trial(), default);
        Assert.Equal((id, false), (again.AssetId!.Value, again.Created));
        Assert.Equal(1, await Count(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'active' AND lower(hostname) = 'pc-181'"));

        // History: both addresses with first / last seen, the address change, identities with last seen.
        Assert.Equal(2, await Count(c, "SELECT count(DISTINCT ip) FROM zentriq.asset_address_history WHERE asset_id = @a", ("a", id)));
        Assert.True(await Count(c, "SELECT count(*) FROM zentriq.asset_changes WHERE asset_id = @a AND kind = 'network' AND component = 'IP address'", ("a", id)) >= 1);
        Assert.True(await Count(c, "SELECT count(*) FROM zentriq.asset_identifiers WHERE asset_id = @a AND last_seen_at > now() - interval '1 minute'", ("a", id)) >= 3);
        var identity = JsonDocument.Parse(await ReconciliationStore.IdentityAsync(c, id, default)).RootElement;
        Assert.Equal("matched", identity.GetProperty("decision").GetProperty("outcome").GetString());
        Assert.True(identity.GetProperty("addresses").GetArrayLength() >= 2);
        var timeline = JsonDocument.Parse(await ReconciliationStore.TimelineAsync(c, id, 200, null, default)).RootElement;
        Assert.Contains(timeline.EnumerateArray(), e => e.GetProperty("component").GetString() == "IP address" && e.GetProperty("change").GetString() == "changed");
        Assert.Contains(timeline.EnumerateArray(), e => e.GetProperty("item").GetString() == "First discovered");
        Assert.Contains(timeline.EnumerateArray(), e => e.GetProperty("kind").GetString() == "network" && e.GetProperty("item").GetString() == "Address first seen");

        // Agent reinstalled: a new agent identity on the same hardware is the same device, recorded in its history.
        var reinstalled = await store.ApplyAsync(c, Doc("PC-181", "4C4C4544-0181-3510-8051-B4C04F4B0181", "5CG181XYZ", "3C:52:82:18:10:01", "10.18.7.33"),
            new MatchHints(Ip: IPAddress.Parse("10.18.7.33"), AgentId: Guid.NewGuid()), Trial(), default);
        Assert.Equal(id, reinstalled.AssetId);
        Assert.Equal(1, await Count(c, "SELECT count(*) FROM zentriq.asset_changes WHERE asset_id = @a AND kind = 'agent' AND change = 'reinstalled'", ("a", id)));

        var rel = JsonDocument.Parse(await ReconciliationStore.RelationshipsAsync(c, id, default)).RootElement;
        Assert.Equal(1, rel.GetProperty("software").GetProperty("count").GetInt32());
        Assert.True(rel.GetProperty("interfaces").GetArrayLength() >= 1);
        var scores = await ReconciliationStore.ScoresAsync(c, [id], default);
        Assert.True(scores[id].Identification.Value >= 85);
        Assert.Contains(scores[id].Completeness.Reasons, r => r.Contains("expected sections"));
    }

    [DbFact]
    public async Task Ambiguous_evidence_goes_to_review_and_the_decision_is_kept()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var discovery = new DiscoveryAssets(ds, Lic());
        var store = new InventoryStore(Lic());
        // Two different kiosks with the same name.
        var k1 = (await store.ApplyAsync(c, Doc("KIOSK-181", "4C4C4544-0001-3510-8051-B4C04F4B0001", "KSK00001", "3C:52:82:00:01:01", "10.18.2.1"), new MatchHints(Ip: IPAddress.Parse("10.18.2.1")), Trial(), default)).AssetId!.Value;
        var k2 = (await store.ApplyAsync(c, Doc("KIOSK-181", "4C4C4544-0002-3510-8051-B4C04F4B0002", "KSK00002", "3C:52:82:00:02:02", "10.18.2.2"), new MatchHints(Ip: IPAddress.Parse("10.18.2.2")), Trial(), default)).AssetId!.Value;
        Assert.NotEqual(k1, k2);
        Assert.True(await Count(c, "SELECT count(*) FROM zentriq.asset_identity_reviews WHERE kind = 'same_name_different_hardware' AND status = 'open'") >= 1);

        // A scan sees the name at a new address with no adapter: it fits both; one pending record, never a merge.
        var p1 = await discovery.ReconcileAsync(IPAddress.Parse("10.18.2.99"), "KIOSK-181", null, [443], None, Trial(), true, default);
        var p2 = await discovery.ReconcileAsync(IPAddress.Parse("10.18.2.99"), "KIOSK-181", null, [443], None, Trial(), true, default);
        Assert.True(p1.Created);
        Assert.Equal((p1.Id, false), (p2.Id, p2.Created));
        Assert.Equal(3, await Count(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'active' AND hostname = 'KIOSK-181'"));
        Assert.Equal(2, await Count(c, "SELECT count(*) FROM zentriq.asset_identity_reviews WHERE kind = 'ambiguous_match' AND status = 'open' AND asset_id = @a", ("a", p1.Id!.Value)));

        // The automatic clean-up does not merge records that share only a name.
        var groups = await DuplicateAssets.FindAsync(c, default);
        Assert.All(groups.Where(g => g.Merge.Any(m => m.Id == k1 || m.Id == k2) || g.Keep.Id == k1 || g.Keep.Id == k2), g => Assert.False(g.Automatic));

        // Administrator: the pending record is the first kiosk (merge); the two kiosks are different devices.
        var reviews = await ReconciliationStore.ReviewsAsync(c, "open", null, 100, default);
        long ReviewId(Guid x, Guid y, string kind) => reviews.First(r => r.GetProperty("kind").GetString() == kind
            && new[] { r.GetProperty("asset").GetProperty("id").GetGuid(), r.GetProperty("other").GetProperty("id").GetGuid() }.Order().SequenceEqual(new[] { x, y }.Order())).GetProperty("id").GetInt64();
        var merge = await ReconciliationStore.DecideAsync(c, ReviewId(p1.Id!.Value, k1, "ambiguous_match"), "merge", k1, null, "admin@test", "same kiosk", default);
        Assert.True(merge.Ok, merge.Message);
        Assert.Equal("duplicate", (string)(await new NpgsqlCommand($"SELECT status FROM zentriq.assets WHERE id = '{p1.Id}'", c).ExecuteScalarAsync())!);
        Assert.Equal(0, await Count(c, "SELECT count(*) FROM zentriq.asset_identity_reviews WHERE status = 'open' AND (asset_id = @a OR other_asset_id = @a)", ("a", p1.Id!.Value)));
        Assert.True(await Count(c, "SELECT count(*) FROM zentriq.asset_address_history WHERE asset_id = @a AND ip = '10.18.2.99'", ("a", k1)) == 1);

        var distinct = await ReconciliationStore.DecideAsync(c, ReviewId(k1, k2, "same_name_different_hardware"), "distinct", null, null, "admin@test", null, default);
        Assert.True(distinct.Ok, distinct.Message);
        Assert.DoesNotContain(await DuplicateAssets.FindAsync(c, default), g => new[] { g.Keep.Id }.Concat(g.Merge.Select(m => m.Id)).ToHashSet().IsSupersetOf([k1, k2]));
        // The decision is not asked again.
        Assert.False(await AssetIdentityStore.AddReviewAsync(c, null, "duplicate_candidate", k2, k1, "again", null, "test", default));
        Assert.Equal(1, await Count(c, "SELECT count(*) FROM zentriq.asset_changes WHERE asset_id = @a AND kind = 'identity' AND change = 'merged'", ("a", k1)));

        var summary = await ReconciliationStore.SummaryAsync(c, 7, 14, default);
        Assert.True(summary["new"] >= 2);
        foreach (var list in ReconciliationStore.Lists.Where(l => l != "duplicates"))
            _ = await ReconciliationStore.ListAsync(c, list, 7, 14, 50, default);
        Assert.NotEmpty(await ReconciliationStore.ListAsync(c, "new", 7, 14, 50, default));
    }
}

/// <summary>
/// Live (Linux CI job): the SSH targets all answer on one address (127.0.0.1, one port each). Each distribution is
/// inventoried twice over SSH and stored: one asset per machine, the second pass updates them, and the shared address
/// never merges two machines. Results go to ssh-identity.md next to ssh-inventory.md.
/// </summary>
public sealed class Release181SshIdentityLiveTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    private static LicenseStatus Trial() => new(LicenseMode.Trial, "trial", null, 14, ["*"], new Dictionary<string, int> { ["devices"] = 500 }, null, null);

    [SshTargetsFact]
    public async Task Machines_behind_one_address_stay_separate_and_repeated_scans_update_them()
    {
        var targets = (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => { var kv = t.Split('='); var hp = kv[1].Split(':'); return (Name: kv[0], Host: hp[0], Port: int.Parse(hp[1])); }).ToList();
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var store = new InventoryStore(new LicensingService(null!, null!, null!, null!, null!));
        var report = new List<string>();
        var ids = new Dictionary<string, Guid>();
        for (var pass = 1; pass <= 2; pass++)
            foreach (var (name, host, port) in targets)
            {
                var cred = new Zentriq.Worker.Agentless.ScanCredential(Guid.NewGuid(), "ci-ssh", "ssh_password", Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH_USER") ?? "zqscan",
                    new Zentriq.Infrastructure.Secrets.CredentialSecret { Password = Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH_PASS") },
                    JsonDocument.Parse(name == "runner" ? $"{{\"port\":{port},\"sudo\":true}}" : $"{{\"port\":{port}}}").RootElement, []);
                var doc = await Zentriq.Worker.Agentless.SshCollector.CollectAsync(ds, host, cred, TimeSpan.FromSeconds(20), "1.1.1.181", default);
                var r = await store.ApplyAsync(c, doc, new MatchHints(Ip: IPAddress.Parse(host)), Trial(), default);
                Assert.NotNull(r.AssetId);
                await using var q = new NpgsqlCommand("SELECT identity->>'outcome', identity->>'confidence', identity->'reasons'->>0 FROM zentriq.assets WHERE id = @a", c);
                q.Parameters.AddWithValue("a", r.AssetId!.Value);
                await using var rd = await q.ExecuteReaderAsync();
                await rd.ReadAsync();
                var line = $"pass {pass} {name} ({doc.Device.Hostname}, {host}:{port}): {(r.Created ? "created" : "updated")} {r.AssetId.Value.ToString()[..8]}, {rd.GetString(0)} {rd.GetString(1)} % ({(rd.IsDBNull(2) ? "" : rd.GetString(2))})";
                report.Add(line);
                if (pass == 1) { Assert.True(r.Created, line); ids[name] = r.AssetId.Value; }
                else Assert.Equal((ids[name], false), (r.AssetId.Value, r.Created));
            }
        Assert.Equal(targets.Count, ids.Values.Distinct().Count());
        Assert.Equal((long)targets.Count, Convert.ToInt64(await new NpgsqlCommand("SELECT count(*) FROM zentriq.assets WHERE status = 'active'", c).ExecuteScalarAsync()));
        Assert.True(targets.Count >= 4, string.Join(" | ", report));
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH_REPORT") is { Length: > 0 } path)
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(path)!, "ssh-identity.md"),
                $"# Live SSH identity (build 181)\n\n{targets.Count} machines behind one address (127.0.0.1), each inventoried twice over SSH: {ids.Values.Distinct().Count()} assets, no duplicates, no merges.\n\n"
                + string.Join("\n", report.Select(r => "- PASS " + r)) + "\n");
    }
}
