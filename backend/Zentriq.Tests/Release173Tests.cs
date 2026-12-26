using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Application.Discovery;
using Zentriq.Application.Licensing;
using Zentriq.Domain.Licensing;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Discovery;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Jobs;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Inventory;
using Zentriq.Worker.Discovery;

namespace Zentriq.Tests;

/// <summary>Build 173: universal IP discovery engine (reachability, UDP probes, ARP, port profiles, network ranges,
/// schedules, duplicate prevention by MAC address, per-address evidence).</summary>
public sealed class Release173Tests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    // ---- reachability ----------------------------------------------------------------------------------------------

    [Fact]
    public void Blocked_ping_alone_never_makes_an_address_offline()
    {
        // Ping blocked, but a TCP port answered: online when identified, partial when not.
        Assert.Equal(Reachability.Online, ReachabilityClassifier.Classify(new() { OpenTcpPorts = 1, HasName = true }));
        Assert.Equal(Reachability.Partial, ReachabilityClassifier.Classify(new() { OpenTcpPorts = 1 }));
        // Only a UDP service (printer answering SNMP) or only mDNS: still found.
        Assert.Equal(Reachability.Online, ReachabilityClassifier.Classify(new() { UdpServices = 1, Recognised = true }));
        Assert.Equal(Reachability.Online, ReachabilityClassifier.Classify(new() { MulticastAnswer = true, HasMac = true }));
        // Present but every port blocked: filtered, not offline.
        Assert.Equal(Reachability.Filtered, ReachabilityClassifier.Classify(new() { ArpReply = true, OnLocalSubnet = true }));
        Assert.Equal(Reachability.Filtered, ReachabilityClassifier.Classify(new() { IcmpReply = true }));
        Assert.Equal(Reachability.Filtered, ReachabilityClassifier.Classify(new() { IcmpProhibited = true }));
        // Nothing at all on a remote subnet: unresponsive, not offline.
        Assert.Equal(Reachability.Unresponsive, ReachabilityClassifier.Classify(new()));
        // Definite negatives only.
        Assert.Equal(Reachability.Offline, ReachabilityClassifier.Classify(new() { OnLocalSubnet = true }));
        Assert.Equal(Reachability.Offline, ReachabilityClassifier.Classify(new() { IcmpHostUnreachable = true }));
        Assert.Equal(Reachability.Partial, ReachabilityClassifier.Classify(new() { TcpRefused = true }));
        Assert.Equal(Reachability.Online, ReachabilityClassifier.Classify(new() { Inventoried = true }));
        Assert.Equal(Reachability.Error, ReachabilityClassifier.Classify(new() { ProbeError = true }));
        Assert.False(Reachability.IsPresent(Reachability.Unresponsive));
        Assert.True(Reachability.IsPresent(Reachability.Filtered));
        Assert.Contains("does not prove", ReachabilityClassifier.Explain(Reachability.Unresponsive, new()));
    }

    // ---- UDP protocol packets ----------------------------------------------------------------------------------------

    [Fact]
    public void NetBios_node_status_query_and_answer()
    {
        var q = Protocols.BuildNbstatQuery(0x1234);
        Assert.Equal(50, q.Length);
        Assert.Equal(0x12, q[0]);
        Assert.Equal(0x20, q[12]);
        Assert.Equal((byte)'C', q[13]);            // '*' = 0x2A → 'C','K'
        Assert.Equal((byte)'K', q[14]);
        Assert.Equal(0x21, q[47]);

        // Answer: header, the same name, NBSTAT record with two names and the MAC address.
        var b = new List<byte>();
        b.AddRange([0x12, 0x34, 0x84, 0x00, 0, 0, 0, 1, 0, 0, 0, 0]);
        b.AddRange(q.Skip(12).Take(34));
        b.AddRange([0x00, 0x21, 0x00, 0x01, 0, 0, 0, 0]);
        var rdata = new List<byte> { 2 };
        rdata.AddRange(Name("PC-ACCOUNTS", 0x00, 0x0400));
        rdata.AddRange(Name("WORKGROUP", 0x00, 0x8400));
        rdata.AddRange([0x00, 0x15, 0x5D, 0x01, 0x02, 0x03]);
        rdata.AddRange(new byte[40]);
        b.AddRange([(byte)(rdata.Count >> 8), (byte)rdata.Count]);
        b.AddRange(rdata);
        var parsed = Protocols.ParseNbstat(b.ToArray());
        Assert.NotNull(parsed);
        Assert.Equal("00:15:5D:01:02:03", parsed!.Value.Mac);
        var (computer, workgroup) = Protocols.ReadNetBios(parsed.Value.Names);
        Assert.Equal("PC-ACCOUNTS", computer);
        Assert.Equal("WORKGROUP", workgroup);

        static byte[] Name(string n, byte suffix, ushort flags)
        {
            var x = new byte[18];
            Encoding.ASCII.GetBytes(n.PadRight(15)).CopyTo(x, 0);
            x[15] = suffix;
            BinaryPrimitives.WriteUInt16BigEndian(x.AsSpan(16), flags);
            return x;
        }
    }

    [Fact]
    public void Mdns_answer_with_compressed_names_gives_host_and_services()
    {
        var ip = IPAddress.Parse("192.168.1.40");
        var query = Protocols.BuildMdnsQuery(ip);
        Assert.Equal(0x80, query[^2] & 0x80);      // QU bit on the last question
        // Response: answer 1 = reverse PTR → printer.local; answer 2 = services PTR → _ipp._tcp.local (pointer into answer 1's name).
        var b = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 2, 0, 0, 0, 0 };
        var rev = Encode("40.1.168.192.in-addr.arpa");
        b.AddRange(rev);
        b.AddRange([0, 12, 0x80, 1, 0, 0, 0, 120]);
        var target = Encode("printer.local");
        b.AddRange([(byte)(target.Length >> 8), (byte)target.Length]);
        var localOffset = b.Count + "printer".Length + 1;    // offset of "local" inside the target
        b.AddRange(target);
        var services = Encode("_services._dns-sd._udp.local");
        b.AddRange(services);
        b.AddRange([0, 12, 0, 1, 0, 0, 0, 120]);
        var ipp = new List<byte>();
        ipp.Add(4); ipp.AddRange("_ipp"u8.ToArray()); ipp.Add(4); ipp.AddRange("_tcp"u8.ToArray());
        ipp.Add((byte)(0xC0 | (localOffset >> 8))); ipp.Add((byte)localOffset);   // pointer to "local"
        b.AddRange([(byte)(ipp.Count >> 8), (byte)ipp.Count]);
        b.AddRange(ipp);
        var parsed = Protocols.ParseResponse(b.ToArray());
        Assert.NotNull(parsed);
        var (host, svc) = Protocols.ReadMdns(parsed!.Value.Records);
        Assert.Equal("printer.local", host);
        Assert.Contains("_ipp._tcp.local", svc);
        Assert.Equal("printer", Zentriq.Worker.Handlers.DiscoveryScanHandler.FromMdns(svc)?.DeviceType);

        static byte[] Encode(string name)
        {
            var x = new List<byte>();
            foreach (var l in name.Split('.')) { x.Add((byte)l.Length); x.AddRange(Encoding.ASCII.GetBytes(l)); }
            x.Add(0);
            return x.ToArray();
        }
    }

    [Fact]
    public void Ssdp_ntp_dns_and_mac_helpers()
    {
        var m = Encoding.ASCII.GetString(Protocols.BuildMSearch("10.0.0.5", 1));
        Assert.StartsWith("M-SEARCH * HTTP/1.1\r\nHOST: 10.0.0.5:1900", m);
        var h = Protocols.ParseSsdp(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=1800\r\nSERVER: Linux/4.4 UPnP/1.0 Synology/DSM\r\nLOCATION: http://10.0.0.5:5000/desc.xml\r\nST: upnp:rootdevice\r\n\r\n"));
        Assert.Equal("Linux/4.4 UPnP/1.0 Synology/DSM", h!["server"]);
        Assert.Null(Protocols.ParseSsdp("garbage"u8.ToArray()));

        var ntp = new byte[48];
        ntp[0] = 0x24; ntp[1] = 2;                 // version 4, server mode, stratum 2
        Assert.Equal(2, Protocols.ParseNtp(ntp));
        Assert.Null(Protocols.ParseNtp(Protocols.BuildNtpRequest()));

        var dnsProbe = Protocols.BuildDnsServerProbe(7);
        Assert.Equal(17, dnsProbe.Length);         // header + root name + type + class
        var refused = (byte[])dnsProbe.Clone();
        refused[2] = 0x80; refused[3] = 0x05;      // response, REFUSED
        Assert.Equal(5, Protocols.ParseResponse(refused)!.Value.Rcode);

        Assert.Equal("AA:BB:CC:DD:EE:FF", Protocols.NormalizeMac("aa-bb-cc-dd-ee-ff"));
        Assert.Equal("AA:BB:CC:DD:EE:FF", Protocols.NormalizeMac("aabb.ccdd.eeff"));
        Assert.False(Protocols.IsUsableMac("00:00:00:00:00:00"));
        Assert.False(Protocols.IsUsableMac("01:00:5E:00:00:FB"));   // multicast
        Assert.True(Protocols.IsUsableMac("00:15:5d:01:02:03"));
        Assert.Equal("4.3.2.1.in-addr.arpa", Protocols.ReverseName(IPAddress.Parse("1.2.3.4")));
    }

    [Fact]
    public void Linux_arp_table_keeps_complete_entries_only()
    {
        var map = ArpCache.ParseProcNetArp("""
            IP address       HW type     Flags       HW address            Mask     Device
            192.168.1.1      0x1         0x2         10:20:30:40:50:60     *        eth0
            192.168.1.7      0x1         0x0         00:00:00:00:00:00     *        eth0
            192.168.1.9      0x1         0x2         aa:bb:cc:dd:ee:09     *        eth0
            """);
        Assert.Equal(2, map.Count);
        Assert.Equal("AA:BB:CC:DD:EE:09", map[TargetParser.ToUInt(IPAddress.Parse("192.168.1.9"))]);
    }

    // ---- profiles, ports, schedules, targets -------------------------------------------------------------------------

    [Fact]
    public void Port_lists_are_parsed_conservatively()
    {
        var (ports, errors) = ServiceCatalog.ParsePorts("22, 80 443;8000-8003\n9100", 1024);
        Assert.Empty(errors);
        Assert.Equal(new[] { 22, 80, 443, 8000, 8001, 8002, 8003, 9100 }, ports);
        Assert.NotEmpty(ServiceCatalog.ParsePorts("1-65535", 1024).Errors);
        Assert.NotEmpty(ServiceCatalog.ParsePorts("http", 1024).Errors);
        Assert.Equal("Raw printing (JetDirect)", ServiceCatalog.NameOf(9100));
        Assert.Equal("TCP 4711", ServiceCatalog.NameOf(4711));
        // Every category the brief asks for is in the catalogue.
        foreach (var c in new[] { ServiceCatalog.RemoteAdmin, ServiceCatalog.FileSharing, ServiceCatalog.Directory, ServiceCatalog.Database, ServiceCatalog.Web,
                     ServiceCatalog.NetworkMgmt, ServiceCatalog.Printing, ServiceCatalog.Virtualization, ServiceCatalog.Storage, ServiceCatalog.RemoteAccess })
            Assert.Contains(ServiceCatalog.Tcp, e => e.Category == c);
    }

    [Fact]
    public void Schedules_compute_the_next_run()
    {
        var after = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);   // Saturday 15:30 in Kolkata
        var daily = new DiscoverySchedule("daily", "02:30", TimeZone: "Asia/Kolkata");
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 21, 0, 0, TimeSpan.Zero), daily.Next(after));    // 02:30 IST Sunday
        var weekly = new DiscoverySchedule("weekly", "09:00", [1, 3], TimeZone: "UTC");
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero), weekly.Next(after));     // Monday
        var hourly = new DiscoverySchedule("hourly", EveryHours: 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 16, 0, 0, TimeSpan.Zero), hourly.Next(after));
        Assert.NotEmpty(new DiscoverySchedule("weekly", "09:00", []).Validate());
        Assert.NotEmpty(new DiscoverySchedule("daily", "25:00").Validate());
        Assert.Null(new DiscoverySchedule("monthly").Next(after));
        Assert.Equal("Weekly on Mon, Wed at 09:00 (UTC)", weekly.Describe());
    }

    [Fact]
    public void Several_subnets_ranges_and_addresses_in_one_scan_and_ipv6_is_refused_clearly()
    {
        var sg = new ScanSafeguards(["10.0.0.0/8", "192.168.0.0/16"], 70_000, 16);
        var p = TargetParser.Parse("192.168.1.0/24\n192.168.10.0/24, 10.10.0.0/16\n10.20.1.10-10.20.1.50\n10.30.0.5", "192.168.1.1", sg);
        Assert.True(p.IsValid, string.Join("; ", p.Errors));
        // CIDR blocks leave out the network and broadcast addresses.
        Assert.Equal(254 + 254 + 65534 + 41 + 1 - 1, p.TotalAddresses);
        var v6 = TargetParser.Parse("fe80::1\n2001:db8::/64", null, sg);
        Assert.False(v6.IsValid);
        Assert.Contains(v6.Errors, e => e.Contains("IPv6 targets are not scanned yet"));
    }

    // ---- network probe (loopback) -------------------------------------------------------------------------------------

    [Fact]
    public async Task Tcp_service_on_an_address_is_found_and_named()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var prober = new NetworkProber(new ArpCache());
            var ev = await prober.ProbeAsync(IPAddress.Loopback, new ProbePlan([port, 1], [], false, 1500, 0, []), default);
            Assert.Contains(port, ev.OpenPorts);
            Assert.True(ev.Present);
            Assert.Contains(DiscoveryMethods.Tcp, ev.Methods());
            Assert.NotNull(ev.ResponseMs);
        }
        finally { listener.Stop(); }
    }

    // ---- database: profiles, scans, duplicates, evidence ------------------------------------------------------------

    private static LicenseStatus Trial(int devices) => new(LicenseMode.Trial, "trial", null, 14, ["*"], new Dictionary<string, int> { ["devices"] = devices }, null, null);

    [DbFact]
    public async Task Built_in_port_profiles_and_scans_from_network_ranges()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.0.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var db = new ZentriqDbContext(new DbContextOptionsBuilder<ZentriqDbContext>().UseNpgsql(ds).Options);
        await using (var conn = await ds.OpenConnectionAsync())
        {
            var profiles = await ScanFactory.PortProfilesAsync(conn, default);
            Assert.Equal(5, profiles.Count(p => p.Builtin));   // Standard, Quick, Infrastructure, Servers; AI services (build 176)
            var std = Assert.Single(profiles, p => p.IsDefault);
            Assert.Equal("Standard", std.Name);
            Assert.Contains(9100, std.TcpPorts);
            Assert.Contains("mdns", std.UdpProbes);
            await using var net = new NpgsqlCommand("INSERT INTO zentriq.discovery_networks (name, targets, exclusions, vlan, segment) VALUES ('Pune LAN', '192.168.10.0/24', '192.168.10.1', 10, 'Office')", conn);
            await net.ExecuteNonQueryAsync();
        }
        var netId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM zentriq.discovery_networks").FirstAsync();
        var jobs = new JobQueue(ds);
        var r = await ScanFactory.CreateAsync(new ScanRequest("ci", "list", "10.1.1.1", null, null, null, null, NetworkIds: [netId]), null, null, db, jobs, default);
        Assert.True(r.Ok, string.Join("; ", r.Errors));
        var cfg = System.Text.Json.JsonSerializer.Deserialize<ScanConfig>(r.Scan!.Config, ScanFactory.JsonOpts)!;
        Assert.Equal("Standard", cfg.PortProfileName);
        Assert.Contains("ssdp", cfg.UdpProbes!);
        Assert.Contains("192.168.10.0/24", cfg.TargetsText);
        Assert.Contains("192.168.10.1", cfg.ExcludeText);
        Assert.Equal(1 + 254 - 1, r.Scan.TotalTargets);
        // Explicit ports through the API (earlier builds' callers) keep working.
        var legacy = await ScanFactory.CreateAsync(new ScanRequest("api", "single", "10.1.1.2", null, null, null, [22, 443]), null, null, db, jobs, default);
        Assert.True(legacy.Ok);
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<ScanConfig>(legacy.Scan!.Config, ScanFactory.JsonOpts)!.UdpProbes);
        var bad = await ScanFactory.CreateAsync(new ScanRequest("v6", "list", "fe80::1", null, null, null, null), null, null, db, jobs, default, validateOnly: true);
        Assert.False(bad.Ok);
    }

    [DbFact]
    public async Task Devices_are_matched_by_mac_address_and_ip_is_only_evidence()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.0.0-test");
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        var assets = new DiscoveryAssets(ds, new LicensingService(null!, null!, null!, null!, null!));
        var none = new Fingerprint();
        var ip1 = IPAddress.Parse("10.5.0.10");
        var ip2 = IPAddress.Parse("10.5.0.11");

        // A device found at two addresses (two adapters, same MAC on a multi-homed device or a DHCP move): one asset.
        var a = await assets.ReconcileAsync(ip1, "nas01", "00:11:32:aa:bb:cc", [445, 5000], none, Trial(50), true, default);
        Assert.True(a.Created);
        var b = await assets.ReconcileAsync(ip2, null, "00-11-32-AA-BB-CC", [445], none, Trial(50), true, default);
        Assert.False(b.Created);
        Assert.Equal(a.Id, b.Id);
        // Discovered again (re-run): same asset, nothing new.
        var again = await assets.ReconcileAsync(ip1, "nas01", "00:11:32:AA:BB:CC", [445, 5000], none, Trial(50), true, default);
        Assert.Equal(a.Id, again.Id);
        Assert.False(again.Created);
        // Another device now holds the first address (different MAC): a new asset, not the old one.
        var other = await assets.ReconcileAsync(ip1, null, "3c:52:82:01:02:03", [9100], none, Trial(50), true, default);
        Assert.True(other.Created);
        Assert.NotEqual(a.Id, other.Id);
        // A device without MAC at an address that has a device: matched by the address.
        var noMac = await assets.ReconcileAsync(ip2, null, null, [445], none, Trial(50), true, default);
        Assert.Equal(a.Id, noMac.Id);

        await using (var cmd = ds.CreateCommand("SELECT count(*)::int FROM zentriq.assets"))
            Assert.Equal(2, (int)(await cmd.ExecuteScalarAsync())!);
        await using (var cmd = ds.CreateCommand("SELECT count(*)::int FROM zentriq.asset_addresses WHERE asset_id = @a"))
        {
            cmd.Parameters.AddWithValue("a", a.Id!.Value);
            Assert.Equal(2, (int)(await cmd.ExecuteScalarAsync())!);
        }

        // Per-address evidence: first and last seen move only when something answered.
        var scanId = Guid.NewGuid();
        await using (var s = ds.CreateCommand("INSERT INTO zentriq.discovery_scans (id, name, scan_type, config) VALUES (@id, 't', 'list', '{}')"))
        {
            s.Parameters.AddWithValue("id", scanId);
            await s.ExecuteNonQueryAsync();
        }
        var seen = new ResultRow(scanId, "10.5.0.10", ip1, "nas01", "inventory_unavailable", [445], "x", 10, false, a.Id, Reachability: Reachability.Online,
            Methods: ["tcp", "arp"], ResponseMs: 2, Mac: "00:11:32:aa:bb:cc", Services: [new ServiceSeen(445, "tcp", "SMB file sharing", ServiceCatalog.FileSharing, null)]);
        await assets.RecordResultAsync(seen, default);
        await assets.RecordAddressAsync(seen, true, default);
        await assets.RecordAddressAsync(seen with { Reachability = Reachability.Unresponsive, AssetId = null, Methods = [] }, false, default);
        await using (var cmd = ds.CreateCommand("SELECT reachability, asset_id, first_seen_at IS NOT NULL, last_seen_at IS NOT NULL, times_seen, host(ip) FROM zentriq.discovered_addresses"))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            Assert.True(await r.ReadAsync());
            Assert.Equal("unresponsive", r.GetString(0));
            Assert.Equal(a.Id, r.GetGuid(1));       // kept from when it answered
            Assert.True(r.GetBoolean(2));
            Assert.True(r.GetBoolean(3));
            Assert.Equal(1, r.GetInt32(4));
        }
        // The stored result carries the new evidence columns; recording it again (resumed scan) changes nothing.
        await assets.RecordResultAsync(seen with { Detail = "second" }, default);
        await using (var cmd = ds.CreateCommand("SELECT reachability, methods, response_ms, upper(mac_address::text), services ->> 0, detail FROM zentriq.scan_results"))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            Assert.True(await r.ReadAsync());
            Assert.Equal("online", r.GetString(0));
            Assert.Equal(new[] { "tcp", "arp" }, r.GetFieldValue<string[]>(1));
            Assert.Equal(2, r.GetInt32(2));
            Assert.Equal("00:11:32:AA:BB:CC", r.GetString(3));
            Assert.Contains("SMB", r.GetString(4));
            Assert.Equal("x", r.GetString(5));
            Assert.False(await r.ReadAsync());
        }
        await assets.RecordCancelledAsync(scanId, ["10.5.0.10", "10.5.0.12", "10.5.0.13"], default);
        await using (var cmd = ds.CreateCommand("SELECT count(*)::int FROM zentriq.scan_results WHERE status = 'cancelled'"))
            Assert.Equal(2, (int)(await cmd.ExecuteScalarAsync())!);
    }

    [DbFact]
    public async Task Inventory_keeps_the_device_addresses_used_by_scans()
    {
        await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.0.0-test");
        await using var conn = new NpgsqlConnection(_db.AppConnection);
        await conn.OpenAsync();
        var store = new InventoryStore(new LicensingService(null!, null!, null!, null!, null!));
        var doc = new InventoryDocument { Source = "agent", CollectorVersion = "test" };
        doc.Device.Hostname = "LAPTOP-9";
        doc.Device.Category = "endpoint";
        doc.Os.Family = "windows";
        doc.Os.Name = "Windows 11";
        doc.Network.Add(new NetworkAdapter { Name = "Wi-Fi", Mac = "aa-bb-cc-00-00-09", Ipv4 = ["10.7.0.9", "169.254.1.1"] });
        doc.Network.Add(new NetworkAdapter { Name = "Ethernet", Mac = "aa:bb:cc:00:00:10", Ipv4 = ["10.8.0.9/24"] });
        var r = await store.ApplyAsync(conn, doc, new MatchHints(), Trial(10), default);
        await using var cmd = new NpgsqlCommand("SELECT host(ip), upper(mac_address::text) FROM zentriq.asset_addresses WHERE asset_id = @a AND source = 'inventory' ORDER BY ip", conn);
        cmd.Parameters.AddWithValue("a", r.AssetId!.Value);
        var rows = new List<string>();
        await using (var rd = await cmd.ExecuteReaderAsync()) while (await rd.ReadAsync()) rows.Add($"{rd.GetString(0)} {rd.GetString(1)}");
        Assert.Equal(new[] { "10.7.0.9 AA:BB:CC:00:00:09", "10.8.0.9 AA:BB:CC:00:00:10" }, rows);
    }
}
