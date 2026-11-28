using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Licenses;
using Zentriq.Inventory;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Accounts signed in to software and licence keys found by detection rules (build 147): the rules (built-in and the
/// administrators' own, for any software), the accounts found on devices, and per product the named accounts
/// reconciled with the vendor's list of assigned accounts and with software metering.
/// </summary>
public static class DetectionEndpoints
{
    public sealed record RuleBody(
        string? Name, string? Vendor, string? Kind, string? Source, string? Os, string? Path, string? ValueName, string? Pattern,
        string? Extensions, string? Exclude, string[]? Products, string? KeyProduct, bool? Enabled, string? Notes);

    public sealed record TestBody(RuleBody? Rule, string? Text);

    public static void MapDetectionEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/sam").WithTags("Software license management").RequireModule(Modules.Licenses).RequireAuthorization(Permissions.LicensesView);

        g.MapGet("/detection-rules", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            var settings = await LicenseSettings.LoadAsync(ds, ct);
            return Results.Ok(new { enabled = settings.AccountDetection, rules = await DetectionStore.ListAsync(ds, true, ct) });
        });

        g.MapPost("/detection-rules", async (RuleBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var (rule, problem) = Check(body, Guid.Empty, null);
            if (problem is not null) return problem;
            var id = await DetectionStore.SaveAsync(ds, rule!, rc.UserName, ct);
            await rc.AuditAsync("licenses.detection_rule_create", rule!.Name, detail: Describe(rule));
            return Results.Ok(await DetectionStore.GetAsync(ds, id, ct));
        }).RequireAuthorization(Permissions.LicensesManage);

        g.MapPut("/detection-rules/{id:guid}", async (Guid id, RuleBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var existing = await DetectionStore.GetAsync(ds, id, ct);
            if (existing is null) return Results.NotFound();
            var (rule, problem) = Check(body, id, existing);
            if (problem is not null) return problem;
            await DetectionStore.SaveAsync(ds, rule!, rc.UserName, ct);
            var saved = await DetectionStore.GetAsync(ds, id, ct);
            await rc.AuditAsync("licenses.detection_rule_update", saved!.Name, detail: Describe(saved));
            return Results.Ok(saved);
        }).RequireAuthorization(Permissions.LicensesManage);

        g.MapDelete("/detection-rules/{id:guid}", async (Guid id, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            var existing = await DetectionStore.GetAsync(ds, id, ct);
            var done = await DetectionStore.DeleteAsync(ds, id, ct);
            if (done is null) return Results.NotFound();
            if (done == false) return Results.Problem(statusCode: 409, title: "A built-in rule cannot be deleted; switch it off instead.");
            await rc.AuditAsync("licenses.detection_rule_delete", existing!.Name);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.LicensesManage);

        // Tries a rule's pattern on a sample (e.g. a few lines of the settings file) before it is sent to the devices.
        g.MapPost("/detection-rules/test", (TestBody body) =>
        {
            var b = body.Rule ?? new RuleBody(null, null, null, null, null, null, null, null, null, null, null, null, null, null);
            var rule = new DetectionRule
            {
                Name = "test", Kind = b.Kind is "key" ? "key" : "account", Source = b.Source ?? "file", Pattern = Blank(b.Pattern), Exclude = Blank(b.Exclude),
                ValueName = Blank(b.ValueName),
            };
            if (!string.IsNullOrWhiteSpace(rule.Pattern))
            {
                try { _ = new System.Text.RegularExpressions.Regex(rule.Pattern); }
                catch (ArgumentException ex) { return Validation.Problem("pattern", "The pattern is not a valid regular expression: " + ex.Message); }
            }
            var text = body.Text ?? "";
            if (text.Length > 200_000) return Validation.Problem("text", "Paste up to 200 000 characters.");
            var values = AccountDetector.Extract(rule, text, wholeValueWhenNoPattern: rule.Source == "registry" && rule.ValueName != "*");
            return Results.Ok(new { values = rule.Kind == "key" ? values.Select(Mask).ToList() : values });
        });

        // Every account found on the devices, with where it was seen.
        g.MapGet("/accounts", async (NpgsqlDataSource ds, string? q, Guid? ruleId, Guid? assetId, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT jsonb_build_object(
                  'enabled', COALESCE((SELECT (value->>'accountDetection')::boolean FROM zentriq.system_settings WHERE key = 'licenses.settings'), true),
                  'rows', COALESCE((SELECT jsonb_agg(to_jsonb(t) ORDER BY t."lastSeenAt" DESC, t."account") FROM (
                    SELECT lower(d.account) AS "account", r.id AS "ruleId", r.name AS "rule", r.vendor AS "vendor",
                           count(DISTINCT d.asset_id) AS "devices", count(DISTINCT d.os_user) FILTER (WHERE d.os_user <> '') AS "users",
                           min(d.first_seen_at) AS "firstSeenAt", max(d.last_seen_at) AS "lastSeenAt",
                           jsonb_agg(jsonb_build_object('assetId', a.id, 'hostname', COALESCE(a.hostname, host(a.primary_ip)), 'osUser', d.os_user,
                                     'location', d.location, 'lastSeenAt', d.last_seen_at) ORDER BY d.last_seen_at DESC) AS "seen"
                      FROM zentriq.sam_device_accounts d
                      JOIN zentriq.sam_detection_rules r ON r.id = d.rule_id
                      JOIN zentriq.assets a ON a.id = d.asset_id AND a.status = 'active'
                     WHERE (@rule::uuid IS NULL OR d.rule_id = @rule) AND (@asset::uuid IS NULL OR d.asset_id = @asset)
                       AND (@q::text IS NULL OR d.account ILIKE '%' || @q || '%' OR d.os_user ILIKE '%' || @q || '%' OR a.hostname ILIKE '%' || @q || '%'
                            OR r.name ILIKE '%' || @q || '%' OR r.vendor ILIKE '%' || @q || '%')
                     GROUP BY 1, 2, 3, 4
                     LIMIT 10000) t), '[]'::jsonb))::text
                """);
            cmd.Parameters.Add(new NpgsqlParameter("rule", NpgsqlDbType.Uuid) { Value = (object?)ruleId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("asset", NpgsqlDbType.Uuid) { Value = (object?)assetId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(q) ? DBNull.Value : q.Trim().Replace("%", "") });
            return Results.Text(await cmd.ExecuteScalarAsync(ct) as string ?? "{}", "application/json");
        });

        // A product's named accounts: the vendor's list (linked web app) reconciled with the accounts signed in on devices
        // where the product is installed and with software metering (last use by that device user).
        g.MapGet("/products/{id:guid}/accounts", async (Guid id, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            var settings = await LicenseSettings.LoadAsync(ds, ct);
            await using var cmd = ds.CreateCommand($$"""
                WITH p AS (SELECT * FROM zentriq.sam_products WHERE id = @pid),
                {{LicenseCompliance.InstallsCte}},
                {{LicenseCompliance.NamedCte}},
                dev AS (
                    SELECT n.account,
                           jsonb_agg(jsonb_build_object('assetId', a.id, 'hostname', COALESCE(a.hostname, host(a.primary_ip)), 'osUser', n.os_user,
                                     'lastSeenAt', n.last_seen_at, 'lastUsed', u.last_used) ORDER BY n.last_seen_at DESC) AS seen,
                           max(n.last_seen_at) AS last_seen, max(u.last_used) AS last_used, bool_or(m.asset_id IS NOT NULL) AS metered
                      FROM named n JOIN zentriq.assets a ON a.id = n.asset_id
                      LEFT JOIN zentriq.software_usage_devices m ON m.asset_id = n.asset_id
                      LEFT JOIN LATERAL (
                          SELECT max(su.day) AS last_used FROM zentriq.software_usage su, p
                           WHERE su.asset_id = n.asset_id AND cardinality(p.exe_patterns) > 0 AND su.exe ILIKE ANY (zentriq.sam_like(p.exe_patterns))
                             AND regexp_replace(lower(su.user_name), '^.*\\', '') = regexp_replace(lower(n.os_user), '^.*\\', '')) u ON true
                     GROUP BY 1),
                vendor AS (
                    -- matched to a device account by the user name or, failing that, by the e-mail address of the vendor's entry
                    SELECT COALESCE((SELECT d.account FROM dev d WHERE d.account = lower(w.user_name)),
                                    (SELECT d.account FROM dev d WHERE d.account = lower(w.email)), lower(w.user_name)) AS account,
                           w.status, w.last_login, w.license_tier
                      FROM zentriq.webapp_accounts w JOIN p ON w.app_id = p.webapp_id)
                SELECT COALESCE(d.account, v.account), v.status, v.last_login, v.license_tier, d.seen::text, d.last_seen, d.last_used,
                       COALESCE(d.metered, false), (SELECT cardinality(exe_patterns) > 0 FROM p), (SELECT webapp_id IS NOT NULL FROM p),
                       (SELECT count(*) FROM vendor) > 0
                  FROM dev d FULL JOIN vendor v ON v.account = d.account
                 ORDER BY 1
                """);
            cmd.Parameters.AddWithValue("pid", id);
            var rows = new List<object>();
            bool? hasList = null;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct))
                {
                    var vendorStatus = r.IsDBNull(1) ? null : r.GetString(1);
                    var seen = r.IsDBNull(4) ? null : JsonNode.Parse(r.GetString(4));
                    DateTime? lastUsed = r.IsDBNull(6) ? null : r.GetDateTime(6);
                    var metered = r.GetBoolean(7) && r.GetBoolean(8);
                    hasList = r.GetBoolean(10);
                    var assigned = vendorStatus is "active" or "invited";
                    string state =
                        seen is null ? (assigned ? "not_seen" : "removed")
                        : hasList == true && !assigned ? "not_in_list"
                        : !metered ? "seen"
                        : lastUsed is { } lu && lu >= DateTime.Today.AddDays(-settings.UnusedDays) ? "in_use" : "unused";
                    if (state == "removed") continue;
                    rows.Add(new
                    {
                        account = r.GetString(0), vendorStatus, vendorLastLogin = r.IsDBNull(2) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(2),
                        plan = r.IsDBNull(3) ? null : r.GetString(3), seen, lastSeenAt = r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5),
                        lastUsed = lastUsed is { } d ? DateOnly.FromDateTime(d) : (DateOnly?)null, state,
                    });
                }
            }
            return Results.Ok(new { unusedDays = settings.UnusedDays, vendorList = hasList ?? false, rows });
        });
    }

    private static (DetectionRuleRow? Rule, IResult? Problem) Check(RuleBody b, Guid id, DetectionRuleRow? existing)
    {
        var builtin = existing?.Builtin == true;
        var row = new DetectionRuleRow
        {
            Id = id,
            Name = builtin ? existing!.Name : (b.Name ?? "").Trim(),
            Vendor = builtin ? existing!.Vendor : Blank(b.Vendor),
            Kind = builtin ? existing!.Kind : (b.Kind ?? "account").Trim().ToLowerInvariant(),
            Source = builtin ? existing!.Source : (b.Source ?? "file").Trim().ToLowerInvariant(),
            Os = builtin ? existing!.Os : (b.Os ?? "windows").Trim().ToLowerInvariant(),
            Path = builtin ? existing!.Path : (b.Path ?? "").Trim(),
            ValueName = builtin ? existing!.ValueName : Blank(b.ValueName),
            Pattern = builtin ? existing!.Pattern : Blank(b.Pattern),
            Extensions = builtin ? existing!.Extensions : Blank(b.Extensions),
            Exclude = Blank(b.Exclude),
            Products = (b.Products ?? existing?.Products ?? []).Select(p => p.Trim()).Where(p => p.Length > 0).ToArray(),
            KeyProduct = builtin ? existing!.KeyProduct : Blank(b.KeyProduct),
            Enabled = b.Enabled ?? existing?.Enabled ?? true,
            Notes = builtin ? existing!.Notes : Blank(b.Notes),
        };
        if (row.Vendor is { Length: > 120 }) return (null, Validation.Problem("vendor", "Up to 120 characters."));
        if (row.Exclude is { Length: > 1000 }) return (null, Validation.Problem("exclude", "Up to 1 000 characters."));
        if (row.Extensions is { Length: > 300 }) return (null, Validation.Problem("extensions", "Up to 300 characters."));
        if (row.Notes is { Length: > 2000 }) return (null, Validation.Problem("notes", "Up to 2 000 characters."));
        if (row.Products.Length > 50 || row.Products.Any(p => p.Length > 200)) return (null, Validation.Problem("products", "Up to 50 product names of up to 200 characters."));
        if (row.Kind == "account" && row.Products.Length == 0 && !builtin)
            return (null, Validation.Problem("products", "Choose the software products whose named accounts this rule counts (wildcards allowed, e.g. Autodesk*)."));
        if (!builtin && AccountDetector.Validate(row.ToAgentRule()) is { } invalid)
        {
            var field = invalid.Contains("pattern", StringComparison.OrdinalIgnoreCase) ? "pattern"
                : invalid.Contains("value name", StringComparison.OrdinalIgnoreCase) ? "valueName"
                : invalid.Contains("name", StringComparison.OrdinalIgnoreCase) && !invalid.Contains("path", StringComparison.OrdinalIgnoreCase) ? "name"
                : invalid.Contains("Kind", StringComparison.Ordinal) ? "kind" : invalid.Contains("Source", StringComparison.Ordinal) ? "source"
                : invalid.Contains("Operating", StringComparison.Ordinal) ? "os" : "path";
            return (null, Validation.Problem(field, invalid));
        }
        return (row, null);
    }

    private static object Describe(DetectionRuleRow r) => new { r.Kind, r.Source, r.Os, r.Path, r.ValueName, r.Pattern, r.Products, r.Enabled };

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Mask(string key) => key.Length <= 5 ? key : "•••••-" + key[^5..];
}
