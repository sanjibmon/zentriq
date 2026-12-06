using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Lifecycle;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Equipment requests from stock (build 164), under Asset Lifecycle › Requests:
///   GET  /lifecycle/requests/summary                 tiles and the stock needed for requests waiting
///   GET  /lifecycle/requests?state=&amp;q=           requests (open, a state, finished, all)
///   POST /lifecycle/requests                         a request entered by IT for a person (approved at once)
///   POST /lifecycle/requests/{id}/approve|deny|cancel|fulfil
///   GET  /lifecycle/requests/{id}/candidates         IT assets in stock that could be handed over instead
///   POST /lifecycle/requests/allocate                reserve stock for requests waiting for it now
///   GET/POST/PUT/DELETE /lifecycle/request-items     the request catalogue
/// </summary>
public static class RequestEndpoints
{
    public sealed record CatalogBody(string Name, string? Description, string? Category, string Kind, string? AssetClass, string? ModelPattern, Guid? AccessoryId,
        bool? Approval, int? MaxQuantity, bool? Active, int? Sort);
    public sealed record RequestBody(Guid CatalogId, int? Quantity, string? Person, string? Email, Guid? DepartmentId, Guid? LocationId, string? Reason, DateOnly? NeededBy);
    public sealed record DecisionBody(string? Note, string? Person, string? Email);
    public sealed record FulfilBody(string? Person, string? Email, Guid? AssetId, string[]? Serials, string? Note);

    private static IResult Fail(RequestException ex) => ex.Status == 400
        ? Validation.Problem(ex.Field, ex.Message)
        : Results.Problem(statusCode: ex.Status, title: ex.Message);

    private static async Task<JsonElement> JsonAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        var json = await cmd.ExecuteScalarAsync(ct) as string ?? "null";
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    /// <summary>IT assets planned or on order that match a catalogue item (alias c).</summary>
    private const string OnOrderSql = """
        CASE c.kind WHEN 'asset' THEN (SELECT count(*) FROM zentriq.v_asset_lifecycle v
                                        WHERE v.stage IN ('planned','on_order') AND v.class = c.asset_class
                                          AND (c.model_pattern IS NULL OR (v.model ILIKE zentriq.request_model_like(c.model_pattern) OR concat_ws(' ', v.manufacturer, v.model) ILIKE zentriq.request_model_like(c.model_pattern)))) END
        """;

    public static void MapRequestEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/lifecycle").WithTags("Equipment requests").RequireModule(Modules.Lifecycle).RequireAuthorization(Permissions.LifecycleView);

