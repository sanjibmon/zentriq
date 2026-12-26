using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory.Ai;

/// <summary>Detection statuses, strongest last. A detection keeps every flag; <see cref="AiDetection.Status"/> is the strongest.</summary>
public static class AiStatus
{
    public const string Unknown = "unknown", Installed = "installed", ServiceRegistered = "service_registered", NetworkReachable = "network_reachable",
        Running = "running", ExecutionObserved = "execution_observed", Supporting = "supporting";

    public static readonly string[] Order = { Unknown, Installed, ServiceRegistered, NetworkReachable, Running, ExecutionObserved };
    public static int Rank(string s) => Array.IndexOf(Order, s);
}

public sealed class AiEvidence
{
    /// <summary>software | registry | package | process | path | service | container | listening | endpoint | network</summary>
    public string Type { get; set; } = "";
    /// <summary>What this evidence shows (an <see cref="AiStatus"/> value; "supporting" adds confidence only).</summary>
    public string Status { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>0–100.</summary>
    public int Confidence { get; set; }
}

public sealed class AiDetection
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Vendor { get; set; }
    public string Category { get; set; } = "";
    public string? Version { get; set; }
    public string? SignatureVersion { get; set; }
    public bool Installed { get; set; }
    public bool Running { get; set; }
    public bool ServiceRegistered { get; set; }
    public bool NetworkReachable { get; set; }
    public bool ExecutionObserved { get; set; }
    public int Confidence { get; set; }
    public List<string> Models { get; set; } = new();
    public List<string> Endpoints { get; set; } = new();
    public List<AiEvidence> Evidence { get; set; } = new();
    /// <summary>Process IDs this detection's process evidence refers to (not stored).</summary>
    public List<int> Pids { get; } = new();

    public string Status =>
        ExecutionObserved ? AiStatus.ExecutionObserved : Running ? AiStatus.Running : NetworkReachable ? AiStatus.NetworkReachable
        : ServiceRegistered ? AiStatus.ServiceRegistered : Installed ? AiStatus.Installed : AiStatus.Unknown;

    /// <summary>
    /// An AI agent instance: an agent runtime or orchestration platform that is running or executing, or an agent
    /// framework seen in use by a running application. Never a desktop assistant, an SDK, an installed-only package or
    /// an open port.
    /// </summary>
    public bool AgentInstance =>
        (Category is "agent_runtime" or "orchestration" && (Running || ExecutionObserved)) || (Category == "agent_framework" && ExecutionObserved);
}

/// <summary>
/// Matches an inventory document against the AI signature catalogue (build 176). Pure: the same document and catalogue
/// always give the same detections. Rules (Phase 5 §10): a package alone is "installed", never an active agent; an
/// open port alone identifies nothing; a desktop app alone is never an autonomous agent; host names are not used.
/// </summary>
public static class AiDetector
{
    private static readonly TimeSpan ReTimeout = TimeSpan.FromMilliseconds(100);

    private static readonly Dictionary<string, double> Weight = new()
    {
        ["software"] = 0.9, ["registry"] = 0.95, ["package"] = 0.85, ["appx"] = 0.92, ["vscode"] = 0.92, ["process"] = 0.8, ["path"] = 0.85,
        ["service"] = 0.85, ["container"] = 0.85, ["listening"] = 0.5, ["endpoint"] = 0.92, ["endpoint-generic"] = 0.6, ["network"] = 0.85, ["environment"] = 0.75,
    };

