using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Zentriq.Inventory;

/// <summary>
/// What an agent reports about itself at every check-in (build 177): its last inventory run and upload, the
/// inventory waiting on the device, its own process and the device clock. Shared by the Windows and Linux agents.
/// </summary>
public sealed class AgentHealthReport
{
    /// <summary>Inventory sections that failed in the last run (count, and up to five of them).</summary>
    [JsonPropertyName("collectorErrors")] public int CollectorErrors { get; set; }
    [JsonPropertyName("collectorErrorSamples")] public List<string>? CollectorErrorSamples { get; set; }
    /// <summary>When the last inventory was collected and how long it took.</summary>
    [JsonPropertyName("lastCollectedUtc")] public DateTime? LastCollectedUtc { get; set; }
    [JsonPropertyName("lastCollectMs")] public long? LastCollectMs { get; set; }
    [JsonPropertyName("lastInventoryBytes")] public long? LastInventoryBytes { get; set; }
    /// <summary>The last upload that failed (null after a successful one).</summary>
    [JsonPropertyName("lastUploadError")] public string? LastUploadError { get; set; }
    [JsonPropertyName("lastUploadErrorUtc")] public DateTime? LastUploadErrorUtc { get; set; }
    /// <summary>An inventory kept on the device because the server could not be reached (offline buffer).</summary>
    [JsonPropertyName("queuedInventoryBytes")] public long? QueuedInventoryBytes { get; set; }
    [JsonPropertyName("queuedSinceUtc")] public DateTime? QueuedSinceUtc { get; set; }
    /// <summary>Agent service running since, its memory, free space on the agent's data drive.</summary>
    [JsonPropertyName("startedUtc")] public DateTime? StartedUtc { get; set; }
    [JsonPropertyName("workingSetMb")] public long? WorkingSetMb { get; set; }
    [JsonPropertyName("dataFreeMb")] public long? DataFreeMb { get; set; }
    /// <summary>Warnings and errors written to the agent log in the last 24 hours.</summary>
    [JsonPropertyName("logWarnings24h")] public int? LogWarnings24h { get; set; }
    [JsonPropertyName("logErrors24h")] public int? LogErrors24h { get; set; }
    /// <summary>The device's clock when the report was made (clock skew).</summary>
    [JsonPropertyName("clockUtc")] public DateTime? ClockUtc { get; set; }
    /// <summary>The agent's last refused update (signature or checksum), if any.</summary>
    [JsonPropertyName("lastUpdateRefusal")] public string? LastUpdateRefusal { get; set; }
}

/// <summary>An agent's state as the server knows it, for <see cref="AgentHealth.Evaluate"/>.</summary>
public sealed class AgentHealthInput
{
    public string Status { get; set; } = "active";
    public bool Online { get; set; }
    public DateTimeOffset? LastCheckin { get; set; }
    public DateTimeOffset? LastInventory { get; set; }
    public int InventoryMinutes { get; set; } = 180;
    public int CheckinMinutes { get; set; } = 30;
    public DateTimeOffset? CertificateExpires { get; set; }
    /// <summary>"ok" | "rejected" | "invalid" — what the server did with the last upload.</summary>
    public string? LastInventoryResult { get; set; }
    public string? LastInventoryError { get; set; }
    public DateTimeOffset? LastInventoryResultAt { get; set; }
    public bool UpdateAvailable { get; set; }
    public bool UpdateFailed { get; set; }
    public DateTimeOffset? LastTamperAt { get; set; }
    public AgentHealthReport? Report { get; set; }
    public DateTimeOffset? ReportAt { get; set; }
}

