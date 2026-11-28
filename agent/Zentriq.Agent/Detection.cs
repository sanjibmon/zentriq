using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Zentriq.Inventory;

namespace Zentriq.Agent;

/// <summary>
/// Account and licence-key detection on Windows (build 147): the rules from the server are kept in
/// %ProgramData%\Zentriq\Agent\detection.json; at inventory time they are applied to every user profile (files) and
/// to the registry of the machine and of the users whose profile is loaded. The result is reused for 6 hours unless
/// the rules change, so a short inventory interval does not search the disk every time.
/// </summary>
internal static class Detection
{
    private static readonly object Gate = new object();
    private static string PolicyFile => Path.Combine(AgentPaths.Root, "detection.json");
    private static DetectionPolicy? _policy;
    private static (long Revision, DateTime At, DetectionResult Result)? _last;

    public static DetectionPolicy Policy
    {
        get
        {
            lock (Gate)
            {
                if (_policy is null)
                {
                    try { _policy = LocalStore.ReadSealed(PolicyFile, "detection rules") is { } saved ? JsonSerializer.Deserialize<DetectionPolicy>(saved) : null; }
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
            Directory.CreateDirectory(AgentPaths.Root);
            LocalStore.WriteSealed(PolicyFile, json, "detection rules");
            lock (Gate) { _policy = p; _last = null; }
            Log.Info($"Detection rules {p.Revision}: " + (p.Enabled ? $"{p.Rules.Count} rule(s)." : "account detection is off."));
        }
        catch (Exception ex) { Log.Warn("Detection rules: could not fetch the rules: " + AgentWorker.Describe(ex)); }
    }

    /// <summary>Adds the accounts (and the keys found by key rules) to an inventory document.</summary>
    public static void AddTo(InventoryDocument doc)
    {
        var p = Policy;
        if (p.Revision < 0) return;                     // never fetched (server before build 147)
        doc.DetectionRevision = p.Enabled ? p.Revision : 0;
        if (!p.Enabled) { doc.Accounts = new List<DetectedAccount>(); return; }
        DetectionResult result;
        lock (Gate)
        {
            if (_last is { } last && last.Revision == p.Revision && last.At > DateTime.UtcNow.AddHours(-6)) result = last.Result;
            else
            {
                var started = DateTime.UtcNow;
                result = AccountDetector.Run(p.Rules, new WindowsDetectionSource());
                _last = (p.Revision, DateTime.UtcNow, result);
                Log.Info($"Detection rules applied in {(DateTime.UtcNow - started).TotalSeconds:0.0} s: {result.Accounts.Count} account(s), {result.Keys.Count} key(s).");
            }
        }
        doc.Accounts = result.Accounts.ToList();
        if (result.Keys.Count > 0) (doc.ProductKeys ??= new List<ProductKeyItem>()).AddRange(result.Keys);
        foreach (var e in result.Errors.Take(10)) doc.Errors.Add("detection: " + e);
    }
}

/// <summary>User profiles from the profile list; the registry of the machine and of loaded user hives.</summary>
internal sealed class WindowsDetectionSource : IDetectionSource
{
    public string Os => "windows";

    public IDictionary<string, string> Variables { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["PROGRAMDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ["ALLUSERSPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ["PROGRAMFILES"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        ["PROGRAMFILES(X86)"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ["PUBLIC"] = Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public",
        ["SYSTEMDRIVE"] = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:",
        ["WINDIR"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
    };

    public IEnumerable<DetectionProfile> Profiles()
    {
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (list is null) yield break;
        string[] loaded;
        try { loaded = Registry.Users.GetSubKeyNames(); } catch (Exception) { loaded = new string[0]; }
        foreach (var sid in list.GetSubKeyNames())
        {
            // Only real accounts (local and domain users, S-1-5-21-…, and Microsoft Entra ID users, S-1-12-1-…).
            if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !sid.StartsWith("S-1-12-1-", StringComparison.Ordinal)) continue;
            string? home;
            using (var k = list.OpenSubKey(sid)) home = k?.GetValue("ProfileImagePath") as string;
            if (string.IsNullOrWhiteSpace(home)) continue;
            home = Environment.ExpandEnvironmentVariables(home!);
            if (!Directory.Exists(home)) continue;
            var user = Name(sid) ?? Path.GetFileName(home);
            var p = new DetectionProfile { User = user, Home = home, Hive = loaded.Contains(sid, StringComparer.OrdinalIgnoreCase) ? @"HKEY_USERS\" + sid : null };
            p.Variables["USERPROFILE"] = home;
            p.Variables["HOME"] = home;
            p.Variables["APPDATA"] = Path.Combine(home, "AppData", "Roaming");
            p.Variables["LOCALAPPDATA"] = Path.Combine(home, "AppData", "Local");
            yield return p;
        }
    }

    private static string? Name(string sid)
    {
        try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; } catch (Exception) { return null; }
    }

    public IEnumerable<string> RegistryKeys(string path)
    {
        var parts = path.Split('\\');
        RegistryKey? root = parts[0].ToUpperInvariant() switch
        {
            "HKEY_LOCAL_MACHINE" => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
            "HKEY_USERS" => RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64),
            _ => null,
        };
        if (root is null) yield break;
        var current = new List<string> { "" };
        for (var i = 1; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0) continue;
            var next = new List<string>();
            foreach (var c in current)
            {
                if (part.IndexOfAny(new[] { '*', '?' }) < 0) { next.Add(c.Length == 0 ? part : c + "\\" + part); continue; }
                next.AddRange(SubKeys(root, c, part));
            }
            current = next;
            if (current.Count == 0) yield break;
        }
        foreach (var c in current)
        {
            bool exists;
            try { using var k = root.OpenSubKey(c); exists = k is not null; } catch (Exception) { exists = false; }
            if (exists) yield return parts[0].ToUpperInvariant() + "\\" + c;
        }
        // HKLM\SOFTWARE also has the 32-bit view (WOW6432Node) for 32-bit programs.
        if (parts[0].Equals("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase) && parts.Length > 1 && parts[1].Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase)
            && !(parts.Length > 2 && parts[2].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)) && Environment.Is64BitOperatingSystem)
        {
            foreach (var k in RegistryKeys("HKEY_LOCAL_MACHINE\\SOFTWARE\\WOW6432Node\\" + string.Join("\\", parts.Skip(2)))) yield return k;
        }
    }

    private static List<string> SubKeys(RegistryKey root, string parent, string part)
    {
        var found = new List<string>();
        RegistryKey? k = null;
        try
        {
            k = parent.Length == 0 ? root : root.OpenSubKey(parent);
            if (k is null) return found;
            var rx = new Regex("^" + Regex.Escape(part).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);
            found.AddRange(k.GetSubKeyNames().Where(n => rx.IsMatch(n)).Take(AccountDetector.MaxGlobFiles).Select(n => parent.Length == 0 ? n : parent + "\\" + n));
        }
        catch (Exception) { }
        finally { if (k is not null && !ReferenceEquals(k, root)) k.Dispose(); }
        return found;
    }

    public IEnumerable<KeyValuePair<string, string>> RegistryValues(string key) => ReadValues(key);

    private static List<KeyValuePair<string, string>> ReadValues(string key)
    {
        var list = new List<KeyValuePair<string, string>>();
        var slash = key.IndexOf('\\');
        if (slash < 0) return list;
        var hive = key.Substring(0, slash).ToUpperInvariant() == "HKEY_USERS" ? RegistryHive.Users : RegistryHive.LocalMachine;
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var k = root.OpenSubKey(key.Substring(slash + 1));
            if (k is null) return list;
            foreach (var name in k.GetValueNames().Take(500))
            {
                var v = k.GetValue(name, null, RegistryValueOptions.None);
                var s = v switch { string str => str, string[] multi => string.Join("\n", multi), _ => null };
                if (!string.IsNullOrEmpty(s)) list.Add(new KeyValuePair<string, string>(name.Length == 0 ? "(Default)" : name, s!));
            }
        }
        catch (Exception) { }
        return list;
    }
}
