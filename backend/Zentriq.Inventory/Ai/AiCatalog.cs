using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory.Ai;

/// <summary>
/// One AI software signature (build 176). Signatures are data: the built-in catalogue (AiSignatures.json, embedded)
/// plus custom ones stored in the database. The engine (<see cref="AiDetector"/>) never changes when one is added.
/// </summary>
public sealed class AiSignature
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("vendor")] public string? Vendor { get; set; }
    /// <summary>desktop_assistant | coding_assistant | local_llm_runtime | agent_framework | agent_runtime | orchestration | ai_sdk</summary>
    [JsonPropertyName("category")] public string Category { get; set; } = "";
    /// <summary>windows | linux | macos</summary>
    [JsonPropertyName("os")] public List<string> Os { get; set; } = new();
    [JsonPropertyName("description")] public string? Description { get; set; }
    /// <summary>high | medium | low: how specific the signature is (scales every evidence's confidence).</summary>
    [JsonPropertyName("confidence")] public string Confidence { get; set; } = "high";
    [JsonPropertyName("signatureVersion")] public string? SignatureVersion { get; set; }
    /// <summary>Installed programs (Windows uninstall entries, dpkg / rpm packages): name and optional publisher, regular expressions.</summary>
    [JsonPropertyName("software")] public List<AiSoftwareRule> Software { get; set; } = new();
    /// <summary>Registry identifiers: Windows uninstall key names or Store package names (regular expressions).</summary>
    [JsonPropertyName("registry")] public List<string> Registry { get; set; } = new();
    /// <summary>Package identifiers: ecosystem (pypi, npm, appx, vscode) and exact name.</summary>
    [JsonPropertyName("packages")] public List<AiPackageRule> Packages { get; set; } = new();
    /// <summary>Executable identifiers: process file names (case-insensitive, exact).</summary>
    [JsonPropertyName("executables")] public List<string> Executables { get; set; } = new();
    /// <summary>File metadata indicators: regular expressions on executable paths and install folders.</summary>
    [JsonPropertyName("paths")] public List<string> Paths { get; set; } = new();
    /// <summary>Service identifiers: Windows service or systemd unit names (case-insensitive, exact).</summary>
    [JsonPropertyName("services")] public List<string> Services { get; set; } = new();
    /// <summary>Container image names (registry/repository, without tag).</summary>
    [JsonPropertyName("containers")] public List<string> Containers { get; set; } = new();
    /// <summary>Default listening ports — supporting evidence only, never a detection by themselves.</summary>
    [JsonPropertyName("ports")] public List<int> Ports { get; set; } = new();
    /// <summary>Network service indicators: HTTP endpoints and the answer that identifies the service.</summary>
    [JsonPropertyName("endpoints")] public List<AiEndpointRule> Endpoints { get; set; } = new();
    /// <summary>Version detection pattern applied to the matched version text (first group).</summary>
    [JsonPropertyName("versionPattern")] public string? VersionPattern { get; set; }

    [JsonIgnore] public bool Builtin { get; set; }

    public double Scale => Confidence switch { "medium" => 0.9, "low" => 0.75, _ => 1.0 };
}

public sealed class AiSoftwareRule
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("publisher")] public string? Publisher { get; set; }
}

