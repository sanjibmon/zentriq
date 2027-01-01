using Npgsql;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Identity;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Asset intelligence and reconciliation (build 181, Phase 7): the reconciliation dashboard, the review of ambiguous
/// matches, and each device's identity, scores, history (timeline) and relationships.
/// </summary>
public static class ReconciliationEndpoints
{
    public sealed record DecisionBody(string Decision, Guid? KeepId, string? Note);

    public static void MapReconciliationEndpoints(this RouteGroupBuilder api)
    {
        var r = api.MapGroup("/reconciliation").WithTags("Reconciliation").RequireModule(Modules.Inventory);

        r.MapGet("/summary", async (int? days, int? staleDays, NpgsqlDataSource ds, DeviceQuery device, CancellationToken ct) =>
        {
            var d = Math.Clamp(days ?? 7, 1, 365);
            var s = Math.Clamp(staleDays ?? 14, 1, 365);
            await using var conn = await ds.OpenConnectionAsync(ct);
            var counts = await ReconciliationStore.SummaryAsync(conn, d, s, ct, device);
            var scores = await ReconciliationStore.ScoresAsync(conn, null, ct, device);
            object Dist(Func<AssetScoreSet, Score> pick) => new
            {
                high = scores.Values.Count(x => pick(x).Level == "high"),
                medium = scores.Values.Count(x => pick(x).Level == "medium"),
                low = scores.Values.Count(x => pick(x).Level == "low"),
                notApplicable = scores.Values.Count(x => pick(x).Level == "n/a"),
                average = scores.Values.Select(x => pick(x).Value).Where(v => v is not null).Select(v => (double)v!.Value).DefaultIfEmpty().Average(),
            };
            return Results.Ok(new
            {
                days = d, staleDays = s, counts,
                scores = new
                {
                    identification = Dist(x => x.Identification), completeness = Dist(x => x.Completeness),
                    freshness = Dist(x => x.Freshness), agentHealth = Dist(x => x.AgentHealth),
                },
            });
        }).RequireAuthorization(Permissions.AssetsView);

        r.MapGet("/lists/{list}", async (string list, int? days, int? staleDays, int? limit, NpgsqlDataSource ds, DeviceQuery device, CancellationToken ct) =>
        {
            if (list == "duplicates") list = "reviews";
            if (list != "reviews" && !ReconciliationStore.Lists.Contains(list)) return Results.NotFound();
            await using var conn = await ds.OpenConnectionAsync(ct);
            if (list == "reviews") return Results.Ok(await ReconciliationStore.ReviewsAsync(conn, "open", null, Math.Clamp(limit ?? 200, 1, 1000), ct, device));
            var rows = await ReconciliationStore.ListAsync(conn, list, Math.Clamp(days ?? 7, 1, 365), Math.Clamp(staleDays ?? 14, 1, 365), Math.Clamp(limit ?? 200, 1, 1000), ct, device);
            var ids = rows.Select(x => x.GetProperty("id").GetGuid()).ToArray();
            Dictionary<Guid, AssetScoreSet> scores = ids.Length == 0 ? new() : await ReconciliationStore.ScoresAsync(conn, ids, ct);
            return Results.Ok(rows.Select(x => new { asset = x, scores = scores.GetValueOrDefault(x.GetProperty("id").GetGuid()) }));
        }).RequireAuthorization(Permissions.AssetsView);

        // Runs the duplicate check now (it also runs every 30 minutes): conclusive groups are listed under Duplicates,
        // the others become review items here.
        r.MapPost("/check", async (NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            var groups = await Zentriq.Infrastructure.Inventory.DuplicateAssets.FindAsync(conn, ct);
            var queued = await Zentriq.Infrastructure.Inventory.DuplicateAssets.QueueReviewsAsync(conn, groups, ct);
            await rc.AuditAsync("asset.identity_check", "duplicates", detail: new { groups = groups.Count, automatic = groups.Count(g => g.Automatic), queued });
            return Results.Ok(new { groups = groups.Count, automatic = groups.Count(g => g.Automatic), queued,
                message = $"{groups.Count(g => g.Automatic)} group(s) with conclusive evidence (merge them under Duplicates or wait for the automatic clean-up); {queued} new review item(s)." });
        }).RequireAuthorization(Permissions.AssetsManage);

        r.MapGet("/reviews", async (string? status, int? limit, NpgsqlDataSource ds, DeviceQuery device, CancellationToken ct) =>
        {
            var st = status is "open" or "merged" or "distinct" or "replacement" or "dismissed" or "resolved" or "all" ? status : "open";
            await using var conn = await ds.OpenConnectionAsync(ct);
            return Results.Ok(await ReconciliationStore.ReviewsAsync(conn, st, null, Math.Clamp(limit ?? 200, 1, 1000), ct, device));
        }).RequireAuthorization(Permissions.AssetsView);

        r.MapGet("/reviews/{id:long}", async (long id, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            var rows = await ReconciliationStore.ReviewsAsync(conn, "all", id, 1, ct);
            return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
        }).RequireAuthorization(Permissions.AssetsView);

        r.MapPost("/reviews/{id:long}/decide", async (long id, DecisionBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (body.Decision is not ("merge" or "distinct" or "replacement" or "dismiss")) return Validation.Problem("decision", "Choose merge, distinct, replacement or dismiss.");
            await using var conn = await ds.OpenConnectionAsync(ct);
            var before = await ReconciliationStore.ReviewsAsync(conn, "all", id, 1, ct);
            if (before.Count == 0) return Results.NotFound();
            ReconciliationStore.DecisionResult result;
            try { result = await ReconciliationStore.DecideAsync(conn, id, body.Decision, body.KeepId, rc.UserId, rc.UserName, body.Note?.Trim() is { Length: > 0 } n ? n[..Math.Min(n.Length, 500)] : null, ct); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: ex.Message); }
            var review = before[0];
            string? Name(string prop) => review.TryGetProperty(prop, out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Object && a.TryGetProperty("name", out var nm) ? nm.GetString() : null;
            await rc.AuditAsync("asset.identity_review", Name("asset") ?? id.ToString(), result.Ok ? "Success" : "Failure", detail: new
            {
                review = id, kind = review.GetProperty("kind").GetString(), decision = body.Decision, keep = body.KeepId, kept = result.Kept, other = Name("other"), note = body.Note, result.Message,
            });
            return result.Ok ? Results.Ok(new { result.Message, result.Kept }) : Results.Problem(statusCode: 409, title: result.Message);
        }).RequireAuthorization(Permissions.AssetsManage);

        // ---- one device ----------------------------------------------------------------------------------------

        api.MapGet("/assets/{id:guid}/identity", async (Guid id, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            var json = await ReconciliationStore.IdentityAsync(conn, id, ct);
            if (json == "null") return Results.NotFound();
            var scores = await ReconciliationStore.ScoresAsync(conn, [id], ct);
            return Results.Ok(new { identity = System.Text.Json.JsonDocument.Parse(json).RootElement, scores = scores.GetValueOrDefault(id) });
        }).RequireAuthorization(Permissions.AssetsView).RequireModule(Modules.Inventory).WithTags("Reconciliation");

        api.MapGet("/assets/{id:guid}/timeline", async (Guid id, int? limit, string? kind, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            var k = kind is "discovery" or "hardware" or "os" or "software" or "network" or "ai" or "agent" or "identity" or "status" ? kind : null;
            return Results.Text(await ReconciliationStore.TimelineAsync(conn, id, Math.Clamp(limit ?? 300, 1, 2000), k, ct), "application/json");
        }).RequireAuthorization(Permissions.AssetsView).RequireModule(Modules.Inventory).WithTags("Reconciliation");

        api.MapGet("/assets/{id:guid}/relationships", async (Guid id, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            return Results.Text(await ReconciliationStore.RelationshipsAsync(conn, id, ct), "application/json");
        }).RequireAuthorization(Permissions.AssetsView).RequireModule(Modules.Inventory).WithTags("Reconciliation");

        api.MapPost("/assets/scores", async (ScoresBody body, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            if (body.Ids is not { Length: > 0 } ids) return Results.Ok(new Dictionary<Guid, AssetScoreSet>());
            await using var conn = await ds.OpenConnectionAsync(ct);
            return Results.Ok(await ReconciliationStore.ScoresAsync(conn, ids.Take(500).ToArray(), ct));
        }).RequireAuthorization(Permissions.AssetsView).RequireModule(Modules.Inventory).WithTags("Reconciliation");
    }

    public sealed record ScoresBody(Guid[]? Ids);
}
