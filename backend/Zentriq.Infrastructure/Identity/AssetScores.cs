namespace Zentriq.Infrastructure.Identity;

/// <summary>What the scores are computed from (one row per asset, read by <see cref="AssetScoreQueries"/>).</summary>
public sealed record AssetScoreInput
{
    public string Category { get; init; } = "other";
    public string? OsFamily { get; init; }
    public string? DeviceType { get; init; }
    public string InventoryStatus { get; init; } = "not_collected";
    // Identity evidence
    public bool AgentId { get; init; }
    public bool Uuid { get; init; }
    public bool Serial { get; init; }
    public int GlobalMacs { get; init; }
    public bool Hostname { get; init; }
    public bool Fqdn { get; init; }
    public bool Ip { get; init; }
    public int OpenReviews { get; init; }
    public string? LastOutcome { get; init; }
    // Inventory sections
    public bool MakeModel { get; init; }
    public bool Os { get; init; }
    public bool CpuMemory { get; init; }
    public bool Disks { get; init; }
    public int Software { get; init; }
    public int Adapters { get; init; }
    public int Services { get; init; }
    public bool Processes { get; init; }
    public bool Firmware { get; init; }
    public int Interfaces { get; init; }
    // Freshness
    public DateTimeOffset LastSeen { get; init; }
    public DateTimeOffset? LastInventory { get; init; }
    /// <summary>The agent's inventory interval, when the asset has an agent.</summary>
    public int? AgentInventoryMinutes { get; init; }
    // Agent health (Phase 6)
    public bool HasAgent { get; init; }
    public bool AgentOnline { get; init; }
    public string? AgentHealth { get; init; }
    public DateTimeOffset? AgentLastCheckin { get; init; }
}

/// <summary>One score with the facts that produced it.</summary>
public sealed record Score(int? Value, string Level, IReadOnlyList<string> Reasons);

public sealed record AssetScoreSet(Score Identification, Score Completeness, Score Freshness, Score AgentHealth);

/// <summary>
/// Build 181: four independent scores per asset, each with its reasons so it can be checked by hand.
/// <list type="bullet">
/// <item><b>Identification confidence</b>: how surely the record is one particular device (agent, hardware UUID,
/// serial, adapters, name, address), lowered by open identity reviews.</item>
/// <item><b>Inventory completeness</b>: the share of the sections expected for this kind of device that were collected.</item>
/// <item><b>Discovery freshness</b>: how recently the device was seen and inventoried, against its expected interval.</item>
/// <item><b>Agent health</b>: the endpoint agent's health (Phase 6); not applicable without an agent.</item>
/// </list>
/// </summary>
public static class AssetScores
{
    public static string Level(int? v) => v is null ? "n/a" : v >= 80 ? "high" : v >= 50 ? "medium" : "low";

    public static AssetScoreSet Evaluate(AssetScoreInput a, DateTimeOffset now) =>
        new(Identification(a), Completeness(a), Freshness(a, now), Agent(a, now));

    public static Score Identification(AssetScoreInput a)
    {
        var r = new List<string>();
        int v;
        if (a.AgentId && a.Uuid && a.Serial) { v = 100; r.Add("endpoint agent, hardware UUID and serial number"); }
        else if ((a.Uuid && a.Serial) || (a.AgentId && (a.Uuid || a.Serial))) { v = 95; r.Add(a.AgentId ? "endpoint agent and hardware identity" : "hardware UUID and serial number"); }
        else if (a.Uuid || a.Serial || a.AgentId) { v = 85; r.Add(a.Uuid ? "hardware UUID" : a.Serial ? "serial number" : "endpoint agent"); }
        else if (a.GlobalMacs > 0) { v = 60 + Math.Min(a.GlobalMacs - 1, 2) * 5; r.Add(a.GlobalMacs == 1 ? "one globally unique network adapter" : $"{a.GlobalMacs} globally unique network adapters"); }
        else if (a.Fqdn || a.Hostname) { v = 35; r.Add(a.Fqdn ? "fully qualified name only" : "host name only"); }
        else if (a.Ip) { v = 10; r.Add("IP address only: not a lasting identity"); }
        else { v = 0; r.Add("no identifying evidence"); }
        if (v < 85 && v >= 35 && a.GlobalMacs > 0 && (a.Hostname || a.Fqdn)) { v += 5; r.Add("name and adapter agree"); }
        if (a.OpenReviews > 0)
        {
            v = Math.Max(0, v - Math.Min(30, 15 * a.OpenReviews));
            r.Add($"{a.OpenReviews} open identity review(s): lowered until an administrator decides");
        }
        if (a.LastOutcome == "ambiguous") r.Add("created from evidence that fitted more than one device");
        return new(v, Level(v), r);
    }

