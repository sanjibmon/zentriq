using Npgsql;
using NpgsqlTypes;

namespace Zentriq.Infrastructure.Inventory;

public sealed record TopoDevice(Guid Id, string? Type, bool Managed);
public sealed record TopoNeighbor(Guid AssetId, string Protocol, int? LocalIfIndex, string? LocalPort, Guid? RemoteAssetId,
    string? RemoteName, string? RemoteChassisId, string? RemoteAddress, string? RemotePort, IReadOnlyList<string> Capabilities);
public sealed record TopoPort(Guid AssetId, int IfIndex, string? Name, string? Description, string? Alias, int? Vlan, IReadOnlyList<int> Vlans);
public sealed record TopoEndpoint(Guid SwitchId, int IfIndex, string? Port, Guid EndpointId, int? Vlan, bool BehindUnmanaged);
public sealed record TopoLink(Guid AssetId, int IfIndex, string? Port, Guid? PeerAssetId, string PeerKey, string? PeerName, int? PeerIfIndex,
    string? PeerPort, string Kind, IReadOnlyList<string> Evidence, string Confidence, IReadOnlyList<int> Vlans, int? NativeVlan);

/// <summary>
/// Network topology: physical links between devices, each backed by evidence.
/// <list type="bullet">
/// <item>LLDP / CDP neighbours: a link both devices report (each naming the other and the ports agreeing) is
/// <c>confirmed</c>; a link only one side reports is <c>reported</c> (the other side is not managed, not in the inventory,
/// or does not run the protocol).</item>
/// <item>A wireless controller's access-point table: controller → access point, <c>reported</c>.</item>
/// <item>The MAC address table: an inventoried device learned on an access port of a switch (the edge-most port, as in
/// Connected Devices) is linked to that port, <c>learned</c>. Devices behind an unmanaged switch say so.</item>
/// </list>
/// No link is created without one of these: devices on the same subnet, or a router that has a device in its ARP table,
/// are not linked. VLANs on a link are the VLANs both ports carry; the native VLAN is the access / PVID both share.
/// </summary>
public static class TopologyStore
{
    private sealed class Half
    {
        public Guid A; public int AIf; public string? APort;
        public Guid? B; public string BKey = ""; public string? BName; public int? BIf; public string? BPort;
        public SortedSet<string> Protocols = new(StringComparer.Ordinal);
        public IReadOnlyList<string> Caps = [];
        public bool Used;
    }

    private static readonly string[] RoleOrder = ["firewall", "vpn_gateway", "load_balancer", "router", "wireless_controller", "switch", "access_point", "network", "endpoint"];

    public static string Role(string? type, IReadOnlyList<string>? caps = null)
    {
        if (type is "firewall" or "vpn_gateway" or "load_balancer" or "router" or "wireless_controller" or "switch" or "access_point") return type;
        if (type is "network" or null)
        {
            caps ??= [];
            if (caps.Contains("router")) return "router";
            if (caps.Contains("wlan-ap")) return "access_point";
            if (caps.Contains("bridge") || caps.Contains("repeater")) return "switch";
            if (type is null && caps.Count > 0) return "endpoint";
            return type is null ? "endpoint" : "network";
        }
        return "endpoint";
    }

    public static string Kind(string a, string b)
    {
        var ia = Array.IndexOf(RoleOrder, a); var ib = Array.IndexOf(RoleOrder, b);
        return ia <= ib ? a + "-" + b : b + "-" + a;
    }

    /// <summary>The interface a neighbour's port text names on a device (name, description or alias; case-insensitive).</summary>
    private static int? FindPort(Dictionary<Guid, List<TopoPort>> ports, Guid asset, string? port)
    {
        if (string.IsNullOrWhiteSpace(port) || !ports.TryGetValue(asset, out var list)) return null;
        var p = port.Trim();
        return list.FirstOrDefault(x => string.Equals(x.Name, p, StringComparison.OrdinalIgnoreCase))?.IfIndex
            ?? list.FirstOrDefault(x => string.Equals(x.Description, p, StringComparison.OrdinalIgnoreCase))?.IfIndex
            ?? list.FirstOrDefault(x => string.Equals(x.Alias, p, StringComparison.OrdinalIgnoreCase))?.IfIndex
            ?? (int.TryParse(p, out var n) && list.Any(x => x.IfIndex == n) ? (int?)n : null);
    }

