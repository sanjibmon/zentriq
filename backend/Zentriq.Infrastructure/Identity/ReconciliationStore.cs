using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Infrastructure.Inventory;

namespace Zentriq.Infrastructure.Identity;

/// <summary>
/// Build 181 (Phase 7): asset reconciliation — scores, the reconciliation dashboard lists, identity reviews and the
/// administrator's decisions, the device timeline (history) and its relationships.
/// </summary>
public static class ReconciliationStore
{
    public static readonly string[] Lists = ["new", "updated", "duplicates", "unknown", "ip_changes", "hardware_changes", "stale"];

    // ---- scores ------------------------------------------------------------------------------------------------

    private const string ScoreSql = """
        SELECT a.id, a.category, a.os_family, a.device_type, a.inventory_status,
               EXISTS (SELECT 1 FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id AND i.kind = 'agent_id'),
               EXISTS (SELECT 1 FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id AND i.kind = 'smbios_uuid') OR length(hw.smbios_uuid) >= 32,
               EXISTS (SELECT 1 FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id AND i.kind = 'serial') OR zentriq.hw_value(a.serial_number) IS NOT NULL,
               (SELECT count(DISTINCT upper(replace(i.value, '-', ':')))::int FROM zentriq.asset_identifiers i
                 WHERE i.asset_id = a.id AND i.kind = 'mac' AND i.value ~ '^[0-9A-Fa-f]{2}[:-]'
                   AND (('x' || substr(i.value, 1, 2))::bit(8)::int & 3) = 0),
               a.hostname IS NOT NULL, a.fqdn IS NOT NULL, a.primary_ip IS NOT NULL,
               (SELECT count(*)::int FROM zentriq.asset_identity_reviews v WHERE v.status = 'open' AND (v.asset_id = a.id OR v.other_asset_id = a.id)),
               a.identity->>'outcome',
               COALESCE(NULLIF(hw.vendor, ''), a.manufacturer, a.manual_manufacturer) IS NOT NULL AND COALESCE(NULLIF(hw.model, ''), a.model, a.manual_model) IS NOT NULL,
               a.os_name IS NOT NULL,
               hw.cpu IS NOT NULL AND hw.ram_gb IS NOT NULL,
               COALESCE(jsonb_array_length(CASE WHEN jsonb_typeof(hw.disks) = 'array' THEN hw.disks END), 0) > 0,
               (SELECT count(*)::int FROM zentriq.software_inventory s WHERE s.asset_id = a.id),
               COALESCE(jsonb_array_length(CASE WHEN jsonb_typeof(d.document->'network') = 'array' THEN d.document->'network' END), 0),
               COALESCE(jsonb_array_length(CASE WHEN jsonb_typeof(d.document->'services') = 'array' THEN d.document->'services' END), 0),
               jsonb_typeof(d.document->'processes') = 'array',
               COALESCE(d.document->'networkDevice'->>'firmware', d.document->'os'->>'version') IS NOT NULL,
               COALESCE(jsonb_array_length(CASE WHEN jsonb_typeof(d.document->'networkDevice'->'interfaces') = 'array' THEN d.document->'networkDevice'->'interfaces' END), 0),
               a.last_seen_at, a.last_inventory_at,
               r.inventory_minutes, r.id IS NOT NULL, COALESCE(r.online_until > now(), false), r.health_status, r.last_checkin_at
          FROM zentriq.assets a
          LEFT JOIN zentriq.hardware_inventory hw ON hw.asset_id = a.id
          LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = a.id
          LEFT JOIN LATERAL (SELECT * FROM zentriq.agent_registrations x WHERE x.asset_id = a.id AND x.status = 'active'
                              ORDER BY x.last_checkin_at DESC NULLS LAST LIMIT 1) r ON true
        """;

