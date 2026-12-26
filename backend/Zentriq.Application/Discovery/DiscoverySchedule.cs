using System.Globalization;

namespace Zentriq.Application.Discovery;

/// <summary>
/// When a saved discovery profile runs by itself (build 173). Kind "hourly" runs every <see cref="EveryHours"/> hours;
/// "daily" at <see cref="Time"/>; "weekly" at <see cref="Time"/> on <see cref="Days"/> (0 = Sunday … 6 = Saturday).
/// Times are local to <see cref="TimeZone"/> (an IANA or Windows time zone id; UTC when missing or unknown).
/// </summary>
public sealed record DiscoverySchedule(string Kind, string? Time = null, int[]? Days = null, int? EveryHours = null, string? TimeZone = null)
{
    public static readonly string[] Kinds = ["hourly", "daily", "weekly"];

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (!Kinds.Contains(Kind)) errors.Add("Schedule: choose hourly, daily or weekly.");
        if (Kind == "hourly" && EveryHours is not (>= 1 and <= 24)) errors.Add("Schedule: run every 1 to 24 hours.");
        if (Kind is "daily" or "weekly" && !TryTime(out _)) errors.Add("Schedule: enter a time as HH:mm, for example 02:30.");
        if (Kind == "weekly" && (Days is null || Days.Length == 0 || Days.Any(d => d is < 0 or > 6))) errors.Add("Schedule: choose at least one day of the week.");
        return errors;
    }

    private bool TryTime(out TimeSpan t) =>
        TimeSpan.TryParseExact(Time ?? "", ["hh\\:mm", "h\\:mm"], CultureInfo.InvariantCulture, out t) && t < TimeSpan.FromDays(1);

    public TimeZoneInfo Zone()
    {
        if (string.IsNullOrWhiteSpace(TimeZone)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(TimeZone); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    /// <summary>The first run strictly after <paramref name="after"/>; null when the schedule is invalid.</summary>
    public DateTimeOffset? Next(DateTimeOffset after)
    {
        if (Validate().Count > 0) return null;
        if (Kind == "hourly")
        {
            var step = TimeSpan.FromHours(EveryHours!.Value);
            // Aligned to whole hours so runs stay at predictable times.
            var start = new DateTimeOffset(after.UtcDateTime.Date.AddHours(after.UtcDateTime.Hour), TimeSpan.Zero);
            var next = start + step;
            while (next <= after) next += step;
            return next;
        }
        TryTime(out var time);
        var zone = Zone();
        var local = TimeZoneInfo.ConvertTime(after, zone);
        for (var i = 0; i <= 8; i++)
        {
            var day = local.Date.AddDays(i);
            if (Kind == "weekly" && !Days!.Contains((int)day.DayOfWeek)) continue;
            var wall = day + time;
            if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);   // a clock change skipped this time
            var candidate = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
            if (candidate > after) return candidate.ToUniversalTime();
        }
        return null;
    }

    public string Describe() => Kind switch
    {
        "hourly" => EveryHours == 1 ? "Every hour" : $"Every {EveryHours} hours",
        "daily" => $"Daily at {Time}",
        "weekly" => $"Weekly on {string.Join(", ", (Days ?? []).Order().Select(d => CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[d]))} at {Time}",
        _ => "Not scheduled",
    } + (Kind is "daily" or "weekly" && !string.IsNullOrWhiteSpace(TimeZone) ? $" ({TimeZone})" : "");
}
