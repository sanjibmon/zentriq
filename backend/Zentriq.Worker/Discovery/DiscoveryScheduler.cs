using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Application.Discovery;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Discovery;
using Zentriq.Infrastructure.Jobs;

namespace Zentriq.Worker.Discovery;

/// <summary>
/// Starts saved discovery profiles on their schedule (build 173). Every minute it claims the profiles that are due (an
/// optimistic update of next_run_at, so two workers never start the same run), checks the scan the same way as a scan
/// started by hand, and queues it. A run is skipped while the profile's previous scan is still running.
/// </summary>
public sealed class DiscoveryScheduler(IServiceScopeFactory scopes, NpgsqlDataSource ds, AuditWriter audit, ILogger<DiscoveryScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunDueAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or JsonException) { logger.LogWarning("Scheduled discovery check failed: {Message}", ex.Message); }
            try { await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    private sealed record Due(Guid Id, string Name, string Config, string Schedule, Guid? OwnerId, DateTimeOffset NextRunAt, string? LastStatus);

    public async Task<int> RunDueAsync(CancellationToken ct)
    {
        var due = new List<Due>();
        await using (var cmd = ds.CreateCommand("""
            SELECT p.id, p.name, p.config::text, p.schedule::text, p.owner_id, p.next_run_at, s.status
              FROM zentriq.discovery_profiles p
              LEFT JOIN zentriq.discovery_scans s ON s.id = p.last_scan_id
             WHERE p.enabled AND p.schedule IS NOT NULL AND p.next_run_at IS NOT NULL AND p.next_run_at <= now()
             ORDER BY p.next_run_at LIMIT 20
            """))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                due.Add(new Due(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetString(6)));

        var started = 0;
        foreach (var p in due)
        {
            var schedule = JsonSerializer.Deserialize<DiscoverySchedule>(p.Schedule, ScanFactory.JsonOpts);
            var next = schedule?.Next(DateTimeOffset.UtcNow);
            // Claim the run: only the worker whose update succeeds starts it.
            await using (var claim = ds.CreateCommand("UPDATE zentriq.discovery_profiles SET next_run_at = @n, last_run_at = now() WHERE id = @id AND next_run_at = @due"))
            {
                claim.Parameters.AddWithValue("id", p.Id);
                claim.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.TimestampTz) { Value = (object?)next ?? DBNull.Value });
                claim.Parameters.AddWithValue("due", p.NextRunAt);
                if (await claim.ExecuteNonQueryAsync(ct) != 1) continue;
            }
            var actor = AuditActor.System("discovery-scheduler");
            if (p.LastStatus is "queued" or "running" or "cancelling")
            {
                await audit.WriteAsync(actor, "scan.schedule_skipped", p.Name, "Success", new { profileId = p.Id, reason = "previous scan still running" }, ct: ct);
                continue;
            }
            var request = JsonSerializer.Deserialize<ScanRequest>(p.Config, ScanFactory.JsonOpts);
            if (request is null) continue;
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ZentriqDbContext>();
            var jobs = scope.ServiceProvider.GetRequiredService<JobQueue>();
            var result = await ScanFactory.CreateAsync(request with { Name = $"{p.Name} (scheduled)" }, p.Id, p.OwnerId, db, jobs, ct);
            if (result.Scan is null)
            {
                await audit.WriteAsync(actor, "scan.create", p.Name, "Failure", new { profileId = p.Id, scheduled = true, errors = result.Errors }, ct: ct);
                logger.LogWarning("Scheduled discovery '{Name}' was not started: {Errors}", p.Name, string.Join("; ", result.Errors));
                continue;
            }
            await using (var upd = ds.CreateCommand("UPDATE zentriq.discovery_profiles SET last_scan_id = @s WHERE id = @id"))
            {
                upd.Parameters.AddWithValue("id", p.Id);
                upd.Parameters.AddWithValue("s", result.Scan.Id);
                await upd.ExecuteNonQueryAsync(ct);
            }
            await audit.WriteAsync(actor, "scan.create", result.Scan.Name, "Success", new { result.Scan.Id, profileId = p.Id, scheduled = true, targets = result.Scan.TotalTargets }, ct: ct);
            started++;
        }
        return started;
    }
}
