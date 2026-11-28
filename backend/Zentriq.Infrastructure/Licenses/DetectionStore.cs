using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Inventory;

namespace Zentriq.Infrastructure.Licenses;

/// <summary>A detection rule as the console shows and edits it.</summary>
public sealed record DetectionRuleRow
{
    [JsonPropertyName("id")] public Guid Id { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("vendor")] public string? Vendor { get; init; }
    [JsonPropertyName("kind")] public string Kind { get; init; } = "account";
    [JsonPropertyName("source")] public string Source { get; init; } = "file";
    [JsonPropertyName("os")] public string Os { get; init; } = "windows";
    [JsonPropertyName("path")] public string Path { get; init; } = "";
    [JsonPropertyName("valueName")] public string? ValueName { get; init; }
    [JsonPropertyName("pattern")] public string? Pattern { get; init; }
    [JsonPropertyName("extensions")] public string? Extensions { get; init; }
    [JsonPropertyName("exclude")] public string? Exclude { get; init; }
    [JsonPropertyName("products")] public string[] Products { get; init; } = [];
    [JsonPropertyName("keyProduct")] public string? KeyProduct { get; init; }
    [JsonPropertyName("enabled")] public bool Enabled { get; init; } = true;
    [JsonPropertyName("builtin")] public bool Builtin { get; init; }
    [JsonPropertyName("notes")] public string? Notes { get; init; }
    [JsonPropertyName("updatedAt")] public DateTimeOffset UpdatedAt { get; init; }
    [JsonPropertyName("accounts")] public long Accounts { get; init; }
    [JsonPropertyName("devices")] public long Devices { get; init; }

    public DetectionRule ToAgentRule() => new()
    {
        Id = Id.ToString(), Name = Name, Vendor = Vendor, Product = KeyProduct, Kind = Kind, Source = Source, Os = Os, Path = Path,
        ValueName = ValueName, Pattern = Pattern, Extensions = Extensions, Exclude = Exclude,
    };
}

/// <summary>
/// Detection rules (build 147) and the accounts the agents find with them. The revision the agents compare changes
/// with every edit of a rule and with the "Detect signed-in accounts" setting.
/// </summary>
public static class DetectionStore
{
    private const string Columns = """
        r.id, r.name, r.vendor, r.kind, r.source, r.os, r.path, r.value_name, r.pattern, r.extensions, r.exclude, r.products, r.key_product,
        r.enabled, r.builtin_key IS NOT NULL, r.notes, r.updated_at
        """;

