using Npgsql;
using Zentriq.Api.Infrastructure;
using Zentriq.Infrastructure.Agents;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Configuration;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Licensing;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// The tray icon on Windows devices, through the agent (client certificate required, like every agent call). The agent
/// service asks on behalf of the signed-in user of the session whose tray asked:
///   GET  /api/agent/v1/tray/config           what the tray shows
///   GET  /api/agent/v1/tray/catalog          Software Center: the software offered to this device and its state here
///   POST /api/agent/v1/tray/install          install one (or ask IT when it needs approval)
///   POST /api/agent/v1/tray/help             Get Remote Help: a help request for the technicians
///   GET  /api/agent/v1/tray/help             the user's recent help requests on this device
///   GET  /api/agent/v1/tray/equipment        Request Equipment: the request catalogue and the user's requests (build 164)
///   POST /api/agent/v1/tray/equipment        ask for an item
///   POST /api/agent/v1/tray/equipment/cancel cancel one of the user's open requests
/// </summary>
public static partial class AgentEndpoints
{
    public sealed record TrayInstallBody(Guid PackageId, string? User, string? Reason);
    public sealed record TrayHelpBody(string? User, string? Message, string? Contact);
    public sealed record TrayEquipmentBody(Guid CatalogId, int? Quantity, string? User, string? Reason);
    public sealed record TrayCancelBody(Guid Id, string? User);