    public static List<TopoLink> Build(IReadOnlyList<TopoDevice> devices, IReadOnlyList<TopoNeighbor> neighbors, IReadOnlyList<TopoPort> portList, IReadOnlyList<TopoEndpoint> endpoints)
    {
        var dev = devices.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());
        var ports = portList.GroupBy(p => p.AssetId).ToDictionary(g => g.Key, g => g.ToList());
        var portByKey = portList.GroupBy(p => (p.AssetId, p.IfIndex)).ToDictionary(g => g.Key, g => g.First());

        // 1. Half-edges from each device's own neighbour table; LLDP and CDP for the same neighbour on the same port merge.
        var halves = new Dictionary<(Guid, int, string), Half>();
        foreach (var n in neighbors)
        {
            if (n.RemoteAssetId == n.AssetId) continue;
            var ident = n.RemoteChassisId ?? n.RemoteName?.Split('.')[0] ?? n.RemoteAddress;
            if (n.RemoteAssetId is null && string.IsNullOrWhiteSpace(ident)) continue;   // nothing identifies the neighbour
            var key = n.RemoteAssetId?.ToString() ?? "n:" + ident!.Trim().ToLowerInvariant();
            var localIf = n.LocalIfIndex ?? FindPort(ports, n.AssetId, n.LocalPort) ?? 0;
            if (!halves.TryGetValue((n.AssetId, localIf, key), out var h))
            {
                h = new Half
                {
                    A = n.AssetId, AIf = localIf, APort = n.Protocol == "wlc" ? null : n.LocalPort, B = n.RemoteAssetId, BKey = key,
                    BName = n.RemoteAssetId is null ? (n.RemoteName ?? n.RemoteChassisId ?? n.RemoteAddress) : null,
                    BIf = n.RemoteAssetId is { } r ? FindPort(ports, r, n.RemotePort) : null, BPort = n.RemotePort, Caps = n.Capabilities,
                };
                halves[(n.AssetId, localIf, key)] = h;
            }
            h.Protocols.Add(n.Protocol);
            h.BPort ??= n.RemotePort;
            if (h.BIf is null && n.RemoteAssetId is { } r2) h.BIf = FindPort(ports, r2, n.RemotePort);
            if (h.Caps.Count == 0) h.Caps = n.Capabilities;
        }

        var links = new List<TopoLink>();
        string RoleOf(Guid? id, IReadOnlyList<string> caps) =>
            id is { } g && dev.TryGetValue(g, out var d) ? Role(d.Type ?? (d.Managed ? "network" : null), caps) : Role(null, caps);

