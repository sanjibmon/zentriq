using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Zentriq.Infrastructure.Inventory;

/// <summary>
/// Limits the devices a read query counts to a department, a location, a category and an operating system (dashboard
/// filters, phase 3.1). It follows the rule of the data scope (apply_scope_policies): every device table of the query,
/// that is <c>assets</c> and each table with an <c>asset_id</c>, is read through the filter, so a query cannot count a
/// device in one place and leave it out in another. Row-level security applies to the filtered query as before: a filter
/// can only make the result smaller. Without a filter the query is not changed.
/// </summary>
public sealed partial record DeviceFilter
{
    public static readonly DeviceFilter None = new();
    public static readonly string[] Categories = ["endpoint", "server", "virtual_host", "network_device", "printer", "iot", "other"];
    public static readonly string[] OsFamilies = ["windows", "linux", "macos"];

    public Guid? Department { get; private init; }
    public bool NoDepartment { get; private init; }
    public Guid? Location { get; private init; }
    public bool NoLocation { get; private init; }
    public string? Category { get; private init; }
    /// <summary>A family (windows, linux, macos), or a system name exactly as the operating system chart shows it.</summary>
    public string? Os { get; private init; }

    public bool Active => Department is not null || NoDepartment || Location is not null || NoLocation || Category is not null || Os is not null;

    /// <summary>Reads the four values of a request. Returns why a value is not valid (null: valid).</summary>
    public static string? Parse(string? department, string? location, string? category, string? os, out DeviceFilter filter)
    {
        filter = None;
        static string? V(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        (department, location, category, os) = (V(department), V(location), V(category), V(os));
        Guid dep = default, loc = default;
        if (department is not (null or "none") && !Guid.TryParse(department, out dep)) return "deviceDepartment must be a department ID or none.";
        if (location is not (null or "none") && !Guid.TryParse(location, out loc)) return "deviceLocation must be a location ID or none.";
        if (category is not null && !Categories.Contains(category)) return "deviceCategory is not a device category.";
        if (os is { Length: > 200 }) return "deviceOs is too long.";
        filter = new DeviceFilter
        {
            Department = department is null or "none" ? null : dep, NoDepartment = department == "none",
            Location = location is null or "none" ? null : loc, NoLocation = location == "none", Category = category, Os = os,
        };
        return null;
    }

    /// <summary>The operating system of an asset (alias a) as charts, lists and filters show it.</summary>
    public const string OsName = "COALESCE(a.os_name, initcap(a.os_family), 'Unknown')";

    /// <summary>Every table with an asset_id (a test compares this with the database).</summary>
    public static readonly IReadOnlySet<string> DeviceTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "accessory_movements", "accessory_units", "agent_registrations", "ai_detection_evidence", "ai_detection_history", "ai_detections", "app_control_events",
        "app_control_requests", "app_control_rules", "asset_actions", "asset_address_history", "asset_addresses", "asset_changes", "asset_contract_assets", "asset_identifiers",
        "asset_identity_reviews", "asset_inventory_documents", "asset_lifecycle", "asset_lifecycle_events", "asset_patch_scans", "asset_patches", "asset_product_keys",
        "bitlocker_keys", "bitlocker_volumes", "cloud_resources", "deployment_job_devices", "device_experience", "device_experience_days", "device_experience_events",
        "device_experience_history", "device_local_admins", "directory_objects", "discovered_addresses", "epm_events", "epm_grants", "epm_requests", "epm_rules",
        "equipment_requests", "hardware_inventory", "hardware_profiles", "help_requests", "host_virtual_machines", "int_events", "network_arp", "network_devices",
        "network_endpoints", "network_interfaces", "network_links", "network_mac_table", "network_modules", "network_neighbors", "network_vlans", "nonit_history",
        "patch_findings", "patch_health", "patch_job_devices", "patch_stage_tests", "patch_staging_servers", "remote_nodes", "remote_recordings", "remote_sessions", "sam_alerts",
        "sam_allocations", "sam_device_accounts", "sam_reclaim_items", "scan_results", "script_job_devices", "sec_exceptions", "sec_results", "sec_scores",
        "self_service_requests", "software_inventory", "software_packages", "software_usage", "software_usage_devices", "software_usage_sessions", "usb_devices", "usb_events",
        "vuln_findings", "warranty_lookups", "webapp_usage",
    };
    /// <summary>Views with one row for each device.</summary>
    private static readonly HashSet<string> DeviceViews = new(StringComparer.Ordinal) { "v_asset_lifecycle" };

