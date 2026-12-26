using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Inventory;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Network topology (build 174): devices, the evidence-backed links between them (network_links), VLANs, subnets and
/// connected endpoints, filtered by VLAN, subnet or location; and the SNMP vendor profiles (built-in and custom).
/// </summary>
public static class NetworkTopologyEndpoints
{
    public sealed record VendorProfileBody(string Name, string? Vendor, string SysObjectPrefix, string? DeviceType, string? ModelOid,
        string? SerialOid, string? FirmwareOid, string? FirmwareRegex, bool? Enabled);
    public sealed record MatchBody(string? SysObjectId, string? SysDescr);

    private sealed class Node
    {
        public string Key = ""; public Guid? AssetId; public string Name = ""; public string? Type; public string Role = "endpoint";
        public string? Category, Manufacturer, Model, Serial, Firmware, Ip, Location, SysObjectId, VendorProfile, SnmpVersion, SysLocation, SysContact;
        public Guid? LocationId; public bool Managed; public bool InInventory; public DateTimeOffset? LastBoot;
        public int PortsTotal, PortsUp; public int[] Vlans = []; public string[] Subnets = []; public JsonElement? Facts;
    }

    public static void MapNetworkTopologyEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/network").WithTags("Network topology").RequireModule(Modules.Inventory);

