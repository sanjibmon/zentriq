using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory;

/// <summary>
/// Read-only access to the device's own files, a local command and the loopback address (build 176). Implemented by
/// the Windows agent; agentless WinRM collection has none of it.
/// </summary>
public interface ILocalProbe
{
    /// <summary>Folder names directly under a folder (empty when it does not exist or cannot be read).</summary>
    IReadOnlyList<string> Directories(string path);
    /// <summary>The start of a text file, or null.</summary>
    string? ReadText(string path, int maxChars);
    /// <summary>GET http://127.0.0.1:port/path; the answer's start, or null when nothing answered.</summary>
    string? LoopbackGet(int port, string path, int timeoutMs, out int status);
    /// <summary>Runs a program (no shell) and returns its output, or null when it is missing, fails or times out.</summary>
    string? Run(string file, string arguments, int timeoutMs);
    /// <summary>Profile folders of the device's users (C:\Users\alice …).</summary>
    IReadOnlyList<string> UserProfiles();
    /// <summary>Program Files, Program Files (x86), ProgramData.</summary>
    IReadOnlyList<string> MachineFolders();
}

/// <summary>
/// The local AI runtime endpoints Zentriq may ask, read-only and on the loopback address only, when the port is
/// listening: version and model lists. No model file is ever read or downloaded.
/// </summary>
public static class AiLocalProbes
{
    public static readonly (int Port, string Path)[] Endpoints =
    {
        (11434, "/api/version"), (11434, "/api/tags"), (11434, "/api/ps"),   // Ollama
        (1234, "/v1/models"), (1234, "/api/v0/models"),                      // LM Studio
        (8080, "/v1/models"), (8080, "/readyz"), (8080, "/health"),          // LocalAI, llama.cpp server
        (8000, "/version"), (8000, "/v1/models"),                            // vLLM
        (5678, "/healthz"),                                                  // n8n
        (3000, "/api/v1/ping"),                                              // Flowise
        (7860, "/api/v1/version"), (7860, "/health"),                        // Langflow
    };

    /// <summary>The same probes as one shell command for Linux (curl or wget, 2 s each, 8 KB each, loopback only).</summary>
    public static string ShellCommand()
    {
        var calls = string.Join("; ", Endpoints.Select(e =>
            $"if echo \" $L \" | grep -q ' {e.Port} '; then printf '### {e.Port} {e.Path} '; " +
            $"if command -v curl >/dev/null 2>&1; then curl -s -m 2 -o /tmp/.zq-probe -w '%{{http_code}}\\n' 'http://127.0.0.1:{e.Port}{e.Path}' 2>/dev/null || echo 0; " +
            $"head -c 8192 /tmp/.zq-probe 2>/dev/null; rm -f /tmp/.zq-probe; " +
            $"elif command -v wget >/dev/null 2>&1; then echo 200; wget -q -T 2 -O - 'http://127.0.0.1:{e.Port}{e.Path}' 2>/dev/null | head -c 8192; else echo 0; fi; echo; fi"));
        return "L=$(ss -ltnH 2>/dev/null | awk '{n=split($4,a,\":\"); print a[n]}' | sort -u | tr '\\n' ' '); " +
               calls;
    }

    /// <summary>Parses the output of <see cref="ShellCommand"/>.</summary>
    public static List<LocalEndpoint> Parse(string output)
    {
        var list = new List<LocalEndpoint>();
        foreach (var block in (output ?? "").Split(new[] { "### " }, StringSplitOptions.RemoveEmptyEntries))
        {
            var nl = block.IndexOf('\n');
            if (nl < 0) continue;
            var head = block.Substring(0, nl).Trim().Split(' ');
            if (head.Length < 3 || !int.TryParse(head[0], out var port) || !int.TryParse(head[2], out var status)) continue;
            if (status == 0) continue;
            var body = block.Substring(nl + 1).TrimEnd('\n');
            list.Add(new LocalEndpoint { Port = port, Path = head[1], Status = status, Body = body.Length > 8192 ? body.Substring(0, 8192) : body });
        }
        return list;
    }
}

