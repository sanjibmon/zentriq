using System.Net;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Application.Discovery;
using Zentriq.Domain;
using Zentriq.Infrastructure.Licensing;

namespace Zentriq.Worker.Discovery;

/// <summary>One service seen on an address: TCP port or UDP probe, its name and category, and what it said.</summary>
public sealed record ServiceSeen(int Port, string Protocol, string Name, string Category, string? Detail);

/// <summary>One per-target row of scan_results (build 173 adds reachability, methods, response time, MAC and services).</summary>
public sealed record ResultRow(Guid ScanId, string Target, IPAddress? Ip, string? Hostname, string Status, int[] Ports, string Detail, int? DurationMs,
    bool Created, Guid? AssetId, string? Protocol = null, Guid? CredentialId = null, string? Reachability = null, IReadOnlyList<string>? Methods = null,
    int? ResponseMs = null, string? Mac = null, IReadOnlyList<string>? UdpServices = null, IReadOnlyList<ServiceSeen>? Services = null);

/// <summary>
/// Writes discovery results: matches or creates the device for an address (by MAC address first, then by address and
/// name, never by address alone when the MAC addresses disagree), and keeps the per-address evidence with first and
/// last seen. An IP address is evidence, never the identity of a device. Build 173.
/// </summary>
public sealed class DiscoveryAssets(NpgsqlDataSource ds, LicensingService licensing)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record Outcome(Guid? Id, bool Created, bool Updated, string? Note);

    /// <summary>Port-based first guess of category and OS family; refined later by credentialed inventory.</summary>
    public static (string Category, string? OsFamily) Classify(int[] open)
    {
        bool Has(int p) => open.Contains(p);
        if (Has(135) || Has(445) || Has(3389) || Has(5985) || Has(5986)) return ("endpoint", "windows");
        if (Has(22)) return ("server", "linux");
        return ("other", null);
    }

    public async Task<Outcome> ReconcileAsync(IPAddress ip, string? hostname, string? mac, int[] openPorts, Zentriq.Inventory.Fingerprint fp,
        Application.Licensing.LicenseStatus license, bool createIfNew, CancellationToken ct)
    {
        mac = Protocols.IsUsableMac(mac) ? Protocols.NormalizeMac(mac) : null;
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Two addresses of one device (same MAC) found at the same time must not both create it.
        await using (var lk = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@k, 73))", conn, tx))
        {
            lk.Parameters.AddWithValue("k", "discovery:" + (mac ?? ip.ToString()));
            await lk.ExecuteNonQueryAsync(ct);
        }

        var existing = await MatchAsync(conn, tx, ip, hostname, mac, ct);
        if (existing is { } id)
        {
            // What was recognised without credentials only fills in what credentialed inventory has not established.
            await using var upd = new NpgsqlCommand("""
                UPDATE zentriq.assets SET last_seen_at = now(), primary_ip = @ip, unreachable_since = NULL,
                       fqdn = COALESCE(@h, fqdn), hostname = COALESCE(hostname, split_part(@h, '.', 1)),
                       mac_address = COALESCE(mac_address, @m::macaddr),
                       device_type = CASE WHEN device_type_manual OR inventory_status = 'success' THEN device_type ELSE COALESCE(@dt, device_type) END,
                       category = CASE WHEN device_type_manual OR source = 'manual' OR inventory_status = 'success' OR @dc::text IS NULL THEN category ELSE @dc END,
                       manufacturer = COALESCE(manufacturer, @mf), model = COALESCE(model, @md),
                       identified_by = CASE WHEN inventory_status = 'success' AND identified_by IS NOT NULL THEN identified_by ELSE COALESCE(@ib::jsonb, identified_by) END,
                       updated_at = now(), row_version = row_version + 1
                 WHERE id = @id
                """, conn, tx);
            upd.Parameters.AddWithValue("id", id);
            AddCommon(upd, ip, hostname, mac, fp);
            await upd.ExecuteNonQueryAsync(ct);
            await AddEvidenceAsync(conn, tx, id, ip, mac, ct);
            await tx.CommitAsync(ct);
            return new(id, false, true, null);
        }

        if (!createIfNew) { await tx.RollbackAsync(ct); return new(null, false, false, null); }
        var (category, osFamily) = Classify(openPorts);
        if (Zentriq.Inventory.DeviceTypes.CategoryFor(fp.DeviceType) is { } fc)
        {
            category = fc;
            osFamily = fc == "network_device" ? "network" : fc is "printer" or "iot" ? "other" : osFamily;
        }
        try
        {
            await licensing.EnsureCapacityAsync(conn, tx, Workloads.FromAssetCategory(category), 1, license, ct);
        }
        catch (WorkloadLimitExceededException ex)
        {
            await tx.RollbackAsync(ct);
            return new(null, false, false, "Asset not added: " + ex.Message);
        }
        var newId = Guid.NewGuid();
        await using (var ins = new NpgsqlCommand("""
            INSERT INTO zentriq.assets (id, hostname, fqdn, primary_ip, mac_address, category, os_family, source, inventory_status, first_seen_at, last_seen_at,
                                        device_type, manufacturer, model, identified_by)
            VALUES (@id, split_part(@h, '.', 1), @h, @ip, @m::macaddr, @c, @os, 'discovery', 'not_collected', now(), now(), @dt, @mf, @md, @ib::jsonb)
            """, conn, tx))
        {
            ins.Parameters.AddWithValue("id", newId);
            AddCommon(ins, ip, hostname, mac, fp);
            ins.Parameters.AddWithValue("c", category);
            ins.Parameters.Add(new NpgsqlParameter("os", NpgsqlDbType.Text) { Value = (object?)osFamily ?? DBNull.Value });
            await ins.ExecuteNonQueryAsync(ct);
        }
        await AddEvidenceAsync(conn, tx, newId, ip, mac, ct);
        await tx.CommitAsync(ct);
        return new(newId, true, false, null);
    }

    /// <summary>
    /// The device at this address: by MAC address; else by address (primary or any known adapter) or name, skipping a
    /// device whose own MAC addresses do not include the one seen now (another device took over the address).
    /// </summary>
    private static async Task<Guid?> MatchAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IPAddress ip, string? hostname, string? mac, CancellationToken ct)
    {
        if (mac is not null)
        {
            await using var byMac = new NpgsqlCommand("""
                SELECT a.id FROM zentriq.asset_identifiers i JOIN zentriq.assets a ON a.id = i.asset_id
                 WHERE i.kind = 'mac' AND upper(replace(i.value, '-', ':')) = @m AND a.status = 'active'
                UNION ALL
                SELECT a.id FROM zentriq.asset_addresses aa JOIN zentriq.assets a ON a.id = aa.asset_id
                 WHERE aa.mac_address = @m::macaddr AND a.status = 'active'
                UNION ALL
                SELECT a.id FROM zentriq.assets a WHERE a.mac_address = @m::macaddr AND a.status = 'active'
                LIMIT 1
                """, conn, tx);
            byMac.Parameters.AddWithValue("m", mac);
            if (await byMac.ExecuteScalarAsync(ct) is Guid g) return g;
        }
        await using var cand = new NpgsqlCommand("""
            WITH c AS (
                SELECT a.id, a.inventory_status = 'success' AS inventoried, a.last_seen_at,
                       (a.primary_ip = @ip OR EXISTS (SELECT 1 FROM zentriq.asset_addresses aa WHERE aa.asset_id = a.id AND aa.ip = @ip)) AS by_ip
                  FROM zentriq.assets a
                 WHERE a.status = 'active'
                   AND (a.id IN (SELECT asset_id FROM zentriq.asset_addresses WHERE ip = @ip)
                        OR a.primary_ip = @ip
                        OR (@h::text IS NOT NULL AND (lower(a.hostname) = lower(@h) OR lower(a.fqdn) = lower(@h) OR lower(a.hostname) = lower(split_part(@h, '.', 1))))))
            SELECT c.id, ARRAY(SELECT upper(replace(i.value, '-', ':')) FROM zentriq.asset_identifiers i WHERE i.asset_id = c.id AND i.kind = 'mac')
                   || ARRAY(SELECT upper(aa.mac_address::text) FROM zentriq.asset_addresses aa WHERE aa.asset_id = c.id AND aa.mac_address IS NOT NULL)
              FROM c
             ORDER BY c.by_ip DESC, c.inventoried DESC, c.last_seen_at DESC NULLS LAST
             LIMIT 20
            """, conn, tx);
        cand.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = ip });
        cand.Parameters.Add(new NpgsqlParameter("h", NpgsqlDbType.Text) { Value = (object?)hostname ?? DBNull.Value });
        var list = new List<(Guid Id, string[] Macs)>();
        await using (var r = await cand.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) list.Add((r.GetGuid(0), r.IsDBNull(1) ? [] : r.GetFieldValue<string[]>(1)));
        foreach (var (id, macs) in list)
        {
            if (mac is not null && macs.Length > 0 && !macs.Contains(mac)) continue;
            await using var lockRow = new NpgsqlCommand("SELECT 1 FROM zentriq.assets WHERE id = @id FOR UPDATE", conn, tx);
            lockRow.Parameters.AddWithValue("id", id);
            await lockRow.ExecuteNonQueryAsync(ct);
            return id;
        }
        return null;
    }

    private static async Task AddEvidenceAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid assetId, IPAddress ip, string? mac, CancellationToken ct)
    {
        await using (var a = new NpgsqlCommand("""
            INSERT INTO zentriq.asset_addresses (asset_id, ip, mac_address, source) VALUES (@a, @ip, @m::macaddr, 'discovery')
            ON CONFLICT (asset_id, ip, source) DO UPDATE SET last_seen_at = now(), mac_address = COALESCE(EXCLUDED.mac_address, asset_addresses.mac_address)
            """, conn, tx))
        {
            a.Parameters.AddWithValue("a", assetId);
            a.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = ip });
            a.Parameters.Add(new NpgsqlParameter("m", NpgsqlDbType.Text) { Value = (object?)mac ?? DBNull.Value });
            await a.ExecuteNonQueryAsync(ct);
        }
        if (mac is null) return;
        await using var i = new NpgsqlCommand("INSERT INTO zentriq.asset_identifiers (asset_id, kind, value) VALUES (@a, 'mac', @v) ON CONFLICT (kind, value) DO NOTHING", conn, tx);
        i.Parameters.AddWithValue("a", assetId);
        i.Parameters.AddWithValue("v", mac);
        await i.ExecuteNonQueryAsync(ct);
    }

    private static void AddCommon(NpgsqlCommand cmd, IPAddress ip, string? hostname, string? mac, Zentriq.Inventory.Fingerprint fp)
    {
        cmd.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = ip });
        cmd.Parameters.Add(new NpgsqlParameter("h", NpgsqlDbType.Text) { Value = (object?)hostname ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("m", NpgsqlDbType.Text) { Value = (object?)mac ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("dt", NpgsqlDbType.Text) { Value = (object?)fp.DeviceType ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("dc", NpgsqlDbType.Text) { Value = (object?)Zentriq.Inventory.DeviceTypes.CategoryFor(fp.DeviceType) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("mf", NpgsqlDbType.Text) { Value = (object?)fp.Manufacturer ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("md", NpgsqlDbType.Text) { Value = (object?)fp.Model ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("ib", NpgsqlDbType.Text) { Value = fp.Evidence.Count > 0 ? JsonSerializer.Serialize(fp.Evidence) : DBNull.Value });
    }

    /// <summary>Keeps the latest evidence for the address; first and last seen move only when something answered.</summary>
    public async Task RecordAddressAsync(ResultRow row, bool present, CancellationToken ct)
    {
        if (row.Ip is null || row.Reachability is null) return;
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.discovered_addresses (ip, asset_id, hostname, mac_address, reachability, methods, open_ports, udp_services, services, response_ms,
                                                      first_seen_at, last_seen_at, last_checked_at, last_scan_id, times_seen)
            VALUES (@ip, @a, @h, @m::macaddr, @r, @meth, @p, @u, @s::jsonb, @ms, CASE WHEN @present THEN now() END, CASE WHEN @present THEN now() END, now(), @scan,
                    CASE WHEN @present THEN 1 ELSE 0 END)
            ON CONFLICT (ip) DO UPDATE SET
                reachability = EXCLUDED.reachability, methods = EXCLUDED.methods, last_checked_at = now(), last_scan_id = EXCLUDED.last_scan_id,
                asset_id = CASE WHEN @present THEN EXCLUDED.asset_id ELSE discovered_addresses.asset_id END,
                hostname = CASE WHEN @present THEN COALESCE(EXCLUDED.hostname, discovered_addresses.hostname) ELSE discovered_addresses.hostname END,
                mac_address = CASE WHEN @present THEN COALESCE(EXCLUDED.mac_address, discovered_addresses.mac_address) ELSE discovered_addresses.mac_address END,
                open_ports = CASE WHEN @present THEN EXCLUDED.open_ports ELSE discovered_addresses.open_ports END,
                udp_services = CASE WHEN @present THEN EXCLUDED.udp_services ELSE discovered_addresses.udp_services END,
                services = CASE WHEN @present THEN EXCLUDED.services ELSE discovered_addresses.services END,
                response_ms = CASE WHEN @present THEN EXCLUDED.response_ms ELSE discovered_addresses.response_ms END,
                first_seen_at = COALESCE(discovered_addresses.first_seen_at, EXCLUDED.first_seen_at),
                last_seen_at = COALESCE(EXCLUDED.last_seen_at, discovered_addresses.last_seen_at),
                times_seen = discovered_addresses.times_seen + EXCLUDED.times_seen
            """);
        cmd.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = row.Ip });
        cmd.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Uuid) { Value = (object?)row.AssetId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("h", NpgsqlDbType.Text) { Value = (object?)row.Hostname ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("m", NpgsqlDbType.Text) { Value = (object?)Protocols.NormalizeMac(row.Mac) ?? DBNull.Value });
        cmd.Parameters.AddWithValue("r", row.Reachability);
        cmd.Parameters.Add(new NpgsqlParameter("meth", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (row.Methods ?? []).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = row.Ports });
        cmd.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (row.UdpServices ?? []).ToArray() });
        cmd.Parameters.AddWithValue("s", JsonSerializer.Serialize(row.Services ?? [], Json));
        cmd.Parameters.Add(new NpgsqlParameter("ms", NpgsqlDbType.Integer) { Value = (object?)row.ResponseMs ?? DBNull.Value });
        cmd.Parameters.AddWithValue("present", present);
        cmd.Parameters.AddWithValue("scan", row.ScanId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Inserts the per-target result; a target already recorded (resumed scan) is only replaced when it was cancelled.</summary>
    public async Task RecordResultAsync(ResultRow row, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.scan_results (scan_id, target, ip_address, hostname, status, open_ports, detail, asset_id, asset_created, duration_ms, protocol, credential_id,
                                              reachability, methods, response_ms, mac_address, udp_services, services)
            VALUES (@s, @t, @ip, @h, @st, @p, @d, @a, @c, @ms, @proto, @cred, @reach, @meth, @rms, @mac::macaddr, @udp, @svc::jsonb)
            ON CONFLICT (scan_id, target) DO UPDATE SET status = EXCLUDED.status, ip_address = EXCLUDED.ip_address, hostname = EXCLUDED.hostname,
                open_ports = EXCLUDED.open_ports, detail = EXCLUDED.detail, asset_id = EXCLUDED.asset_id, asset_created = EXCLUDED.asset_created,
                duration_ms = EXCLUDED.duration_ms, protocol = EXCLUDED.protocol, credential_id = EXCLUDED.credential_id, recorded_at = now(),
                reachability = EXCLUDED.reachability, methods = EXCLUDED.methods, response_ms = EXCLUDED.response_ms, mac_address = EXCLUDED.mac_address,
                udp_services = EXCLUDED.udp_services, services = EXCLUDED.services
            WHERE zentriq.scan_results.status = 'cancelled'
            """);
        cmd.Parameters.AddWithValue("s", row.ScanId);
        cmd.Parameters.AddWithValue("t", row.Target);
        cmd.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = (object?)row.Ip ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("h", NpgsqlDbType.Text) { Value = (object?)row.Hostname ?? DBNull.Value });
        cmd.Parameters.AddWithValue("st", row.Status);
        cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = row.Ports });
        cmd.Parameters.AddWithValue("d", row.Detail);
        cmd.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Uuid) { Value = (object?)row.AssetId ?? DBNull.Value });
        cmd.Parameters.AddWithValue("c", row.Created);
        cmd.Parameters.Add(new NpgsqlParameter("ms", NpgsqlDbType.Integer) { Value = (object?)row.DurationMs ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("proto", NpgsqlDbType.Text) { Value = (object?)row.Protocol ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("cred", NpgsqlDbType.Uuid) { Value = (object?)row.CredentialId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("reach", NpgsqlDbType.Text) { Value = (object?)row.Reachability ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("meth", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (row.Methods ?? []).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("rms", NpgsqlDbType.Integer) { Value = (object?)row.ResponseMs ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("mac", NpgsqlDbType.Text) { Value = (object?)Protocols.NormalizeMac(row.Mac) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("udp", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (row.UdpServices ?? []).ToArray() });
        cmd.Parameters.AddWithValue("svc", JsonSerializer.Serialize(row.Services ?? [], Json));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Records every target not probed as cancelled, in one statement.</summary>
    public async Task RecordCancelledAsync(Guid scanId, IReadOnlyCollection<string> targets, CancellationToken ct)
    {
        if (targets.Count == 0) return;
        await using var cmd = ds.CreateCommand("""
            INSERT INTO zentriq.scan_results (scan_id, target, status, detail)
            SELECT @s, t, 'cancelled', 'Not probed: scan was cancelled.' FROM unnest(@t) AS t
            ON CONFLICT (scan_id, target) DO NOTHING
            """);
        cmd.Parameters.AddWithValue("s", scanId);
        cmd.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = targets.Take(100_000).ToArray() });
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