    public static Score Completeness(AssetScoreInput a)
    {
        var expected = new List<(string Name, bool Present)>();
        var computer = a.Category is "endpoint" or "server" or "virtual_host" && a.OsFamily is "windows" or "linux" or "macos";
        var network = a.Category is "network_device" or "printer";
        if (computer)
        {
            expected.Add(("manufacturer and model", a.MakeModel));
            expected.Add(("hardware identity (UUID or serial)", a.Uuid || a.Serial));
            expected.Add(("operating system", a.Os));
            expected.Add(("processor and memory", a.CpuMemory));
            expected.Add(("disks", a.Disks));
            expected.Add(("installed software", a.Software > 0));
            expected.Add(("network adapters", a.Adapters > 0));
            expected.Add(("services", a.Services > 0));
            expected.Add(("processes", a.Processes));
        }
        else if (network)
        {
            expected.Add(("manufacturer and model", a.MakeModel));
            expected.Add(("serial number", a.Serial));
            expected.Add(("firmware or OS version", a.Firmware || a.Os));
            expected.Add(("interfaces", a.Interfaces > 0 || a.Adapters > 0));
            expected.Add(("MAC address", a.GlobalMacs > 0));
        }
        else
        {
            expected.Add(("device type", a.DeviceType is not null && a.DeviceType != "unknown"));
            expected.Add(("manufacturer and model", a.MakeModel));
            expected.Add(("name", a.Hostname || a.Fqdn));
            expected.Add(("MAC address", a.GlobalMacs > 0));
        }
        var have = expected.Count(e => e.Present);
        var v = (int)Math.Round(100.0 * have / expected.Count);
        var r = new List<string> { $"{have} of {expected.Count} expected sections for {(computer ? "a computer" : network ? "a network device" : "this kind of device")}" };
        var missing = expected.Where(e => !e.Present).Select(e => e.Name).ToList();
        if (missing.Count > 0) r.Add("missing: " + string.Join(", ", missing));
        if (a.InventoryStatus != "success")
            r.Add(a.InventoryStatus switch
            {
                "failed" => "the last inventory attempt failed",
                "unavailable" => "inventory not available (no agent and no working credential)",
                _ => "never inventoried: only discovery data",
            });
        return new(v, Level(v), r);
    }

    public static Score Freshness(AssetScoreInput a, DateTimeOffset now)
    {
        var r = new List<string>();
        // Expected: the agent's inventory interval, or a week for devices inventoried by scans.
        var expected = a.AgentInventoryMinutes is { } m && m > 0 ? TimeSpan.FromMinutes(m) : TimeSpan.FromDays(7);
        var seenAgo = now - a.LastSeen;
        var invAgo = a.LastInventory is { } li ? now - li : (TimeSpan?)null;
        int Part(TimeSpan ago)
        {
            if (ago <= expected + TimeSpan.FromMinutes(15)) return 100;
            if (ago <= expected * 2) return 80;
            if (ago <= TimeSpan.FromDays(7) + expected) return 60;
            if (ago <= TimeSpan.FromDays(30)) return 30;
            return 0;
        }
        var seen = Part(seenAgo);
        r.Add($"last seen {Ago(seenAgo)} ago");
        int v;
        if (invAgo is { } ia)
        {
            var inv = Part(ia);
            r.Add($"last inventory {Ago(ia)} ago (expected every {Ago(expected)})");
            v = (seen + inv * 2) / 3;
        }
        else
        {
            r.Add("never inventoried");
            v = Math.Min(seen, 50);
        }
        if (seenAgo > TimeSpan.FromDays(30)) r.Add("not seen for more than 30 days: stale");
        return new(v, Level(v), r);
    }

    public static Score Agent(AssetScoreInput a, DateTimeOffset now)
    {
        if (!a.HasAgent) return new(null, "n/a", ["no endpoint agent: not applicable"]);
        var r = new List<string>();
        int v = a.AgentHealth switch
        {
            "healthy" => 100,
            "warning" => 70,
            "unhealthy" => 30,
            _ => a.AgentOnline ? 70 : 20,
        };
        r.Add(a.AgentHealth is null ? "the agent does not report its health (before 1.1.1.180)" : $"agent health: {a.AgentHealth}");
        if (!a.AgentOnline)
        {
            v = Math.Min(v, 20);
            r.Add(a.AgentLastCheckin is { } c ? $"offline, last check-in {Ago(now - c)} ago" : "never checked in");
        }
        else r.Add("online");
        return new(v, Level(v), r);
    }

    public static string Ago(TimeSpan t) =>
        t.TotalMinutes < 1 ? "less than a minute" : t.TotalMinutes < 90 ? $"{(int)t.TotalMinutes} min" : t.TotalHours < 48 ? $"{(int)t.TotalHours} h" : $"{(int)t.TotalDays} days";
}