    private static AssetScoreInput ReadScore(NpgsqlDataReader r) => new()
    {
        Category = r.GetString(1), OsFamily = r.IsDBNull(2) ? null : r.GetString(2), DeviceType = r.IsDBNull(3) ? null : r.GetString(3),
        InventoryStatus = r.GetString(4), AgentId = r.GetBoolean(5), Uuid = !r.IsDBNull(6) && r.GetBoolean(6), Serial = !r.IsDBNull(7) && r.GetBoolean(7),
        GlobalMacs = r.GetInt32(8), Hostname = r.GetBoolean(9), Fqdn = r.GetBoolean(10), Ip = r.GetBoolean(11), OpenReviews = r.GetInt32(12),
        LastOutcome = r.IsDBNull(13) ? null : r.GetString(13), MakeModel = r.GetBoolean(14), Os = r.GetBoolean(15), CpuMemory = r.GetBoolean(16),
        Disks = r.GetBoolean(17), Software = r.GetInt32(18), Adapters = r.GetInt32(19), Services = r.GetInt32(20), Processes = !r.IsDBNull(21) && r.GetBoolean(21),
        Firmware = r.GetBoolean(22), Interfaces = r.GetInt32(23), LastSeen = r.GetFieldValue<DateTimeOffset>(24),
        LastInventory = r.IsDBNull(25) ? null : r.GetFieldValue<DateTimeOffset>(25), AgentInventoryMinutes = r.IsDBNull(26) ? null : r.GetInt32(26),
        HasAgent = r.GetBoolean(27), AgentOnline = r.GetBoolean(28), AgentHealth = r.IsDBNull(29) ? null : r.GetString(29),
        AgentLastCheckin = r.IsDBNull(30) ? null : r.GetFieldValue<DateTimeOffset>(30),
    };