    public static List<AiDetection> Detect(InventoryDocument doc, AiCatalog catalog)
    {
        var os = doc.Os.Family ?? "";
        var result = new List<AiDetection>();
        foreach (var sig in catalog.Signatures)
        {
            if (sig.Os.Count > 0 && os.Length > 0 && !sig.Os.Contains(os)) continue;
            var d = Match(doc, sig);
            if (d is not null) result.Add(d);
        }
        FoldChildProcesses(doc, result);
        return result.OrderBy(x => x.Category).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// A runtime's own worker processes are part of it: Ollama runs its models in "llama-server" / "ollama runner"
    /// child processes. A detection whose only evidence is processes whose parent belongs to another detected product
    /// is folded into that product (as supporting evidence) instead of being reported as a second runtime.
    /// </summary>
    private static void FoldChildProcesses(InventoryDocument doc, List<AiDetection> result)
    {
        var parent = (doc.Processes ?? new List<ProcessItem>()).GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First().ParentPid);
        foreach (var child in result.ToList())
        {
            if (child.Pids.Count == 0 || child.Evidence.Any(e => e.Type is not ("process" or "path" or "listening"))) continue;
            var owner = result.FirstOrDefault(o => o != child && o.Pids.Count > 0 &&
                child.Pids.All(pid => parent.TryGetValue(pid, out var pp) && pp is { } ppid && o.Pids.Contains(ppid)));
            if (owner is null) continue;
            result.Remove(child);
            owner.Evidence.Add(new AiEvidence { Type = "process", Status = AiStatus.Supporting, Detail = $"Worker process(es) of {owner.Name}: {string.Join(", ", child.Pids.Select(p => (doc.Processes!.First(x => x.Pid == p).Name) + " (PID " + p + ")"))}", Confidence = 50 });
        }
    }

