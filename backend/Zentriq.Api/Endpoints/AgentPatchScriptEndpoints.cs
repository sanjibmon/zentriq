using Npgsql;
using Zentriq.Api.Infrastructure;
using Zentriq.Infrastructure.Agents;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Deployment;
using Zentriq.Infrastructure.Patches;
using Zentriq.Infrastructure.Scripts;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Patch management and scripts on the agent port (client certificate required, like every agent call):
///   POST /api/agent/v1/patches                  the result of a scan for missing updates (and of an installation)
///   POST /api/agent/v1/patches/health           the result of a health check (build 152)
///   POST /api/agent/v1/actions/{id}/output      the output and exit code of a script the device ran
/// Patch staging, for the agent on the staging server (build 152):
///   GET  /api/agent/v1/staging/config           port, store, antivirus and the download ticket key
///   GET  /api/agent/v1/staging/work             updates to download and the files to keep
///   POST /api/agent/v1/staging/report           progress and outcome for one update
///   POST /api/agent/v1/staging/status           the server's state, certificate pin, antivirus and disk space
/// </summary>
public static partial class AgentEndpoints
{
    public sealed record ScriptOutputBody(int? ExitCode, string? Stdout, string? Stderr, string? Outcome, int? DurationMs);
    public sealed record HealthReport(bool Ok, string? Message, System.Text.Json.JsonElement? Details);

    private static void MapAgentPatchScriptEndpoints(RouteGroupBuilder g)
    {
        g.MapPost("/patches", async (ScanReport body, HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Problem(statusCode: 409, title: "This agent has not sent its inventory yet.");
            var platform = AppControlStore.Family(await PlatformOfAsync(ds, agent.Id, ct));
            var res = await PatchStore.IngestAsync(ds, assetId, platform, body, ct);
            return Results.Ok(new { missing = res.Missing, installed = res.Installed, failed = res.Failed });
        }).AllowAnonymous();

        g.MapPost("/patches/health", async (HealthReport body, HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.Problem(statusCode: 409, title: "This agent has not sent its inventory yet.");
            await StagingStore.SaveHealthAsync(ds, assetId, body.Ok, body.Message, body.Details, ct);
            return Results.NoContent();
        }).AllowAnonymous();

        g.MapGet("/staging/config", async (HttpContext http, NpgsqlDataSource ds, AgentServer server, Zentriq.Infrastructure.Secrets.CredentialProtector protector, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            var cfg = agent.AssetId is { } assetId ? await StagingStore.ConfigForAgentAsync(ds, protector, assetId, ct) : null;
            return cfg is null ? Results.NotFound() : Results.Ok(cfg);
        }).AllowAnonymous();

        g.MapGet("/staging/work", async (HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            var work = agent.AssetId is { } assetId ? await StagingStore.WorkAsync(ds, assetId, ct) : null;
            return work is null ? Results.NotFound() : Results.Ok(work);
        }).AllowAnonymous();

        g.MapPost("/staging/report", async (StagingStore.StageReport body, HttpContext http, NpgsqlDataSource ds, AgentServer server, AuditWriter audit, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            if (agent.AssetId is not { } assetId) return Results.NotFound();
            var (ok, blocked) = await StagingStore.ReportAsync(ds, assetId, body, ct);
            if (blocked is not null)
                await audit.WriteAsync(new AuditActor(null, "Zentriq staging server", ClientIp(http)?.ToString()), "patch.stage_blocked", blocked,
                    detail: new { patchId = body.PatchId, body.Message, body.AvResult }, ct: ct);
            return ok ? Results.NoContent() : Results.Conflict();
        }).AllowAnonymous();

        g.MapPost("/staging/status", async (StagingStore.StatusReport body, HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            return agent.AssetId is { } assetId && await StagingStore.StatusAsync(ds, assetId, body, ct) ? Results.NoContent() : Results.NotFound();
        }).AllowAnonymous();

        g.MapPost("/actions/{actionId:guid}/output", async (Guid actionId, ScriptOutputBody body, HttpContext http, NpgsqlDataSource ds, AgentServer server, CancellationToken ct) =>
        {
            var (agent, error) = await AuthenticateAsync(http, ds, server, ct);
            if (agent is null) return error!;
            var ok = await ScriptStore.SaveOutputAsync(ds, actionId, agent.Id, body.ExitCode, body.Stdout, body.Stderr, body.Outcome, body.DurationMs, ct);
            return ok ? Results.NoContent() : Results.NotFound();
        }).AllowAnonymous();
    }
}
