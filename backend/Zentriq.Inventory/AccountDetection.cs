using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory;

/// <summary>
/// A detection rule (build 147): where a program keeps the account signed in to it, or its licence key / serial
/// number. Rules come from the server (built-in ones and the administrators' own); the agent applies them at
/// inventory time and sends only the values found — never file contents.
/// </summary>
public sealed class DetectionRule
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("vendor")] public string? Vendor { get; set; }
    /// <summary>Product name shown with a key found by a key rule.</summary>
    [JsonPropertyName("product")] public string? Product { get; set; }
    /// <summary>account | key</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "account";
    /// <summary>file | registry | search</summary>
    [JsonPropertyName("source")] public string Source { get; set; } = "file";
    /// <summary>windows | macos | linux | any</summary>
    [JsonPropertyName("os")] public string Os { get; set; } = "windows";
    /// <summary>
    /// file: a file path, * allowed in any part (%APPDATA%\Vendor\*\settings.xml, ~/Library/Preferences/x.plist);
    /// registry: HKCU\... or HKLM\... key, * allowed in any part; search: a folder searched with its subfolders.
    /// </summary>
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    /// <summary>registry: the value name (* for every value of the key).</summary>
    [JsonPropertyName("valueName")] public string? ValueName { get; set; }
    /// <summary>Regular expression; the group named v, else group 1, else the whole match is the value. Empty: an e-mail address (accounts) or the whole value (registry).</summary>
    [JsonPropertyName("pattern")] public string? Pattern { get; set; }
    /// <summary>search: file extensions searched, comma-separated (empty: the usual settings files).</summary>
    [JsonPropertyName("extensions")] public string? Extensions { get; set; }
    /// <summary>Values to ignore, comma-separated wildcards (e.g. *@vendor.com, noreply@*).</summary>
    [JsonPropertyName("exclude")] public string? Exclude { get; set; }
}

/// <summary>The rules sent to an agent.</summary>
public sealed class DetectionPolicy
{
    [JsonPropertyName("revision")] public long Revision { get; set; }
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("rules")] public List<DetectionRule> Rules { get; set; } = new List<DetectionRule>();
}

/// <summary>An account found on the device by a detection rule.</summary>
public sealed class DetectedAccount
{
    [JsonPropertyName("ruleId")] public string RuleId { get; set; } = "";
    /// <summary>The device user whose profile holds it ("" for a machine-wide location).</summary>
    [JsonPropertyName("user")] public string User { get; set; } = "";
    [JsonPropertyName("account")] public string Account { get; set; } = "";
    /// <summary>Where it was found (file or registry path), so a search can be turned into an exact rule.</summary>
    [JsonPropertyName("location")] public string? Location { get; set; }
}