    /// <summary>The four scores of the given assets (or of every active asset when <paramref name="ids"/> is null).</summary>
    public static async Task<Dictionary<Guid, AssetScoreSet>> ScoresAsync(NpgsqlConnection conn, Guid[]? ids, CancellationToken ct, DeviceFilter? filter = null)
    {
        await using var cmd = new NpgsqlCommand(ScoreSql + (ids is null ? " WHERE a.status = 'active'" : " WHERE a.id = ANY(@ids)"), conn);
        if (ids is not null) cmd.Parameters.AddWithValue("ids", ids);
        (filter ?? DeviceFilter.None).Apply(cmd);
        var map = new Dictionary<Guid, AssetScoreSet>();
        var now = DateTimeOffset.UtcNow;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) map[r.GetGuid(0)] = AssetScores.Evaluate(ReadScore(r), now);
        return map;
    }

    // ---- reconciliation dashboard --------------------------------------------------------------------------------

    /// <summary>Counts for the dashboard tiles.</summary>
    public static async Task<Dictionary<string, long>> SummaryAsync(NpgsqlConnection conn, int days, int staleDays, CancellationToken ct, DeviceFilter? filter = null)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT
              (SELECT count(*) FROM zentriq.assets WHERE status = 'active' AND first_seen_at > now() - make_interval(days => @d)),
              (SELECT count(DISTINCT c.asset_id) FROM zentriq.asset_changes c JOIN zentriq.assets a ON a.id = c.asset_id AND a.status = 'active'
                WHERE c.detected_at > now() - make_interval(days => @d) AND a.first_seen_at <= now() - make_interval(days => @d)),
              (SELECT count(*) FROM zentriq.asset_identity_reviews v WHERE v.status = 'open'),
              (SELECT count(*) FROM zentriq.assets a WHERE a.status = 'active'
                 AND (COALESCE(a.device_type, 'unknown') = 'unknown' OR (a.hostname IS NULL AND a.fqdn IS NULL AND a.inventory_status <> 'success'
                      AND NOT EXISTS (SELECT 1 FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id)))),
              (SELECT count(DISTINCT c.asset_id) FROM zentriq.asset_changes c JOIN zentriq.assets a ON a.id = c.asset_id AND a.status = 'active'
                WHERE c.kind = 'network' AND c.component = 'IP address' AND c.detected_at > now() - make_interval(days => @d)),
              (SELECT count(DISTINCT c.asset_id) FROM zentriq.asset_changes c JOIN zentriq.assets a ON a.id = c.asset_id AND a.status = 'active'
                WHERE c.kind = 'hardware' AND c.detected_at > now() - make_interval(days => @d)),
              (SELECT count(*) FROM zentriq.assets a WHERE a.status = 'active'
                 AND (a.last_seen_at < now() - make_interval(days => @s) OR (a.inventory_status = 'success' AND a.last_inventory_at < now() - make_interval(days => @s)))),
              (SELECT count(*) FROM zentriq.assets WHERE status = 'active')
            """, conn);
        cmd.Parameters.AddWithValue("d", days);
        cmd.Parameters.AddWithValue("s", staleDays);
        (filter ?? DeviceFilter.None).Apply(cmd);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new()
        {
            ["new"] = r.GetInt64(0), ["updated"] = r.GetInt64(1), ["duplicates"] = r.GetInt64(2), ["unknown"] = r.GetInt64(3),
            ["ip_changes"] = r.GetInt64(4), ["hardware_changes"] = r.GetInt64(5), ["stale"] = r.GetInt64(6), ["total"] = r.GetInt64(7),
        };
    }

    /// <summary>One list of the dashboard as JSON rows (asset, what happened, when, scores).</summary>
    public static async Task<List<JsonElement>> ListAsync(NpgsqlConnection conn, string list, int days, int staleDays, int limit, CancellationToken ct, DeviceFilter? filter = null)
    {
        var where = list switch
        {
            "new" => "a.first_seen_at > now() - make_interval(days => @d)",
            "updated" => "a.first_seen_at <= now() - make_interval(days => @d) AND EXISTS (SELECT 1 FROM zentriq.asset_changes c WHERE c.asset_id = a.id AND c.detected_at > now() - make_interval(days => @d))",
            "unknown" => "(COALESCE(a.device_type, 'unknown') = 'unknown' OR (a.hostname IS NULL AND a.fqdn IS NULL AND a.inventory_status <> 'success' AND NOT EXISTS (SELECT 1 FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id)))",
            "ip_changes" => "EXISTS (SELECT 1 FROM zentriq.asset_changes c WHERE c.asset_id = a.id AND c.kind = 'network' AND c.component = 'IP address' AND c.detected_at > now() - make_interval(days => @d))",
            "hardware_changes" => "EXISTS (SELECT 1 FROM zentriq.asset_changes c WHERE c.asset_id = a.id AND c.kind = 'hardware' AND c.detected_at > now() - make_interval(days => @d))",
            "stale" => "(a.last_seen_at < now() - make_interval(days => @s) OR (a.inventory_status = 'success' AND a.last_inventory_at < now() - make_interval(days => @s)))",
            _ => throw new ArgumentException("Unknown list.", nameof(list)),
        };
        var detail = list switch
        {
            "ip_changes" or "hardware_changes" or "updated" => $"""
                (SELECT COALESCE(jsonb_agg(jsonb_build_object('at', c.detected_at, 'kind', c.kind, 'change', c.change, 'component', c.component, 'item', c.item,
                         'old', c.old_value, 'new', c.new_value) ORDER BY c.detected_at DESC), '[]') FROM (
                   SELECT * FROM zentriq.asset_changes c WHERE c.asset_id = a.id AND c.detected_at > now() - make_interval(days => @d)
                   {(list == "ip_changes" ? "AND c.kind = 'network' AND c.component = 'IP address'" : list == "hardware_changes" ? "AND c.kind = 'hardware'" : "")}
                   ORDER BY c.detected_at DESC LIMIT 5) c)
                """,
            _ => "'[]'::jsonb",
        };
        var order = list switch { "new" => "a.first_seen_at DESC", "stale" => "a.last_seen_at ASC", _ => "a.last_seen_at DESC" };
        await using var cmd = new NpgsqlCommand($$"""
            SELECT jsonb_build_object('id', a.id, 'name', COALESCE(a.hostname, a.fqdn, host(a.primary_ip)), 'ip', host(a.primary_ip), 'deviceType', a.device_type,
                   'category', a.category, 'source', a.source, 'inventoryStatus', a.inventory_status, 'firstSeen', a.first_seen_at, 'lastSeen', a.last_seen_at,
                   'lastInventory', a.last_inventory_at, 'manufacturer', COALESCE(a.manufacturer, a.manual_manufacturer), 'model', COALESCE(a.model, a.manual_model),
                   'serial', a.serial_number, 'mac', a.mac_address::text, 'identity', a.identity, 'changes', {{detail}})::text
              FROM zentriq.assets a
             WHERE a.status = 'active' AND {{where}}
             ORDER BY {{order}} LIMIT @l
            """, conn);
        cmd.Parameters.AddWithValue("d", days);
        cmd.Parameters.AddWithValue("s", staleDays);
        cmd.Parameters.AddWithValue("l", limit);
        (filter ?? DeviceFilter.None).Apply(cmd);
        var rows = new List<JsonElement>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) rows.Add(JsonDocument.Parse(r.GetString(0)).RootElement.Clone());
        return rows;
    }

    // ---- reviews -------------------------------------------------------------------------------------------------

    private const string AssetJson = """
        jsonb_build_object('id', x.id, 'name', COALESCE(x.hostname, x.fqdn, host(x.primary_ip)), 'hostname', x.hostname, 'fqdn', x.fqdn, 'ip', host(x.primary_ip),
          'status', x.status, 'deviceType', x.device_type, 'source', x.source, 'inventoryStatus', x.inventory_status,
          'manufacturer', COALESCE(NULLIF(hx.vendor, ''), x.manufacturer, x.manual_manufacturer), 'model', COALESCE(NULLIF(hx.model, ''), x.model, x.manual_model),
          'serial', COALESCE(x.serial_number, x.manual_serial), 'smbiosUuid', hx.smbios_uuid, 'os', x.os_name,
          'macs', ARRAY(SELECT DISTINCT upper(replace(i.value, '-', ':')) FROM zentriq.asset_identifiers i WHERE i.asset_id = x.id AND i.kind = 'mac'),
          'ips', ARRAY(SELECT DISTINCT host(h.ip) FROM zentriq.asset_address_history h WHERE h.asset_id = x.id AND h.last_seen > now() - interval '30 days'),
          'agents', (SELECT COALESCE(jsonb_agg(jsonb_build_object('id', g.id, 'version', g.agent_version, 'status', g.status, 'lastCheckin', g.last_checkin_at)), '[]')
                       FROM zentriq.agent_registrations g WHERE g.asset_id = x.id),
          'firstSeen', x.first_seen_at, 'lastSeen', x.last_seen_at, 'lastInventory', x.last_inventory_at,
          'software', (SELECT count(*) FROM zentriq.software_inventory s WHERE s.asset_id = x.id), 'identity', x.identity)
        """;

    /// <summary>Reviews with both records side by side (newest first).</summary>
    public static async Task<List<JsonElement>> ReviewsAsync(NpgsqlConnection conn, string status, long? id, int limit, CancellationToken ct, DeviceFilter? filter = null)
    {
        await using var cmd = new NpgsqlCommand($$"""
            SELECT jsonb_build_object('id', v.id, 'kind', v.kind, 'status', v.status, 'reason', v.reason, 'evidence', v.evidence, 'source', v.source,
                   'occurrences', v.occurrences, 'createdAt', v.created_at, 'lastSeenAt', v.last_seen_at, 'decidedAt', v.decided_at, 'decidedBy', v.decided_by_name,
                   'note', v.note,
                   'asset', (SELECT {{AssetJson.Replace("hx.", "h1.").Replace("x.", "a1.")}} FROM zentriq.assets a1 LEFT JOIN zentriq.hardware_inventory h1 ON h1.asset_id = a1.id WHERE a1.id = v.asset_id),
                   'other', (SELECT {{AssetJson.Replace("hx.", "h2.").Replace("x.", "a2.")}} FROM zentriq.assets a2 LEFT JOIN zentriq.hardware_inventory h2 ON h2.asset_id = a2.id WHERE a2.id = v.other_asset_id))::text
              FROM zentriq.asset_identity_reviews v
             WHERE (@id::bigint IS NULL AND (@st = 'all' OR v.status = @st)) OR v.id = @id
             ORDER BY v.last_seen_at DESC LIMIT @l
            """, conn);
        cmd.Parameters.AddWithValue("st", status);
        cmd.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Bigint) { Value = (object?)id ?? DBNull.Value });
        cmd.Parameters.AddWithValue("l", limit);
        // Only the list of reviews is limited; the other record of a pair is always shown.
        if (filter is { Active: true }) { cmd.CommandText = cmd.CommandText.Replace("FROM zentriq.assets a1", "FROM ONLY zentriq.assets a1").Replace("FROM zentriq.assets a2", "FROM ONLY zentriq.assets a2"); filter.Apply(cmd); }
        var rows = new List<JsonElement>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) rows.Add(JsonDocument.Parse(r.GetString(0)).RootElement.Clone());
        return rows;
    }

    public sealed record DecisionResult(bool Ok, string Message, Guid? Kept = null);

    /// <summary>
    /// The administrator's decision on a review: <c>merge</c> (the two records are one device; keep
    /// <paramref name="keepId"/>), <c>distinct</c> (different devices: never merged automatically), <c>replacement</c>
    /// (the newer device replaced the older one: the older is retired and linked), or <c>dismiss</c> (nothing to do).
    /// </summary>
    public static async Task<DecisionResult> DecideAsync(NpgsqlConnection conn, long id, string decision, Guid? keepId, Guid? userId, string userName, string? note, CancellationToken ct)
    {
        Guid a, b; string kind, status;
        await using (var q = new NpgsqlCommand("SELECT asset_id, other_asset_id, kind, status FROM zentriq.asset_identity_reviews WHERE id = @id", conn))
        {
            q.Parameters.AddWithValue("id", id);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return new(false, "Review not found.");
            a = r.GetGuid(0); b = r.IsDBNull(1) ? Guid.Empty : r.GetGuid(1); kind = r.GetString(2); status = r.GetString(3);
        }
        if (status != "open") return new(false, "This review was already decided.");
        if (b == Guid.Empty && decision is "merge" or "replacement" or "distinct")
            return new(false, "This review is about one record; choose Dismiss after checking it.");
        string newStatus;
        Guid? kept = null;
        switch (decision)
        {
            case "merge":
                var keep = keepId ?? a;
                if (keep != a && keep != b) return new(false, "Keep one of the two records.");
                var drop = keep == a ? b : a;
                await Zentriq.Infrastructure.Inventory.DuplicateAssets.MergeAsync(conn, keep, [drop], ct, userName);
                newStatus = "merged"; kept = keep;
                break;
            case "distinct": newStatus = "distinct"; break;
            case "replacement":
                // The older record (seen less recently) was replaced by the newer one.
                await using (var tx = await conn.BeginTransactionAsync(ct))
                {
                    await Zentriq.Infrastructure.Inventory.InventoryActor.SetAsync(conn, tx, userName, ct);
                    Guid? old = null, repl = null;
                    await using (var rp = new NpgsqlCommand("""
                        WITH p AS (SELECT id, last_seen_at FROM zentriq.assets WHERE id IN (@a, @b) ORDER BY last_seen_at ASC LIMIT 1),
                             n AS (SELECT id FROM zentriq.assets WHERE id IN (@a, @b) AND id <> (SELECT id FROM p))
                        UPDATE zentriq.assets SET replaced_by = (SELECT id FROM n), status = CASE WHEN status = 'active' THEN 'retired' ELSE status END,
                               retired_at = COALESCE(retired_at, now()), updated_at = now(), row_version = row_version + 1
                         WHERE id = (SELECT id FROM p)
                        RETURNING id, replaced_by
                        """, conn, tx))
                    {
                        rp.Parameters.AddWithValue("a", a);
                        rp.Parameters.AddWithValue("b", b);
                        await using var r = await rp.ExecuteReaderAsync(ct);
                        if (await r.ReadAsync(ct)) { old = r.GetGuid(0); repl = r.GetGuid(1); }
                    }
                    if (old is { } o && repl is { } n2)
                    {
                        // The lifecycle stage follows, with its event. A merged record (duplicate) has none of its own.
                        await using (var st = new NpgsqlCommand("SELECT status FROM zentriq.assets WHERE id = @id", conn, tx))
                        {
                            st.Parameters.AddWithValue("id", o);
                            if (await st.ExecuteScalarAsync(ct) is "retired")
                                await Zentriq.Infrastructure.Lifecycle.LifecycleStore.RetireAsync(conn, tx, o, "Replaced by another device (Asset Reconciliation)", userName, ct);
                        }
                        await AssetIdentityStore.ChangeAsync(conn, tx, o, "status", "replaced", "Status", "Replaced by another device and retired", "active", n2.ToString(), "review", ct);
                        await AssetIdentityStore.ChangeAsync(conn, tx, n2, "status", "replaced", "Status", "Replaces an earlier device", o.ToString(), null, "review", ct);
                        kept = n2;
                    }
                    await tx.CommitAsync(ct);
                }
                newStatus = "replacement";
                break;
            case "dismiss": newStatus = "dismissed"; break;
            default: return new(false, "Unknown decision.");
        }
        await using (var u = new NpgsqlCommand("""
            UPDATE zentriq.asset_identity_reviews SET status = @s, decided_at = now(), decided_by = @u, decided_by_name = @n, note = @note WHERE id = @id;
            -- The same pair's other open reviews are settled by the same decision.
            UPDATE zentriq.asset_identity_reviews SET status = @s, decided_at = now(), decided_by = @u, decided_by_name = @n, note = 'decided with review ' || @id
             WHERE status = 'open' AND id <> @id AND @b::uuid IS NOT NULL
               AND LEAST(asset_id, COALESCE(other_asset_id, asset_id)) = LEAST(@a, @b) AND GREATEST(asset_id, COALESCE(other_asset_id, asset_id)) = GREATEST(@a, @b);
            """, conn))
        {
            u.Parameters.AddWithValue("id", id);
            u.Parameters.AddWithValue("s", newStatus);
            u.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Uuid) { Value = (object?)userId ?? DBNull.Value });
            u.Parameters.AddWithValue("n", userName);
            u.Parameters.Add(new NpgsqlParameter("note", NpgsqlDbType.Text) { Value = (object?)note ?? DBNull.Value });
            u.Parameters.AddWithValue("a", a);
            u.Parameters.Add(new NpgsqlParameter("b", NpgsqlDbType.Uuid) { Value = b == Guid.Empty ? DBNull.Value : b });
            await u.ExecuteNonQueryAsync(ct);
        }
        if (decision is not "merge")
            await AssetIdentityStore.ChangeAsync(conn, null, a, "identity", "reviewed", "Identity", AssetIdentityStore.Label(kind) + ": " + newStatus,
                null, b == Guid.Empty ? null : b.ToString(), "review by " + userName, ct);
        return new(true, decision switch
        {
            "merge" => "The two records were merged into one device.",
            "distinct" => "Marked as different devices; they will not be merged automatically.",
            "replacement" => "The older device was retired and linked to the device that replaced it.",
            _ => "Dismissed.",
        }, kept);
    }

    // ---- history and relationships -------------------------------------------------------------------------------

    /// <summary>The device's identities with first and last seen, its last identity decision, and its open reviews.</summary>
    public static async Task<string> IdentityAsync(NpgsqlConnection conn, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT jsonb_build_object(
              'decision', a.identity, 'replacedBy', a.replaced_by, 'mergedInto', a.merged_into, 'status', a.status,
              'firstDiscovered', a.first_seen_at, 'lastDiscovered', a.last_seen_at, 'lastInventory', a.last_inventory_at,
              'identifiers', (SELECT COALESCE(jsonb_agg(jsonb_build_object('kind', i.kind, 'value', CASE WHEN i.kind = 'serial' THEN split_part(i.value, '|', 2) ELSE i.value END,
                                'firstSeen', i.created_at, 'lastSeen', i.last_seen_at, 'source', i.source) ORDER BY i.kind, i.created_at), '[]')
                                FROM zentriq.asset_identifiers i WHERE i.asset_id = a.id),
              'addresses', (SELECT COALESCE(jsonb_agg(jsonb_build_object('ip', host(h.ip), 'mac', NULLIF(h.mac_address, '00:00:00:00:00:00')::text, 'interface', h.interface,
                                'source', h.source, 'firstSeen', h.first_seen, 'lastSeen', h.last_seen, 'sightings', h.sightings,
                                'current', EXISTS (SELECT 1 FROM zentriq.asset_addresses c WHERE c.asset_id = a.id AND c.ip = h.ip) OR a.primary_ip = h.ip)
                                ORDER BY h.last_seen DESC), '[]')
                                FROM (SELECT * FROM zentriq.asset_address_history h WHERE h.asset_id = a.id ORDER BY h.last_seen DESC LIMIT 200) h),
              'reviews', (SELECT COALESCE(jsonb_agg(jsonb_build_object('id', v.id, 'kind', v.kind, 'status', v.status, 'reason', v.reason, 'otherAssetId',
                                CASE WHEN v.asset_id = a.id THEN v.other_asset_id ELSE v.asset_id END, 'createdAt', v.created_at, 'decidedAt', v.decided_at,
                                'decidedBy', v.decided_by_name) ORDER BY v.created_at DESC), '[]')
                                FROM zentriq.asset_identity_reviews v WHERE v.asset_id = a.id OR v.other_asset_id = a.id),
              'mergedRecords', (SELECT COALESCE(jsonb_agg(jsonb_build_object('id', m.id, 'name', COALESCE(m.hostname, host(m.primary_ip)), 'firstSeen', m.first_seen_at)), '[]')
                                FROM zentriq.assets m WHERE m.merged_into = a.id))::text
              FROM zentriq.assets a WHERE a.id = @id
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync(ct) as string ?? "null";
    }

    /// <summary>
    /// The device's history as one timeline, newest first: discovered, hardware, operating system, software, network
    /// (addresses and adapters), AI applications, agent, identity and status changes, lifecycle events.
    /// </summary>
    public static async Task<string> TimelineAsync(NpgsqlConnection conn, Guid id, int limit, string? kind, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            WITH t AS (
                SELECT a.first_seen_at AS at, 'discovery' AS kind, 'detected' AS change, 'Device' AS component, 'First discovered' AS item,
                       NULL::text AS old, a.source AS new, a.source AS source FROM zentriq.assets a WHERE a.id = @id
                UNION ALL
                SELECT c.detected_at, CASE WHEN c.component = 'Operating system' THEN 'os' ELSE c.kind END, c.change, c.component, c.item, c.old_value, c.new_value, c.source
                  FROM zentriq.asset_changes c WHERE c.asset_id = @id
                UNION ALL
                SELECT h.first_seen, 'network', 'detected', 'IP address', 'Address first seen', NULL,
                       host(h.ip) || COALESCE(' (' || NULLIF(h.mac_address, '00:00:00:00:00:00')::text || ')', ''), h.source
                  FROM zentriq.asset_address_history h WHERE h.asset_id = @id
                UNION ALL
                SELECT x.at, 'ai', x.event, 'AI application', x.name, NULL, concat_ws(' · ', x.status, x.version, CASE WHEN x.confidence IS NOT NULL THEN x.confidence || ' %' END), x.source
                  FROM zentriq.ai_detection_history x WHERE x.asset_id = @id
                UNION ALL
                SELECT g.enrolled_at, 'agent', 'installed', 'Endpoint agent', 'Agent enrolled', NULL, g.agent_version, 'agent'
                  FROM zentriq.agent_registrations g WHERE g.asset_id = @id AND g.enrolled_at IS NOT NULL
                UNION ALL
                SELECT g.revoked_at, 'agent', 'removed', 'Endpoint agent', 'Agent revoked', g.agent_version, NULL, 'console'
                  FROM zentriq.agent_registrations g WHERE g.asset_id = @id AND g.revoked_at IS NOT NULL
                UNION ALL
                SELECT l.at, 'status', 'changed', 'Lifecycle', l.kind, COALESCE(l.from_stage, l.from_status), COALESCE(l.to_stage, l.to_status, l.reason), l.actor
                  FROM zentriq.asset_lifecycle_events l WHERE l.asset_id = @id
                UNION ALL
                SELECT a.retired_at, 'status', 'changed', 'Status', 'Retired', 'active', a.status, NULL FROM zentriq.assets a WHERE a.id = @id AND a.retired_at IS NOT NULL
                UNION ALL
                SELECT m.updated_at, 'identity', 'merged', 'Identity', 'Duplicate record merged into this device', COALESCE(m.hostname, host(m.primary_ip)), m.id::text, 'duplicates'
                  FROM zentriq.assets m WHERE m.merged_into = @id
                  AND NOT EXISTS (SELECT 1 FROM zentriq.asset_changes c WHERE c.asset_id = @id AND c.kind = 'identity' AND c.change = 'merged' AND c.new_value = m.id::text))
            SELECT COALESCE(jsonb_agg(jsonb_build_object('at', at, 'kind', kind, 'change', change, 'component', component, 'item', item, 'old', old, 'new', new, 'source', source)
                   ORDER BY at DESC), '[]')::text
              FROM (SELECT * FROM t WHERE at IS NOT NULL AND (@k::text IS NULL OR kind = @k) ORDER BY at DESC LIMIT @l) x
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("l", limit);
        cmd.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Text) { Value = (object?)kind ?? DBNull.Value });
        return await cmd.ExecuteScalarAsync(ct) as string ?? "[]";
    }

    /// <summary>
    /// The device's relationships: the host it runs on and the VMs it hosts, the switch ports it is connected to (and,
    /// for a switch, what is connected to it), its interfaces and their addresses, installed software, AI applications,
    /// endpoint agents, and replacement / merge links.
    /// </summary>
    public static async Task<string> RelationshipsAsync(NpgsqlConnection conn, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT jsonb_build_object(
              'hostedOn', (SELECT COALESCE(jsonb_agg(jsonb_build_object('assetId', h.id, 'name', COALESCE(h.hostname, host(h.primary_ip)), 'hypervisor', v.hypervisor,
                              'vmName', v.name, 'state', v.state, 'lastSeen', v.last_seen)), '[]')
                             FROM zentriq.host_virtual_machines v JOIN zentriq.assets h ON h.id = v.asset_id AND h.status = 'active' WHERE v.guest_asset_id = @id),
              'virtualMachines', (SELECT COALESCE(jsonb_agg(jsonb_build_object('assetId', g.id, 'name', v.name, 'guestName', COALESCE(g.hostname, host(g.primary_ip)),
                              'state', v.state, 'hypervisor', v.hypervisor, 'biosUuid', v.bios_uuid, 'lastSeen', v.last_seen) ORDER BY lower(v.name)), '[]')
                             FROM zentriq.host_virtual_machines v LEFT JOIN zentriq.assets g ON g.id = v.guest_asset_id AND g.status = 'active' WHERE v.asset_id = @id),
              'network', (SELECT COALESCE(jsonb_agg(jsonb_build_object('assetId', CASE WHEN l.asset_id = @id THEN l.peer_asset_id ELSE l.asset_id END,
                              'name', CASE WHEN l.asset_id = @id THEN COALESCE(p.hostname, l.peer_name, host(p.primary_ip)) ELSE COALESCE(s.hostname, host(s.primary_ip)) END,
                              'port', CASE WHEN l.asset_id = @id THEN l.port ELSE l.peer_port END,
                              'peerPort', CASE WHEN l.asset_id = @id THEN l.peer_port ELSE l.port END,
                              'kind', l.kind, 'confidence', l.confidence, 'vlans', l.vlans, 'lastSeen', l.last_seen)), '[]')
                             FROM zentriq.network_links l
                             LEFT JOIN zentriq.assets p ON p.id = l.peer_asset_id
                             LEFT JOIN zentriq.assets s ON s.id = l.asset_id
                            WHERE l.asset_id = @id OR l.peer_asset_id = @id),
              'interfaces', (SELECT COALESCE(jsonb_agg(jsonb_build_object('interface', i.interface, 'mac', i.mac, 'ips', i.ips, 'lastSeen', i.last_seen)), '[]') FROM (
                              SELECT COALESCE(x.interface, '') AS interface, NULLIF(x.mac_address, '00:00:00:00:00:00')::text AS mac,
                                     array_agg(DISTINCT host(x.ip)) AS ips, max(x.last_seen) AS last_seen
                                FROM zentriq.asset_address_history x WHERE x.asset_id = @id AND x.last_seen > now() - interval '30 days'
                               GROUP BY 1, 2 ORDER BY max(x.last_seen) DESC LIMIT 64) i),
              'software', jsonb_build_object('count', (SELECT count(*) FROM zentriq.software_inventory s WHERE s.asset_id = @id),
                              'sample', (SELECT COALESCE(jsonb_agg(n ORDER BY n), '[]') FROM (SELECT DISTINCT s.name AS n FROM zentriq.software_inventory s WHERE s.asset_id = @id ORDER BY 1 LIMIT 12) q)),
              'aiApplications', (SELECT COALESCE(jsonb_agg(jsonb_build_object('name', d.name, 'category', d.category, 'status', d.status, 'version', d.version,
                              'confidence', d.confidence, 'firstSeen', d.first_seen, 'lastSeen', d.last_seen) ORDER BY d.name), '[]')
                             FROM zentriq.ai_detections d WHERE d.asset_id = @id),
              'agents', (SELECT COALESCE(jsonb_agg(jsonb_build_object('id', g.id, 'version', g.agent_version, 'status', g.status, 'enrolledAt', g.enrolled_at,
                              'lastCheckin', g.last_checkin_at, 'health', g.health_status) ORDER BY g.enrolled_at DESC), '[]')
                             FROM zentriq.agent_registrations g WHERE g.asset_id = @id),
              'replacedBy', (SELECT jsonb_build_object('assetId', r.id, 'name', COALESCE(r.hostname, host(r.primary_ip))) FROM zentriq.assets a JOIN zentriq.assets r ON r.id = a.replaced_by WHERE a.id = @id),
              'replaces', (SELECT COALESCE(jsonb_agg(jsonb_build_object('assetId', o.id, 'name', COALESCE(o.hostname, host(o.primary_ip)), 'retiredAt', o.retired_at)), '[]')
                             FROM zentriq.assets o WHERE o.replaced_by = @id),
              'mergedRecords', (SELECT count(*) FROM zentriq.assets m WHERE m.merged_into = @id))::text
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync(ct) as string ?? "null";
    }
}
