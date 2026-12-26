using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Inventory;
using Zentriq.Inventory.Ai;

namespace Zentriq.Infrastructure.Inventory;

/// <summary>
/// AI tool detections (build 176): the signature catalogue (built-in + custom), packages, detections with their
/// evidence and history. Detections come from a device's inventory (agent, WinRM, SSH) and, separately, from network
/// probes of discovery scans; the two never overwrite each other.
/// </summary>
public static class AiStore
{
    // Per database (host, port, name): a process may serve more than one (tests do).
    private static readonly Dictionary<string, (AiCatalog Catalog, DateTime At)> Cache = new();
    private static readonly object CacheLock = new();

    public static void Invalidate() { lock (CacheLock) Cache.Clear(); }

    /// <summary>The effective catalogue: built-in signatures without the switched-off ones, plus custom signatures.</summary>
    public static async Task<AiCatalog> CatalogAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var cacheKey = $"{conn.Host}:{conn.Port}/{conn.Database}";
        lock (CacheLock)
            if (Cache.TryGetValue(cacheKey, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(30)) return c.Catalog;
        var custom = new List<AiSignature>();
        var disabled = new List<string>();
        await using (var cmd = new NpgsqlCommand("SELECT key, builtin, enabled, definition::text FROM zentriq.ai_signatures", conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var key = r.GetString(0);
                if (!r.GetBoolean(2)) { disabled.Add(key); continue; }
                if (r.GetBoolean(1) || r.IsDBNull(3)) continue;
                try
                {
                    var sig = AiCatalog.Parse(r.GetString(3));
                    sig.Key = key;
                    if (AiCatalog.Validate(sig).Count == 0) custom.Add(sig);
                }
                catch (JsonException) { }
            }
        var catalog = AiCatalog.Combine(AiCatalog.Builtin, custom, disabled);
        lock (CacheLock) Cache[cacheKey] = (catalog, DateTime.UtcNow);
        return catalog;
    }

    public static async Task<AiCatalog> CatalogAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        return await CatalogAsync(conn, null, ct);
    }