        // ---- catalogue -----------------------------------------------------------------------------------------------
        g.MapGet("/request-items", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand($$"""
                SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t."active" DESC, t."sort", t."name"), '[]')::text FROM (
                  SELECT c.id AS "id", c.name AS "name", c.description AS "description", c.category AS "category", c.kind AS "kind", c.asset_class AS "assetClass",
                         c.model_pattern AS "modelPattern", c.accessory_id AS "accessoryId", ai.name AS "accessory", COALESCE(ai.serial_tracked, false) AS "serialTracked",
                         c.approval AS "approval", c.max_quantity AS "maxQuantity", c.active AS "active", c.sort AS "sort", c.updated_at AS "updatedAt",
                         {{EquipmentRequests.AvailableSql}} AS "available", {{OnOrderSql}} AS "onOrder",
                         (SELECT count(*) FROM zentriq.equipment_requests q WHERE q.catalog_id = c.id AND q.state IN ('submitted','waiting_stock','reserved')) AS "open",
                         (SELECT count(*) FROM zentriq.equipment_requests q WHERE q.catalog_id = c.id AND q.state = 'fulfilled') AS "fulfilled"
                    FROM zentriq.request_catalog c LEFT JOIN zentriq.accessory_items ai ON ai.id = c.accessory_id) t
                """);
            return Results.Ok(await JsonAsync(cmd, ct));
        });

        async Task<IResult> SaveItem(Guid? id, CatalogBody b, EquipmentRequests requests, RequestContext rc, CancellationToken ct)
        {
            try
            {
                var saved = await requests.SaveCatalogAsync(id, new CatalogInput(b.Name ?? "", b.Description, b.Category, b.Kind ?? "", b.AssetClass, b.ModelPattern, b.AccessoryId,
                    b.Approval ?? true, b.MaxQuantity ?? 1, b.Active ?? true, b.Sort ?? 0), rc.UserName, ct);
                await rc.AuditAsync("lifecycle.request_item", b.Name, detail: new { id = saved, b.Kind, b.AssetClass, b.ModelPattern, b.AccessoryId, b.Approval, b.Active });
                return Results.Ok(new { id = saved });
            }
            catch (RequestException ex) { return Fail(ex); }
        }
        g.MapPost("/request-items", (CatalogBody b, EquipmentRequests r, RequestContext rc, CancellationToken ct) => SaveItem(null, b, r, rc, ct))
            .RequireAuthorization(Permissions.LifecycleManage);
        g.MapPut("/request-items/{id:guid}", (Guid id, CatalogBody b, EquipmentRequests r, RequestContext rc, CancellationToken ct) => SaveItem(id, b, r, rc, ct))
            .RequireAuthorization(Permissions.LifecycleManage);
        g.MapDelete("/request-items/{id:guid}", async (Guid id, EquipmentRequests requests, RequestContext rc, CancellationToken ct) =>
        {
            try { await requests.DeleteCatalogAsync(id, ct); }
            catch (RequestException ex) { return Fail(ex); }
            await rc.AuditAsync("lifecycle.request_item_delete", id.ToString());
            return Results.NoContent();
        }).RequireAuthorization(Permissions.LifecycleManage);

        // ---- requests --------------------------------------------------------------------------------------------------
        g.MapGet("/requests/summary", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand($$"""
                SELECT jsonb_build_object(
                  'submitted', (SELECT count(*) FROM zentriq.equipment_requests WHERE state = 'submitted'),
                  'waitingStock', (SELECT count(*) FROM zentriq.equipment_requests WHERE state = 'waiting_stock'),
                  'reserved', (SELECT count(*) FROM zentriq.equipment_requests WHERE state = 'reserved'),
                  'fulfilled30', (SELECT count(*) FROM zentriq.equipment_requests WHERE state = 'fulfilled' AND fulfilled_at > now() - interval '30 days'),
                  'avgDays90', (SELECT round(avg(extract(epoch FROM fulfilled_at - created_at) / 86400)::numeric, 1) FROM zentriq.equipment_requests
                                 WHERE state = 'fulfilled' AND fulfilled_at > now() - interval '90 days'),
                  'fromStock90', (SELECT round(100.0 * count(*) FILTER (WHERE NOT waited_for_stock) / NULLIF(count(*), 0), 1) FROM zentriq.equipment_requests
                                   WHERE state = 'fulfilled' AND fulfilled_at > now() - interval '90 days'),
                  'catalogue', (SELECT count(*) FROM zentriq.request_catalog WHERE active),
                  'shortage', (SELECT COALESCE(jsonb_agg(to_jsonb(s) ORDER BY s."toOrder" DESC, s."name"), '[]') FROM (
                       SELECT c.id AS "id", c.name AS "name", c.kind AS "kind", w.n AS "waiting", {{EquipmentRequests.AvailableSql}} AS "available",
                              COALESCE({{OnOrderSql}}, 0) AS "onOrder",
                              GREATEST(0, w.n - ({{EquipmentRequests.AvailableSql}}) - COALESCE({{OnOrderSql}}, 0)) AS "toOrder"
                         FROM zentriq.request_catalog c
                         JOIN (SELECT catalog_id, sum(quantity) n FROM zentriq.equipment_requests WHERE state = 'waiting_stock' GROUP BY catalog_id) w ON w.catalog_id = c.id) s)
                )::text
                """);
            return Results.Ok(await JsonAsync(cmd, ct));
        });

        g.MapGet("/requests", async (NpgsqlDataSource ds, string? state, string? q, string? person, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t."createdAt" DESC), '[]')::text FROM (
                  SELECT x.id AS "id", x.number AS "number", 'REQ-' || lpad(x.number::text, 6, '0') AS "ref", x.catalog_id AS "catalogId", x.item_name AS "item",
                         x.kind AS "kind", x.quantity AS "quantity", x.state AS "state", x.source AS "source", x.asset_id AS "assetId", fa.hostname AS "fromDevice",
                         x.requester_user AS "user", x.person AS "person", x.email AS "email", x.department_id AS "departmentId", dp.name AS "department",
                         x.location_id AS "locationId", lo.name AS "location", x.reason AS "reason", x.needed_by AS "neededBy",
                         x.reserved_asset_id AS "reservedAssetId", COALESCE(rl.asset_tag, ra.hostname, ra.serial_number, ra.manual_serial) AS "reservedAsset",
                         x.reserved_location_id AS "reservedLocationId", rlo.name AS "reservedLocation",
                         x.fulfilled_asset_id AS "fulfilledAssetId", COALESCE(fl.asset_tag, fu.hostname, fu.serial_number, fu.manual_serial) AS "fulfilledAsset",
                         x.waited_for_stock AS "waitedForStock", x.note AS "note", x.notice AS "notice", x.decided_by AS "decidedBy", x.created_by AS "createdBy",
                         x.created_at AS "createdAt", x.updated_at AS "updatedAt", x.approved_at AS "approvedAt", x.reserved_at AS "reservedAt",
                         x.fulfilled_at AS "fulfilledAt", x.closed_at AS "closedAt", x.fulfilled_by AS "fulfilledBy", COALESCE(ai.serial_tracked, false) AS "serialTracked"
                    FROM zentriq.equipment_requests x
                    LEFT JOIN zentriq.assets fa ON fa.id = x.asset_id
                    LEFT JOIN zentriq.departments dp ON dp.id = x.department_id
                    LEFT JOIN zentriq.locations lo ON lo.id = x.location_id
                    LEFT JOIN zentriq.assets ra ON ra.id = x.reserved_asset_id LEFT JOIN zentriq.asset_lifecycle rl ON rl.asset_id = x.reserved_asset_id
                    LEFT JOIN zentriq.locations rlo ON rlo.id = x.reserved_location_id
                    LEFT JOIN zentriq.assets fu ON fu.id = x.fulfilled_asset_id LEFT JOIN zentriq.asset_lifecycle fl ON fl.asset_id = x.fulfilled_asset_id
                    LEFT JOIN zentriq.accessory_items ai ON ai.id = x.accessory_id
                   WHERE (@st = 'all' OR (@st = 'open' AND x.state IN ('submitted','waiting_stock','reserved'))
                          OR (@st = 'done' AND x.state IN ('fulfilled','denied','cancelled')) OR x.state = @st)
                     AND (@q = '' OR x.item_name ILIKE '%' || @q || '%' OR x.person ILIKE '%' || @q || '%' OR x.requester_user ILIKE '%' || @q || '%'
                          OR 'REQ-' || lpad(x.number::text, 6, '0') ILIKE '%' || @q || '%' OR fa.hostname ILIKE '%' || @q || '%')
                     AND (@p = '' OR lower(btrim(x.person)) = lower(btrim(@p)))
                   ORDER BY x.created_at DESC LIMIT 500) t
                """);
            cmd.Parameters.AddWithValue("st", state is "open" or "done" or "all" || (state is not null && EquipmentRequests.States.Contains(state)) ? state : "open");
            cmd.Parameters.AddWithValue("q", q?.Trim() ?? "");
            cmd.Parameters.AddWithValue("p", person?.Trim() ?? "");
            return Results.Ok(await JsonAsync(cmd, ct));
        });

        g.MapPost("/requests", async (RequestBody b, EquipmentRequests requests, RequestContext rc, CancellationToken ct) =>
        {
            try
            {
                var r = await requests.SubmitAsync(new NewRequest(b.CatalogId, b.Quantity ?? 1, b.Reason, b.NeededBy, "console",
                    Person: b.Person, Email: b.Email, DepartmentId: b.DepartmentId, LocationId: b.LocationId), rc.UserName, ct);
                await rc.AuditAsync("lifecycle.request_create", EquipmentRequests.Number(r.Number), detail: new { r.Id, b.CatalogId, b.Person, b.Quantity, r.State });
                return Results.Ok(new { id = r.Id, number = r.Number, state = r.State, message = r.Message });
            }
            catch (RequestException ex) { return Fail(ex); }
        }).RequireAuthorization(Permissions.LifecycleManage);

        g.MapPost("/requests/{id:guid}/approve", async (Guid id, DecisionBody b, EquipmentRequests requests, RequestContext rc, CancellationToken ct) =>
        {
            try
            {
                var state = await requests.ApproveAsync(id, rc.UserName, b.Person, b.Email, ct);
                await rc.AuditAsync("lifecycle.request_approve", id.ToString(), detail: new { id, state, b.Person });
                return Results.Ok(new { state, message = state == "reserved" ? "Approved and reserved: ready to hand over." : "Approved. Nothing in stock: it is reserved as soon as stock arrives." });
            }
            catch (RequestException ex) { return Fail(ex); }
            catch (LifecycleValidationException ex) { return Validation.Problem(ex.Field, ex.Message); }
        }).RequireAuthorization(Permissions.LifecycleManage);

        g.MapPost("/requests/{id:guid}/deny", async (Guid id, DecisionBody b, EquipmentRequests requests, RequestContext rc, CancellationToken ct) =>
        {
            try
            {
                await requests.DenyAsync(id, rc.UserName, b.Note, ct);
                await rc.AuditAsync("lifecycle.request_deny", id.ToString(), detail: new { id, b.Note });
                return Results.Ok(new { message = "Request declined; the person is told." });
            }
            catch (RequestException ex) { return Fail(ex); }
        }).RequireAuthorization(Permissions.LifecycleManage);

        g.MapPost("/requests/{id:guid}/cancel", async (Guid id, DecisionBody b, EquipmentRequests requests, RequestContext rc, CancellationToken ct) =>
        {
            try
            {
                await requests.CancelAsync(id, rc.UserName, b.Note, null, ct);
                await rc.AuditAsync("lifecycle.request_cancel", id.ToString(), detail: new { id, b.Note });
                return Results.Ok(new { message = "Request cancelled; anything reserved for it is back in stock." });
            }
            catch (RequestException ex) { return Fail(ex); }
            catch (LifecycleValidationException ex) { return Validation.Problem(ex.Field, ex.Message); }
        }).RequireAuthorization(Permissions.LifecycleManage);

        g.MapPost("/requests/{id:guid}/fulfil", async (Guid id, FulfilBody b, NpgsqlDataSource ds, EquipmentRequests requests, RequestContext rc, CancellationToken ct) =>
        {
            await using (var k = ds.CreateCommand("SELECT kind FROM zentriq.equipment_requests WHERE id = @id"))
            {
                k.Parameters.AddWithValue("id", id);
                if (await k.ExecuteScalarAsync(ct) is "accessory" && !rc.Has(Permissions.AccessoriesManage))
                    return Results.Problem(statusCode: 403, title: "Handing over an accessory issues it from stock, which needs the permission to manage IT accessories.");
            }
            try
            {
                var message = await requests.FulfilAsync(id, rc.UserName, new Handover(b.Person, b.Email, b.AssetId, b.Serials?.Select(s => s.Trim()).Where(s => s.Length > 0).ToArray(), b.Note), ct);
                await rc.AuditAsync("lifecycle.request_fulfil", id.ToString(), detail: new { id, b.Person, b.AssetId, b.Serials });
                return Results.Ok(new { message });
            }
            catch (RequestException ex) { return Fail(ex); }
        }).RequireAuthorization(Permissions.LifecycleManage);

        g.MapGet("/requests/{id:guid}/candidates", async (Guid id, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT COALESCE(jsonb_agg(to_jsonb(t)), '[]')::text FROM (
                  SELECT v.asset_id AS "id", COALESCE(v.asset_tag, v.hostname, v.serial) AS "name", v.asset_tag AS "assetTag", v.serial AS "serial",
                         concat_ws(' ', v.manufacturer, v.model) AS "model", v.status AS "status", lo.name AS "location",
                         (x.reserved_asset_id = v.asset_id) AS "reservedHere"
                    FROM zentriq.equipment_requests x
                    JOIN zentriq.v_asset_lifecycle v ON v.stage = 'in_stock' AND v.class = x.asset_class
                         AND (x.model_pattern IS NULL OR (v.model ILIKE zentriq.request_model_like(x.model_pattern) OR concat_ws(' ', v.manufacturer, v.model) ILIKE zentriq.request_model_like(x.model_pattern)))
                    LEFT JOIN zentriq.locations lo ON lo.id = v.location_id
                   WHERE x.id = @id AND x.kind = 'asset'
                     AND NOT EXISTS (SELECT 1 FROM zentriq.equipment_requests o WHERE o.reserved_asset_id = v.asset_id AND o.state = 'reserved' AND o.id <> x.id)
                   ORDER BY (x.reserved_asset_id = v.asset_id) DESC, (v.location_id IS NOT DISTINCT FROM x.location_id) DESC, v.stage_changed_at LIMIT 100) t
                """);
            cmd.Parameters.AddWithValue("id", id);
            return Results.Ok(await JsonAsync(cmd, ct));
        });

        g.MapPost("/requests/allocate", async (EquipmentRequests requests, RequestContext rc, CancellationToken ct) =>
        {
            var n = await requests.AllocateAsync(rc.UserName, ct);
            if (n > 0) await rc.AuditAsync("lifecycle.request_reserve", $"{n} request(s)", detail: new { reserved = n });
            return Results.Ok(new { reserved = n, message = n == 0 ? "Nothing new in stock for the requests waiting." : $"{n} request(s) reserved and ready to hand over." });
        }).RequireAuthorization(Permissions.LifecycleManage);
    }
}
