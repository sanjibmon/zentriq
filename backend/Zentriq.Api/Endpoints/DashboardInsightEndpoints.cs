using Npgsql;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Security;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Dashboards, phase 3.1:
///   GET /dashboard/filters             the departments, locations, categories and systems of the devices the user may see
///   GET /dashboard/security-problems   different devices with a security problem, by reason; the device list takes ?securityProblem=
/// </summary>
public static class DashboardInsightEndpoints
{
    /// <summary>The reasons the user may see: licensed module and its view permission.</summary>
    public static async Task<List<SecurityReason>> ReasonsAsync(RequestContext rc, CancellationToken ct)
    {
        var status = await rc.LicenseAsync(ct);
        return SecurityProblems.All.Where(r => status.ModuleEnabled(r.Module) && rc.Has(r.Permission)).ToList();
    }

    public static void MapDashboardInsightEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/dashboard").WithTags("Dashboards").RequireModule(Modules.Dashboards).RequireAuthorization(Permissions.DashboardView);

        g.MapGet("/filters", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            async Task<List<object>> Rows(string sql)
            {
                var list = new List<object>();
                await using var cmd = new NpgsqlCommand(sql, conn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) list.Add(new { value = r.GetString(0), label = r.GetString(1), devices = r.GetInt64(2) });
                return list;
            }
            return Results.Ok(new
            {
                departments = await Rows("""
                    SELECT COALESCE(d.id::text, 'none'), COALESCE(d.name, 'Unassigned'), count(*) FROM zentriq.assets a LEFT JOIN zentriq.departments d ON d.id = a.department_id
                     WHERE a.status = 'active' GROUP BY d.id, d.name ORDER BY d.id IS NULL, lower(d.name)
                    """),
                locations = await Rows("""
                    SELECT COALESCE(l.id::text, 'none'), COALESCE(l.name, 'Unassigned'), count(*) FROM zentriq.assets a LEFT JOIN zentriq.locations l ON l.id = a.location_id
                     WHERE a.status = 'active' GROUP BY l.id, l.name ORDER BY l.id IS NULL, lower(l.name)
                    """),
                categories = await Rows("SELECT a.category, a.category, count(*) FROM zentriq.assets a WHERE a.status = 'active' GROUP BY 1 ORDER BY 3 DESC, 1"),
                osFamilies = await Rows("SELECT a.os_family, a.os_family, count(*) FROM zentriq.assets a WHERE a.status = 'active' AND a.os_family IN ('windows','linux','macos') GROUP BY 1 ORDER BY 3 DESC, 1"),
                os = await Rows($"SELECT {DeviceFilter.OsName}, {DeviceFilter.OsName}, count(*) FROM zentriq.assets a WHERE a.status = 'active' GROUP BY 1 ORDER BY 3 DESC, 1 LIMIT 200"),
            });
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/security-problems", async (NpgsqlDataSource ds, DeviceQuery device, RequestContext rc, CancellationToken ct) =>
        {
            var status = await rc.LicenseAsync(ct);
            var reasons = await ReasonsAsync(rc, ct);
            // What was not counted, so that a smaller number is not mistaken for a better one.
            var leftOut = SecurityProblems.All.Except(reasons).Select(r => new { r.Key, r.Label, why = status.ModuleEnabled(r.Module) ? "permission" : "license" }).ToList();
            if (reasons.Count == 0) return Results.Ok(new { @checked = (long?)null, affected = (long?)null, reasons = Array.Empty<object>(), byReasons = Array.Empty<long>(), leftOut });
            await using var conn = await ds.OpenConnectionAsync(ct);
            var s = await SecurityProblems.LoadAsync(conn, reasons, device, ct);
            return Results.Ok(new { @checked = (long?)s.Checked, affected = (long?)s.Affected, reasons = s.Reasons, byReasons = s.ByReasons, leftOut });
        });
    }
}
