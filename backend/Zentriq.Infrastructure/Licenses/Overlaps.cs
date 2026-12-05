using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Infrastructure.Deployment;

namespace Zentriq.Infrastructure.Licenses;

/// <summary>
/// Overlapping software (build 163): applications that do the same job (PDF, compression, remote access, password
/// managers …) installed side by side. Functions are built in (Resources/software-functions.json) and point at entries of
/// the software catalogue (plus a few applications of their own); the organisation picks a standard per function and
/// marks the others allowed or to retire. Retiring blocks new installations (application control) and removes the
/// application through licence reclamation, telling the users which application to use instead.
/// </summary>
public static class Overlaps
{
    public sealed class Function
    {
        [JsonPropertyName("key")] public string Key { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("description")] public string Description { get; set; } = "";
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        [JsonPropertyName("catalogKeys")] public List<string> CatalogKeys { get; set; } = [];
        [JsonPropertyName("extra")] public List<SoftwareCatalog.Entry> Extra { get; set; } = [];
    }

    private sealed class File
    {
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        [JsonPropertyName("functions")] public List<Function> Functions { get; set; } = [];
    }

    private static readonly Lazy<IReadOnlyList<Function>> Shared = new(() =>
    {
        using var s = typeof(Overlaps).Assembly.GetManifestResourceStream("Zentriq.Licenses.SoftwareFunctions.json")
            ?? throw new InvalidOperationException("The software functions are missing from this build.");
        return (JsonSerializer.Deserialize<File>(s) ?? new File()).Functions;
    });

    /// <summary>The built-in functions.</summary>
    public static IReadOnlyList<Function> Functions => Shared.Value;

    /// <summary>An application of a function: a catalogue entry (the organisation's own entry of that key wins) or one of the function's own.</summary>
    public sealed record App(string FunctionKey, string Key, string Name, string? Publisher, string[] NamePatterns, string[] PublisherPatterns, SoftwareCatalog.Entry Entry);