    /// <summary>Replaces the device's packages (Python, Node.js, Store apps, editor extensions).</summary>
    public static async Task SavePackagesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid assetId, InventoryDocument doc, CancellationToken ct)
    {
        if (doc.Packages is null) return;   // not collected (older agent, WinRM without file access): keep what is known
        await using (var del = new NpgsqlCommand("DELETE FROM zentriq.software_packages WHERE asset_id = @a", conn, tx))
        {
            del.Parameters.AddWithValue("a", assetId);
            await del.ExecuteNonQueryAsync(ct);
        }
        var items = doc.Packages.Where(p => p.Ecosystem is "pypi" or "npm" or "appx" or "vscode" && p.Name.Length > 0).Take(10_000).ToList();
        if (items.Count == 0) return;
        await using var ins = new NpgsqlCommand("""
            INSERT INTO zentriq.software_packages (asset_id, ecosystem, name, version, location, user_name)
            SELECT @a, e, n, v, l, u FROM unnest(@e, @n, @v, @l, @u) AS t(e, n, v, l, u)
            """, conn, tx);
        ins.Parameters.AddWithValue("a", assetId);
        ins.Parameters.Add(Arr("e", items.Select(i => i.Ecosystem)));
        ins.Parameters.Add(Arr("n", items.Select(i => Cut(i.Name, 214))));
        ins.Parameters.Add(Arr("v", items.Select(i => Cut(i.Version, 100))));
        ins.Parameters.Add(Arr("l", items.Select(i => Cut(i.Location, 400))));
        ins.Parameters.Add(Arr("u", items.Select(i => Cut(i.User, 100))));
        await ins.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Detections from the device's own inventory: new, changed and gone products, with evidence and history.</summary>
    public static async Task SaveInventoryAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid assetId, InventoryDocument doc, AiCatalog catalog, CancellationToken ct)
    {
        var found = AiDetector.Detect(doc, catalog);
        await SaveAsync(conn, tx, assetId, "inventory", found, removeMissing: true, ct);
    }

    /// <summary>Detections from a discovery scan's network probes of the device (identification only).</summary>
    public static async Task SaveNetworkAsync(NpgsqlConnection conn, Guid assetId, List<AiDetection> found, bool probed, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SaveAsync(conn, tx, assetId, "network", found, removeMissing: probed, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task SaveAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid assetId, string source, List<AiDetection> found, bool removeMissing, CancellationToken ct)
    {
        var existing = new Dictionary<string, (long Id, string Status, string? Version, int Confidence)>();
        await using (var cmd = new NpgsqlCommand("SELECT id, signature_key, status, version, confidence FROM zentriq.ai_detections WHERE asset_id = @a AND source = @s", conn, tx))
        {
            cmd.Parameters.AddWithValue("a", assetId);
            cmd.Parameters.AddWithValue("s", source);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) existing[r.GetString(1)] = (r.GetInt64(0), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetInt32(4));
        }
        foreach (var d in found)
        {
            var had = existing.TryGetValue(d.Key, out var prev);
            var changed = had && (prev.Status != d.Status || prev.Version != d.Version);
            await using var up = new NpgsqlCommand("""
                INSERT INTO zentriq.ai_detections (asset_id, signature_key, source, name, vendor, category, version, installed, running, service_registered,
                    network_reachable, execution_observed, status, agent_instance, confidence, models, endpoints, signature_version)
                VALUES (@a, @k, @src, @n, @v, @c, @ver, @i, @r, @sr, @nr, @eo, @st, @ag, @conf, @m, @ep, @sv)
                ON CONFLICT (asset_id, signature_key, source) DO UPDATE SET name = EXCLUDED.name, vendor = EXCLUDED.vendor, category = EXCLUDED.category,
                    version = EXCLUDED.version, installed = EXCLUDED.installed, running = EXCLUDED.running, service_registered = EXCLUDED.service_registered,
                    network_reachable = EXCLUDED.network_reachable, execution_observed = EXCLUDED.execution_observed, status = EXCLUDED.status,
                    agent_instance = EXCLUDED.agent_instance, confidence = EXCLUDED.confidence, models = EXCLUDED.models, endpoints = EXCLUDED.endpoints,
                    signature_version = EXCLUDED.signature_version, last_seen = now(),
                    last_changed = CASE WHEN zentriq.ai_detections.status IS DISTINCT FROM EXCLUDED.status OR zentriq.ai_detections.version IS DISTINCT FROM EXCLUDED.version
                                        THEN now() ELSE zentriq.ai_detections.last_changed END
                RETURNING id
                """, conn, tx);
            up.Parameters.AddWithValue("a", assetId);
            up.Parameters.AddWithValue("k", d.Key);
            up.Parameters.AddWithValue("src", source);
            up.Parameters.AddWithValue("n", d.Name);
            up.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Text) { Value = (object?)d.Vendor ?? DBNull.Value });
            up.Parameters.AddWithValue("c", d.Category);
            up.Parameters.Add(new NpgsqlParameter("ver", NpgsqlDbType.Text) { Value = (object?)Cut(d.Version, 100) ?? DBNull.Value });
            up.Parameters.AddWithValue("i", d.Installed);
            up.Parameters.AddWithValue("r", d.Running);
            up.Parameters.AddWithValue("sr", d.ServiceRegistered);
            up.Parameters.AddWithValue("nr", d.NetworkReachable);
            up.Parameters.AddWithValue("eo", d.ExecutionObserved);
            up.Parameters.AddWithValue("st", d.Status);
            up.Parameters.AddWithValue("ag", d.AgentInstance);
            up.Parameters.AddWithValue("conf", Math.Clamp(d.Confidence, 0, 100));
            up.Parameters.Add(Arr("m", d.Models.Take(100)));
            up.Parameters.Add(Arr("ep", d.Endpoints.Take(50)));
            up.Parameters.Add(new NpgsqlParameter("sv", NpgsqlDbType.Text) { Value = (object?)d.SignatureVersion ?? DBNull.Value });
            var id = (long)(await up.ExecuteScalarAsync(ct))!;

            await using (var del = new NpgsqlCommand("DELETE FROM zentriq.ai_detection_evidence WHERE detection_id = @id", conn, tx))
            {
                del.Parameters.AddWithValue("id", id);
                await del.ExecuteNonQueryAsync(ct);
            }
            var ev = d.Evidence.Take(100).ToList();
            await using (var ins = new NpgsqlCommand("""
                INSERT INTO zentriq.ai_detection_evidence (detection_id, asset_id, type, status, detail, confidence)
                SELECT @id, @a, t, s, d, c FROM unnest(@t, @s, @d, @c) AS x(t, s, d, c)
                """, conn, tx))
            {
                ins.Parameters.AddWithValue("id", id);
                ins.Parameters.AddWithValue("a", assetId);
                ins.Parameters.Add(Arr("t", ev.Select(e => e.Type)));
                ins.Parameters.Add(Arr("s", ev.Select(e => e.Status)));
                ins.Parameters.Add(Arr("d", ev.Select(e => Cut(e.Detail, 1000))));
                ins.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = ev.Select(e => Math.Clamp(e.Confidence, 0, 100)).ToArray() });
                await ins.ExecuteNonQueryAsync(ct);
            }
            if (!had || changed)
                await HistoryAsync(conn, tx, assetId, d.Key, source, d.Name, had ? "changed" : "detected", d.Status, d.Version, d.Confidence,
                    had ? $"{prev.Status}{(prev.Version is null ? "" : " " + prev.Version)} → {d.Status}{(d.Version is null ? "" : " " + d.Version)}" : string.Join("; ", d.Evidence.Take(3).Select(e => e.Detail)), ct);
        }
        if (!removeMissing) return;
        var keys = found.Select(f => f.Key).ToHashSet();
        foreach (var (key, prev) in existing.Where(e => !keys.Contains(e.Key)))
        {
            string name;
            await using (var del = new NpgsqlCommand("DELETE FROM zentriq.ai_detections WHERE id = @id RETURNING name", conn, tx))
            {
                del.Parameters.AddWithValue("id", prev.Id);
                name = (string)(await del.ExecuteScalarAsync(ct) ?? key);
            }
            await HistoryAsync(conn, tx, assetId, key, source, name, "removed", prev.Status, prev.Version, prev.Confidence,
                source == "network" ? "No longer answers on the network" : "No longer found in the device's inventory", ct);
        }
    }

    private static async Task HistoryAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid assetId, string key, string source, string name, string ev, string? status,
        string? version, int? confidence, string? detail, CancellationToken ct)
    {
        await using var h = new NpgsqlCommand("""
            INSERT INTO zentriq.ai_detection_history (asset_id, signature_key, source, name, event, status, version, confidence, detail)
            VALUES (@a, @k, @s, @n, @e, @st, @v, @c, @d)
            """, conn, tx);
        h.Parameters.AddWithValue("a", assetId);
        h.Parameters.AddWithValue("k", key);
        h.Parameters.AddWithValue("s", source);
        h.Parameters.AddWithValue("n", name);
        h.Parameters.AddWithValue("e", ev);
        h.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)status ?? DBNull.Value });
        h.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Text) { Value = (object?)Cut(version, 100) ?? DBNull.Value });
        h.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Integer) { Value = (object?)confidence ?? DBNull.Value });
        h.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Text) { Value = (object?)Cut(detail, 1000) ?? DBNull.Value });
        await h.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Re-runs the catalogue over every device's stored inventory (after a signature was added, changed or switched
    /// off): the stored document plus the software and package tables. No device is contacted.
    /// </summary>
    public static async Task<int> ReevaluateAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        Invalidate();
        var ids = new List<Guid>();
        await using (var cmd = ds.CreateCommand("SELECT d.asset_id FROM zentriq.asset_inventory_documents d JOIN zentriq.assets a ON a.id = d.asset_id AND a.status = 'active'"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        var n = 0;
        foreach (var id in ids)
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            var catalog = await CatalogAsync(conn, null, ct);
            var doc = await StoredDocumentAsync(conn, id, ct);
            if (doc is null) continue;
            await using var tx = await conn.BeginTransactionAsync(ct);
            await SaveInventoryAsync(conn, tx, id, doc, catalog, ct);
            // Software categories follow the catalogue: programs a signature identifies are "ai", the others keep their rule category.
            var ai = AiDetector.SoftwareNames(doc, catalog);
            var names = doc.Software.Select(x => x.Name).Distinct().ToList();
            await using (var cat = new NpgsqlCommand("""
                UPDATE zentriq.software_inventory s SET category = t.c FROM unnest(@n, @c) AS t(n, c)
                 WHERE s.asset_id = @a AND s.name = t.n AND s.category IS DISTINCT FROM t.c
                """, conn, tx))
            {
                cat.Parameters.AddWithValue("a", id);
                cat.Parameters.Add(Arr("n", names));
                cat.Parameters.Add(Arr("c", names.Select(nm => ai.Contains(nm) ? "ai" : SoftwareCategories.Classify(nm, doc.Software.First(x => x.Name == nm).Publisher))));
                await cat.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            n++;
        }
        return n;
    }

    /// <summary>The last inventory of a device as stored: document, software list and packages.</summary>
    public static async Task<InventoryDocument?> StoredDocumentAsync(NpgsqlConnection conn, Guid assetId, CancellationToken ct)
    {
        InventoryDocument? doc;
        await using (var cmd = new NpgsqlCommand("SELECT document::text FROM zentriq.asset_inventory_documents WHERE asset_id = @a", conn))
        {
            cmd.Parameters.AddWithValue("a", assetId);
            if (await cmd.ExecuteScalarAsync(ct) is not string json) return null;
            doc = JsonSerializer.Deserialize<InventoryDocument>(json, InventoryStore.Json);
        }
        if (doc is null) return null;
        doc.Software.Clear();
        await using (var cmd = new NpgsqlCommand("SELECT name, version, publisher, source, install_location, registry_key, user_sid FROM zentriq.software_inventory WHERE asset_id = @a", conn))
        {
            cmd.Parameters.AddWithValue("a", assetId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                doc.Software.Add(new SoftwareItem
                {
                    Name = r.GetString(0), Version = S(r, 1), Publisher = S(r, 2), Source = S(r, 3), InstallLocation = S(r, 4), Key = S(r, 5), UserSid = S(r, 6),
                });
        }
        var pkgs = new List<PackageItem>();
        await using (var cmd = new NpgsqlCommand("SELECT ecosystem, name, version, location, user_name FROM zentriq.software_packages WHERE asset_id = @a", conn))
        {
            cmd.Parameters.AddWithValue("a", assetId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                pkgs.Add(new PackageItem { Ecosystem = r.GetString(0), Name = r.GetString(1), Version = S(r, 2), Location = S(r, 3), User = S(r, 4) });
        }
        doc.Packages = pkgs.Count > 0 ? pkgs : null;
        return doc;
    }

    private static string? S(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
    private static NpgsqlParameter Arr(string name, IEnumerable<string?> values) =>
        new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values.ToArray() };
}