        g.MapGet("/topology", async (NpgsqlDataSource ds, bool? endpoints, int? vlan, string? subnet, Guid? locationId, CancellationToken ct) =>
        {
            System.Net.IPNetwork? net = null;
            if (!string.IsNullOrWhiteSpace(subnet))
            {
                if (!System.Net.IPNetwork.TryParse(subnet.Trim(), out var n)) return Validation.Problem("subnet", "Give a subnet in CIDR notation, e.g. 10.1.20.0/24.");
                net = n;
            }
            var nodes = new Dictionary<string, Node>();
            await using (var cmd = ds.CreateCommand("""
                WITH ids AS (
                    SELECT a.id FROM zentriq.assets a LEFT JOIN zentriq.network_devices nd ON nd.asset_id = a.id
                     WHERE a.status = 'active' AND (a.category = 'network_device' OR nd.asset_id IS NOT NULL)
                    UNION SELECT l.asset_id FROM zentriq.network_links l
                    UNION SELECT l.peer_asset_id FROM zentriq.network_links l WHERE l.peer_asset_id IS NOT NULL)
                SELECT a.id, COALESCE(a.hostname, zentriq.asset_ipv4(a.id), host(a.primary_ip)), a.device_type, a.category, a.manufacturer, a.model,
                       a.serial_number, d.document->'os'->>'version', COALESCE(zentriq.asset_ipv4(a.id), host(a.primary_ip)), loc.name, a.location_id,
                       nd.asset_id IS NOT NULL, nd.snmp_version, nd.sys_object_id, nd.vendor_profile_name, COALESCE(nd.vendor_facts, '[]')::text,
                       d.document->'os'->>'lastBoot', d.document->'device'->>'location', d.document->'device'->>'contact',
                       COALESCE(nd.ports_total, 0), COALESCE(nd.ports_up, 0),
                       (SELECT array_agg(DISTINCT v.vlan_id) FROM zentriq.network_vlans v WHERE v.asset_id = a.id),
                       (SELECT array_agg(DISTINCT s.net::text) FROM zentriq.network_interfaces i CROSS JOIN LATERAL unnest(i.subnets) AS s(net) WHERE i.asset_id = a.id)
                  FROM ids JOIN zentriq.assets a ON a.id = ids.id AND a.status = 'active'
                  LEFT JOIN zentriq.network_devices nd ON nd.asset_id = a.id
                  LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = a.id
                  LEFT JOIN zentriq.locations loc ON loc.id = a.location_id
                 LIMIT 6000
                """))
            {
                cmd.CommandTimeout = 60;
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var id = r.GetGuid(0);
                    var type = Str(r, 2);
                    var managed = r.GetBoolean(11);
                    var nd = new Node
                    {
                        Key = id.ToString(), AssetId = id, Name = Str(r, 1) ?? id.ToString()[..8], Type = type ?? (managed ? "network" : null), Category = Str(r, 3),
                        Manufacturer = Str(r, 4), Model = Str(r, 5), Serial = Str(r, 6), Firmware = Str(r, 7), Ip = Str(r, 8), Location = Str(r, 9),
                        LocationId = r.IsDBNull(10) ? null : r.GetGuid(10), Managed = managed, InInventory = true, SnmpVersion = Str(r, 12), SysObjectId = Str(r, 13),
                        VendorProfile = Str(r, 14), Facts = JsonDocument.Parse(r.GetString(15)).RootElement.Clone(),
                        LastBoot = DateTimeOffset.TryParse(Str(r, 16), out var lb) ? lb : null, SysLocation = Str(r, 17), SysContact = Str(r, 18),
                        PortsTotal = r.GetInt32(19), PortsUp = r.GetInt32(20),
                        Vlans = r.IsDBNull(21) ? Array.Empty<int>() : r.GetFieldValue<int[]>(21).OrderBy(x => x).ToArray(),
                        Subnets = r.IsDBNull(22) ? Array.Empty<string>() : r.GetFieldValue<string[]>(22).OrderBy(x => x).ToArray(),
                    };
                    nd.Role = TopologyStore.Role(nd.Type);
                    if (nd.Category is not "network_device" && !managed && nd.Role == "network") nd.Role = "endpoint";
                    nodes[nd.Key] = nd;
                }
            }

            var links = new List<Dictionary<string, object?>>();
            await using (var cmd = ds.CreateCommand("""
                SELECT l.id, l.asset_id, l.if_index, l.port, l.peer_asset_id, l.peer_key, l.peer_name, l.peer_port, l.kind, l.evidence, l.confidence,
                       l.vlans, l.native_vlan, l.first_seen, l.last_seen, i.speed_mbps, i.oper
                  FROM zentriq.network_links l
                  JOIN zentriq.assets a ON a.id = l.asset_id AND a.status = 'active'
                  LEFT JOIN zentriq.assets p ON p.id = l.peer_asset_id
                  LEFT JOIN zentriq.network_interfaces i ON i.asset_id = l.asset_id AND i.if_index = l.if_index
                 WHERE (l.peer_asset_id IS NULL OR p.status = 'active')
                 ORDER BY l.id LIMIT 30000
                """))
            {
                cmd.CommandTimeout = 60;
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var a = r.GetGuid(1).ToString();
                    var peerKey = r.IsDBNull(4) ? r.GetString(5) : r.GetGuid(4).ToString();
                    var kind = r.GetString(8);
                    if (!nodes.TryGetValue(a, out var an)) continue;
                    if (!nodes.ContainsKey(peerKey))
                    {
                        if (!r.IsDBNull(4)) continue;   // an inventoried peer outside this user's scope
                        var parts = kind.Split('-');
                        var peerRole = parts.Length == 2 ? (parts[0] == an.Role ? parts[1] : parts[0]) : "network";
                        nodes[peerKey] = new Node { Key = peerKey, Name = Str(r, 6) ?? peerKey[2..], Role = peerRole, InInventory = false };
                    }
                    links.Add(new Dictionary<string, object?>
                    {
                        ["id"] = r.GetInt64(0), ["a"] = a, ["b"] = peerKey, ["aPort"] = Str(r, 3), ["aIfIndex"] = r.GetInt32(2), ["bPort"] = Str(r, 7),
                        ["kind"] = kind, ["evidence"] = r.GetFieldValue<string[]>(9), ["confidence"] = r.GetString(10),
                        ["vlans"] = r.GetFieldValue<int[]>(11), ["nativeVlan"] = r.IsDBNull(12) ? null : (object)r.GetInt32(12),
                        ["firstSeen"] = r.GetFieldValue<DateTimeOffset>(13), ["lastSeen"] = r.GetFieldValue<DateTimeOffset>(14),
                        ["speedMbps"] = r.IsDBNull(15) ? null : (object)r.GetInt64(15), ["oper"] = Str(r, 16),
                    });
                }
            }