        // 2. Pair the two halves of a link between inventoried devices: B's table names A, and the ports agree.
        foreach (var pair in halves.Values.Where(x => x.B is not null).GroupBy(x => x.A.CompareTo(x.B!.Value) < 0 ? (x.A, x.B!.Value) : (x.B!.Value, x.A)))
        {
            var lo = pair.Where(x => x.A == pair.Key.Item1).ToList();
            var hi = pair.Where(x => x.A == pair.Key.Item2).ToList();
            var candidates = new List<(Half L, Half H, int Score)>();
            foreach (var l in lo)
                foreach (var h in hi)
                {
                    var lSaysH = l.BIf is { } x ? (x == h.AIf ? 1 : -9) : 0;     // lo's table names hi's port
                    var hSaysL = h.BIf is { } y ? (y == l.AIf ? 1 : -9) : 0;
                    var score = lSaysH + hSaysL;
                    if (score < 0) continue;                                      // the ports contradict each other: different links
                    if (score == 0 && (lo.Count > 1 || hi.Count > 1)) continue;   // nothing ties them and there are several: do not guess
                    candidates.Add((l, h, score));
                }
            foreach (var (l, h, _) in candidates.OrderByDescending(c => c.Score))
            {
                if (l.Used || h.Used) continue;
                l.Used = h.Used = true;
                var ev = l.Protocols.Select(p => p + ":a").Concat(h.Protocols.Select(p => p + ":b")).ToList();
                links.Add(Link(l.A, l.AIf, l.APort ?? h.BPort, l.B, l.BKey, null, h.AIf == 0 ? l.BIf : h.AIf, h.APort ?? l.BPort,
                    Kind(RoleOf(l.A, []), RoleOf(l.B, l.Caps)), ev, "confirmed", portByKey));
            }
        }
        // 3. Links only one side reports.
        foreach (var h in halves.Values.Where(x => !x.Used))
            links.Add(Link(h.A, h.AIf, h.APort, h.B, h.BKey, h.BName, h.BIf, h.BPort,
                Kind(RoleOf(h.A, []), RoleOf(h.B, h.Caps)), h.Protocols.Select(p => p + ":a").ToList(), "reported", portByKey));

