using Npgsql;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Configuration;
using Zentriq.Infrastructure.Executive;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Infrastructure.Lifecycle;
using Zentriq.Infrastructure.Mail;

namespace Zentriq.Worker;

/// <summary>
/// Equipment requests and the executive summary in the background (build 164):
/// <list type="bullet">
/// <item>every 5 minutes, stock is reserved for approved requests waiting for it (IT assets added to stock, accessories
/// received) and the people are told that their request is ready;</item>
/// <item>every hour, today's value of each key figure of the executive summary is recorded (the trends);</item>
/// <item>on the first days of each month, the executive summary is e-mailed to its recipients (when turned on).</item>
/// </list>
/// </summary>
public sealed class RequestsAndGoals(NpgsqlDataSource ds, EquipmentRequests requests, MailService mail, ZentriqOptions options, AuditWriter audit,
    IServiceScopeFactory scopes, ILogger<RequestsAndGoals> logger) : BackgroundService
{
    private DateTimeOffset _nextSnapshot = DateTimeOffset.UtcNow.AddMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var n = await requests.AllocateAsync("system", stoppingToken);
                if (n > 0) logger.LogInformation("Equipment requests: {Count} request(s) reserved from new stock.", n);
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or RequestException or LifecycleValidationException)
            {
                logger.LogWarning("Equipment requests: reserving stock failed: {Message}", ex.Message);
            }

            if (DateTimeOffset.UtcNow >= _nextSnapshot)
            {
                _nextSnapshot = DateTimeOffset.UtcNow.AddHours(1);
                try { await ExecutiveSummary.SnapshotAsync(ds, stoppingToken); }
                catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException) { logger.LogWarning("Executive summary: recording today's values failed: {Message}", ex.Message); }
                await MonthlyEmailAsync(stoppingToken);
            }
            try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task MonthlyEmailAsync(CancellationToken ct)
    {
        try
        {
            var s = await ExecutiveSummary.SettingsAsync(ds, ct);
            var now = DateTime.Now;
            var month = now.ToString("yyyy-MM");
            if (!s.MonthlyEmail || s.Recipients.Count == 0 || s.LastSent == month || now.Day > 3) return;
            using var scope = scopes.CreateScope();
            var status = await scope.ServiceProvider.GetRequiredService<LicensingService>().GetStatusAsync(ct);
            var sent = await ExecutiveSummary.SendAsync(ds, mail, options, status.ModuleEnabled, s.Recipients, ct);
            s.LastSent = month;
            await ExecutiveSummary.SaveSettingsAsync(ds, s, ct);
            await audit.WriteAsync(AuditActor.System("executive"), "executive.email", null, detail: new { recipients = sent, month }, ct: ct);
            logger.LogInformation("Executive summary e-mailed to {Count} recipient(s).", sent);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or MailException)
        {
            logger.LogWarning("Executive summary: the monthly e-mail failed: {Message}", ex.Message);
        }
    }
}