    public static async Task<long> RevisionAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        var on = (await LicenseSettings.LoadAsync(ds, ct)).AccountDetection;
        await using var cmd = ds.CreateCommand("SELECT COALESCE((max(extract(epoch FROM updated_at)) * 1000)::bigint, 0) + count(*) FROM zentriq.sam_detection_rules");
        var raw = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct) ?? 0L);
        return on ? raw * 2 + 2 : raw * 2 + 1;
    }

    /// <summary>The rules for agents: the enabled ones (none while detection is switched off).</summary>
    public static async Task<DetectionPolicy> PolicyAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        var on = (await LicenseSettings.LoadAsync(ds, ct)).AccountDetection;
        var policy = new DetectionPolicy { Revision = await RevisionAsync(ds, ct), Enabled = on };
        if (on) policy.Rules = (await ListAsync(ds, false, ct)).Where(r => r.Enabled).Select(r => r.ToAgentRule()).ToList();
        return policy;
    }

    public static async Task<List<DetectionRuleRow>> ListAsync(NpgsqlDataSource ds, bool withCounts, CancellationToken ct)
    {
        var sql = withCounts
            ? $"""
               SELECT {Columns}, COALESCE(c.accounts, 0), COALESCE(c.devices, 0)
                 FROM zentriq.sam_detection_rules r
                 LEFT JOIN (SELECT rule_id, count(DISTINCT lower(account)) AS accounts, count(DISTINCT asset_id) AS devices
                              FROM zentriq.sam_device_accounts GROUP BY 1) c ON c.rule_id = r.id
                ORDER BY r.builtin_key IS NULL, lower(COALESCE(r.vendor, '')), lower(r.name), r.os
               """
            : $"SELECT {Columns}, 0, 0 FROM zentriq.sam_detection_rules r ORDER BY lower(r.name)";
        await using var cmd = ds.CreateCommand(sql);
        var list = new List<DetectionRuleRow>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    public static async Task<DetectionRuleRow?> GetAsync(NpgsqlDataSource ds, Guid id, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand($"SELECT {Columns}, 0, 0 FROM zentriq.sam_detection_rules r WHERE r.id = @id");
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    private static DetectionRuleRow Read(NpgsqlDataReader r)
    {
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return new DetectionRuleRow
        {
            Id = r.GetGuid(0), Name = r.GetString(1), Vendor = S(2), Kind = r.GetString(3), Source = r.GetString(4), Os = r.GetString(5),
            Path = r.GetString(6), ValueName = S(7), Pattern = S(8), Extensions = S(9), Exclude = S(10), Products = r.GetFieldValue<string[]>(11),
            KeyProduct = S(12), Enabled = r.GetBoolean(13), Builtin = r.GetBoolean(14), Notes = S(15), UpdatedAt = r.GetFieldValue<DateTimeOffset>(16),
            Accounts = Convert.ToInt64(r.GetValue(17)), Devices = Convert.ToInt64(r.GetValue(18)),
        };
    }

    /// <summary>Inserts (id empty) or updates a rule. A built-in rule keeps its locations; only enabled, products and exclusions change.</summary>
    public static async Task<Guid> SaveAsync(NpgsqlDataSource ds, DetectionRuleRow rule, string? user, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(rule.Id == Guid.Empty
            ? """
              INSERT INTO zentriq.sam_detection_rules (name, vendor, kind, source, os, path, value_name, pattern, extensions, exclude, products, key_product, enabled, notes, created_by)
              VALUES (@name, @vendor, @kind, @source, @os, @path, @value, @pattern, @ext, @exclude, @products, @kp, @enabled, @notes, @user)
              RETURNING id
              """
            : """
              UPDATE zentriq.sam_detection_rules SET
                     name = CASE WHEN builtin_key IS NULL THEN @name ELSE name END,
                     vendor = CASE WHEN builtin_key IS NULL THEN @vendor ELSE vendor END,
                     kind = CASE WHEN builtin_key IS NULL THEN @kind ELSE kind END,
                     source = CASE WHEN builtin_key IS NULL THEN @source ELSE source END,
                     os = CASE WHEN builtin_key IS NULL THEN @os ELSE os END,
                     path = CASE WHEN builtin_key IS NULL THEN @path ELSE path END,
                     value_name = CASE WHEN builtin_key IS NULL THEN @value ELSE value_name END,
                     pattern = CASE WHEN builtin_key IS NULL THEN @pattern ELSE pattern END,
                     extensions = CASE WHEN builtin_key IS NULL THEN @ext ELSE extensions END,
                     key_product = CASE WHEN builtin_key IS NULL THEN @kp ELSE key_product END,
                     notes = CASE WHEN builtin_key IS NULL THEN @notes ELSE notes END,
                     exclude = @exclude, products = @products, enabled = @enabled, updated_at = now()
               WHERE id = @id
              RETURNING id
              """);
        cmd.Parameters.AddWithValue("id", rule.Id);
        cmd.Parameters.AddWithValue("name", rule.Name.Trim());
        cmd.Parameters.Add(Text("vendor", rule.Vendor));
        cmd.Parameters.AddWithValue("kind", rule.Kind);
        cmd.Parameters.AddWithValue("source", rule.Source);
        cmd.Parameters.AddWithValue("os", rule.Os);
        cmd.Parameters.AddWithValue("path", rule.Path.Trim());
        cmd.Parameters.Add(Text("value", rule.ValueName));
        cmd.Parameters.Add(Text("pattern", rule.Pattern));
        cmd.Parameters.Add(Text("ext", rule.Extensions));
        cmd.Parameters.Add(Text("exclude", rule.Exclude));
        cmd.Parameters.Add(new NpgsqlParameter("products", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = rule.Products.Select(p => p.Trim()).Where(p => p.Length is > 0 and <= 200).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToArray(),
        });
        cmd.Parameters.Add(Text("kp", rule.KeyProduct));
        cmd.Parameters.AddWithValue("enabled", rule.Enabled);
        cmd.Parameters.Add(Text("notes", rule.Notes));
        cmd.Parameters.Add(Text("user", user));
        var id = await cmd.ExecuteScalarAsync(ct);
        return id is Guid g ? g : Guid.Empty;
    }

    /// <summary>Deletes a rule of the administrators' own (built-in rules are switched off instead) with the accounts it found.</summary>
    public static async Task<bool?> DeleteAsync(NpgsqlDataSource ds, Guid id, CancellationToken ct)
    {
        var rule = await GetAsync(ds, id, ct);
        if (rule is null) return null;
        if (rule.Builtin) return false;
        await using var cmd = ds.CreateCommand("DELETE FROM zentriq.sam_detection_rules WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
        return true;
    }

    /// <summary>
    /// Stores the accounts a device reported with its inventory: new ones are added, seen ones refreshed, the device's
    /// accounts no longer reported are removed. Revision 0 (detection off on the agent) or the setting off removes them all.
    /// </summary>
    public static async Task RecordAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid assetId, IReadOnlyList<DetectedAccount> accounts, long? revision, CancellationToken ct)
    {
        await using (var on = new NpgsqlCommand("SELECT (value->>'accountDetection')::boolean FROM zentriq.system_settings WHERE key = @k", conn, tx))
        {
            on.Parameters.AddWithValue("k", LicenseSettings.Key);
            if (await on.ExecuteScalarAsync(ct) is false || revision == 0) accounts = [];
        }
        var rows = accounts
            .Where(a => Guid.TryParse(a.RuleId, out _) && !string.IsNullOrWhiteSpace(a.Account))
            .Select(a => (Rule: Guid.Parse(a.RuleId), User: Cut(a.User, 200) ?? "", Account: Cut(a.Account, 254)!, Location: Cut(a.Location, 400)))
            .GroupBy(a => (a.Rule, a.User, a.Account.ToLowerInvariant())).Select(g => g.First())
            .Take(AccountDetector.MaxAccounts).ToList();
        await using var cmd = new NpgsqlCommand("""
            WITH input AS (
                SELECT * FROM unnest(@rules::uuid[], @users::text[], @accounts::text[], @locations::text[]) AS t(rule_id, os_user, account, location)
                 WHERE EXISTS (SELECT 1 FROM zentriq.sam_detection_rules r WHERE r.id = t.rule_id)),
            up AS (
                INSERT INTO zentriq.sam_device_accounts AS d (asset_id, rule_id, os_user, account, location)
                SELECT @a, rule_id, os_user, account, location FROM input
                ON CONFLICT (asset_id, rule_id, os_user, lower(account)) DO UPDATE SET last_seen_at = now(), location = EXCLUDED.location, account = EXCLUDED.account
                RETURNING d.id)
            DELETE FROM zentriq.sam_device_accounts x WHERE x.asset_id = @a AND NOT EXISTS (SELECT 1 FROM up WHERE up.id = x.id)
            """, conn, tx);
        cmd.Parameters.AddWithValue("a", assetId);
        cmd.Parameters.Add(new NpgsqlParameter("rules", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = rows.Select(r => r.Rule).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("users", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = rows.Select(r => r.User).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("accounts", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = rows.Select(r => r.Account).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("locations", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = rows.Select(r => r.Location).ToArray() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Removes every account found (detection switched off).</summary>
    public static async Task ClearAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("DELETE FROM zentriq.sam_device_accounts");
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string? Cut(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Replace("\0", "").Trim();
        return t.Length == 0 ? null : t.Length > max ? t[..max] : t;
    }

    private static NpgsqlParameter Text(string name, string? value) =>
        new(name, NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim() };
}