            // Filters: endpoints, VLAN, subnet, location. A filtered view keeps the matching devices and their direct links.
            bool IsEndpointLink(Dictionary<string, object?> l) => ((string)l["kind"]!).EndsWith("-endpoint", StringComparison.Ordinal) || (string)l["kind"]! == "endpoint-endpoint";
            if (endpoints != true) links = links.Where(l => !IsEndpointLink(l)).ToList();
            HashSet<string>? keep = null;
            if (vlan is { } vl)
            {
                keep = nodes.Values.Where(n => n.Vlans.Contains(vl)).Select(n => n.Key).ToHashSet();
                links = links.Where(l => ((int[])l["vlans"]!).Contains(vl) || (l["nativeVlan"] as int?) == vl).ToList();
                foreach (var l in links) { keep.Add((string)l["a"]!); keep.Add((string)l["b"]!); }
            }
            if (net is { } subnetNet)
            {
                var inNet = nodes.Values.Where(n => n.Ip is { } ip && IPAddress.TryParse(ip, out var addr) && subnetNet.Contains(addr) || n.Subnets.Contains(subnetNet.ToString()))
                    .Select(n => n.Key).ToHashSet();
                keep = keep is null ? inNet : keep.Intersect(inNet).ToHashSet();
            }
            if (locationId is { } loc)
            {
                var atLoc = nodes.Values.Where(n => n.LocationId == loc).Select(n => n.Key).ToHashSet();
                keep = keep is null ? atLoc : keep.Intersect(atLoc).ToHashSet();
            }
            if (keep is not null)
            {
                links = links.Where(l => keep.Contains((string)l["a"]!) || keep.Contains((string)l["b"]!)).ToList();
                foreach (var l in links) { keep.Add((string)l["a"]!); keep.Add((string)l["b"]!); }
            }
            var linked = links.SelectMany(l => new[] { (string)l["a"]!, (string)l["b"]! }).ToHashSet();
            // Show every network device (also without links: they are part of the network) and every linked node.
            var shown = nodes.Values.Where(n => keep is null ? linked.Contains(n.Key) || n.Role != "endpoint" : keep.Contains(n.Key)).Take(3000).ToList();
            var shownKeys = shown.Select(n => n.Key).ToHashSet();
            links = links.Where(l => shownKeys.Contains((string)l["a"]!) && shownKeys.Contains((string)l["b"]!)).ToList();