public sealed class AgentHealthResult
{
    /// <summary>healthy | warning | unhealthy | offline | never | revoked</summary>
    public string Status { get; set; } = "healthy";
    /// <summary>synced | due | stale | failed | queued | never</summary>
    public string Sync { get; set; } = "never";
    public List<string> Problems { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Agent health (build 177). Offline and never-connected agents are reported as such; an agent that is in contact is
/// <b>unhealthy</b> when its inventory does not reach the server or its identity is about to lapse, a <b>warning</b>
/// for problems that do not stop inventory, otherwise <b>healthy</b>. Pure, so console and tests agree.
/// </summary>
public static class AgentHealth
{
    public static AgentHealthResult Evaluate(AgentHealthInput a, DateTimeOffset now)
    {
        var r = new AgentHealthResult();
        var interval = TimeSpan.FromMinutes(Math.Max(5, a.InventoryMinutes));
        var rep = a.Report;

        // Inventory synchronisation.
        if (a.LastInventoryResult is "rejected" or "invalid" && a.LastInventoryResultAt is { } rt && (a.LastInventory is null || rt > a.LastInventory))
            r.Sync = "failed";
        else if (rep?.QueuedInventoryBytes is > 0 && rep.QueuedSinceUtc is { } q && q > (a.LastInventory?.UtcDateTime ?? DateTime.MinValue))
            r.Sync = "queued";
        else if (a.LastInventory is null) r.Sync = "never";
        else if (now - a.LastInventory <= interval + interval + TimeSpan.FromMinutes(15)) r.Sync = now - a.LastInventory <= interval + TimeSpan.FromMinutes(15) ? "synced" : "due";
        else r.Sync = "stale";

        if (a.Status is "revoked" or "replaced") { r.Status = "revoked"; return r; }
        if (a.LastCheckin is null) { r.Status = "never"; return r; }

        // Unhealthy: inventory does not reach the server, or the identity lapses.
        if (r.Sync == "failed") r.Problems.Add($"The server did not store the last inventory: {a.LastInventoryError ?? "rejected"}.");
        if (r.Sync == "stale") r.Problems.Add($"No inventory for {Ago(now - a.LastInventory!.Value)} (expected every {Minutes(a.InventoryMinutes)}).");
        if (r.Sync == "never" && now - a.LastCheckin > TimeSpan.FromHours(2)) r.Problems.Add("The agent checks in but has never sent an inventory.");
        if (rep?.LastUploadError is { } ue && rep.LastUploadErrorUtc is { } uet && uet > (a.LastInventory?.UtcDateTime ?? DateTime.MinValue) && a.Online)
            r.Problems.Add("Inventory upload failing: " + ue);
        if (a.CertificateExpires is { } exp)
        {
            if (exp <= now) r.Problems.Add("The agent certificate has expired; the agent must be enrolled again.");
            else if (exp - now < TimeSpan.FromDays(7)) r.Problems.Add($"The agent certificate expires on {exp:yyyy-MM-dd} and has not been renewed.");
        }
        if (rep?.ClockUtc is { } clock && a.ReportAt is { } at)
        {
            var skew = (clock - at.UtcDateTime).Duration();
            if (skew > TimeSpan.FromMinutes(10)) r.Problems.Add($"The device clock is {Ago(skew)} off; certificates and schedules may fail.");
            else if (skew > TimeSpan.FromMinutes(2)) r.Warnings.Add($"The device clock is {Ago(skew)} off.");
        }
        if (rep is { CollectorErrors: > 0 })
        {
            var core = (rep.CollectorErrorSamples ?? new List<string>()).Any(e => e.StartsWith("operating system", StringComparison.OrdinalIgnoreCase) || e.StartsWith("computer system", StringComparison.OrdinalIgnoreCase));
            (core ? r.Problems : r.Warnings).Add($"{rep.CollectorErrors} inventory section(s) failed{(rep.CollectorErrorSamples is { Count: > 0 } s ? ": " + string.Join("; ", s.Take(3)) : "")}.");
        }

        // Warnings: problems that do not stop inventory.
        if (r.Sync == "due") r.Warnings.Add("Inventory is overdue.");
        if (a.CertificateExpires is { } e2 && e2 > now && e2 - now >= TimeSpan.FromDays(7) && e2 - now < TimeSpan.FromDays(30)) r.Warnings.Add($"The agent certificate expires on {e2:yyyy-MM-dd}.");
        if (a.UpdateAvailable) r.Warnings.Add("A newer agent version is available on the server.");
        if (a.UpdateFailed) r.Warnings.Add("The last agent update failed.");
        if (rep?.LastUpdateRefusal is { } refusal) r.Warnings.Add("Update refused by the agent: " + refusal);
        if (rep?.DataFreeMb is { } free && free < 1024) r.Warnings.Add($"Only {free} MB free on the agent's data drive.");
        if (rep?.WorkingSetMb is { } ws && ws > 500) r.Warnings.Add($"The agent uses {ws} MB of memory.");
        if (rep?.LogErrors24h is { } le && le >= 20) r.Warnings.Add($"{le} errors in the agent log in the last 24 hours.");
        if (a.LastTamperAt is { } t && now - t < TimeSpan.FromHours(24)) r.Warnings.Add($"Tampering reported {Ago(now - t)} ago.");
        if (a.Report is null && a.Online) r.Warnings.Add("The agent does not report its health (version before 1.1.1.177).");

        r.Status = !a.Online ? "offline" : r.Problems.Count > 0 ? "unhealthy" : r.Warnings.Count > 0 ? "warning" : "healthy";
        return r;
    }

    private static string Minutes(int m) => m % 60 == 0 ? $"{m / 60} h" : $"{m} min";

    public static string Ago(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} day(s)" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalSeconds} s";
}