    public static List<App> Apps(IEnumerable<SoftwareCatalog.Entry> catalog)
    {
        var byKey = new Dictionary<string, SoftwareCatalog.Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in catalog) byKey[e.Key] = e;   // later (own) entries replace built-in ones
        var list = new List<App>();
        foreach (var f in Functions)
        {
            foreach (var k in f.CatalogKeys)
                if (byKey.TryGetValue(k, out var e)) list.Add(new App(f.Key, e.Key, e.Name, e.Publisher, [.. e.NamePatterns], [.. e.PublisherPatterns], e));
            foreach (var x in f.Extra)
                list.Add(new App(f.Key, x.Key, x.Name, x.Publisher, [.. x.NamePatterns], [.. x.PublisherPatterns], x));
        }
        return list;
    }

    /// <summary>The standard catalogue plus the organisation's own entries.</summary>
    public static async Task<List<SoftwareCatalog.Entry>> CatalogAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        var list = SoftwareCatalog.Standard.Entries.ToList();
        await using var cmd = ds.CreateCommand("SELECT id, key, name, publisher, category, platforms, name_patterns, publisher_patterns FROM zentriq.software_catalog");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new SoftwareCatalog.Entry
            {
                Id = r.GetGuid(0), Key = r.GetString(1), Name = r.GetString(2), Publisher = r.IsDBNull(3) ? null : r.GetString(3), Category = r.GetString(4),
                Platforms = [.. r.GetFieldValue<string[]>(5)], NamePatterns = [.. r.GetFieldValue<string[]>(6)], PublisherPatterns = [.. r.GetFieldValue<string[]>(7)], BuiltIn = false,
            });
        return list;
    }

    /// <summary>
    /// Per application: devices it is installed on, devices where it was used (software metering, 90 days) and how many of
    /// its devices meter, the licensed product with the same installations and its licence cost, and the decision; per
    /// function: devices with two or more of its applications. JSON for the console.
    /// </summary>
    public static async Task<string> LoadAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        var apps = Apps(await CatalogAsync(ds, ct));
        var json = JsonSerializer.Serialize(apps.Select(a => new { fk = a.FunctionKey, ak = a.Key, nm = a.Name, names = a.NamePatterns, pubs = a.PublisherPatterns }));
        await using var cmd = ds.CreateCommand("""
            WITH apps AS (SELECT * FROM jsonb_to_recordset(@apps) AS x(fk text, ak text, nm text, names text[], pubs text[])),
            sw AS (SELECT s.asset_id, s.name, s.publisher FROM zentriq.software_inventory s JOIN zentriq.assets a ON a.id = s.asset_id AND a.status = 'active'),
            dn AS (SELECT DISTINCT name, publisher FROM sw),
            m AS (SELECT apps.fk, apps.ak, dn.name, dn.publisher FROM apps JOIN dn ON dn.name ILIKE ANY (zentriq.sam_like(apps.names))
                   AND (cardinality(apps.pubs) = 0 OR dn.publisher IS NULL OR dn.publisher ILIKE ANY (zentriq.sam_like(apps.pubs)))),
            inst AS (SELECT DISTINCT m.fk, m.ak, sw.asset_id FROM m JOIN sw ON sw.name = m.name AND sw.publisher IS NOT DISTINCT FROM m.publisher),
            dp AS (SELECT DISTINCT product FROM zentriq.software_usage WHERE day > current_date - 90 AND product IS NOT NULL),
            mp AS (SELECT apps.fk, apps.ak, dp.product FROM apps JOIN dp ON dp.product ILIKE ANY (zentriq.sam_like(apps.names))),
            used AS (SELECT DISTINCT mp.fk, mp.ak, u.asset_id FROM mp JOIN zentriq.software_usage u ON u.product = mp.product AND u.day > current_date - 90),
            lic AS (SELECT DISTINCT ON (m.fk, m.ak) m.fk, m.ak, p.id AS product_id, p.name AS product,
                           (SELECT avg(l.unit_cost) FROM zentriq.sam_licenses l WHERE l.product_id = p.id AND l.status = 'active' AND l.unit_cost IS NOT NULL) AS unit_cost,
                           (SELECT min(l.currency) FROM zentriq.sam_licenses l WHERE l.product_id = p.id AND l.status = 'active' AND l.unit_cost IS NOT NULL) AS currency
                      FROM m JOIN zentriq.sam_products p ON p.kind = 'installed' AND p.needs_license AND m.name ILIKE ANY (zentriq.sam_like(p.name_patterns))
                     ORDER BY m.fk, m.ak, p.name),
            per AS (
              SELECT apps.fk, apps.ak, apps.nm,
                     (SELECT count(*) FROM inst i WHERE i.fk = apps.fk AND i.ak = apps.ak) AS devices,
                     (SELECT count(*) FROM inst i JOIN used u ON u.fk = i.fk AND u.ak = i.ak AND u.asset_id = i.asset_id WHERE i.fk = apps.fk AND i.ak = apps.ak) AS used,
                     (SELECT count(*) FROM inst i JOIN zentriq.software_usage_devices md ON md.asset_id = i.asset_id AND md.reported_at > now() - interval '14 days'
                       WHERE i.fk = apps.fk AND i.ak = apps.ak) AS metered,
                     (SELECT string_agg(DISTINCT m.name, ' · ') FROM m WHERE m.fk = apps.fk AND m.ak = apps.ak) AS seen_as
                FROM apps),
            several AS (SELECT fk, count(*) AS devices FROM (SELECT fk, asset_id FROM inst GROUP BY fk, asset_id HAVING count(DISTINCT ak) > 1) t GROUP BY fk)
            SELECT jsonb_build_object(
              'apps', (SELECT COALESCE(jsonb_agg(jsonb_build_object('functionKey', per.fk, 'key', per.ak, 'devices', per.devices, 'used', per.used, 'metered', per.metered,
                         'seenAs', per.seen_as, 'productId', lic.product_id, 'product', lic.product, 'unitCost', lic.unit_cost, 'currency', lic.currency,
                         'decision', d.decision, 'note', d.note, 'decidedBy', d.decided_by, 'decidedAt', d.decided_at,
                         'blocked', EXISTS (SELECT 1 FROM zentriq.app_control_rules r WHERE r.catalog_key = per.ak AND r.action = 'block' AND r.group_id IS NULL AND r.asset_id IS NULL),
                         'removing', (SELECT count(*) FROM zentriq.sam_reclaim_items x JOIN zentriq.sam_products p ON p.id = x.product_id
                                       WHERE (p.catalog_key = 'app:' || per.ak OR lower(p.name) = lower(per.nm)) AND x.purpose = 'retire' AND x.state IN ('candidate','notified','reclaiming')),
                         'removed', (SELECT count(*) FROM zentriq.sam_reclaim_items x JOIN zentriq.sam_products p ON p.id = x.product_id
                                       WHERE (p.catalog_key = 'app:' || per.ak OR lower(p.name) = lower(per.nm)) AND x.purpose = 'retire' AND x.state = 'reclaimed'))), '[]')
                         FROM per LEFT JOIN lic ON lic.fk = per.fk AND lic.ak = per.ak
                         LEFT JOIN zentriq.software_function_decisions d ON d.function_key = per.fk AND d.app_key = per.ak),
              'several', (SELECT COALESCE(jsonb_object_agg(fk, devices), '{}') FROM several),
              'settings', (SELECT COALESCE(jsonb_object_agg(function_key, enabled), '{}') FROM zentriq.software_function_settings)
            )::text
            """);
        cmd.Parameters.Add(new NpgsqlParameter("apps", NpgsqlDbType.Jsonb) { Value = json });
        var data = JsonDocument.Parse(await cmd.ExecuteScalarAsync(ct) as string ?? "{}").RootElement;

        var settings = data.GetProperty("settings");
        var several = data.GetProperty("several");
        var stats = data.GetProperty("apps").EnumerateArray().ToDictionary(a => (a.GetProperty("functionKey").GetString()!, a.GetProperty("key").GetString()!), a => a);
        var functions = Functions.Select(f =>
        {
            var enabled = settings.TryGetProperty(f.Key, out var en) ? en.GetBoolean() : f.Enabled;
            var list = apps.Where(a => a.FunctionKey == f.Key).Select(a =>
            {
                var st = stats.GetValueOrDefault((a.FunctionKey, a.Key));
                return new
                {
                    key = a.Key, name = a.Name, publisher = a.Publisher, builtIn = a.Entry.BuiltIn && a.Entry.Id is null,
                    inCatalog = f.CatalogKeys.Contains(a.Key, StringComparer.OrdinalIgnoreCase), stats = st.ValueKind == JsonValueKind.Object ? st : (JsonElement?)null,
                };
            }).ToList();
            var installed = list.Count(a => a.stats is { } x && x.GetProperty("devices").GetInt64() > 0);
            return new
            {
                key = f.Key, name = f.Name, description = f.Description, enabled, installed, overlap = enabled && installed > 1,
                devicesWithSeveral = several.TryGetProperty(f.Key, out var sv) ? sv.GetInt64() : 0,
                apps = list,
            };
        }).ToList();
        return JsonSerializer.Serialize(new { functions });
    }
}