        // 4. Endpoints from the MAC address table (one port per device: the edge-most, chosen by Connected Devices).
        var existing = links.ToLookup(l => (l.AssetId, l.PeerAssetId));
        foreach (var e in endpoints.GroupBy(x => x.EndpointId).Select(g => g.First()))
        {
            if (e.EndpointId == e.SwitchId) continue;
            var same = existing[(e.SwitchId, (Guid?)e.EndpointId)].Concat(existing[(e.EndpointId, (Guid?)e.SwitchId)]).FirstOrDefault();
            if (same is not null)
            {
                // An LLDP neighbour (IP phone, access point) that is also learned on the port: the MAC table agrees.
                var i = links.IndexOf(same);
                links[i] = same with { Evidence = same.Evidence.Append("mac:" + (same.AssetId == e.SwitchId ? "a" : "b")).Distinct().ToList() };
                continue;
            }
            var ev = new List<string> { "mac:a" };
            if (e.BehindUnmanaged) ev.Add("unmanaged");
            var role = RoleOf(e.EndpointId, []);
            links.Add(new TopoLink(e.SwitchId, e.IfIndex, e.Port, e.EndpointId, e.EndpointId.ToString(), null, null, null,
                Kind(RoleOf(e.SwitchId, []), role), ev, "learned", e.Vlan is > 0 ? new[] { e.Vlan.Value } : Array.Empty<int>(), e.Vlan is > 0 ? e.Vlan : null));
        }
        return links;
    }

    private static TopoLink Link(Guid a, int aIf, string? aPort, Guid? b, string bKey, string? bName, int? bIf, string? bPort, string kind,
        List<string> evidence, string confidence, Dictionary<(Guid, int), TopoPort> ports)
    {
        ports.TryGetValue((a, aIf), out var pa);
        TopoPort? pb = null;
        if (b is { } bid && bIf is { } bi) ports.TryGetValue((bid, bi), out pb);
        IReadOnlyList<int> va = pa?.Vlans ?? [], vb = pb?.Vlans ?? [];
        IReadOnlyList<int> vlans;
        if (va.Count > 0 && vb.Count > 0)
        {
            vlans = va.Intersect(vb).OrderBy(x => x).ToList();
            if (vlans.Count == 0) evidence.Add("vlan_mismatch");
        }
        else vlans = (va.Count > 0 ? va : vb).OrderBy(x => x).ToList();
        int? native;
        if (pa?.Vlan is { } x1 && pb?.Vlan is { } x2) native = x1 == x2 ? x1 : null;
        else native = pa?.Vlan ?? pb?.Vlan;
        if (native is not > 0) native = null;
        return new TopoLink(a, aIf, aPort ?? pa?.Name, b, bKey, bName, bIf, bPort ?? pb?.Name, kind, evidence, confidence, vlans, native);
    }

    /// <summary>Rebuilds network_links from the neighbour tables, ports and connected devices (after a full network refresh).</summary>
    public static async Task RebuildAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        var devices = new List<TopoDevice>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT a.id, a.device_type, nd.asset_id IS NOT NULL FROM zentriq.assets a LEFT JOIN zentriq.network_devices nd ON nd.asset_id = a.id
             WHERE a.status = 'active' AND (nd.asset_id IS NOT NULL OR a.category = 'network_device'
                OR EXISTS (SELECT 1 FROM zentriq.network_neighbors nb WHERE nb.remote_asset_id = a.id)
                OR EXISTS (SELECT 1 FROM zentriq.network_endpoints e WHERE e.asset_id = a.id))
            """, conn, tx) { CommandTimeout = 120 })
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) devices.Add(new TopoDevice(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetBoolean(2)));

        var neighbors = new List<TopoNeighbor>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT nb.asset_id, nb.protocol, nb.local_if_index, nb.local_port, ra.id, nb.remote_name, nb.remote_chassis_id, host(nb.remote_address), nb.remote_port, nb.capabilities
              FROM zentriq.network_neighbors nb JOIN zentriq.assets a ON a.id = nb.asset_id AND a.status = 'active'
              LEFT JOIN zentriq.assets ra ON ra.id = nb.remote_asset_id AND ra.status = 'active'
            """, conn, tx) { CommandTimeout = 120 })
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                neighbors.Add(new TopoNeighbor(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2), Str(r, 3), r.IsDBNull(4) ? null : r.GetGuid(4),
                    Str(r, 5), Str(r, 6), Str(r, 7), Str(r, 8), r.IsDBNull(9) ? Array.Empty<string>() : r.GetFieldValue<string[]>(9)));

        var ports = new List<TopoPort>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT i.asset_id, i.if_index, i.name, i.description, i.alias, i.vlan, i.vlans FROM zentriq.network_interfaces i
              JOIN zentriq.assets a ON a.id = i.asset_id AND a.status = 'active'
             WHERE i.type IS DISTINCT FROM 'loopback'
            """, conn, tx) { CommandTimeout = 120 })
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                ports.Add(new TopoPort(r.GetGuid(0), r.GetInt32(1), Str(r, 2), Str(r, 3), Str(r, 4), r.IsDBNull(5) ? null : r.GetInt32(5), r.IsDBNull(6) ? Array.Empty<int>() : r.GetFieldValue<int[]>(6)));

        var endpoints = new List<TopoEndpoint>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT e.switch_id, e.if_index, e.port, e.asset_id, e.vlan, e.behind_unmanaged
              FROM zentriq.network_endpoints e
              JOIN zentriq.assets a ON a.id = e.asset_id AND a.status = 'active'
              JOIN zentriq.assets s ON s.id = e.switch_id AND s.status = 'active'
             WHERE e.if_index IS NOT NULL AND e.last_seen > now() - interval '30 days'
             ORDER BY e.asset_id, e.last_seen DESC
            """, conn, tx) { CommandTimeout = 120 })
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                endpoints.Add(new TopoEndpoint(r.GetGuid(0), r.GetInt32(1), Str(r, 2), r.GetGuid(3), r.IsDBNull(4) ? null : r.GetInt32(4), !r.IsDBNull(5) && r.GetBoolean(5)));

        var links = Build(devices, neighbors, ports, endpoints)
            .GroupBy(l => (l.AssetId, l.IfIndex, l.PeerKey)).Select(g => g.First()).Take(100_000).ToList();

        await using (var del = new NpgsqlCommand("""
            CREATE TEMP TABLE IF NOT EXISTS zq_link_seen ON COMMIT DROP AS SELECT asset_id, if_index, peer_key, first_seen FROM zentriq.network_links WITH NO DATA;
            TRUNCATE zq_link_seen;
            INSERT INTO zq_link_seen SELECT asset_id, if_index, peer_key, first_seen FROM zentriq.network_links;
            -- The same link seen from the other side earlier keeps its first-seen time.
            INSERT INTO zq_link_seen SELECT peer_asset_id, COALESCE(peer_if_index, 0), asset_id::text, first_seen FROM zentriq.network_links WHERE peer_asset_id IS NOT NULL;
            DELETE FROM zentriq.network_links;
            """, conn, tx) { CommandTimeout = 120 })
            await del.ExecuteNonQueryAsync(ct);
        if (links.Count == 0) return;
        await using var ins = new NpgsqlCommand("""
            INSERT INTO zentriq.network_links (asset_id, if_index, port, peer_asset_id, peer_key, peer_name, peer_if_index, peer_port, kind, evidence, confidence, vlans, native_vlan, first_seen, last_seen)
            SELECT x.a, x.i, x.p, x.pa, x.pk, x.pn, x.pi, x.pp, x.k,
                   CASE WHEN x.ev IS NULL OR x.ev = '' THEN '{}'::text[] ELSE string_to_array(x.ev, ',') END, x.c,
                   CASE WHEN x.vs IS NULL OR x.vs = '' THEN '{}'::integer[] ELSE string_to_array(x.vs, ',')::integer[] END, x.nv,
                   COALESCE((SELECT min(s.first_seen) FROM zq_link_seen s WHERE s.asset_id = x.a AND s.if_index = x.i AND s.peer_key = x.pk),
                            (SELECT min(s.first_seen) FROM zq_link_seen s WHERE x.pa IS NOT NULL AND s.asset_id = x.pa AND s.peer_key = x.a::text
                                AND s.if_index = COALESCE(x.pi, 0)), now()), now()
              FROM unnest(@a, @i, @p, @pa, @pk, @pn, @pi, @pp, @k, @ev, @c, @vs, @nv) AS x(a, i, p, pa, pk, pn, pi, pp, k, ev, c, vs, nv)
            ON CONFLICT (asset_id, if_index, peer_key) DO NOTHING
            """, conn, tx) { CommandTimeout = 120 };
        ins.Parameters.AddWithValue("a", links.Select(l => l.AssetId).ToArray());
        ins.Parameters.AddWithValue("i", links.Select(l => l.IfIndex).ToArray());
        ins.Parameters.Add(Texts("p", links.Select(l => Trunc(l.Port, 200))));
        ins.Parameters.Add(new NpgsqlParameter("pa", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = links.Select(l => l.PeerAssetId).ToArray() });
        ins.Parameters.Add(Texts("pk", links.Select(l => Trunc(l.PeerKey, 200))));
        ins.Parameters.Add(Texts("pn", links.Select(l => Trunc(l.PeerName, 255))));
        ins.Parameters.Add(new NpgsqlParameter("pi", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = links.Select(l => l.PeerIfIndex).ToArray() });
        ins.Parameters.Add(Texts("pp", links.Select(l => Trunc(l.PeerPort, 200))));
        ins.Parameters.Add(Texts("k", links.Select(l => l.Kind)));
        ins.Parameters.Add(Texts("ev", links.Select(l => string.Join(",", l.Evidence))));
        ins.Parameters.Add(Texts("c", links.Select(l => l.Confidence)));
        ins.Parameters.Add(Texts("vs", links.Select(l => l.Vlans.Count == 0 ? null : string.Join(",", l.Vlans.Take(4094)))));
        ins.Parameters.Add(new NpgsqlParameter("nv", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = links.Select(l => l.NativeVlan).ToArray() });
        await ins.ExecuteNonQueryAsync(ct);
    }

    private static string? Str(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
    private static NpgsqlParameter Texts(string name, IEnumerable<string?> values) =>
        new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values.ToArray() };
}
