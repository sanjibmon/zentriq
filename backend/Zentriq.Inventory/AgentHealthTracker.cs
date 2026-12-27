using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Zentriq.Inventory;

/// <summary>
/// The agent's own health, sent with every check-in by the Windows and Linux agents (build 177): last inventory run and upload, the offline buffer,
/// process memory, free space and log warnings / errors of the last 24 hours. Kept in memory; nothing is sent elsewhere.
/// </summary>
public static class AgentHealthTracker
{
    private static readonly object Gate = new object();
    private static readonly DateTime Started = DateTime.UtcNow;
    private static readonly Queue<DateTime> Warnings = new Queue<DateTime>();
    private static readonly Queue<DateTime> Errors = new Queue<DateTime>();
    private static DateTime? _collected, _uploadErrorAt;
    private static long? _collectMs, _bytes;
    private static int _sectionErrors;
    private static List<string>? _samples;
    private static string? _uploadError, _updateRefusal;

    public static void Logged(string level)
    {
        lock (Gate)
        {
            var q = level.StartsWith("ERROR", StringComparison.Ordinal) ? Errors : level.StartsWith("WARN", StringComparison.Ordinal) ? Warnings : null;
            if (q is null) return;
            q.Enqueue(DateTime.UtcNow);
            while (q.Count > 0 && (q.Count > 5000 || q.Peek() < DateTime.UtcNow.AddHours(-24))) q.Dequeue();
        }
    }

    public static void Collected(long ms, long bytes, IList<string> errors)
    {
        lock (Gate)
        {
            _collected = DateTime.UtcNow; _collectMs = ms; _bytes = bytes; _sectionErrors = errors.Count;
            _samples = errors.Take(5).Select(e => e.Length > 200 ? e.Substring(0, 200) : e).ToList();
        }
    }

    public static void Uploaded() { lock (Gate) { _uploadError = null; _uploadErrorAt = null; } }

    public static void UploadFailed(string why) { lock (Gate) { _uploadError = why.Length > 300 ? why.Substring(0, 300) : why; _uploadErrorAt = DateTime.UtcNow; } }

    public static void UpdateRefused(string why) { lock (Gate) _updateRefusal = why.Length > 300 ? why.Substring(0, 300) : why; }

    public static void UpdateAccepted() { lock (Gate) _updateRefusal = null; }

    public static AgentHealthReport Report(string queuedInventoryPath, string dataRoot)
    {
        var r = new AgentHealthReport { StartedUtc = Started, ClockUtc = DateTime.UtcNow };
        lock (Gate)
        {
            r.CollectorErrors = _sectionErrors; r.CollectorErrorSamples = _samples; r.LastCollectedUtc = _collected; r.LastCollectMs = _collectMs;
            r.LastInventoryBytes = _bytes; r.LastUploadError = _uploadError; r.LastUploadErrorUtc = _uploadErrorAt; r.LastUpdateRefusal = _updateRefusal;
            var since = DateTime.UtcNow.AddHours(-24);
            r.LogWarnings24h = Warnings.Count(t => t >= since);
            r.LogErrors24h = Errors.Count(t => t >= since);
        }
        try
        {
            var q = new FileInfo(queuedInventoryPath);
            if (q.Exists) { r.QueuedInventoryBytes = q.Length; r.QueuedSinceUtc = q.LastWriteTimeUtc; }
        }
        catch (Exception) { }
        try { using var p = Process.GetCurrentProcess(); r.WorkingSetMb = p.WorkingSet64 / (1024 * 1024); } catch (Exception) { }
        try { r.DataFreeMb = new DriveInfo(Path.GetPathRoot(dataRoot)!).AvailableFreeSpace / (1024 * 1024); } catch (Exception) { }
        return r;
    }
}