            var vlans = new List<object>();
            await using (var cmd = ds.CreateCommand("""
                SELECT v.vlan_id, (array_agg(v.name ORDER BY v.name) FILTER (WHERE v.name IS NOT NULL AND v.name <> ''))[1], count(DISTINCT v.asset_id)::int
                  FROM zentriq.network_vlans v JOIN zentriq.assets a ON a.id = v.asset_id AND a.status = 'active'
                 GROUP BY v.vlan_id ORDER BY v.vlan_id LIMIT 4094
                """))
            {
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) vlans.Add(new { id = r.GetInt32(0), name = Str(r, 1), devices = r.GetInt32(2) });
            }
            var subnets = nodes.Values.SelectMany(n => n.Subnets.Select(s => (Subnet: s, n.Key))).GroupBy(x => x.Subnet)
                .Select(x => new { cidr = x.Key, devices = x.Select(y => y.Key).Distinct().Count() }).OrderBy(x => x.cidr, StringComparer.Ordinal).Take(2000).ToList();
            var locations = nodes.Values.Where(n => n.LocationId is not null).GroupBy(n => n.LocationId!.Value)
                .Select(x => new { id = x.Key, name = x.First().Location, devices = x.Count() }).OrderBy(x => x.name).ToList();

            return Results.Json(new
            {
                nodes = shown.Select(n => new
                {
                    key = n.Key, assetId = n.AssetId, name = n.Name, type = n.Type, role = n.Role, inInventory = n.InInventory, managed = n.Managed,
                    manufacturer = n.Manufacturer, model = n.Model, serialNumber = n.Serial, firmware = n.Firmware, ip = n.Ip, location = n.Location,
                    locationId = n.LocationId, snmpVersion = n.SnmpVersion, sysObjectId = n.SysObjectId, vendorProfile = n.VendorProfile,
                    sysLocation = n.SysLocation, sysContact = n.SysContact, lastBoot = n.LastBoot, portsTotal = n.PortsTotal, portsUp = n.PortsUp,
                    vlans = n.Vlans, subnets = n.Subnets, facts = n.Facts,
                    links = links.Count(l => (string)l["a"]! == n.Key || (string)l["b"]! == n.Key),
                }),
                links,
                vlans, subnets, locations,
                counts = new
                {
                    devices = shown.Count(n => n.Role != "endpoint"), endpoints = shown.Count(n => n.Role == "endpoint"), links = links.Count,
                    confirmed = links.Count(l => (string)l["confidence"]! == "confirmed"), reported = links.Count(l => (string)l["confidence"]! == "reported"),
                    learned = links.Count(l => (string)l["confidence"]! == "learned"), truncated = shown.Count >= 3000,
                },
            });
        }).RequireAuthorization(Permissions.AssetsView);

        // ---- SNMP vendor profiles ----------------------------------------------------------------------------------
        g.MapGet("/vendor-profiles", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            var custom = new List<object>();
            await using (var cmd = ds.CreateCommand("""
                SELECT id, name, vendor, sys_object_prefix, device_type, model_oid, serial_oid, firmware_oid, firmware_regex, enabled, updated_at
                  FROM zentriq.snmp_vendor_profiles ORDER BY name
                """))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                    custom.Add(new
                    {
                        id = r.GetGuid(0), name = r.GetString(1), vendor = Str(r, 2), sysObjectPrefix = r.GetString(3), deviceType = Str(r, 4), modelOid = Str(r, 5),
                        serialOid = Str(r, 6), firmwareOid = Str(r, 7), firmwareRegex = Str(r, 8), enabled = r.GetBoolean(9), updatedAt = r.GetFieldValue<DateTimeOffset>(10),
                    });
            return Results.Ok(new
            {
                builtin = SnmpVendorProfiles.Builtin.Select(p => new
                {
                    key = p.Key, name = p.Name, vendor = p.Vendor, objectIdPrefixes = p.ObjectIdPrefixes.Select(x => x.TrimEnd('.')), descrWords = p.DescrWords,
                    types = new[] { p.DefaultType }.Concat(p.TypeByObjectId.Select(t => t.Value)).Concat(p.TypeByDescr.Select(t => t.Value)).Where(t => t is not null).Distinct(),
                    objects = new[] { ("Model", p.ModelOid), ("Serial number", p.SerialOid), ("Firmware", p.FirmwareOid), ("Hardware", p.HardwareOid), ("CPU %", p.CpuOid), ("Memory %", p.MemoryOid) }
                        .Where(x => x.Item2 is not null).Select(x => new { label = x.Item1, oid = x.Item2 })
                        .Concat(p.Facts.Select(f => new { label = f.Label, oid = (string?)f.Oid })),
                    firmwareFromDescr = p.FirmwareFromDescr is not null, modelFromDescr = p.ModelFromDescr is not null,
                    tables = p.Columns.Length > 0 ? "Wireless controller access-point table" : null,
                }),
                custom,
            });
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/vendor-profiles/match", async (MatchBody body, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            var custom = await SnmpProfileStore.LoadAsync(ds, ct);
            var oid = body.SysObjectId?.Trim().TrimStart('.');
            var p = SnmpVendorProfiles.Match(oid, body.SysDescr, null, custom);
            var d = SnmpVendorProfiles.Apply(p, new Dictionary<string, string>(), oid, body.SysDescr);
            return Results.Ok(new
            {
                profile = p?.Key, name = p?.Name, builtin = p?.Builtin, vendor = p?.Vendor is { Length: > 0 } v ? v : SnmpMapper.Vendor(oid), deviceType = d.DeviceType,
                model = d.Model, firmware = d.Firmware ?? SnmpVendorProfiles.GenericFirmware(body.SysDescr),
            });
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/vendor-profiles", async (VendorProfileBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (Validate(body) is { } bad) return Validation.Problem(bad.Field, bad.Message);
            await using var cmd = ds.CreateCommand("""
                INSERT INTO zentriq.snmp_vendor_profiles (name, vendor, sys_object_prefix, device_type, model_oid, serial_oid, firmware_oid, firmware_regex, enabled, created_by)
                VALUES (@n, @v, @p, @t, @mo, @so, @fo, @fr, @e, @by) RETURNING id
                """);
            Bind(cmd, body);
            cmd.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = (object?)rc.UserId ?? DBNull.Value });
            try
            {
                var id = (Guid)(await cmd.ExecuteScalarAsync(ct))!;
                await rc.AuditAsync("snmp_profile.created", body.Name.Trim(), detail: new { body.SysObjectPrefix, body.DeviceType });
                return Results.Created($"/api/v1/network/vendor-profiles/{id}", new { id });
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Validation.Problem("name", "A profile with this name exists.");
            }
        }).RequireAuthorization(Permissions.ScansProfiles);

        g.MapPut("/vendor-profiles/{id:guid}", async (Guid id, VendorProfileBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (Validate(body) is { } bad) return Validation.Problem(bad.Field, bad.Message);
            await using var cmd = ds.CreateCommand("""
                UPDATE zentriq.snmp_vendor_profiles SET name = @n, vendor = @v, sys_object_prefix = @p, device_type = @t, model_oid = @mo, serial_oid = @so,
                       firmware_oid = @fo, firmware_regex = @fr, enabled = @e, updated_at = now()
                 WHERE id = @id
                """);
            Bind(cmd, body);
            cmd.Parameters.AddWithValue("id", id);
            try
            {
                if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Results.NotFound();
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Validation.Problem("name", "A profile with this name exists.");
            }
            await rc.AuditAsync("snmp_profile.updated", body.Name.Trim(), detail: new { id, body.SysObjectPrefix, body.DeviceType, body.Enabled });
            return Results.NoContent();
        }).RequireAuthorization(Permissions.ScansProfiles);

        g.MapDelete("/vendor-profiles/{id:guid}", async (Guid id, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("DELETE FROM zentriq.snmp_vendor_profiles WHERE id = @id RETURNING name");
            cmd.Parameters.AddWithValue("id", id);
            if (await cmd.ExecuteScalarAsync(ct) is not string name) return Results.NotFound();
            await rc.AuditAsync("snmp_profile.deleted", name, detail: new { id });
            return Results.NoContent();
        }).RequireAuthorization(Permissions.ScansProfiles);
    }

    private static void Bind(NpgsqlCommand cmd, VendorProfileBody b)
    {
        static object Db(string? s) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : (object)s.Trim();
        cmd.Parameters.AddWithValue("n", b.Name.Trim());
        cmd.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Text) { Value = Db(b.Vendor) });
        cmd.Parameters.AddWithValue("p", b.SysObjectPrefix.Trim().TrimStart('.').TrimEnd('.'));
        cmd.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Text) { Value = Db(b.DeviceType) });
        cmd.Parameters.Add(new NpgsqlParameter("mo", NpgsqlDbType.Text) { Value = Db(b.ModelOid?.TrimStart('.')) });
        cmd.Parameters.Add(new NpgsqlParameter("so", NpgsqlDbType.Text) { Value = Db(b.SerialOid?.TrimStart('.')) });
        cmd.Parameters.Add(new NpgsqlParameter("fo", NpgsqlDbType.Text) { Value = Db(b.FirmwareOid?.TrimStart('.')) });
        cmd.Parameters.Add(new NpgsqlParameter("fr", NpgsqlDbType.Text) { Value = Db(b.FirmwareRegex) });
        cmd.Parameters.AddWithValue("e", b.Enabled ?? true);
    }

    public static (string Field, string Message)? Validate(VendorProfileBody b)
    {
        if (string.IsNullOrWhiteSpace(b.Name) || b.Name.Trim().Length > 100) return ("name", "Enter a name (max 100 characters).");
        if (b.Vendor is { Length: > 100 }) return ("vendor", "The vendor name can have at most 100 characters.");
        var prefix = (b.SysObjectPrefix ?? "").Trim().TrimStart('.').TrimEnd('.');
        if (!Regex.IsMatch(prefix, @"^1\.3\.6\.1\.4\.1\.[0-9]+(\.[0-9]+)*$") || prefix.Length > 200)
            return ("sysObjectPrefix", "The sysObjectID prefix must be under 1.3.6.1.4.1 (the vendor's enterprise number), e.g. 1.3.6.1.4.1.12345 or 1.3.6.1.4.1.12345.1.2.");
        if (!string.IsNullOrWhiteSpace(b.DeviceType) && !DeviceTypes.IsKnown(b.DeviceType.Trim())) return ("deviceType", "Unknown device type.");
        foreach (var (field, oid) in new[] { ("modelOid", b.ModelOid), ("serialOid", b.SerialOid), ("firmwareOid", b.FirmwareOid) })
            if (!string.IsNullOrWhiteSpace(oid) && !SnmpVendorProfiles.IsOid(oid, 7)) return (field, $"'{oid.Trim()}' is not a numeric OID (for example 1.3.6.1.4.1.12345.1.1.0).");
        if (!string.IsNullOrWhiteSpace(b.FirmwareRegex))
        {
            if (b.FirmwareRegex.Length > 300) return ("firmwareRegex", "The pattern can have at most 300 characters.");
            try
            {
                var rx = new Regex(b.FirmwareRegex, RegexOptions.None, TimeSpan.FromMilliseconds(200));
                if (rx.GetGroupNumbers().Length < 2) return ("firmwareRegex", "The pattern needs a group in parentheses around the version, e.g. Version ([0-9.]+).");
            }
            catch (ArgumentException ex) { return ("firmwareRegex", "Not a valid pattern: " + ex.Message); }
        }
        if (string.IsNullOrWhiteSpace(b.DeviceType) && string.IsNullOrWhiteSpace(b.ModelOid) && string.IsNullOrWhiteSpace(b.SerialOid)
            && string.IsNullOrWhiteSpace(b.FirmwareOid) && string.IsNullOrWhiteSpace(b.FirmwareRegex))
            return ("deviceType", "Give a device type or at least one object to read.");
        return null;
    }

    private static string? Str(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