    /// <summary>Request Equipment is offered: turned on, Asset Lifecycle licensed and something in the catalogue.</summary>
    private static async Task<bool> EquipmentOfferedAsync(TraySettings s, NpgsqlDataSource ds, LicensingService licensing, CancellationToken ct)
    {
        if (!s.Enabled || !s.EquipmentRequests) return false;
        if (!(await licensing.GetStatusAsync(ct)).ModuleEnabled(Zentriq.Domain.Modules.Lifecycle)) return false;
        await using var cmd = ds.CreateCommand("SELECT EXISTS (SELECT 1 FROM zentriq.request_catalog WHERE active)");
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    private static void MapAgentTrayEndpoints(RouteGroupBuilder g)
    {
        g.MapGet("/tray/config", async (HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            var s = await SelfService.SettingsAsync(ds, ct);
            return Results.Ok(new
            {
                s.Enabled, s.SoftwareCenter, s.RemoteHelp, s.CompanyName, s.SupportText,
                equipmentRequests = await EquipmentOfferedAsync(s, ds, http.RequestServices.GetRequiredService<LicensingService>(), ct),
            });
        }).AllowAnonymous();

        g.MapGet("/tray/equipment", async (string? user, HttpContext http, NpgsqlDataSource ds, AgentServer server, LicensingService licensing, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Ok(new { offered = false, items = Array.Empty<object>(), requests = Array.Empty<object>() });
            var offered = await EquipmentOfferedAsync(await SelfService.SettingsAsync(ds, ct), ds, licensing, ct);
            await using var cmd = ds.CreateCommand($$"""
                SELECT jsonb_build_object(
                  'items', CASE WHEN @offered THEN (SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t."category" NULLS LAST, t."sort", t."name"), '[]') FROM (
                      SELECT c.id AS "id", c.name AS "name", c.description AS "description", c.category AS "category", c.kind AS "kind", c.sort AS "sort",
                             c.max_quantity AS "maxQuantity", c.approval AS "approval", ({{Zentriq.Infrastructure.Lifecycle.EquipmentRequests.AvailableSql}}) > 0 AS "inStock"
                        FROM zentriq.request_catalog c WHERE c.active) t) ELSE '[]'::jsonb END,
                  'requests', (SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t."createdAt" DESC), '[]') FROM (
                      SELECT q.id AS "id", 'REQ-' || lpad(q.number::text, 6, '0') AS "ref", q.item_name AS "item", q.quantity AS "quantity", q.state AS "state",
                             q.note AS "note", lo.name AS "location", q.created_at AS "createdAt", q.updated_at AS "updatedAt"
                        FROM zentriq.equipment_requests q LEFT JOIN zentriq.locations lo ON lo.id = q.reserved_location_id
                       WHERE q.asset_id = @a AND lower(COALESCE(q.requester_user, '')) = lower(@u)
                         AND (q.state IN ('submitted','waiting_stock','reserved') OR q.updated_at > now() - interval '60 days')
                       ORDER BY q.created_at DESC LIMIT 20) t),
                  'offered', @offered)::text
                """);
            cmd.Parameters.AddWithValue("offered", offered);
            cmd.Parameters.AddWithValue("a", assetId);
            cmd.Parameters.AddWithValue("u", user ?? "");
            return Results.Text(await cmd.ExecuteScalarAsync(ct) as string ?? "{}", "application/json");
        }).AllowAnonymous();

        g.MapPost("/tray/equipment", async (TrayEquipmentBody body, HttpContext http, NpgsqlDataSource ds, AgentServer server, LicensingService licensing,
            Zentriq.Infrastructure.Lifecycle.EquipmentRequests requests, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Problem(statusCode: 409, title: "This agent has not sent its inventory yet.");
            if (!await EquipmentOfferedAsync(await SelfService.SettingsAsync(ds, ct), ds, licensing, ct))
                return Results.Problem(statusCode: 403, title: "Request Equipment is turned off.");
            if (string.IsNullOrWhiteSpace(body.User)) return Results.Problem(statusCode: 400, title: "Nobody is signed in on this device.");
            try
            {
                var r = await requests.SubmitAsync(new Zentriq.Infrastructure.Lifecycle.NewRequest(body.CatalogId, body.Quantity ?? 1, body.Reason, null, "tray",
                    AssetId: assetId, RequesterUser: body.User), $"agent:{agent.Id}", ct);
                await AuditAgentAsync(http, agent, "lifecycle.request_create", Zentriq.Infrastructure.Lifecycle.EquipmentRequests.Number(r.Number),
                    new { user = body.User, body.CatalogId, body.Quantity, r.State }, ct);
                return Results.Ok(new { id = r.Id, number = Zentriq.Infrastructure.Lifecycle.EquipmentRequests.Number(r.Number), state = r.State, message = r.Message });
            }
            catch (Zentriq.Infrastructure.Lifecycle.RequestException ex)
            {
                return Results.Problem(statusCode: ex.Status, title: ex.Message);
            }
        }).AllowAnonymous();

        g.MapPost("/tray/equipment/cancel", async (TrayCancelBody body, HttpContext http, NpgsqlDataSource ds, AgentServer server,
            Zentriq.Infrastructure.Lifecycle.EquipmentRequests requests, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Problem(statusCode: 409, title: "This agent has not sent its inventory yet.");
            try
            {
                await requests.CancelAsync(body.Id, $"agent:{agent.Id} ({body.User})", "Cancelled by the person who asked", (assetId, body.User), ct);
                await AuditAgentAsync(http, agent, "lifecycle.request_cancel", body.Id.ToString(), new { user = body.User }, ct);
                return Results.Ok(new { message = "Request cancelled." });
            }
            catch (Zentriq.Infrastructure.Lifecycle.RequestException ex)
            {
                return Results.Problem(statusCode: ex.Status, title: ex.Message);
            }
        }).AllowAnonymous();

        g.MapGet("/tray/catalog", async (HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Ok(Array.Empty<CatalogItem>());
            var s = await SelfService.SettingsAsync(ds, ct);
            if (!s.Enabled || !s.SoftwareCenter) return Results.Ok(Array.Empty<CatalogItem>());
            return Results.Ok(await SelfService.CatalogAsync(ds, assetId, AppControlStore.Family(await PlatformOfAsync(ds, agent.Id, ct)), ct));
        }).AllowAnonymous();

        g.MapPost("/tray/install", async (TrayInstallBody body, HttpContext http, NpgsqlDataSource ds, AgentServer server, ZentriqPaths paths, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Problem(statusCode: 409, title: "This agent has not sent its inventory yet.");
            var s = await SelfService.SettingsAsync(ds, ct);
            if (!s.Enabled || !s.SoftwareCenter) return Results.Problem(statusCode: 403, title: "The Software Center is turned off.");
            var res = await SelfService.RequestAsync(ds, body.PackageId, assetId, agent.Id, AppControlStore.Family(await PlatformOfAsync(ds, agent.Id, ct)), body.User, body.Reason,
                id => File.Exists(DeploymentFiles.PathOf(paths, id)), ct);
            if (res.State == "installing") AgentPresence.Instance.Nudge();
            await AuditAgentAsync(http, agent, "selfservice." + (res.State == "pending" ? "request" : res.State == "installing" ? "install" : "refused"), body.PackageId.ToString(),
                new { user = body.User, res.State, res.Message }, ct);
            return Results.Ok(res);
        }).AllowAnonymous();

        g.MapPost("/tray/help", async (TrayHelpBody body, HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Problem(statusCode: 409, title: "This agent has not sent its inventory yet.");
            var s = await SelfService.SettingsAsync(ds, ct);
            if (!s.Enabled || !s.RemoteHelp) return Results.Problem(statusCode: 403, title: "Get Remote Help is turned off.");
            if (string.IsNullOrWhiteSpace(body.Message)) return Validation.Problem("message", "Describe the problem.");
            var number = await SelfService.CreateHelpAsync(ds, assetId, body.User, body.Message, body.Contact, ct);
            await AuditAgentAsync(http, agent, "help.request", $"#{number}", new { user = body.User }, ct);
            return Results.Ok(new { number, message = $"Help request #{number} was sent. A technician will contact you." });
        }).AllowAnonymous();

        g.MapGet("/tray/help", async (string? user, HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Ok(Array.Empty<object>());
            await using var cmd = ds.CreateCommand("""
                SELECT number, message, status, created_at, updated_at FROM zentriq.help_requests
                 WHERE asset_id = @a AND (@u = '' OR lower(user_name) = lower(@u)) ORDER BY created_at DESC LIMIT 10
                """);
            cmd.Parameters.AddWithValue("a", assetId);
            cmd.Parameters.AddWithValue("u", user ?? "");
            var list = new List<object>();
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                list.Add(new { number = r.GetInt64(0), message = r.GetString(1), status = r.GetString(2), createdAt = r.GetFieldValue<DateTimeOffset>(3), updatedAt = r.GetFieldValue<DateTimeOffset>(4) });
            return Results.Ok(list);
        }).AllowAnonymous();
    }

    /// <summary>Audit entry for something the device asked on behalf of its user (no console user).</summary>
    private static Task AuditAgentAsync(HttpContext http, AgentIdentity agent, string action, string? target, object detail, CancellationToken ct) =>
        http.RequestServices.GetRequiredService<AuditWriter>().WriteAsync(new AuditActor(null, $"agent:{agent.Id}", http.Connection.RemoteIpAddress?.ToString()), action, target, detail: detail, ct: ct);
}