/// <summary>Python, Node.js and editor-extension packages, containers and local endpoints on a Windows device (agent).</summary>
public static class WindowsLocalScan
{
    public static void Scan(InventoryDocument doc, ILocalProbe local)
    {
        var pkgs = doc.Packages ??= new List<PackageItem>();
        var profiles = local.UserProfiles();
        var machine = local.MachineFolders();

        // Python: per-user and machine-wide interpreters, Anaconda / Miniconda and their environments, and the
        // environments of running Python processes (…\venv\Scripts\python.exe → …\venv\Lib\site-packages).
        var sitePackages = new List<(string Path, string? User)>();
        foreach (var prof in profiles)
        {
            var user = LastPart(prof);
            foreach (var py in local.Directories(prof + @"\AppData\Local\Programs\Python")) sitePackages.Add((prof + @"\AppData\Local\Programs\Python\" + py + @"\Lib\site-packages", user));
            foreach (var py in local.Directories(prof + @"\AppData\Roaming\Python")) sitePackages.Add((prof + @"\AppData\Roaming\Python\" + py + @"\site-packages", user));
            foreach (var conda in new[] { "anaconda3", "miniconda3", "miniforge3" })
            {
                sitePackages.Add((prof + "\\" + conda + @"\Lib\site-packages", user));
                foreach (var env in local.Directories(prof + "\\" + conda + @"\envs")) sitePackages.Add((prof + "\\" + conda + @"\envs\" + env + @"\Lib\site-packages", user));
            }
        }
        foreach (var root in machine)
        {
            foreach (var py in local.Directories(root).Where(d => d.StartsWith("Python", StringComparison.OrdinalIgnoreCase)))
                sitePackages.Add((root + "\\" + py + @"\Lib\site-packages", null));
            foreach (var conda in new[] { "anaconda3", "miniconda3", "miniforge3" })
            {
                sitePackages.Add((root + "\\" + conda + @"\Lib\site-packages", null));
                foreach (var env in local.Directories(root + "\\" + conda + @"\envs")) sitePackages.Add((root + "\\" + conda + @"\envs\" + env + @"\Lib\site-packages", null));
            }
        }
        foreach (var p in doc.Processes ?? new List<ProcessItem>())
        {
            if (p.Path is not { } exe || !Regex.IsMatch(exe, @"\\pythonw?(3(\.\d+)?)?\.exe$", RegexOptions.IgnoreCase)) continue;
            var dir = exe.Substring(0, exe.LastIndexOf('\\'));
            if (dir.EndsWith(@"\Scripts", StringComparison.OrdinalIgnoreCase)) dir = dir.Substring(0, dir.Length - 8);
            sitePackages.Add((dir + @"\Lib\site-packages", null));
        }
        foreach (var (path, user) in sitePackages.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
            foreach (var d in local.Directories(path))
                if (PackageNames.FromDistInfo(d) is { } pk && pkgs.Count < 8000)
                {
                    pk.Location = path; pk.User = user;
                    pkgs.Add(pk);
                }

        // Node.js: global packages (per user and machine-wide).
        var nodeRoots = profiles.Select(p => (Path: p + @"\AppData\Roaming\npm\node_modules", User: (string?)LastPart(p)))
            .Concat(machine.Select(m => (Path: m + @"\nodejs\node_modules", User: (string?)null)));
        foreach (var (path, user) in nodeRoots)
            foreach (var d in local.Directories(path))
            {
                var names = d.StartsWith("@", StringComparison.Ordinal) ? local.Directories(path + "\\" + d).Select(x => d + "/" + x) : new[] { d };
                foreach (var name in names)
                {
                    var json = local.ReadText(path + "\\" + name.Replace('/', '\\') + @"\package.json", 4000);
                    pkgs.Add(new PackageItem { Ecosystem = "npm", Name = name, Version = PackageNames.JsonVersion(json), Location = path, User = user });
                }
            }

        // VS Code, VS Code Insiders, Cursor and Windsurf extensions (GitHub Copilot, Continue, …).
        foreach (var prof in profiles)
            foreach (var editor in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf" })
            {
                var path = prof + "\\" + editor + @"\extensions";
                foreach (var d in local.Directories(path))
                    if (PackageNames.FromExtensionFolder(d) is { } pk)
                    {
                        pk.Location = path; pk.User = LastPart(prof);
                        pkgs.Add(pk);
                    }
            }

        // Docker Desktop / Podman containers.
        foreach (var engine in new[] { "docker", "podman" })
        {
            var outp = local.Run(engine, "ps -a --no-trunc --format \"{{.Names}}\t{{.Image}}\t{{.State}}\t{{.Ports}}\"", 15000);
            if (outp is null) continue;
            (doc.Containers ??= new List<ContainerItem>()).AddRange(ContainerLines(engine, outp));
        }

        // Local AI runtime endpoints (only ports that are listening).
        var listening = new HashSet<int>((doc.Listening ?? new List<ListeningPort>()).Select(l => l.Port));
        foreach (var (port, path) in AiLocalProbes.Endpoints)
        {
            if (!listening.Contains(port)) continue;
            var body = local.LoopbackGet(port, path, 2000, out var status);
            if (body is null && status == 0) continue;
            (doc.LocalEndpoints ??= new List<LocalEndpoint>()).Add(new LocalEndpoint { Port = port, Path = path, Status = status, Body = body is { Length: > 8192 } ? body.Substring(0, 8192) : body });
        }
        if (pkgs.Count == 0) doc.Packages = null;
    }

    public static IEnumerable<ContainerItem> ContainerLines(string engine, string output)
    {
        foreach (var line in output.Replace("\r", "").Split('\n'))
        {
            var p = line.Split('\t');
            if (p.Length < 3 || p[0].Trim().Length == 0) continue;
            yield return new ContainerItem { Engine = engine, Name = p[0].Trim(), Image = p[1].Trim(), State = p[2].Trim().ToLowerInvariant(), Ports = p.Length > 3 ? p[3].Trim() : null };
        }
    }

    private static string LastPart(string path) => path.TrimEnd('\\', '/').Split('\\', '/').Last();
}

/// <summary>Package names from folder names (wheel dist-info, egg-info, editor extensions) and package.json.</summary>
public static class PackageNames
{
    private static readonly Regex DistInfo = new(@"^(?<n>[A-Za-z0-9][A-Za-z0-9._]*?)-(?<v>\d[^-]*?)\.(dist|egg)-info$", RegexOptions.Compiled);
    private static readonly Regex Ext = new(@"^(?<n>[a-z0-9][a-z0-9-]*\.[a-z0-9][a-z0-9-]*?)-(?<v>\d+\.\d+[0-9A-Za-z.+-]*?)(-(win32|linux|darwin|alpine|web)-[a-z0-9]+)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex JsonVer = new("\"version\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);

    /// <summary>"langchain_core-0.3.21.dist-info" → pypi langchain-core 0.3.21 (PEP 503 normalized name).</summary>
    public static PackageItem? FromDistInfo(string folder)
    {
        var m = DistInfo.Match(folder);
        return m.Success ? new PackageItem { Ecosystem = "pypi", Name = NormalizePypi(m.Groups["n"].Value), Version = m.Groups["v"].Value } : null;
    }

    public static string NormalizePypi(string name) => Regex.Replace(name, @"[-_.]+", "-").ToLowerInvariant();

    /// <summary>"github.copilot-chat-0.23.2" → vscode github.copilot-chat 0.23.2.</summary>
    public static PackageItem? FromExtensionFolder(string folder)
    {
        var m = Ext.Match(folder);
        return m.Success ? new PackageItem { Ecosystem = "vscode", Name = m.Groups["n"].Value.ToLowerInvariant(), Version = m.Groups["v"].Value } : null;
    }

    public static string? JsonVersion(string? json)
    {
        if (json is null) return null;
        var m = JsonVer.Match(json);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>The owner of a home-folder path (/home/alice/… → alice, /root/… → root, C:\Users\bob\… → bob).</summary>
    public static string? UserOf(string path)
    {
        var m = Regex.Match(path ?? "", @"^(?:/home/([^/]+)|/(root)(?:/|$)|[A-Za-z]:\\Users\\([^\\]+))");
        return !m.Success ? null : m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? "root" : m.Groups[3].Value;
    }
}