/// <summary>A user profile on the device.</summary>
public sealed class DetectionProfile
{
    public string User { get; set; } = "";
    public string Home { get; set; } = "";
    /// <summary>Registry root of the user's hive when it is loaded (HKEY_USERS\SID); null otherwise.</summary>
    public string? Hive { get; set; }
    /// <summary>Folder variables of this profile (USERPROFILE, APPDATA, LOCALAPPDATA).</summary>
    public Dictionary<string, string> Variables { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>What the detector reads on the device. Files are read through the file system; the registry only on Windows.</summary>
public interface IDetectionSource
{
    /// <summary>windows | macos | linux</summary>
    string Os { get; }
    IEnumerable<DetectionProfile> Profiles();
    /// <summary>Machine-wide folder variables (PROGRAMDATA, PROGRAMFILES …).</summary>
    IDictionary<string, string> Variables { get; }
    /// <summary>Registry keys matching a path (HKEY_LOCAL_MACHINE\… or HKEY_USERS\SID\…, * in any part).</summary>
    IEnumerable<string> RegistryKeys(string path);
    /// <summary>String values of a key (REG_SZ, REG_EXPAND_SZ, REG_MULTI_SZ joined by new lines).</summary>
    IEnumerable<KeyValuePair<string, string>> RegistryValues(string key);
}

public sealed class DetectionResult
{
    public List<DetectedAccount> Accounts { get; } = new List<DetectedAccount>();
    public List<ProductKeyItem> Keys { get; } = new List<ProductKeyItem>();
    public List<string> Errors { get; } = new List<string>();
}

/// <summary>
/// Applies detection rules on the device. Bounded: files up to 2 MB (1 MB when searching), at most 2 000 files per
/// folder search, 50 values per rule, 500 accounts in all, 60 seconds in all; locations that hold credentials
/// (password stores, browser profiles' logins and cookies, SSH and private keys, the security hives) are never read.
/// </summary>
public static class AccountDetector
{
    public const int MaxAccounts = 500;
    public const int MaxValuesPerRule = 50;
    public const int MaxFileBytes = 2 * 1024 * 1024;
    public const int MaxSearchFileBytes = 1024 * 1024;
    public const int MaxSearchFiles = 2000;
    public const int MaxSearchDepth = 8;
    public const int MaxGlobFiles = 300;
    public const string EmailPattern = @"(?<v>[A-Za-z0-9][A-Za-z0-9._%+\-]{0,63}@[A-Za-z0-9](?:[A-Za-z0-9\-]{0,62}\.)+[A-Za-z]{2,24})";
    public const string DefaultExtensions = "xml,json,ini,cfg,conf,config,txt,dat,db,sqlite,plist,properties,settings,yaml,yml,lic,user";
    private static readonly string[] DefaultExclude = { "*@example.com", "*@example.org", "*@example.net", "noreply@*", "no-reply@*", "donotreply@*", "*@localhost", "*@*.local", "*@*.invalid", "*@*.png", "*@*.jpg", "*@*.gif", "*@2x.*", "*@3x.*" };
    private static readonly string[] SkippedFolders = { "cache", "caches", "code cache", "gpucache", "logs", "log", "temp", "tmp", "crashdumps", "crashpad", "crash reports", "dawncache", "shadercache", "blob_storage", "service worker", "indexeddb", "webcache" };

    /// <summary>Paths never read, whatever a rule says (lower case, / or \ both match).</summary>
    private static readonly string[] Forbidden =
    {
        "/.ssh/", "/.gnupg/", "/.aws/", "/.azure/", "/.kube/", "/.docker/config", "/microsoft/credentials/", "/microsoft/protect/", "/microsoft/crypto/",
        "/microsoft/vault/", "/microsoft/windows/inetcookies", "/login data", "/cookies", "/web data", "/key3.db", "/key4.db", "/logins.json",
        "/cert9.db", "/keychains/", "/etc/shadow", "/etc/gshadow", "/etc/sudoers", "/system32/config/", "/zentriq/", "/.password-store/", "/1password/", "/keepass",
        "/bitwarden/", "/lastpass/", "/id_rsa", "/id_ed25519", "/ntuser.dat",
    };
    private static readonly string[] ForbiddenExtensions = { ".pem", ".pfx", ".p12", ".key", ".kdbx", ".ppk", ".keychain", ".keychain-db" };

    public static bool IsForbiddenPath(string path)
    {
        var p = path.Replace('\\', '/').ToLowerInvariant();
        if (p.Contains("/../") || p.EndsWith("/..", StringComparison.Ordinal)) return true;
        if (ForbiddenExtensions.Any(e => p.EndsWith(e, StringComparison.Ordinal))) return true;
        return Forbidden.Any(f => p.Contains(f) || (f.EndsWith("/", StringComparison.Ordinal) && p.EndsWith(f.TrimEnd('/'), StringComparison.Ordinal)));
    }

    /// <summary>The security hives, LSA secrets and Zentriq's own keys are never read.</summary>
    public static bool IsForbiddenRegistry(string key)
    {
        var k = key.ToLowerInvariant().Replace('/', '\\').TrimEnd('\\') + "\\";
        k = k.Replace("hkey_local_machine\\", "hklm\\");
        return k.StartsWith("hklm\\sam\\", StringComparison.Ordinal) || k.StartsWith("hklm\\security\\", StringComparison.Ordinal)
            || k.Contains("\\control\\lsa\\") || k.Contains("\\zentriq\\");
    }

    /// <summary>Checks a rule as the server stores it; null when valid, otherwise the reason.</summary>
    public static string? Validate(DetectionRule r)
    {
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 120) return "Give the rule a name (up to 120 characters).";
        if (r.Kind != "account" && r.Kind != "key") return "Kind must be account or key.";
        if (r.Source != "file" && r.Source != "registry" && r.Source != "search") return "Source must be file, registry or search.";
        if (r.Os != "windows" && r.Os != "macos" && r.Os != "linux" && r.Os != "any") return "Operating system must be windows, macos, linux or any.";
        if (string.IsNullOrWhiteSpace(r.Path) || r.Path.Length > 500) return "Enter the path (up to 500 characters).";
        if (r.Path.Replace('\\', '/').Split('/').Any(s => s == "..")) return "The path cannot contain '..'.";
        if (r.Source == "registry")
        {
            if (r.Os != "windows") return "Registry rules are for Windows.";
            var root = r.Path.Split('\\')[0].ToUpperInvariant();
            if (root != "HKCU" && root != "HKLM" && root != "HKEY_CURRENT_USER" && root != "HKEY_LOCAL_MACHINE") return @"A registry path starts with HKCU\ or HKLM\.";
            if (string.IsNullOrWhiteSpace(r.ValueName)) return "Enter the registry value name (* for every value of the key).";
            if (IsForbiddenRegistry(r.Path)) return "That part of the registry holds credentials and is never read.";
        }
        else
        {
            if (IsForbiddenPath(r.Path)) return "That location holds credentials or keys and is never read.";
            if (r.Source == "search" && r.Path.IndexOf('*') >= 0 && r.Path.Replace('\\', '/').TrimEnd('/').Split('/').Last().IndexOf('*') >= 0)
                return "A search starts from a folder; put * in a folder name, not at the end.";
        }
        if (r.Source == "search" && r.Kind == "key") return "Keys are read from an exact file or registry value; search finds accounts only.";
        if (r.Kind == "key" && r.Source == "file" && string.IsNullOrWhiteSpace(r.Pattern)) return "A key read from a file needs a pattern that captures the key.";
        if (!string.IsNullOrWhiteSpace(r.Pattern))
        {
            if (r.Pattern!.Length > 500) return "The pattern is too long (up to 500 characters).";
            try { _ = new Regex(r.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(250)); }
            catch (ArgumentException ex) { return "The pattern is not a valid regular expression: " + ex.Message; }
        }
        return null;
    }

    /// <summary>Values the pattern captures in a text (for the rule editor's test and for the agent).</summary>
    public static List<string> Extract(DetectionRule rule, string text, bool wholeValueWhenNoPattern = false)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(text)) return found;
        var pattern = string.IsNullOrWhiteSpace(rule.Pattern) ? (rule.Kind == "account" && !wholeValueWhenNoPattern ? EmailPattern : null) : rule.Pattern;
        if (pattern is null) { Add(found, rule, text.Trim()); return found; }
        var rx = new Regex(pattern, RegexOptions.Multiline, TimeSpan.FromMilliseconds(250));
        try
        {
            foreach (Match m in rx.Matches(text))
            {
                var g = m.Groups["v"];
                var v = g.Success ? g.Value : m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value;
                Add(found, rule, v);
                if (found.Count >= MaxValuesPerRule) break;
            }
        }
        catch (RegexMatchTimeoutException) { }
        return found;
    }

    private static void Add(List<string> found, DetectionRule rule, string raw)
    {
        var v = Clean(raw);
        if (v is null) return;
        if (rule.Kind == "account")
        {
            if (v.Length > 254) return;
            if (v.IndexOf('@') > 0) v = v.ToLowerInvariant();
            if (Excluded(rule, v)) return;
        }
        else if (v.Length < 4 || v.Length > 100) return;
        if (!found.Contains(v, StringComparer.OrdinalIgnoreCase)) found.Add(v);
    }

    private static string? Clean(string s)
    {
        var t = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim().Trim('"', '\'');
        return t.Length == 0 ? null : t;
    }

    public static bool Excluded(DetectionRule rule, string value)
    {
        var own = (rule.Exclude ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0);
        return DefaultExclude.Concat(own).Any(p => Like(value, p));
    }

    public static bool Like(string value, string pattern)
    {
        var rx = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(value, rx, RegexOptions.IgnoreCase | RegexOptions.Singleline);
    }

    public static bool AppliesTo(DetectionRule r, string os) => r.Os == "any" || string.Equals(r.Os, os, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the path depends on the user (per-profile).</summary>
    public static bool PerUser(DetectionRule r)
    {
        var p = r.Path.Trim();
        if (r.Source == "registry") return p.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase) || p.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase);
        return p.StartsWith("~", StringComparison.Ordinal) || Regex.IsMatch(p, "%(USERPROFILE|APPDATA|LOCALAPPDATA|HOME)%", RegexOptions.IgnoreCase);
    }

    /// <summary>Expands %VARIABLES% and ~ with the profile's and the machine's folders; null when a variable is unknown.</summary>
    public static string? Expand(string path, DetectionProfile? profile, IDictionary<string, string> machine)
    {
        var p = path.Trim();
        if (p.StartsWith("~", StringComparison.Ordinal))
        {
            if (profile is null) return null;
            p = profile.Home + p.Substring(1);
        }
        var failed = false;
        p = Regex.Replace(p, "%([A-Za-z0-9_()]+)%", m =>
        {
            var name = m.Groups[1].Value;
            if (profile is not null && profile.Variables.TryGetValue(name, out var pv)) return pv;
            if (machine.TryGetValue(name, out var mv)) return mv;
            failed = true;
            return m.Value;
        });
        return failed ? null : p;
    }

    /// <summary>Runs every rule that applies to this operating system.</summary>
    public static DetectionResult Run(IEnumerable<DetectionRule> rules, IDetectionSource source, TimeSpan? budget = null)
    {
        var result = new DetectionResult();
        var clock = Stopwatch.StartNew();
        var limit = budget ?? TimeSpan.FromSeconds(60);
        List<DetectionProfile> profiles;
        try { profiles = source.Profiles().ToList(); }
        catch (Exception ex) { result.Errors.Add("user profiles: " + ex.Message); profiles = new List<DetectionProfile>(); }
        foreach (var rule in rules.Where(r => AppliesTo(r, source.Os)))
        {
            if (clock.Elapsed > limit) { result.Errors.Add("detection rules: stopped after " + (int)limit.TotalSeconds + " seconds; the remaining rules were not applied"); break; }
            if (result.Accounts.Count >= MaxAccounts) break;
            try
            {
                if (Validate(rule) is { } invalid) { result.Errors.Add($"rule '{rule.Name}': {invalid}"); continue; }
                var targets = PerUser(rule) ? profiles.Cast<DetectionProfile?>() : new DetectionProfile?[] { null };
                foreach (var profile in targets)
                {
                    var values = rule.Source switch
                    {
                        "registry" => FromRegistry(rule, profile, source),
                        "search" => FromSearch(rule, profile, source, clock, limit),
                        _ => FromFiles(rule, profile, source),
                    };
                    foreach (var (value, location) in values.Take(MaxValuesPerRule))
                    {
                        if (rule.Kind == "key")
                        {
                            if (result.Keys.Count >= ProductKeys.MaxKeys) break;
                            if (result.Keys.Any(k => k.Key == value && k.Product == KeyProduct(rule))) continue;
                            result.Keys.Add(new ProductKeyItem
                            {
                                Product = KeyProduct(rule), Publisher = rule.Vendor, Application = "other", Source = "rule", Key = value,
                                Note = Trim(rule.Name + (profile is null ? "" : " · " + profile.User) + " · " + location, 300),
                            });
                        }
                        else
                        {
                            if (result.Accounts.Count >= MaxAccounts) break;
                            var user = profile?.User ?? "";
                            if (result.Accounts.Any(a => a.RuleId == rule.Id && a.User == user && string.Equals(a.Account, value, StringComparison.OrdinalIgnoreCase))) continue;
                            result.Accounts.Add(new DetectedAccount { RuleId = rule.Id, User = user, Account = value, Location = Trim(location, 400) });
                        }
                    }
                }
            }
            catch (Exception ex) { result.Errors.Add($"rule '{rule.Name}': {ex.Message}"); }
        }
        return result;
    }

    private static string KeyProduct(DetectionRule r) => Trim(string.IsNullOrWhiteSpace(r.Product) ? r.Name : r.Product!, 200)!;

    private static string? Trim(string? s, int max) => s is null ? null : s.Length > max ? s.Substring(0, max) : s;

    private static IEnumerable<(string Value, string Location)> FromFiles(DetectionRule rule, DetectionProfile? profile, IDetectionSource source)
    {
        var path = Expand(rule.Path, profile, source.Variables);
        if (path is null) yield break;
        foreach (var file in Glob(path).Take(MaxGlobFiles))
        {
            if (IsForbiddenPath(file)) continue;
            var text = ReadText(file, MaxFileBytes);
            if (text is null) continue;
            foreach (var v in Extract(rule, text)) yield return (v, file);
        }
    }

    private static IEnumerable<(string Value, string Location)> FromRegistry(DetectionRule rule, DetectionProfile? profile, IDetectionSource source)
    {
        var path = rule.Path.Trim().TrimEnd('\\');
        var slash = path.IndexOf('\\');
        var root = (slash < 0 ? path : path.Substring(0, slash)).ToUpperInvariant();
        var rest = slash < 0 ? "" : path.Substring(slash + 1);
        string full;
        if (root == "HKCU" || root == "HKEY_CURRENT_USER")
        {
            if (profile?.Hive is null) yield break;
            full = profile.Hive + (rest.Length > 0 ? "\\" + rest : "");
        }
        else full = "HKEY_LOCAL_MACHINE" + (rest.Length > 0 ? "\\" + rest : "");
        var count = 0;
        foreach (var key in source.RegistryKeys(full))
        {
            if (++count > MaxGlobFiles) yield break;
            if (IsForbiddenRegistry(key)) continue;
            foreach (var kv in source.RegistryValues(key))
            {
                if (!Like(kv.Key, rule.ValueName ?? "*")) continue;
                foreach (var v in Extract(rule, kv.Value, wholeValueWhenNoPattern: rule.ValueName != "*"))
                    yield return (v, key + "\\" + kv.Key);
            }
        }
    }

    /// <summary>Searches a folder and its subfolders for the pattern; values found in more files come first (at most 3 per profile).</summary>
    private static IEnumerable<(string Value, string Location)> FromSearch(DetectionRule rule, DetectionProfile? profile, IDetectionSource source, Stopwatch clock, TimeSpan limit)
    {
        var folder = Expand(rule.Path, profile, source.Variables);
        if (folder is null) return Enumerable.Empty<(string, string)>();
        var exts = new HashSet<string>((string.IsNullOrWhiteSpace(rule.Extensions) ? DefaultExtensions : rule.Extensions!)
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(e => "." + e.Trim().TrimStart('.').ToLowerInvariant()));
        var counts = new Dictionary<string, (int N, string Where)>(StringComparer.OrdinalIgnoreCase);
        var files = 0;
        foreach (var root in Glob(folder, directories: true))
        {
            foreach (var file in Walk(root, 0))
            {
                if (files++ >= MaxSearchFiles || clock.Elapsed > limit) break;
                if (!exts.Contains(System.IO.Path.GetExtension(file).ToLowerInvariant()) || IsForbiddenPath(file)) continue;
                var text = ReadText(file, MaxSearchFileBytes);
                if (text is null) continue;
                foreach (var v in Extract(rule, text))
                    counts[v] = counts.TryGetValue(v, out var c) ? (c.N + 1, c.Where) : (1, file);
            }
        }
        return counts.OrderByDescending(c => c.Value.N).ThenBy(c => c.Key, StringComparer.Ordinal).Take(3).Select(c => (c.Key, c.Value.Where));
    }

    private static IEnumerable<string> Walk(string dir, int depth)
    {
        string[] entries;
        try { entries = Directory.GetFiles(dir); } catch (Exception) { yield break; }
        foreach (var f in entries) yield return f;
        if (depth >= MaxSearchDepth) yield break;
        string[] subs;
        try { subs = Directory.GetDirectories(dir); } catch (Exception) { yield break; }
        foreach (var d in subs)
        {
            var name = System.IO.Path.GetFileName(d).ToLowerInvariant();
            if (SkippedFolders.Contains(name) || IsForbiddenPath(d + "/")) continue;
            try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch (Exception) { continue; }
            foreach (var f in Walk(d, depth + 1)) yield return f;
        }
    }

    /// <summary>Files (or folders) matching a path with * or ? in any part.</summary>
    public static IEnumerable<string> Glob(string path, bool directories = false)
    {
        var p = path.Replace('/', System.IO.Path.DirectorySeparatorChar).Replace('\\', System.IO.Path.DirectorySeparatorChar);
        if (p.IndexOfAny(new[] { '*', '?' }) < 0)
        {
            if (directories ? Directory.Exists(p) : File.Exists(p)) yield return p;
            yield break;
        }
        var sep = System.IO.Path.DirectorySeparatorChar;
        var parts = p.Split(sep);
        var start = new List<string> { parts[0].Length == 0 ? sep.ToString() : parts[0] + (parts[0].EndsWith(":", StringComparison.Ordinal) ? sep.ToString() : "") };
        var current = start;
        for (var i = 1; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0) continue;
            var last = i == parts.Length - 1;
            var next = new List<string>();
            foreach (var dir in current)
            {
                if (part.IndexOfAny(new[] { '*', '?' }) < 0)
                {
                    var c = System.IO.Path.Combine(dir, part);
                    if (last ? (directories ? Directory.Exists(c) : File.Exists(c)) : Directory.Exists(c)) next.Add(c);
                    continue;
                }
                try
                {
                    var found = last && !directories ? Directory.GetFiles(dir, part) : Directory.GetDirectories(dir, part);
                    next.AddRange(found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Take(MaxGlobFiles));
                }
                catch (Exception) { }
            }
            current = next;
            if (current.Count == 0) yield break;
        }
        foreach (var c in current) yield return c;
    }

    /// <summary>
    /// The text of a file for matching: bytes as Latin-1 (finds ASCII values also in binary files such as SQLite
    /// databases) and, when the file looks like UTF-16, its UTF-16 text as well.
    /// </summary>
    public static string? ReadText(string file, int maxBytes)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length == 0) return null;
            byte[] bytes;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var n = (int)Math.Min(info.Length, maxBytes);
                bytes = new byte[n];
                var read = 0;
                while (read < n) { var r = fs.Read(bytes, read, n - read); if (r <= 0) break; read += r; }
                if (read < n) Array.Resize(ref bytes, read);
            }
            var chars = new char[bytes.Length];
            var zeros = 0;
            for (var i = 0; i < bytes.Length; i++) { chars[i] = (char)bytes[i]; if (bytes[i] == 0) zeros++; }
            var text = new string(chars);
            if (zeros > bytes.Length / 4) text += "\n" + Encoding.Unicode.GetString(bytes, 0, bytes.Length & ~1);
            return text;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>Detection source for macOS and Linux: home folders, no registry.</summary>
