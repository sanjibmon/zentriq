using System.Net;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Zentriq.Infrastructure.Identity;

/// <summary>
/// Database side of the identity resolver (build 181): loads the assets that share evidence with an observation,
/// stores the decision on the asset, keeps address and identifier history, and records review items.
/// </summary>
public static class AssetIdentityStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Resolves the observation against the active assets and locks the chosen one. When no active asset fits well, the retired ones
    /// are considered, with the same rules but only for evidence that belongs to the device itself (agent, hardware UUID, serial
    /// number, adapter): a name or an address that a new device took over never brings an old one back.
    /// </summary>
    public static async Task<IdentityDecision> ResolveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IdentityEvidence e, Guid? preferred, CancellationToken ct)
    {
        // One observation of a piece of hardware at a time: two agents (or an agent and a scan) that report a new device at the same
        // moment would otherwise both find nothing and create it twice. Always in the same order, so that nobody waits in a circle.
        var hardwareKeys = e.MacKeys.Select(m => "mac|" + m).Append(e.UuidKey is null ? null : "uuid|" + e.UuidKey).Append(e.SerialKey is null ? null : "serial|" + e.SerialKey).OfType<string>().ToArray();
        if (hardwareKeys.Length > 0)
        {
            await using var one = new NpgsqlCommand("SELECT pg_advisory_xact_lock(h) FROM (SELECT DISTINCT hashtextextended(k, 62) AS h FROM unnest(@k) AS k ORDER BY h) x", conn, tx);
            one.Parameters.AddWithValue("k", hardwareKeys);
            await one.ExecuteNonQueryAsync(ct);
        }
        // Active and retired ones in one query: read one after the other, a device that another scan reactivates in between
        // would be in neither list, and a second record would be created.
        var all = await CandidatesAsync(conn, tx, e, preferred, ct, withRetired: true);
        var candidates = all.Where(c => !c.Retired).ToList();
        var decision = AssetIdentity.Resolve(e, candidates, preferred);
        // Also when an active asset fits only by its name or address, but a retired one by its hardware.
        var match = decision.Considered.FirstOrDefault(m => m.AssetId == decision.AssetId);
        var hardware = e.AgentId is not null || e.UuidKey is not null || e.SerialKey is not null;
        var weak = match is { Strong: false } && match.Score < AssetIdentity.MacWeight;
        if (match is null ? hardware || e.MacKeys.Count > 0 : weak && hardware)
        {
            var retired = AssetIdentity.Resolve(e, all.Where(c => c.Retired).ToList(), preferred);
            if (retired.AssetId is { } rid && retired.Considered.First(m => m.AssetId == rid) is { Accepted: true } m2 && (m2.Strong || (match is null && m2.Score >= AssetIdentity.MacWeight)))
                decision = retired with { Retired = true, Review = [.. retired.Review.Where(h => h.Kind == "hardware_identity_changed")] };
        }
        if (decision.AssetId is { } id)
        {
            await using var lk = new NpgsqlCommand("SELECT 1 FROM zentriq.assets WHERE id = @id FOR UPDATE", conn, tx);
            lk.Parameters.AddWithValue("id", id);
            await lk.ExecuteNonQueryAsync(ct);
        }
        return decision;
    }

    /// <summary>The active assets that share any evidence with the observation (at most 50), and the retired ones when asked for (at most 50 more).</summary>
    public static async Task<List<IdentityCandidate>> CandidatesAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, IdentityEvidence e, Guid? preferred, CancellationToken ct, bool withRetired = false)
    {
        var macs = e.MacKeys.ToArray();
        await using var cmd = new NpgsqlCommand("""
            WITH ids AS (
                SELECT i.asset_id FROM zentriq.asset_identifiers i
                 WHERE (i.kind = 'agent_id' AND i.value = @agent)
                    OR (i.kind = 'smbios_uuid' AND upper(i.value) = @uuid)
                    OR (i.kind = 'serial' AND i.value = @serial)
                    OR (i.kind = 'mac' AND upper(replace(i.value, '-', ':')) = ANY(@macs))
                UNION SELECT r.asset_id FROM zentriq.agent_registrations r WHERE r.id = @agentid AND r.asset_id IS NOT NULL
                UNION SELECT h.asset_id FROM zentriq.hardware_inventory h WHERE @uuid::text IS NOT NULL AND upper(h.smbios_uuid) = @uuid
                UNION SELECT a.id FROM zentriq.assets a WHERE @name::text IS NOT NULL AND (lower(a.hostname) = @name OR lower(split_part(a.fqdn, '.', 1)) = @name)
                UNION SELECT aa.asset_id FROM zentriq.asset_addresses aa WHERE aa.ip = @ip OR upper(aa.mac_address::text) = ANY(@macs)
                UNION SELECT a.id FROM zentriq.assets a WHERE a.primary_ip = @ip OR upper(a.mac_address::text) = ANY(@macs)
                UNION SELECT @pref WHERE @pref IS NOT NULL)
            SELECT a.id, a.hostname, a.fqdn, COALESCE(NULLIF(h.vendor, ''), a.manufacturer), COALESCE(NULLIF(h.model, ''), a.model),
                   a.inventory_status = 'success', a.last_seen_at,
                   ARRAY(SELECT r.id FROM zentriq.agent_registrations r WHERE r.asset_id = a.id AND r.status = 'active')
                       || ARRAY(SELECT i.value::uuid FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id AND i.kind = 'agent_id'
                                   AND i.value ~ '^[0-9a-fA-F-]{36}$'),
                   ARRAY(SELECT r.id FROM zentriq.agent_registrations r WHERE r.asset_id = a.id AND r.status = 'active' AND r.last_checkin_at > now() - interval '1 day'),
                   ARRAY(SELECT upper(i.value) FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id AND i.kind = 'smbios_uuid')
                       || CASE WHEN h.smbios_uuid IS NOT NULL THEN ARRAY[upper(h.smbios_uuid)] ELSE '{}'::text[] END,
                   ARRAY(SELECT i.value FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id AND i.kind = 'serial'),
                   ARRAY(SELECT upper(replace(i.value, '-', ':')) FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id AND i.kind = 'mac')
                       || ARRAY(SELECT upper(x.mac_address::text) FROM zentriq.asset_addresses x WHERE x.asset_id = a.id AND x.mac_address IS NOT NULL)
                       || CASE WHEN a.mac_address IS NOT NULL THEN ARRAY[upper(a.mac_address::text)] ELSE '{}'::text[] END,
                   ARRAY(SELECT host(x.ip) FROM zentriq.asset_addresses x WHERE x.asset_id = a.id)
                       || CASE WHEN a.primary_ip IS NOT NULL THEN ARRAY[host(a.primary_ip)] ELSE '{}'::text[] END,
                   -- Addresses tied to this device by stronger evidence (its own inventory, or a scan that saw its adapter) in the last day.
                   ARRAY(SELECT host(x.ip) FROM zentriq.asset_addresses x WHERE x.asset_id = a.id AND (x.source = 'inventory' OR x.mac_address IS NOT NULL)
                            AND x.last_seen_at > now() - interval '1 day'),
                   EXISTS (SELECT 1 FROM zentriq.asset_identity_reviews v WHERE v.asset_id = a.id AND v.status = 'open' AND v.kind IN ('ambiguous_match','possible_match')),
                   a.serial_number, a.manufacturer, a.status = 'retired'
              FROM zentriq.assets a
              LEFT JOIN zentriq.hardware_inventory h ON h.asset_id = a.id
             WHERE a.id IN (SELECT asset_id FROM ids) AND (a.status = 'active' OR (@retired AND a.status = 'retired'))
             ORDER BY a.status = 'active' DESC, a.last_seen_at DESC
             LIMIT CASE WHEN @retired THEN 100 ELSE 50 END
            """, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter("agent", NpgsqlDbType.Text) { Value = (object?)e.AgentId?.ToString("D") ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("agentid", NpgsqlDbType.Uuid) { Value = (object?)e.AgentId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("uuid", NpgsqlDbType.Text) { Value = (object?)e.UuidKey ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("serial", NpgsqlDbType.Text) { Value = (object?)e.SerialKey ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("macs", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = macs });
        cmd.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text) { Value = (object?)e.NameKey ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = (object?)e.Ip ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("pref", NpgsqlDbType.Uuid) { Value = (object?)preferred ?? DBNull.Value });
        cmd.Parameters.AddWithValue("retired", withRetired);
        var list = new List<IdentityCandidate>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            static IPAddress[] Ips(string[] a) => a.Select(x => IPAddress.TryParse(x, out var ip) ? ip : null).OfType<IPAddress>().Distinct().ToArray();
            var serials = r.GetFieldValue<string[]>(10).ToList();
            // A serial number known only from a scan (SNMP, the asset record) counts as well.
            if (!r.IsDBNull(15) && AssetIdentity.SerialKey(r.IsDBNull(16) ? null : r.GetString(16), r.GetString(15)) is { } sk && !serials.Contains(sk)) serials.Add(sk);
            list.Add(new IdentityCandidate
            {
                AssetId = r.GetGuid(0),
                Hostname = r.IsDBNull(1) ? null : r.GetString(1),
                Fqdn = r.IsDBNull(2) ? null : r.GetString(2),
                Manufacturer = r.IsDBNull(3) ? null : r.GetString(3),
                Model = r.IsDBNull(4) ? null : r.GetString(4),
                Inventoried = r.GetBoolean(5),
                LastSeen = r.GetFieldValue<DateTimeOffset>(6),
                AgentIds = r.GetFieldValue<Guid[]>(7).Distinct().ToArray(),
                LiveAgentIds = r.GetFieldValue<Guid[]>(8),
                SmbiosUuids = r.GetFieldValue<string[]>(9).Distinct().ToArray(),
                SerialKeys = serials,
                Macs = r.GetFieldValue<string[]>(11).Distinct().ToArray(),
                CurrentIps = Ips(r.GetFieldValue<string[]>(12)),
                FreshInventoryIps = Ips(r.GetFieldValue<string[]>(13)),
                PendingReview = r.GetBoolean(14),
                Retired = r.GetBoolean(17),
            });
        }
        return list;
    }

    /// <summary>Stores the decision on the asset (explains its identification) and records what needs review.</summary>
    public static async Task RecordAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid assetId, IdentityDecision d, IdentityEvidence e, string source, bool created, CancellationToken ct)
    {
        var identity = new
        {
            outcome = created ? (d.Outcome == "ambiguous" ? "ambiguous" : "new") : "matched",
            confidence = d.Confidence,
            reasons = d.Reasons,
            source,
            at = DateTimeOffset.UtcNow,
            evidence = Describe(e),
        };
        await using (var cmd = new NpgsqlCommand("UPDATE zentriq.assets SET identity = @j::jsonb WHERE id = @id", conn, tx))
        {
            cmd.Parameters.AddWithValue("id", assetId);
            cmd.Parameters.AddWithValue("j", JsonSerializer.Serialize(identity, Json));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        foreach (var hint in d.Review)
            await AddReviewAsync(conn, tx, hint.Kind, assetId, hint.OtherAssetId == assetId ? null : hint.OtherAssetId, hint.Reason, Describe(e), source, ct);
    }

    /// <summary>Opens (or counts again) a review item, unless an administrator already decided about the pair.</summary>
    public static async Task<bool> AddReviewAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string kind, Guid assetId, Guid? other, string reason, object? evidence, string? source, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            WITH decided AS (
                SELECT 1 FROM zentriq.asset_identity_reviews
                 WHERE status IN ('distinct','replacement','dismissed') AND @o::uuid IS NOT NULL
                   AND LEAST(asset_id, COALESCE(other_asset_id, asset_id)) = LEAST(@a, @o) AND GREATEST(asset_id, COALESCE(other_asset_id, asset_id)) = GREATEST(@a, @o)),
            upd AS (
                UPDATE zentriq.asset_identity_reviews SET occurrences = occurrences + 1, last_seen_at = now(), reason = @r, evidence = COALESCE(@e::jsonb, evidence)
                 WHERE status = 'open' AND kind = @k
                   AND LEAST(asset_id, COALESCE(other_asset_id, asset_id)) = LEAST(@a, COALESCE(@o, @a))
                   AND GREATEST(asset_id, COALESCE(other_asset_id, asset_id)) = GREATEST(@a, COALESCE(@o, @a))
                RETURNING id)
            INSERT INTO zentriq.asset_identity_reviews (kind, asset_id, other_asset_id, reason, evidence, source)
            SELECT @k, @a, @o, @r, @e::jsonb, @s
             WHERE NOT EXISTS (SELECT 1 FROM decided) AND NOT EXISTS (SELECT 1 FROM upd)
               AND (@o::uuid IS NULL OR @o <> @a)
            ON CONFLICT DO NOTHING
            RETURNING id
            """, conn, tx);
        cmd.Parameters.AddWithValue("k", kind);
        cmd.Parameters.AddWithValue("a", assetId);
        cmd.Parameters.Add(new NpgsqlParameter("o", NpgsqlDbType.Uuid) { Value = (object?)other ?? DBNull.Value });
        cmd.Parameters.AddWithValue("r", reason.Length > 1000 ? reason[..1000] : reason);
        cmd.Parameters.Add(new NpgsqlParameter("e", NpgsqlDbType.Text) { Value = evidence is null ? DBNull.Value : JsonSerializer.Serialize(evidence, Json) });
        cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Text) { Value = (object?)source ?? DBNull.Value });
        var inserted = await cmd.ExecuteScalarAsync(ct) is long;
        if (inserted)
            await ChangeAsync(conn, tx, assetId, "identity", "reviewed", "Identity", Label(kind), null, reason, source, ct);
        return inserted;
    }

    public static string Label(string kind) => kind switch
    {
        "ambiguous_match" => "Ambiguous match",
        "possible_match" => "Possible match",
        "duplicate" => "Possible duplicate",
        "duplicate_candidate" => "Duplicate candidate",
        "same_name_different_hardware" => "Same name, other hardware",
        "possible_clone" => "Possible cloned machine",
        "agent_identity_reused" => "Agent identity reused",
        "hardware_identity_changed" => "Hardware identity changed",
        _ => kind,
    };

    public static object Describe(IdentityEvidence e) => new
    {
        agentId = e.AgentId,
        smbiosUuid = e.UuidKey,
        serial = e.SerialKey?.Split('|')[1],
        manufacturer = e.Manufacturer,
        model = e.Model,
        macs = e.MacKeys,
        hostname = e.Hostname,
        fqdn = e.Fqdn,
        ip = e.Ip?.ToString(),
    };

    /// <summary>Appends one entry to the device's change history.</summary>
    public static async Task ChangeAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid assetId, string kind, string change, string component, string item,
        string? oldValue, string? newValue, string? source, CancellationToken ct)
    {
        static string? T(string? s) => s is null ? null : s.Length <= 400 ? s : s[..400];
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO zentriq.asset_changes (asset_id, kind, change, component, item, old_value, new_value, source)
            VALUES (@a, @k, @c, @comp, @i, @o, @n, @s)
            """, conn, tx);
        cmd.Parameters.AddWithValue("a", assetId);
        cmd.Parameters.AddWithValue("k", kind);
        cmd.Parameters.AddWithValue("c", change);
        cmd.Parameters.AddWithValue("comp", component);
        cmd.Parameters.AddWithValue("i", T(item)!);
        cmd.Parameters.Add(new NpgsqlParameter("o", NpgsqlDbType.Text) { Value = (object?)T(oldValue) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Text) { Value = (object?)T(newValue) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Text) { Value = (object?)source ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Records the addresses seen in this observation (history with first / last seen) and, when the device's main
    /// address changed, an entry in its change history.
    /// </summary>
    public static async Task ObserveAddressesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid assetId, IPAddress? previousPrimary, IPAddress? newPrimary,
        IReadOnlyList<(IPAddress Ip, string? Mac, string? Interface)> addresses, string source, CancellationToken ct)
    {
        var rows = addresses.Where(a => a.Ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork || a.Ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            .GroupBy(a => (a.Ip, Mac: AssetIdentity.MacKey(a.Mac) ?? "00:00:00:00:00:00")).Select(g => g.First() with { Mac = g.Key.Mac }).Take(256).ToList();
        if (rows.Count > 0)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO zentriq.asset_address_history (asset_id, ip, mac_address, interface, source)
                SELECT @a, i, m::macaddr, n, @s FROM unnest(@ips, @macs, @names) AS t(i, m, n)
                ON CONFLICT (asset_id, ip, mac_address) DO UPDATE SET last_seen = now(), sightings = asset_address_history.sightings + 1,
                       interface = COALESCE(EXCLUDED.interface, asset_address_history.interface), source = EXCLUDED.source
                """, conn, tx);
            cmd.Parameters.AddWithValue("a", assetId);
            cmd.Parameters.AddWithValue("s", source);
            cmd.Parameters.Add(new NpgsqlParameter("ips", NpgsqlDbType.Array | NpgsqlDbType.Inet) { Value = rows.Select(r => r.Ip).ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter("macs", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = rows.Select(r => r.Mac).ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter("names", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = rows.Select(r => r.Interface is { Length: > 200 } n ? n[..200] : r.Interface).ToArray() });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if (previousPrimary is not null && newPrimary is not null && !previousPrimary.Equals(newPrimary))
            await ChangeAsync(conn, tx, assetId, "network", "changed", "IP address", "Main IP address", previousPrimary.ToString(), newPrimary.ToString(), source, ct);
    }

    /// <summary>
    /// Records the identities in this observation with when they were last seen. A MAC address reported by this device
    /// after a strong match (agent, UUID, serial) moves to it from a device that no longer reports it (an adapter moved).
    /// </summary>
    public static async Task ObserveIdentifiersAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid assetId, IReadOnlyList<(string Kind, string Value)> ids,
        bool strongMatch, string source, CancellationToken ct)
    {
        // A device's first adapters are not "added" changes; later ones are.
        bool hadMacs;
        await using (var hm = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM zentriq.asset_identifiers WHERE asset_id = @a AND kind = 'mac')", conn, tx))
        {
            hm.Parameters.AddWithValue("a", assetId);
            hadMacs = (bool)(await hm.ExecuteScalarAsync(ct))!;
        }
        foreach (var (kind, value) in ids)
        {
            var v = value.Length > 300 ? value[..300] : value;
            Guid? owner = null;
            await using (var find = new NpgsqlCommand("SELECT asset_id FROM zentriq.asset_identifiers WHERE kind = @k AND value = @v", conn, tx))
            {
                find.Parameters.AddWithValue("k", kind);
                find.Parameters.AddWithValue("v", v);
                owner = await find.ExecuteScalarAsync(ct) as Guid?;
            }
            if (owner is null)
            {
                await using var ins = new NpgsqlCommand("INSERT INTO zentriq.asset_identifiers (asset_id, kind, value, source) VALUES (@a, @k, @v, @s) ON CONFLICT (kind, value) DO NOTHING", conn, tx);
                ins.Parameters.AddWithValue("a", assetId);
                ins.Parameters.AddWithValue("k", kind);
                ins.Parameters.AddWithValue("v", v);
                ins.Parameters.AddWithValue("s", source);
                if (await ins.ExecuteNonQueryAsync(ct) > 0)
                {
                    if (kind == "mac" && hadMacs) await ChangeAsync(conn, tx, assetId, "network", "added", "Network adapter", v, null, v, source, ct);
                    if (kind == "agent_id")
                    {
                        // A second agent identity on the same device: the agent was reinstalled (or re-enrolled).
                        await using var prev = new NpgsqlCommand("SELECT count(*) FROM zentriq.asset_identifiers WHERE asset_id = @a AND kind = 'agent_id' AND value <> @v", conn, tx);
                        prev.Parameters.AddWithValue("a", assetId);
                        prev.Parameters.AddWithValue("v", v);
                        if ((long)(await prev.ExecuteScalarAsync(ct))! > 0)
                            await ChangeAsync(conn, tx, assetId, "agent", "reinstalled", "Endpoint agent", "Agent reinstalled or re-enrolled", null, v, source, ct);
                    }
                }
                continue;
            }
            if (owner == assetId)
            {
                await using var upd = new NpgsqlCommand("UPDATE zentriq.asset_identifiers SET last_seen_at = now(), source = @s WHERE kind = @k AND value = @v", conn, tx);
                upd.Parameters.AddWithValue("k", kind);
                upd.Parameters.AddWithValue("v", v);
                upd.Parameters.AddWithValue("s", source);
                await upd.ExecuteNonQueryAsync(ct);
                continue;
            }
            if (kind == "mac" && strongMatch)
            {
                await using var mv = new NpgsqlCommand("""
                    UPDATE zentriq.asset_identifiers SET asset_id = @a, last_seen_at = now(), source = @s
                     WHERE kind = 'mac' AND value = @v AND asset_id = @o AND last_seen_at < now() - interval '1 hour'
                    """, conn, tx);
                mv.Parameters.AddWithValue("a", assetId);
                mv.Parameters.AddWithValue("o", owner.Value);
                mv.Parameters.AddWithValue("v", v);
                mv.Parameters.AddWithValue("s", source);
                if (await mv.ExecuteNonQueryAsync(ct) > 0)
                {
                    await ChangeAsync(conn, tx, owner.Value, "network", "moved", "Network adapter", v, v, null, source, ct);
                    await ChangeAsync(conn, tx, assetId, "network", "moved", "Network adapter", v, null, v, source, ct);
                }
            }
        }
    }
}