    private static AiDetection? Match(InventoryDocument doc, AiSignature sig)
    {
        var d = new AiDetection { Key = sig.Key, Name = sig.Name, Vendor = sig.Vendor, Category = sig.Category, SignatureVersion = sig.SignatureVersion };
        string? version = null;
        void Add(string type, string status, string detail, string weightKey)
        {
            if (d.Evidence.Any(e => e.Type == type && e.Detail == detail)) return;
            d.Evidence.Add(new AiEvidence { Type = type, Status = status, Detail = detail, Confidence = (int)Math.Round(Weight[weightKey] * sig.Scale * 100) });
            switch (status)
            {
                case AiStatus.Installed: d.Installed = true; break;
                case AiStatus.Running: d.Running = true; d.Installed = true; break;
                case AiStatus.ServiceRegistered: d.ServiceRegistered = true; d.Installed = true; break;
                case AiStatus.NetworkReachable: d.NetworkReachable = true; break;
                case AiStatus.ExecutionObserved: d.ExecutionObserved = true; break;
            }
        }

        // Installed programs and registry identifiers.
        foreach (var s in doc.Software)
        {
            var who = s.UserSid is null ? "" : " (installed for one user)";
            if (sig.Software.Any(r => Is(r.Name, s.Name) && (r.Publisher is null || Is(r.Publisher, s.Publisher ?? ""))))
            {
                Add("software", AiStatus.Installed, $"Installed program: {s.Name}{(s.Version is null ? "" : " " + s.Version)}{(s.Publisher is null ? "" : " · " + s.Publisher)} · {s.Source ?? "inventory"}{who}", "software");
                version ??= s.Version;
            }
            if (s.Key is { } key && sig.Registry.Any(r => Is(r, key)))
            {
                Add("registry", AiStatus.Installed, $"Uninstall key {key}{who}", "registry");
                version ??= s.Version;
            }
            if (s.InstallLocation is { } loc && sig.Paths.Any(p => Is(p, loc + "\\") || Is(p, loc + "/")))
                Add("path", AiStatus.Installed, $"Install folder {loc}", "path");
        }

        // Packages: Python, Node.js, Store apps, editor extensions.
        foreach (var p in doc.Packages ?? new List<PackageItem>())
        {
            var hit = sig.Packages.Any(r => r.Ecosystem == p.Ecosystem && (p.Ecosystem == "pypi" ? PackageNames.NormalizePypi(r.Name) == p.Name : string.Equals(r.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
                      || (p.Ecosystem == "appx" && sig.Registry.Any(r => Is(r, p.Name)));
            if (!hit) continue;
            var label = p.Ecosystem switch { "pypi" => "Python package", "npm" => "Node.js package", "appx" => "Store app", "vscode" => "Editor extension", _ => "Package" };
            Add("package", AiStatus.Installed, $"{label} {p.Name}{(p.Version is null ? "" : " " + p.Version)}{(p.Location is null ? "" : " in " + p.Location)}{(p.User is null ? "" : " (user " + p.User + ")")}",
                p.Ecosystem is "appx" or "vscode" ? p.Ecosystem : "package");
            version ??= p.Version;

            // A running process from the environment that contains the framework: the framework is in use.
            // Only a dedicated environment (virtualenv, conda env, application folder) counts: a running system
            // interpreter (/usr/bin/python3, C:\Program Files\Python312) says nothing about this package being used.
            if (p.Ecosystem == "pypi" && p.Location is { } site && EnvRoot(site) is { } env && !SharedInterpreter(env))
                foreach (var proc in doc.Processes ?? new List<ProcessItem>())
                {
                    var loaded = proc.Environments?.Any(e => string.Equals(e.TrimEnd('/', '\\'), site.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase)) == true;
                    var launched = new[] { proc.Path, proc.Argv0 }.Any(x => x is not null && x.StartsWith(env, StringComparison.OrdinalIgnoreCase) && IsInterpreter(x));
                    if (!loaded && !launched) continue;
                    Add("environment", sig.Category is "agent_framework" or "ai_sdk" ? AiStatus.ExecutionObserved : AiStatus.Running,
                        loaded ? $"Process {proc.Name} (PID {proc.Pid}) has loaded code from {site}, which contains {p.Name} {p.Version}"
                               : $"Process {proc.Name} (PID {proc.Pid}) runs from {env}, which contains {p.Name} {p.Version}", "environment");
                }
        }

        // Processes: executable names and paths.
        var pids = new HashSet<int>();
        foreach (var proc in doc.Processes ?? new List<ProcessItem>())
        {
            var file = FileName(proc.Path) ?? proc.Name;
            var byName = sig.Executables.Any(x => string.Equals(x, file, StringComparison.OrdinalIgnoreCase) || string.Equals(x, proc.Name, StringComparison.OrdinalIgnoreCase));
            var byPath = proc.Path is { } path && sig.Paths.Any(r => Is(r, path));
            if (!byName && !byPath) continue;
            pids.Add(proc.Pid);
            d.Pids.Add(proc.Pid);
            Add(byPath ? "path" : "process", AiStatus.Running, $"Running process {proc.Name} (PID {proc.Pid}{(proc.User is null ? "" : ", user " + proc.User)}){(proc.Path is null ? "" : " · " + proc.Path)}", byPath ? "path" : "process");
        }

        // Services (Windows services, systemd units).
        foreach (var s in doc.Services)
        {
            if (!sig.Services.Any(x => string.Equals(x, s.Name, StringComparison.OrdinalIgnoreCase))) continue;
            Add("service", AiStatus.ServiceRegistered, $"Service {s.Name}{(s.StartMode is null ? "" : " · " + s.StartMode)}{(s.State is null ? "" : " · " + s.State)}", "service");
            if (s.State is { } st && Regex.IsMatch(st, "^(running|active)$", RegexOptions.IgnoreCase))
            {
                Add("service", AiStatus.Running, $"Service {s.Name} is running", "service");
                if (s.Pid is { } pid) pids.Add(pid);
            }
        }

        // Containers.
        foreach (var c in doc.Containers ?? new List<ContainerItem>())
        {
            var repo = ImageRepository(c.Image);
            if (!sig.Containers.Any(x => string.Equals(ImageRepository(x), repo, StringComparison.OrdinalIgnoreCase))) continue;
            var running = c.State is "running" or "restarting";
            Add("container", running ? AiStatus.Running : AiStatus.Installed, $"{c.Engine} container {c.Name} ({c.Image}) {c.State}{(string.IsNullOrEmpty(c.Ports) ? "" : " · " + c.Ports)}", "container");
            if (running && ImageTag(c.Image) is { } tag && tag != "latest") version ??= tag;
        }

        // Local endpoints (read-only GETs on the loopback address). A generic answer only counts with other evidence.
        foreach (var ep in sig.Endpoints)
            foreach (var le in doc.LocalEndpoints ?? new List<LocalEndpoint>())
            {
                if (le.Path != ep.Path || (ep.Port is { } port && port != le.Port) || le.Status is < 200 or >= 300 || le.Body is null) continue;
                if (!Is(ep.Contains, le.Body)) continue;
                if (ep.RequiresOther && d.Evidence.All(e => e.Status == AiStatus.Supporting)) continue;
                var url = $"http://127.0.0.1:{le.Port}{le.Path}";
                Add("endpoint", AiStatus.NetworkReachable, $"GET {url} answered {le.Status}: {Short(le.Body)}", ep.RequiresOther ? "endpoint-generic" : "endpoint");
                if (!d.Endpoints.Contains($"127.0.0.1:{le.Port}")) d.Endpoints.Add($"127.0.0.1:{le.Port}");
                if (ep.VersionPattern is not null && Group(ep.VersionPattern, le.Body) is { } v) version = v;
                var models = ep.Models is null ? new List<string>() : Models(le.Body, ep.Models);
                foreach (var m in models) if (!d.Models.Contains(m) && d.Models.Count < 100) d.Models.Add(m);
                if (ep.LoadedPattern is not null && Is(ep.LoadedPattern, le.Body))
                    Add("endpoint", AiStatus.ExecutionObserved, $"{url} reports {(models.Count > 0 ? "loaded / served model(s): " + string.Join(", ", models.Take(5)) : "a loaded model")}", "endpoint");
            }

        // No identifying evidence: nothing is reported (ports below never identify anything on their own).
        if (d.Evidence.Count == 0) return null;

        // Listening ports: of the matched processes (evidence that the runtime serves), or the signature's default
        // port when it is open and the software is already identified (supporting only).
        foreach (var l in doc.Listening ?? new List<ListeningPort>())
        {
            if (l.Pid is { } pid && pids.Contains(pid))
            {
                Add("listening", AiStatus.Running, $"Listening on {l.Address}:{l.Port} ({l.Process ?? "process"}, PID {pid})", "listening");
                var ep = $"{(l.Address is null or "0.0.0.0" or "::" or "*" ? "*" : l.Address)}:{l.Port}";
                if (!d.Endpoints.Contains(ep)) d.Endpoints.Add(ep);
            }
            else if (sig.Ports.Contains(l.Port))
                Add("listening", AiStatus.Supporting, $"Port {l.Port} is listening ({l.Process ?? "owner not visible"}) — the default port, supporting only", "listening");
        }

        d.Version = version is null ? null : sig.VersionPattern is not null && Group(sig.VersionPattern, version) is { } vv ? vv : version;
        // Confidence: the strongest evidence, plus a little for each further independent kind of evidence.
        var best = d.Evidence.Max(e => e.Confidence);
        var kinds = d.Evidence.Where(e => e.Status != AiStatus.Supporting).Select(e => e.Type).Distinct().Count();
        d.Confidence = Math.Min(99, best + Math.Max(0, kinds - 1) * 4 + (d.Evidence.Any(e => e.Status == AiStatus.Supporting) ? 2 : 0));
        return d;
    }

    /// <summary>Names of installed programs that an AI signature identifies (their software category is "ai").</summary>
    public static HashSet<string> SoftwareNames(InventoryDocument doc, AiCatalog catalog)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in doc.Software)
            foreach (var sig in catalog.Signatures)
                if (sig.Software.Any(r => Is(r.Name, s.Name) && (r.Publisher is null || Is(r.Publisher, s.Publisher ?? ""))) || (s.Key is { } k && sig.Registry.Any(r => Is(r, k))))
                { names.Add(s.Name); break; }
        return names;
    }

    /// <summary>A network fingerprint (server-side discovery probe) for <paramref name="sig"/>, or null.</summary>
    public static AiDetection? FromNetwork(AiSignature sig, string host, int port, string path, int status, string body)
    {
        foreach (var ep in sig.Endpoints.Where(e => e.Network && e.Path == path && (e.Port is null || e.Port == port)))
        {
            if (status is < 200 or >= 300 || !Is(ep.Contains, body)) continue;
            var d = new AiDetection { Key = sig.Key, Name = sig.Name, Vendor = sig.Vendor, Category = sig.Category, SignatureVersion = sig.SignatureVersion, NetworkReachable = true };
            d.Endpoints.Add($"{host}:{port}");
            d.Evidence.Add(new AiEvidence { Type = "network", Status = AiStatus.NetworkReachable, Detail = $"GET http://{host}:{port}{path} answered {status}: {Short(body)}", Confidence = (int)Math.Round(Weight["network"] * sig.Scale * 100) });
            if (ep.VersionPattern is not null) d.Version = Group(ep.VersionPattern, body);
            d.Confidence = d.Evidence[0].Confidence;
            return d;
        }
        return null;
    }

    /// <summary>The (port, path) pairs the server may probe over the network.</summary>
    public static List<(int Port, string Path)> NetworkProbes(AiCatalog catalog, IEnumerable<int> openPorts)
    {
        var open = new HashSet<int>(openPorts);
        var list = new List<(int, string)>();
        foreach (var ep in catalog.Signatures.SelectMany(s => s.Endpoints).Where(e => e.Network))
            foreach (var port in ep.Port is { } p ? new[] { p } : new[] { 80, 443, 3000, 8080 })
                if (open.Contains(port) && !list.Contains((port, ep.Path))) list.Add((port, ep.Path));
        return list;
    }

    private static bool Is(string pattern, string text)
    {
        try { return Regex.IsMatch(text ?? "", pattern, RegexOptions.IgnoreCase, ReTimeout); }
        catch (RegexMatchTimeoutException) { return false; }
        catch (ArgumentException) { return false; }
    }

    private static string? Group(string pattern, string text)
    {
        try
        {
            var m = Regex.Match(text ?? "", pattern, RegexOptions.IgnoreCase, ReTimeout);
            return m.Success ? (m.Groups.Count > 1 ? m.Groups[1].Value : m.Value).Trim() : null;
        }
        catch (Exception) { return null; }
    }

    private static List<string> Models(string body, string path)
    {
        var list = new List<string>();
        var parts = path.Split(new[] { "[]." }, StringSplitOptions.None);
        try
        {
            using var j = JsonDocument.Parse(body);
            if (j.RootElement.ValueKind == JsonValueKind.Object && j.RootElement.TryGetProperty(parts[0], out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var m in arr.EnumerateArray())
                    if (m.ValueKind == JsonValueKind.Object && m.TryGetProperty(parts[1], out var n) && n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 } s)
                        list.Add(s.Length > 120 ? s.Substring(0, 120) : s);
        }
        catch (JsonException) { }
        return list;
    }

    /// <summary>The environment root of a site-packages folder: /opt/app/.venv/lib/python3.11/site-packages → /opt/app/.venv.</summary>
    public static string? EnvRoot(string sitePackages)
    {
        var m = Regex.Match(sitePackages, @"^(.*?)[/\\](lib|Lib)([/\\]python[0-9.]+)?[/\\](site|dist)-packages$");
        return m.Success && m.Groups[1].Value.Length > 1 ? m.Groups[1].Value : null;
    }

    /// <summary>A machine-wide or base interpreter rather than an application's own environment.</summary>
    public static bool SharedInterpreter(string env) =>
        Regex.IsMatch(env, @"^(/usr|/usr/local|/opt/homebrew|/Library/Frameworks/Python\.framework.*)$") ||
        Regex.IsMatch(env, @"[/\\](Python\d*|anaconda3|miniconda3|miniforge3)$", RegexOptions.IgnoreCase);

    private static bool IsInterpreter(string exe) => Regex.IsMatch(FileName(exe) ?? "", @"^(python|pythonw)(\d+(\.\d+)?)?(\.exe)?$", RegexOptions.IgnoreCase);

    private static string? FileName(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var i = Math.Max(path!.LastIndexOf('/'), path.LastIndexOf('\\'));
        return i >= 0 ? path.Substring(i + 1) : path;
    }

    /// <summary>"docker.io/ollama/ollama:0.5.7" → "ollama/ollama"; "ghcr.io/open-webui/open-webui:main" → "ghcr.io/open-webui/open-webui".</summary>
    public static string ImageRepository(string image)
    {
        var s = (image ?? "").Trim().ToLowerInvariant();
        var at = s.IndexOf('@');
        if (at >= 0) s = s.Substring(0, at);
        var slash = s.LastIndexOf('/');
        var colon = s.LastIndexOf(':');
        if (colon > slash) s = s.Substring(0, colon);
        if (s.StartsWith("docker.io/", StringComparison.Ordinal)) s = s.Substring(10);
        if (s.StartsWith("library/", StringComparison.Ordinal)) s = s.Substring(8);
        return s;
    }

    private static string? ImageTag(string image)
    {
        var s = image ?? "";
        var slash = s.LastIndexOf('/');
        var colon = s.LastIndexOf(':');
        return colon > slash ? s.Substring(colon + 1) : null;
    }

    private static string Short(string s)
    {
        var t = Regex.Replace(s ?? "", @"\s+", " ").Trim();
        return t.Length > 160 ? t.Substring(0, 160) + "…" : t;
    }
}