public sealed class UnixDetectionSource : IDetectionSource
{
    private readonly bool _mac;
    public UnixDetectionSource(bool mac)
    {
        _mac = mac;
        Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROGRAMDATA"] = mac ? "/Library/Application Support" : "/etc",
            ["PROGRAMFILES"] = mac ? "/Applications" : "/opt",
        };
    }

    public string Os => _mac ? "macos" : "linux";
    public IDictionary<string, string> Variables { get; }

    public IEnumerable<DetectionProfile> Profiles()
    {
        var root = _mac ? "/Users" : "/home";
        var dirs = new List<string>();
        try { dirs.AddRange(Directory.GetDirectories(root)); } catch (Exception) { }
        if (!_mac && Directory.Exists("/root")) dirs.Add("/root");
        foreach (var d in dirs.OrderBy(x => x, StringComparer.Ordinal))
        {
            var user = System.IO.Path.GetFileName(d);
            if (user == "Shared" || user.StartsWith(".", StringComparison.Ordinal) || user == "Guest") continue;
            yield return For(user, d, _mac);
        }
    }

    public static DetectionProfile For(string user, string home, bool mac)
    {
        var p = new DetectionProfile { User = user, Home = home };
        p.Variables["USERPROFILE"] = home;
        p.Variables["HOME"] = home;
        p.Variables["APPDATA"] = mac ? home + "/Library/Application Support" : home + "/.config";
        p.Variables["LOCALAPPDATA"] = mac ? home + "/Library/Application Support" : home + "/.local/share";
        return p;
    }

    public IEnumerable<string> RegistryKeys(string path) => Enumerable.Empty<string>();
    public IEnumerable<KeyValuePair<string, string>> RegistryValues(string key) => Enumerable.Empty<KeyValuePair<string, string>>();
}
