using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Zentriq.Inventory;

namespace Zentriq.AgentLinux;

/// <summary>
/// Account and licence-key detection on Linux and macOS (build 147): file and folder-search rules applied to every
/// home folder. The rules are kept in the data folder; the result is reused for 6 hours unless the rules change.
/// </summary>
internal static class Detection
{
    private static readonly object Gate = new();
    private static string PolicyFile => Path.Combine(Paths.Data, "detection.json");
    private static DetectionPolicy? _policy;
    private static (long Revision, DateTime At, DetectionResult Result)? _last;

    private static DetectionPolicy Policy
    {
        get
        {
            lock (Gate)
            {
                if (_policy is null)
                {
                    try { _policy = File.Exists(PolicyFile) ? JsonSerializer.Deserialize<DetectionPolicy>(File.ReadAllText(PolicyFile)) : null; }
                    catch (Exception ex) { Log.Warn("Detection rules: could not read the saved rules: " + ex.Message); }
                    _policy ??= new DetectionPolicy { Revision = -1 };
                }
                return _policy;
            }
        }
    }

    public static void Sync(ServerClient client, DetectionInfo? info, CancellationToken ct)
    {
        if (info is null || info.Revision == Policy.Revision) return;
        try
        {
            var json = client.GetDetectionPolicyAsync(ct).GetAwaiter().GetResult();
            var p = JsonSerializer.Deserialize<DetectionPolicy>(json) ?? new DetectionPolicy();
            Directory.CreateDirectory(Paths.Data);
            File.WriteAllText(PolicyFile, json);
            lock (Gate) { _policy = p; _last = null; }
            Log.Info($"Detection rules {p.Revision}: " + (p.Enabled ? $"{p.Rules.Count(r => AccountDetector.AppliesTo(r, Os.Mac ? "macos" : "linux"))} rule(s) for this system." : "account detection is off."));
        }
        catch (Exception ex) { Log.Warn("Detection rules: could not fetch the rules: " + AgentWorker.Describe(ex)); }
    }

    public static void AddTo(InventoryDocument doc)
    {
        var p = Policy;
        if (p.Revision < 0) return;
        doc.DetectionRevision = p.Enabled ? p.Revision : 0;
        if (!p.Enabled) { doc.Accounts = new List<DetectedAccount>(); return; }
        DetectionResult result;
        lock (Gate)
        {
            if (_last is { } last && last.Revision == p.Revision && last.At > DateTime.UtcNow.AddHours(-6)) result = last.Result;
            else
            {
                var started = DateTime.UtcNow;
                result = AccountDetector.Run(p.Rules, new UnixDetectionSource(Os.Mac));
                _last = (p.Revision, DateTime.UtcNow, result);
                Log.Info($"Detection rules applied in {(DateTime.UtcNow - started).TotalSeconds:0.0} s: {result.Accounts.Count} account(s), {result.Keys.Count} key(s).");
            }
        }
        doc.Accounts = result.Accounts.ToList();
        if (result.Keys.Count > 0) (doc.ProductKeys ??= new List<ProductKeyItem>()).AddRange(result.Keys);
        foreach (var e in result.Errors.Take(10)) doc.Errors.Add("detection: " + e);
    }
}