public sealed class AiPackageRule
{
    [JsonPropertyName("ecosystem")] public string Ecosystem { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

public sealed class AiEndpointRule
{
    /// <summary>Port (null: any port the service answers on, e.g. 80 / 443 behind a proxy).</summary>
    [JsonPropertyName("port")] public int? Port { get; set; }
    [JsonPropertyName("path")] public string Path { get; set; } = "/";
    /// <summary>Regular expression the answer must match.</summary>
    [JsonPropertyName("contains")] public string Contains { get; set; } = "";
    [JsonPropertyName("versionPattern")] public string? VersionPattern { get; set; }
    /// <summary>Where the model names are in a JSON answer: "models[].name", "data[].id".</summary>
    [JsonPropertyName("models")] public string? Models { get; set; }
    /// <summary>When the answer matches this, a model is loaded or being served: execution observed.</summary>
    [JsonPropertyName("loadedPattern")] public string? LoadedPattern { get; set; }
    /// <summary>The server may probe this endpoint over the network during discovery (identification only, no model lists).</summary>
    [JsonPropertyName("network")] public bool Network { get; set; }
    /// <summary>The answer is generic (OpenAI-compatible, health check): it confirms the service only together with other evidence.</summary>
    [JsonPropertyName("requiresOther")] public bool RequiresOther { get; set; }
}

public sealed class AiCatalog
{
    public static readonly string[] Categories = { "desktop_assistant", "coding_assistant", "local_llm_runtime", "agent_framework", "agent_runtime", "orchestration", "ai_sdk" };
    public static readonly string[] Ecosystems = { "pypi", "npm", "appx", "vscode" };

    [JsonPropertyName("catalogVersion")] public string CatalogVersion { get; set; } = "";
    [JsonPropertyName("schema")] public int Schema { get; set; } = 1;
    [JsonPropertyName("signatures")] public List<AiSignature> Signatures { get; set; } = new();

    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static AiCatalog? _builtin;

    /// <summary>The built-in catalogue shipped with this version.</summary>
    public static AiCatalog Builtin
    {
        get
        {
            if (_builtin is not null) return _builtin;
            using var s = typeof(AiCatalog).Assembly.GetManifestResourceStream("Zentriq.Inventory.Ai.AiSignatures.json")
                          ?? throw new InvalidOperationException("Built-in AI signature catalogue missing.");
            using var r = new StreamReader(s);
            var c = JsonSerializer.Deserialize<AiCatalog>(r.ReadToEnd(), Json) ?? throw new InvalidOperationException("Built-in AI signature catalogue unreadable.");
            foreach (var sig in c.Signatures) sig.Builtin = true;
            return _builtin = c;
        }
    }

    /// <summary>Built-in signatures (without the disabled ones) plus custom signatures; a custom one replaces a built-in one with the same key.</summary>
    public static AiCatalog Combine(AiCatalog builtin, IEnumerable<AiSignature> custom, IEnumerable<string> disabled)
    {
        var off = new HashSet<string>(disabled, StringComparer.OrdinalIgnoreCase);
        var list = custom.ToList();
        var keys = new HashSet<string>(list.Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
        var all = builtin.Signatures.Where(b => !keys.Contains(b.Key)).Concat(list).Where(s => !off.Contains(s.Key)).ToList();
        return new AiCatalog { CatalogVersion = builtin.CatalogVersion + (list.Count > 0 ? $"+{list.Count} custom" : ""), Schema = builtin.Schema, Signatures = all };
    }

    public static AiSignature Parse(string json) => JsonSerializer.Deserialize<AiSignature>(json, Json) ?? throw new FormatException("Empty signature.");

    /// <summary>Errors that make a signature unusable (empty when it is valid).</summary>
    public static List<string> Validate(AiSignature s)
    {
        var e = new List<string>();
        if (!Regex.IsMatch(s.Key ?? "", "^[a-z0-9][a-z0-9-]{1,63}$")) e.Add("key: 2–64 lower-case letters, digits and hyphens.");
        if (string.IsNullOrWhiteSpace(s.Name) || s.Name.Length > 120) e.Add("name: required, at most 120 characters.");
        if (!Categories.Contains(s.Category)) e.Add("category: one of " + string.Join(", ", Categories) + ".");
        if (s.Os.Count == 0 || s.Os.Any(o => o is not ("windows" or "linux" or "macos"))) e.Add("os: windows, linux and/or macos.");
        if (s.Confidence is not ("high" or "medium" or "low")) e.Add("confidence: high, medium or low.");
        var identifiers = s.Software.Count + s.Registry.Count + s.Packages.Count + s.Executables.Count + s.Paths.Count + s.Services.Count + s.Containers.Count + s.Endpoints.Count;
        if (identifiers == 0) e.Add("at least one identifier (software, registry, packages, executables, paths, services, containers or endpoints) is needed; ports alone never identify software.");
        if (identifiers > 200) e.Add("at most 200 identifiers.");
        foreach (var r in s.Software) { Re(e, "software.name", r.Name); if (r.Publisher is not null) Re(e, "software.publisher", r.Publisher); }
        foreach (var r in s.Registry) Re(e, "registry", r);
        foreach (var r in s.Paths) Re(e, "paths", r);
        foreach (var p in s.Packages)
        {
            if (!Ecosystems.Contains(p.Ecosystem)) e.Add($"packages: ecosystem '{p.Ecosystem}' is not one of {string.Join(", ", Ecosystems)}.");
            if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 214) e.Add("packages: a name is required.");
        }
        foreach (var x in s.Executables.Concat(s.Services).Concat(s.Containers))
            if (string.IsNullOrWhiteSpace(x) || x.Length > 200) e.Add("executables / services / containers: names of 1–200 characters.");
        foreach (var p in s.Ports) if (p is < 1 or > 65535) e.Add($"ports: {p} is not a TCP port.");
        foreach (var ep in s.Endpoints)
        {
            if (ep.Port is { } port && port is < 1 or > 65535) e.Add($"endpoints: {ep.Port} is not a TCP port.");
            if (!(ep.Path ?? "").StartsWith("/", StringComparison.Ordinal) || ep.Path!.Length > 200 || ep.Path.Contains("..")) e.Add("endpoints: path must start with / (no ..).");
            if (string.IsNullOrWhiteSpace(ep.Contains)) e.Add("endpoints: 'contains' (what identifies the answer) is required.");
            else Re(e, "endpoints.contains", ep.Contains);
            if (ep.VersionPattern is not null) Re(e, "endpoints.versionPattern", ep.VersionPattern);
            if (ep.LoadedPattern is not null) Re(e, "endpoints.loadedPattern", ep.LoadedPattern);
            if (ep.Models is not null && !Regex.IsMatch(ep.Models, @"^[A-Za-z_][A-Za-z0-9_]*\[\]\.[A-Za-z_][A-Za-z0-9_]*$")) e.Add("endpoints.models: like models[].name or data[].id.");
        }
        if (s.VersionPattern is not null) Re(e, "versionPattern", s.VersionPattern);
        return e;
    }

    private static void Re(List<string> e, string field, string pattern)
    {
        if (string.IsNullOrEmpty(pattern) || pattern.Length > 500) { e.Add($"{field}: a pattern of 1–500 characters."); return; }
        try { _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
        catch (ArgumentException ex) { e.Add($"{field}: not a valid regular expression ({ex.Message})."); }
    }
}
