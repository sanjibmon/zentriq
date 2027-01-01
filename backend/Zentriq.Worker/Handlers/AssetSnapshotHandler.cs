using System.Text.Json;
using Zentriq.Domain;
using Zentriq.Infrastructure.Snapshots;

namespace Zentriq.Worker.Handlers;

/// <summary>Records the daily asset snapshot of one reporting date. Running it again is harmless: a recorded date is left as it is.</summary>
public sealed class AssetSnapshotHandler(AssetSnapshotStore store) : IJobHandler
{
    public string JobType => JobTypes.AssetSnapshot;

    public async Task<object?> ExecuteAsync(JobContext context, CancellationToken ct)
    {
        if (!JsonDocument.Parse(context.Job.Payload).RootElement.TryGetProperty("day", out var d) || !DateOnly.TryParseExact(d.GetString(), "yyyy-MM-dd", out var day))
            throw new PermanentJobException("The job names no date.");
        try
        {
            var r = await store.RecordAsync(day, ct);
            await context.LogAsync($"{AssetSnapshotStore.Name(day)}: {r.Outcome} ({r.Classification}), {r.Devices} device(s) in {r.Rows} row(s), {r.DurationMs} ms.", ct: ct);
            if (r.Difference is { } x and not 0)
                await context.LogAsync($"{x:+0;-0} device(s) are not explained by the movements since the day before. Cause: a change that was saved around midnight, or devices changed directly in the database.", "warning", ct);
            return r;
        }
        catch (SnapshotRuleException ex)
        {
            await store.ReportFailureAsync(day, ex.Message, ct);
            throw new PermanentJobException(ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && context.Job.Attempts >= context.Job.MaxAttempts)
        {
            await store.ReportFailureAsync(day, ex.Message, CancellationToken.None);
            throw;
        }
    }
}