    /// <summary>Settings where a row without a device applies to every device: those rows stay.</summary>
    private static readonly HashSet<string> AllDevicesWhenNull = new(StringComparer.Ordinal) { "app_control_rules", "epm_rules", "sec_exceptions" };

    /// <summary>Condition on <c>zentriq.assets a</c>; its parameters are added by <see cref="Apply"/>.</summary>
    private string Condition()
    {
        var c = new List<string>();
        if (NoDepartment) c.Add("a.department_id IS NULL"); else if (Department is not null) c.Add("a.department_id = @df_dep");
        if (NoLocation) c.Add("a.location_id IS NULL"); else if (Location is not null) c.Add("a.location_id = @df_loc");
        if (Category is not null) c.Add("a.category = @df_cat");
        if (Os is not null) c.Add(OsFamilies.Contains(Os) ? "a.os_family = @df_os" : $"{OsName} = @df_os");
        return string.Join(" AND ", c);
    }

    /// <summary>Limits the devices of a command that only reads. Does nothing without a filter.</summary>
    public NpgsqlCommand Apply(NpgsqlCommand cmd)
    {
        if (!Active) return cmd;
        cmd.CommandText = Rewrite(cmd.CommandText);
        if (Department is { } d) cmd.Parameters.Add(new NpgsqlParameter("df_dep", NpgsqlDbType.Uuid) { Value = d });
        if (Location is { } l) cmd.Parameters.Add(new NpgsqlParameter("df_loc", NpgsqlDbType.Uuid) { Value = l });
        if (Category is { } k) cmd.Parameters.Add(new NpgsqlParameter("df_cat", NpgsqlDbType.Text) { Value = k });
        if (Os is { } o) cmd.Parameters.Add(new NpgsqlParameter("df_os", NpgsqlDbType.Text) { Value = o });
        return cmd;
    }

    /// <summary>The query with every device table read through the filter.</summary>
    public string Rewrite(string sql)
    {
        if (!Active) return sql;
        if (!Reads().IsMatch(sql)) throw new InvalidOperationException("A device filter applies to SELECT queries only.");
        var where = Condition();
        return TableRef().Replace(sql, m =>
        {
            var table = m.Groups["t"].Value;
            string source;
            if (table == "assets") source = $"(SELECT a.* FROM zentriq.assets a WHERE {where})";
            else if (DeviceTables.Contains(table) || DeviceViews.Contains(table))
                source = $"(SELECT x.* FROM zentriq.{table} x WHERE {(AllDevicesWhenNull.Contains(table) ? "x.asset_id IS NULL OR " : "")}x.asset_id IN (SELECT a.id FROM zentriq.assets a WHERE {where}))";
            else return m.Value;
            // A subquery needs a name: the query's own alias, else the name of the table.
            var alias = m.Groups["a"].Value;
            var own = alias.Length > 0 && !Keywords.Contains(alias);
            return $"{m.Groups["pre"].Value}{source} {(own ? $"AS {alias}" : $"AS {table}{m.Groups["rest"].Value}")}";
        });
    }

    /// <summary>Words that can follow a table without being its alias.</summary>
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "JOIN", "LEFT", "RIGHT", "FULL", "INNER", "CROSS", "NATURAL", "ON", "USING", "GROUP", "ORDER", "HAVING", "LIMIT", "OFFSET", "UNION", "EXCEPT", "INTERSECT",
        "WINDOW", "FETCH", "FOR", "TABLESAMPLE",
    };

    [GeneratedRegex(@"^\s*(SELECT|WITH)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Reads();

    [GeneratedRegex(@"(?<pre>\b(?:FROM|JOIN)\s+|,\s*)zentriq\.(?<t>[a-z_][a-z0-9_]*)\b(?![(.])(?<rest>\s+(?:AS\s+)?(?<a>[a-z_][a-z0-9_]*)\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex TableRef();
}
