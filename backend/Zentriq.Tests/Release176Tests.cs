using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Inventory;
using Zentriq.Inventory.Ai;
using Zentriq.Worker.Agentless;

namespace Zentriq.Tests;

/// <summary>
/// Build 176 (Phase 5): software intelligence and AI tool discovery. Signature catalogue, detection rules and the
/// seven acceptance situations (installed / running app, installed / running runtime, installed framework, framework
/// used by a running application, service reachable on the network), the rules that must never fire (a library alone,
/// an open port alone, a desktop app as an agent, a host name), collectors and storage.
/// </summary>
public sealed class Release176Tests
{
    internal static AiCatalog C => AiCatalog.Builtin;

    internal static InventoryDocument Win() => new() { Os = { Family = "windows", Name = "Windows 11 Pro" }, Device = { Hostname = "WS-AI-01" } };
    internal static InventoryDocument Lin() => new() { Os = { Family = "linux", Name = "Ubuntu 24.04" }, Device = { Hostname = "gpu-01" } };
    private static AiDetection? Find(InventoryDocument d, string key) => AiDetector.Detect(d, C).SingleOrDefault(x => x.Key == key);

    [Fact]
    public void Catalogue_is_valid_and_covers_the_phase_5_products()
    {
        Assert.True(C.Signatures.Count >= 50, $"{C.Signatures.Count} signatures");
        Assert.Matches(@"^\d{4}\.\d{2}\.\d+$", C.CatalogVersion);
        Assert.Equal(C.Signatures.Count, C.Signatures.Select(s => s.Key).Distinct().Count());
        foreach (var s in C.Signatures)
        {
            var errors = AiCatalog.Validate(s);
            Assert.True(errors.Count == 0, s.Key + ": " + string.Join(" ", errors));
            Assert.False(string.IsNullOrEmpty(s.SignatureVersion), s.Key);
        }
        foreach (var key in new[] { "chatgpt-desktop", "claude-desktop", "microsoft-copilot", "gemini-desktop", "cursor", "windsurf", "github-copilot", "continue",
                     "ollama", "lm-studio", "localai", "vllm", "llama-cpp", "langchain", "langgraph", "crewai", "autogen", "semantic-kernel",
                     "n8n", "flowise", "dify", "langflow" })
            Assert.Contains(C.Signatures, s => s.Key == key);
        foreach (var cat in AiCatalog.Categories) Assert.Contains(C.Signatures, s => s.Category == cat);
    }

    // ---- the seven acceptance situations ------------------------------------------------------------------------

    [Fact]
    public void A1_installed_but_not_running_ai_application()
    {
        var d = Win();
        d.Software.Add(new SoftwareItem { Name = "Claude", Version = "0.10.14", Publisher = "Anthropic, PBC", Source = "registry", Key = "AnthropicClaude", UserSid = "S-1-5-21-1-2-3-1001" });
        var c = Find(d, "claude-desktop")!;
        Assert.Equal((true, false, false, AiStatus.Installed, "0.10.14"), (c.Installed, c.Running, c.AgentInstance, c.Status, c.Version));
        Assert.Contains(c.Evidence, e => e.Type == "registry" && e.Detail.Contains("one user"));
        Assert.True(c.Confidence >= 90);
    }

    [Fact]
    public void A2_running_ai_application_is_running_but_never_an_agent()
    {
        var d = Win();
        d.Software.Add(new SoftwareItem { Name = "Claude", Version = "0.10.14", Publisher = "Anthropic, PBC", Key = "AnthropicClaude" });
        d.Processes = [new ProcessItem { Name = "claude.exe", Pid = 4410, Path = @"C:\Users\asha\AppData\Local\AnthropicClaude\app-0.10.14\claude.exe" }];
        d.Packages = [new PackageItem { Ecosystem = "appx", Name = "OpenAI.ChatGPT-Desktop", Version = "1.2025.112.0", User = "S-1-5-21-1" }];
        d.Processes.Add(new ProcessItem { Name = "ChatGPT.exe", Pid = 5120, Path = @"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2025.112.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe" });
        var claude = Find(d, "claude-desktop")!;
        Assert.Equal((true, AiStatus.Running, false), (claude.Running, claude.Status, claude.AgentInstance));
        var gpt = Find(d, "chatgpt-desktop")!;
        Assert.Equal((true, true, false, "1.2025.112.0"), (gpt.Installed, gpt.Running, gpt.AgentInstance, gpt.Version));
        // Claude Code (a CLI agent) is not Claude Desktop, and the reverse.
        Assert.Null(Find(d, "claude-code"));
    }

    [Fact]
    public void A3_installed_local_llm_runtime_not_running()
    {
        var d = Lin();
        d.Services.Add(new ServiceItem { Name = "ollama", State = "dead", StartMode = "disabled" });
        d.Packages = [new PackageItem { Ecosystem = "pypi", Name = "vllm", Version = "0.6.4", Location = "/srv/llm/.venv/lib/python3.11/site-packages" }];
        var o = Find(d, "ollama")!;
        Assert.Equal((true, true, false, false, AiStatus.ServiceRegistered), (o.Installed, o.ServiceRegistered, o.Running, o.ExecutionObserved, o.Status));
        var v = Find(d, "vllm")!;
        Assert.Equal((true, false, AiStatus.Installed), (v.Installed, v.Running, v.Status));
    }

    [Fact]
    public void A4_running_local_llm_runtime_with_version_endpoint_and_loaded_model()
    {
        var d = Lin();
        d.Services.Add(new ServiceItem { Name = "ollama", State = "running", StartMode = "enabled", Pid = 812 });
        d.Processes = [new ProcessItem { Name = "ollama", Pid = 812, Path = "/usr/local/bin/ollama", User = "ollama" }];
        d.Listening = [new ListeningPort { Port = 11434, Address = "127.0.0.1", Pid = 812, Process = "ollama" }];
        d.LocalEndpoints =
        [
            new LocalEndpoint { Port = 11434, Path = "/api/version", Status = 200, Body = "{\"version\":\"0.5.7\"}" },
            new LocalEndpoint { Port = 11434, Path = "/api/tags", Status = 200, Body = "{\"models\":[{\"name\":\"llama3.2:3b\",\"size\":2019393189},{\"name\":\"all-minilm:latest\"}]}" },
            new LocalEndpoint { Port = 11434, Path = "/api/ps", Status = 200, Body = "{\"models\":[{\"name\":\"llama3.2:3b\",\"size_vram\":0}]}" },
        ];
        var o = Find(d, "ollama")!;
        Assert.Equal((true, true, true, true, AiStatus.ExecutionObserved, "0.5.7"), (o.Running, o.ServiceRegistered, o.NetworkReachable, o.ExecutionObserved, o.Status, o.Version));
        Assert.Equal(new[] { "llama3.2:3b", "all-minilm:latest" }, o.Models);
        Assert.Contains("127.0.0.1:11434", o.Endpoints);
        Assert.Contains(o.Evidence, e => e.Type == "listening" && e.Detail.Contains("PID 812"));
        Assert.False(o.AgentInstance);   // a model runtime serving models is not an agent
        Assert.True(o.Confidence >= 95);
    }

    [Fact]
    public void A5_installed_agent_framework_is_installed_only()
    {
        var d = Lin();
        d.Packages =
        [
            new PackageItem { Ecosystem = "pypi", Name = "langchain-core", Version = "0.3.21", Location = "/opt/agents/.venv/lib/python3.11/site-packages" },
            new PackageItem { Ecosystem = "pypi", Name = "crewai", Version = "0.86.0", Location = "/home/dev/proj/.venv/lib/python3.12/site-packages", User = "dev" },
            new PackageItem { Ecosystem = "npm", Name = "@langchain/langgraph", Version = "0.2.30", Location = "/srv/bot/node_modules" },
        ];
        foreach (var key in new[] { "langchain", "crewai", "langgraph" })
        {
            var f = Find(d, key)!;
            Assert.Equal((true, false, false, false, AiStatus.Installed), (f.Installed, f.Running, f.ExecutionObserved, f.AgentInstance, f.Status));
        }
    }

    [Fact]
    public void A6_framework_used_by_an_executing_application_is_execution_observed()
    {
        var d = Lin();
        d.Packages = [new PackageItem { Ecosystem = "pypi", Name = "langchain-core", Version = "0.3.21", Location = "/opt/agents/.venv/lib/python3.11/site-packages" }];
        d.Processes = [new ProcessItem { Name = "python3", Pid = 2201, Path = "/opt/agents/.venv/bin/python3.11", User = "svc-agent" }];
        var f = Find(d, "langchain")!;
        Assert.Equal((true, true, true, AiStatus.ExecutionObserved), (f.Installed, f.ExecutionObserved, f.AgentInstance, f.Status));
        Assert.Contains(f.Evidence, e => e.Type == "environment" && e.Detail.Contains("PID 2201") && e.Detail.Contains("/opt/agents/.venv"));
        // The same process on Windows (venv\Scripts\python.exe).
        var w = Win();
        w.Packages = [new PackageItem { Ecosystem = "pypi", Name = "crewai", Version = "0.86.0", Location = @"C:\agents\crew\.venv\Lib\site-packages" }];
        w.Processes = [new ProcessItem { Name = "python.exe", Pid = 77, Path = @"C:\agents\crew\.venv\Scripts\python.exe" }];
        Assert.True(Find(w, "crewai")!.ExecutionObserved);
    }

    [Fact]
    public void A7_ai_service_reachable_over_the_network_is_network_only()
    {
        var ollama = C.Signatures.Single(s => s.Key == "ollama");
        var d = AiDetector.FromNetwork(ollama, "10.20.30.50", 11434, "/api/version", 200, "{\"version\":\"0.5.7\"}")!;
        Assert.Equal((true, false, false, AiStatus.NetworkReachable, "0.5.7"), (d.NetworkReachable, d.Installed, d.Running, d.Status, d.Version));
        Assert.Contains("10.20.30.50:11434", d.Endpoints);
        var n8n = C.Signatures.Single(s => s.Key == "n8n");
        Assert.NotNull(AiDetector.FromNetwork(n8n, "10.0.0.9", 5678, "/", 200, "<!DOCTYPE html><html><head><title>n8n.io - Workflow Automation</title>"));
        // Only identification endpoints go over the network: never the model lists.
        var probes = AiDetector.NetworkProbes(C, [22, 11434, 5678, 7860]);
        Assert.Contains((11434, "/api/version"), probes);
        Assert.DoesNotContain(probes, p => p.Path is "/api/tags" or "/api/ps");
        Assert.DoesNotContain(probes, p => p.Port == 22);
    }

    // ---- rules that must never fire -----------------------------------------------------------------------------

    [Fact]
    public void Rule_a_python_library_alone_is_never_an_active_agent()
    {
        var d = Lin();
        d.Packages =
        [
            new PackageItem { Ecosystem = "pypi", Name = "openai", Version = "1.57.0", Location = "/opt/app/venv/lib/python3.12/site-packages" },
            new PackageItem { Ecosystem = "pypi", Name = "ollama", Version = "0.4.4", Location = "/opt/app/venv/lib/python3.12/site-packages" },
            new PackageItem { Ecosystem = "pypi", Name = "autogen-agentchat", Version = "0.4.0", Location = "/opt/app/venv/lib/python3.12/site-packages" },
        ];
        var all = AiDetector.Detect(d, C);
        Assert.All(all, x => Assert.False(x.AgentInstance || x.Running || x.ExecutionObserved, x.Key));
        // The ollama Python client is not the Ollama runtime.
        Assert.Contains(all, x => x.Key == "ollama-client");
        Assert.DoesNotContain(all, x => x.Key == "ollama");
        // A running system interpreter does not make a package "in use".
        var sys = Lin();
        sys.Packages = [new PackageItem { Ecosystem = "pypi", Name = "langchain", Version = "0.3.1", Location = "/usr/lib/python3/dist-packages" }];
        sys.Processes = [new ProcessItem { Name = "python3", Pid = 900, Path = "/usr/bin/python3.12" }];
        Assert.False(Find(sys, "langchain")!.ExecutionObserved);
    }

    [Fact]
    public void Rule_an_open_port_alone_identifies_nothing()
    {
        var d = Lin();
        d.Listening = [new ListeningPort { Port = 11434, Address = "0.0.0.0" }, new ListeningPort { Port = 5678, Address = "0.0.0.0" }, new ListeningPort { Port = 8000, Address = "0.0.0.0" }];
        Assert.Empty(AiDetector.Detect(d, C));
        // A generic OpenAI-compatible answer on vLLM's port is not vLLM without other evidence.
        d.LocalEndpoints = [new LocalEndpoint { Port = 8000, Path = "/version", Status = 200, Body = "{\"version\":\"1.2.0\"}" }];
        Assert.Empty(AiDetector.Detect(d, C));
        // A web server that does not identify itself as the AI service: nothing, over the network as well.
        var ollama = C.Signatures.Single(s => s.Key == "ollama");
        Assert.Null(AiDetector.FromNetwork(ollama, "10.0.0.1", 11434, "/api/version", 404, "<html>Not Found</html>"));
        Assert.Null(AiDetector.FromNetwork(ollama, "10.0.0.1", 11434, "/api/version", 200, "<html>nginx</html>"));
        // With the runtime identified, its default port is supporting evidence only.
        d.Services.Add(new ServiceItem { Name = "ollama", State = "dead" });
        var o = Find(d, "ollama")!;
        Assert.Contains(o.Evidence, e => e.Type == "listening" && e.Status == AiStatus.Supporting);
        Assert.False(o.Running);
    }

    [Fact]
    public void Rule_a_desktop_app_alone_is_never_an_autonomous_agent()
    {
        var d = Win();
        d.Packages = [new PackageItem { Ecosystem = "appx", Name = "Microsoft.Copilot", Version = "1.25.1" }, new PackageItem { Ecosystem = "vscode", Name = "github.copilot", Version = "1.250.0" }];
        d.Processes = [new ProcessItem { Name = "Copilot.exe", Pid = 1 }, new ProcessItem { Name = "Cursor.exe", Pid = 2, Path = @"C:\Users\a\AppData\Local\Programs\cursor\Cursor.exe" }];
        var all = AiDetector.Detect(d, C);
        Assert.Contains(all, x => x.Key == "microsoft-copilot" && x.Running);
        Assert.Contains(all, x => x.Key == "cursor" && x.Running);
        Assert.All(all, x => Assert.False(x.AgentInstance, x.Key));
    }

    [Fact]
    public void Rule_an_api_host_name_alone_proves_nothing()
    {
        var d = Win();
        d.WebHosts = ["api.openai.com", "claude.ai", "api.anthropic.com", "gemini.google.com", "copilot.microsoft.com"];
        Assert.Empty(AiDetector.Detect(d, C));
    }

    [Fact]
    public void A_runtimes_own_worker_process_is_not_a_second_runtime()
    {
        // Found on the CI runner: the Ollama container runs its models in a "llama-server" child process.
        var d = Lin();
        d.Processes = [new ProcessItem { Name = "ollama", Pid = 100, ParentPid = 1 }, new ProcessItem { Name = "llama-server", Pid = 120, ParentPid = 100 },
                       new ProcessItem { Name = "llama-server", Pid = 300, ParentPid = 1 }];
        var all = AiDetector.Detect(d, C);
        var o = all.Single(x => x.Key == "ollama");
        Assert.Contains(o.Evidence, e => e.Status == AiStatus.Supporting && e.Detail.Contains("llama-server (PID 120)"));
        // A llama-server of its own (PID 300, parent init) is still llama.cpp.
        Assert.Contains(all, x => x.Key == "llama-cpp");
        d.Processes.RemoveAt(2);
        Assert.DoesNotContain(AiDetector.Detect(d, C), x => x.Key == "llama-cpp");
    }

    [Fact]
    public void Agent_runtime_running_is_an_agent_instance()
    {
        var d = Lin();
        d.Containers = [new ContainerItem { Engine = "docker", Name = "openhands-app", Image = "docker.all-hands.dev/all-hands-ai/openhands:0.17", State = "running", Ports = "0.0.0.0:3000->3000/tcp" },
                        new ContainerItem { Engine = "docker", Name = "n8n", Image = "docker.n8n.io/n8nio/n8n:1.72.1", State = "exited" }];
        var oh = Find(d, "openhands")!;
        Assert.Equal((true, true, "0.17"), (oh.Running, oh.AgentInstance, oh.Version));
        var n8n = Find(d, "n8n")!;
        Assert.Equal((true, false, false), (n8n.Installed, n8n.Running, n8n.AgentInstance));
    }

    // ---- catalogue extensibility ----------------------------------------------------------------------------------

    [Fact]
    public void Custom_signatures_extend_and_override_without_engine_changes()
    {
        var custom = AiCatalog.Parse("""
            { "key": "acme-agent", "name": "ACME Agent", "vendor": "ACME", "category": "agent_runtime", "os": ["linux"], "confidence": "medium",
              "services": ["acme-agent"], "executables": ["acme-agentd"], "endpoints": [{ "port": 9900, "path": "/health", "contains": "\"service\":\"acme\"", "network": true }] }
            """);
        Assert.Empty(AiCatalog.Validate(custom));
        var cat = AiCatalog.Combine(C, [custom], ["ollama"]);
        var d = Lin();
        d.Processes = [new ProcessItem { Name = "acme-agentd", Pid = 5 }];
        d.Services.Add(new ServiceItem { Name = "ollama", State = "running" });
        var found = AiDetector.Detect(d, cat);
        var acme = Assert.Single(found, x => x.Key == "acme-agent");
        Assert.Equal((true, true, 72), (acme.Running, acme.AgentInstance, acme.Confidence));   // 0.8 × 0.9 (medium)
        Assert.DoesNotContain(found, x => x.Key == "ollama");                                   // switched off
        Assert.Contains("+1 custom", cat.CatalogVersion);

        var bad = AiCatalog.Parse("""{ "key": "X", "name": "", "category": "robot", "os": [], "ports": [99999], "paths": ["(unclosed"] }""");
        var errors = string.Join(" | ", AiCatalog.Validate(bad));
        foreach (var part in new[] { "key:", "name:", "category:", "os:", "ports:", "paths:" }) Assert.Contains(part, errors);
        var portsOnly = AiCatalog.Parse("""{ "key": "ports-only", "name": "P", "category": "ai_sdk", "os": ["linux"], "ports": [11434] }""");
        Assert.Contains(AiCatalog.Validate(portsOnly), e => e.Contains("ports alone never identify"));
    }

    // ---- collectors ------------------------------------------------------------------------------------------------

    [Fact]
    public void Package_name_parsers()
    {
        Assert.Equal(("pypi", "langchain-core", "0.3.21"), Tuple(PackageNames.FromDistInfo("langchain_core-0.3.21.dist-info")!));
        Assert.Equal(("pypi", "pyautogen", "0.2.35"), Tuple(PackageNames.FromDistInfo("pyautogen-0.2.35.dist-info")!));
        Assert.Equal(("pypi", "llama-cpp-python", "0.3.5"), Tuple(PackageNames.FromDistInfo("llama_cpp_python-0.3.5.egg-info")!));
        Assert.Null(PackageNames.FromDistInfo("__pycache__"));
        Assert.Equal(("vscode", "github.copilot-chat", "0.23.2"), Tuple(PackageNames.FromExtensionFolder("github.copilot-chat-0.23.2")!));
        Assert.Equal(("vscode", "continue.continue", "0.9.250"), Tuple(PackageNames.FromExtensionFolder("continue.continue-0.9.250-win32-x64")!));
        Assert.Equal(("appx", "OpenAI.ChatGPT-Desktop", "1.2025.112.0"), Tuple(WindowsCollector.ParseAppx("OpenAI.ChatGPT-Desktop_1.2025.112.0_x64__2p2nqsd0c76g0")!));
        Assert.Equal("ollama/ollama", AiDetector.ImageRepository("docker.io/ollama/ollama:0.5.7"));
        Assert.Equal("ghcr.io/open-webui/open-webui", AiDetector.ImageRepository("ghcr.io/open-webui/open-webui:main"));
        Assert.Equal("n8nio/n8n", AiDetector.ImageRepository("n8nio/n8n@sha256:abc"));
        Assert.Equal(("alice", "root", "bob"), (PackageNames.UserOf("/home/alice/.venv/x"), PackageNames.UserOf("/root/.npm"), PackageNames.UserOf(@"C:\Users\bob\AppData")));
        Assert.Equal("/opt/a/.venv", AiDetector.EnvRoot("/opt/a/.venv/lib/python3.11/site-packages"));
        Assert.Equal(@"C:\agents\.venv", AiDetector.EnvRoot(@"C:\agents\.venv\Lib\site-packages"));
        Assert.True(AiDetector.SharedInterpreter("/usr") && AiDetector.SharedInterpreter(@"C:\Program Files\Python312") && !AiDetector.SharedInterpreter("/opt/a/.venv"));
    }

    private static (string, string, string?) Tuple(PackageItem p) => (p.Ecosystem, p.Name, p.Version);

    [Fact]
    public void Linux_package_container_port_and_endpoint_outputs_are_parsed()
    {
        var o = new Dictionary<string, string>
        {
            ["osrelease"] = "ID=ubuntu\nVERSION_ID=24.04\nPRETTY_NAME=\"Ubuntu 24.04.1 LTS\"",
            ["processes"] = "  812     1 ollama        900000  3600 ollama\n 2201     1 svc-agent     120000   600 python3\n",
            ["procexe"] = "812\t/usr/local/bin/ollama\t/usr/local/bin/ollama\t\n2201\t/usr/bin/python3.11\t/opt/agents/.venv/bin/python3.11\t/opt/agents/.venv/lib/python3.11/site-packages/\n",
            ["pypkgs"] = "/opt/agents/.venv/lib/python3.11/site-packages/langchain_core-0.3.21.dist-info\n/opt/agents/.venv/lib/python3.11/site-packages/requests-2.32.3.dist-info\n/usr/lib/python3/dist-packages/PyYAML-6.0.1.egg-info\n",
            ["npmpkgs"] = "/usr/lib/node_modules/@anthropic-ai/claude-code\t1.0.3\n/usr/lib/node_modules/npm\t10.9.0\n/srv/bot/node_modules/@langchain/langgraph\t0.2.30\n",
            ["vscodeext"] = "/home/dev/.vscode/extensions/github.copilot-1.250.0/\n/home/dev/.vscode-server/extensions/continue.continue-0.9.250-linux-x64/\n",
            ["containers"] = "docker\tzq-ollama\tollama/ollama:latest\trunning\t0.0.0.0:11434->11434/tcp\ndocker\tzq-n8n\tn8nio/n8n:1.72.1\texited\t\n",
            ["listening"] = "LISTEN 0      4096       127.0.0.1:11434      0.0.0.0:*    users:((\"ollama\",pid=812,fd=3))\nLISTEN 0 128 [::]:22 [::]:*\n",
            ["aiprobe"] = "### 11434 /api/version 200\n{\"version\":\"0.5.7\"}\n### 11434 /api/ps 200\n{\"models\":[]}\n### 8000 /v1/models 0\n\n",
        };
        var doc = UnixCollector.ParseLinux(o, "Linux\nx86_64\n6.8.0\n", "1");
        var py = doc.Processes!.Single(p => p.Pid == 2201);
        Assert.Equal(("/usr/bin/python3.11", "/opt/agents/.venv/bin/python3.11"), (py.Path, py.Argv0));   // a venv's python is a link to the base interpreter
        Assert.Equal(new[] { "/opt/agents/.venv/lib/python3.11/site-packages" }, py.Environments);
        Assert.Contains(doc.Packages!, p => p.Ecosystem == "pypi" && p.Name == "langchain-core" && p.Location == "/opt/agents/.venv/lib/python3.11/site-packages");
        Assert.Contains(doc.Packages!, p => p.Ecosystem == "pypi" && p.Name == "pyyaml");
        Assert.Contains(doc.Packages!, p => p.Ecosystem == "npm" && p.Name == "@anthropic-ai/claude-code" && p.Version == "1.0.3" && p.Location == "/usr/lib/node_modules");
        Assert.Contains(doc.Packages!, p => p.Ecosystem == "vscode" && p.Name == "continue.continue" && p.User == "dev");
        Assert.Equal(2, doc.Containers!.Count);
        Assert.Equal(("ollama", 812), (doc.Listening!.Single(l => l.Port == 11434).Process, doc.Listening!.Single(l => l.Port == 11434).Pid!.Value));
        Assert.Equal(2, doc.LocalEndpoints!.Count);   // the 0 (no answer) is dropped

        var found = AiDetector.Detect(doc, C).ToDictionary(x => x.Key);
        Assert.Equal(AiStatus.Running, found["ollama"].Status);                 // /api/ps lists no loaded model
        Assert.Equal("0.5.7", found["ollama"].Version);
        Assert.True(found["langchain"].ExecutionObserved);
        Assert.Equal(AiStatus.Installed, found["claude-code"].Status);
        Assert.Equal(AiStatus.Installed, found["n8n"].Status);
        Assert.True(found["github-copilot"].Installed && found["continue"].Installed && found["langgraph"].Installed);
        // The probe command only asks the loopback address and only listening ports.
        var cmd = AiLocalProbes.ShellCommand();
        Assert.Contains("http://127.0.0.1:11434/api/version", cmd);
        Assert.DoesNotContain("0.0.0.0", cmd);
    }

    private sealed class FakeRegistry(Dictionary<string, Dictionary<string, object>> keys) : IRegistrySource
    {
        public IReadOnlyList<string> SubKeys(string path) =>
            keys.Keys.Where(k => k.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)).Select(k => k[(path.Length + 1)..].Split('\\')[0]).Distinct().ToList();
        public string? GetString(string path, string name) => keys.TryGetValue(path, out var v) && v.TryGetValue(name, out var o) ? o as string : null;
        public int? GetDword(string path, string name) => keys.TryGetValue(path, out var v) && v.TryGetValue(name, out var o) && o is int i ? i : null;
    }

    private sealed class FakeWmi : IWmiSource
    {
        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string ns, string wql)
        {
            if (wql.Contains("Win32_OperatingSystem")) return [new Dictionary<string, object?> { ["Caption"] = "Microsoft Windows 11 Pro", ["Version"] = "10.0.26100", ["ProductType"] = 1u }];
            if (wql.Contains("Win32_ComputerSystem")) return [new Dictionary<string, object?> { ["Name"] = "WS-AI-01", ["DNSHostName"] = "WS-AI-01", ["Manufacturer"] = "Dell Inc.", ["Model"] = "Latitude 7450" }];
            if (wql.Contains("Win32_Process")) return [new Dictionary<string, object?> { ["Name"] = "python.exe", ["ProcessId"] = 77u, ["ExecutablePath"] = @"C:\agents\crew\.venv\Scripts\python.exe" },
                                                      new Dictionary<string, object?> { ["Name"] = "ollama.exe", ["ProcessId"] = 90u, ["ExecutablePath"] = @"C:\Users\asha\AppData\Local\Programs\Ollama\ollama.exe" }];
            if (wql.Contains("MSFT_NetTCPConnection")) return [new Dictionary<string, object?> { ["LocalAddress"] = "127.0.0.1", ["LocalPort"] = (ushort)11434, ["OwningProcess"] = 90u }];
            throw new InvalidOperationException("Invalid class");
        }
    }

    private sealed class FakeLocal : ILocalProbe
    {
        public readonly Dictionary<string, string[]> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<string> Directories(string path) => Dirs.TryGetValue(path, out var d) ? d : [];
        public string? ReadText(string path, int maxChars) => path.EndsWith(@"claude-code\package.json") ? "{ \"name\": \"@anthropic-ai/claude-code\", \"version\": \"1.0.3\" }" : null;
        public string? LoopbackGet(int port, string path, int timeoutMs, out int status)
        {
            status = port == 11434 && path == "/api/version" ? 200 : 0;
            return status == 200 ? "{\"version\":\"0.5.7\"}" : null;
        }
        public string? Run(string file, string arguments, int timeoutMs) => file == "docker" ? "zq-n8n\tn8nio/n8n:1.72.1\trunning\t0.0.0.0:5678->5678/tcp\n" : null;
        public IReadOnlyList<string> UserProfiles() => [@"C:\Users\asha"];
        public IReadOnlyList<string> MachineFolders() => [@"C:\Program Files", @"C:\ProgramData"];
    }

    [Fact]
    public void Windows_per_user_programs_store_apps_and_agent_local_scan()
    {
        const string sid = "S-1-5-21-111-222-333-1001";
        var reg = new FakeRegistry(new()
        {
            [$@"HKU\{sid}\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AnthropicClaude"] = new() { ["DisplayName"] = "Claude", ["DisplayVersion"] = "0.10.14", ["Publisher"] = "Anthropic, PBC" },
            [$@"HKU\{sid}\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{{1AB}}_is1"] = new() { ["DisplayName"] = "Cursor (User)", ["DisplayVersion"] = "0.44.11", ["Publisher"] = "Anysphere" },
            [$@"HKU\{sid}_Classes\x"] = new() { ["DisplayName"] = "ignored" },
            [$@"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\{sid}\OpenAI.ChatGPT-Desktop_1.2025.112.0_x64__2p2nqsd0c76g0"] = new(),
            [$@"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications\Microsoft.Copilot_1.0_x64__8wekyb3d8bbwe"] = new(),
        });
        var local = new FakeLocal();
        local.Dirs[@"C:\agents\crew\.venv\Lib\site-packages"] = ["crewai-0.86.0.dist-info", "requests-2.32.3.dist-info"];
        local.Dirs[@"C:\Users\asha\AppData\Roaming\npm\node_modules"] = ["@anthropic-ai"];
        local.Dirs[@"C:\Users\asha\AppData\Roaming\npm\node_modules\@anthropic-ai"] = ["claude-code"];
        local.Dirs[@"C:\Users\asha\.vscode\extensions"] = ["github.copilot-1.250.0", "ms-python.python-2024.22.0-win32-x64"];
        var doc = WindowsCollector.Collect(new FakeWmi(), reg, "agent", "1", true, local);
        var claude = doc.Software.Single(s => s.Name == "Claude");
        Assert.Equal((sid, "AnthropicClaude", (string?)null), (claude.UserSid, claude.Key, claude.Architecture));
        Assert.DoesNotContain(doc.Software, s => s.Name == "ignored");
        Assert.Contains(doc.Packages!, p => p.Ecosystem == "appx" && p.Name == "OpenAI.ChatGPT-Desktop" && p.User == sid);
        Assert.DoesNotContain(doc.Packages!, p => p.Name == "Microsoft.Copilot");   // the Applications list is not a user's install
        Assert.Contains(doc.Packages!, p => p.Ecosystem == "pypi" && p.Name == "crewai" && p.Location == @"C:\agents\crew\.venv\Lib\site-packages");
        Assert.Contains(doc.Packages!, p => p.Ecosystem == "npm" && p.Name == "@anthropic-ai/claude-code" && p.Version == "1.0.3" && p.User == "asha");
        Assert.Contains(doc.Packages!, p => p.Ecosystem == "vscode" && p.Name == "github.copilot");
        Assert.Equal("n8nio/n8n:1.72.1", Assert.Single(doc.Containers!).Image);
        Assert.Equal(90, doc.Listening!.Single().Pid);
        Assert.Equal("0.5.7", AiDetector.Detect(doc, C).Single(x => x.Key == "ollama").Version);

        var found = AiDetector.Detect(doc, C).ToDictionary(x => x.Key);
        Assert.Equal(AiStatus.Installed, found["claude-desktop"].Status);
        Assert.Equal(AiStatus.Installed, found["cursor"].Status);
        Assert.Equal(AiStatus.Installed, found["chatgpt-desktop"].Status);
        Assert.True(found["crewai"].ExecutionObserved);
        Assert.Equal(AiStatus.Running, found["n8n"].Status);
        Assert.True(found["ollama"].Running && found["ollama"].NetworkReachable);
        // Software categories: programs a signature identifies are "ai".
        SoftwareCategories.Apply(doc, AiDetector.SoftwareNames(doc, C));
        Assert.Equal("ai", doc.Software.Single(s => s.Name == "Cursor (User)").Category);
    }

    [Theory]
    [InlineData("Docker Desktop", "Docker Inc.", "container")]
    [InlineData("VMware Workstation", "VMware, Inc.", "virtualization")]
    [InlineData("Microsoft SQL Server 2022 (64-bit)", "Microsoft Corporation", "database")]
    [InlineData("postgresql-16", null, "database")]
    [InlineData("CrowdStrike Windows Sensor", "CrowdStrike, Inc.", "security")]
    [InlineData("Veeam Agent for Microsoft Windows", "Veeam Software Group GmbH", "backup")]
    [InlineData("Microsoft Visual Studio Code", "Microsoft Corporation", "development")]
    [InlineData("nginx", null, "server")]
    [InlineData("Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft Corporation", "system")]
    [InlineData("libssl3", null, "system")]
    [InlineData("LibreOffice 24.8", "The Document Foundation", "desktop")]
    [InlineData("Ollama version 0.5.7", "Ollama", "ai")]
    [InlineData("Zentriq Agent", "Zentriq", "other")]
    public void Software_categories(string name, string? publisher, string expected) => Assert.Equal(expected, SoftwareCategories.Classify(name, publisher));
}

/// <summary>Detections stored with evidence and history; catalogue changes applied to stored inventories.</summary>
public sealed class Release176DatabaseTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    private static InventoryDocument Box(bool running, bool ollama = true)
    {
        var d = Release176Tests.Lin();
        d.Device.Hostname = "gpu-77"; d.Device.SerialNumber = "SN-GPU-77";
        d.Network.Add(new NetworkAdapter { Name = "eth0", Mac = "52:54:00:aa:00:77", Ipv4 = ["10.9.0.77"] });
        if (ollama)
        {
            d.Software.Add(new SoftwareItem { Name = "ollama", Version = "0.5.7", Source = "dpkg" });
            d.Services.Add(new ServiceItem { Name = "ollama", State = running ? "running" : "dead", Pid = running ? 812 : null });
        }
        d.Packages = [new PackageItem { Ecosystem = "pypi", Name = "langchain-core", Version = "0.3.21", Location = "/opt/a/.venv/lib/python3.11/site-packages" }];
        return d;
    }

    private static async Task<T> Scalar<T>(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        var v = await cmd.ExecuteScalarAsync();
        return v is null or DBNull ? default! : (T)v;
    }

    [DbFact]
    public async Task Detections_evidence_history_categories_and_reevaluation()
    {
        await using var ds = NpgsqlDataSource.Create(_db.AppConnection);
        await using var c = await ds.OpenConnectionAsync();
        var store = Release174DatabaseTests.Store();
        var lic = Release174DatabaseTests.Trial();
        AiStore.Invalidate();
        var r = await store.ApplyAsync(c, Box(running: false), new MatchHints(Ip: System.Net.IPAddress.Parse("10.9.0.77")), lic, default);
        var id = r.AssetId!.Value;
        Assert.Equal("service_registered", await Scalar<string>(c, $"SELECT status FROM zentriq.ai_detections WHERE asset_id = '{id}' AND signature_key = 'ollama'"));
        Assert.Equal("installed", await Scalar<string>(c, $"SELECT status FROM zentriq.ai_detections WHERE asset_id = '{id}' AND signature_key = 'langchain'"));
        Assert.True(await Scalar<long>(c, $"SELECT count(*) FROM zentriq.ai_detection_evidence WHERE asset_id = '{id}'") >= 3);
        Assert.Equal(2L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.ai_detection_history WHERE asset_id = '{id}' AND event = 'detected'"));
        Assert.Equal("ai", await Scalar<string>(c, $"SELECT category FROM zentriq.software_inventory WHERE asset_id = '{id}' AND name = 'ollama'"));
        Assert.Equal(1L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.software_packages WHERE asset_id = '{id}'"));
        Assert.Equal(0L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.asset_inventory_documents WHERE asset_id = '{id}' AND jsonb_typeof(document->'packages') = 'array'"));

        // Started: changed. Same again: no new history. Uninstalled: removed.
        await store.ApplyAsync(c, Box(running: true), new MatchHints(Ip: System.Net.IPAddress.Parse("10.9.0.77")), lic, default);
        Assert.Equal("running", await Scalar<string>(c, $"SELECT status FROM zentriq.ai_detections WHERE asset_id = '{id}' AND signature_key = 'ollama'"));
        await store.ApplyAsync(c, Box(running: true), new MatchHints(Ip: System.Net.IPAddress.Parse("10.9.0.77")), lic, default);
        Assert.Equal(1L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.ai_detection_history WHERE asset_id = '{id}' AND event = 'changed'"));
        await store.ApplyAsync(c, Box(running: true, ollama: false), new MatchHints(Ip: System.Net.IPAddress.Parse("10.9.0.77")), lic, default);
        Assert.Equal(0L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.ai_detections WHERE asset_id = '{id}' AND signature_key = 'ollama'"));
        Assert.Equal(1L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.ai_detection_history WHERE asset_id = '{id}' AND event = 'removed' AND signature_key = 'ollama'"));

        // Network detections are kept apart from inventory detections.
        var ollama = AiCatalog.Builtin.Signatures.Single(s => s.Key == "ollama");
        await AiStore.SaveNetworkAsync(c, id, [AiDetector.FromNetwork(ollama, "10.9.0.77", 11434, "/api/version", 200, "{\"version\":\"0.5.8\"}")!], true, default);
        Assert.Equal("network_reachable", await Scalar<string>(c, $"SELECT status FROM zentriq.ai_detections WHERE asset_id = '{id}' AND signature_key = 'ollama' AND source = 'network'"));
        await store.ApplyAsync(c, Box(running: true, ollama: false), new MatchHints(Ip: System.Net.IPAddress.Parse("10.9.0.77")), lic, default);
        Assert.Equal(1L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.ai_detections WHERE asset_id = '{id}' AND source = 'network'"));

        // A custom signature for an in-house package, applied to the stored inventory without contacting the device.
        await using (var ins = new NpgsqlCommand("INSERT INTO zentriq.ai_signatures (key, builtin, enabled, definition) VALUES ('house-agent', false, true, @d::jsonb)", c))
        {
            ins.Parameters.AddWithValue("d", """{ "key": "house-agent", "name": "House agent", "category": "agent_framework", "os": ["linux"], "packages": [{ "ecosystem": "pypi", "name": "langchain-core" }] }""");
            await ins.ExecuteNonQueryAsync();
        }
        await using (var off = new NpgsqlCommand("INSERT INTO zentriq.ai_signatures (key, builtin, enabled) VALUES ('langchain', true, false)", c)) await off.ExecuteNonQueryAsync();
        Assert.True(await AiStore.ReevaluateAsync(ds, default) >= 1);
        Assert.Equal(1L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.ai_detections WHERE asset_id = '{id}' AND signature_key = 'house-agent'"));
        Assert.Equal(0L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.ai_detections WHERE asset_id = '{id}' AND signature_key = 'langchain'"));
        Assert.Equal(1L, await Scalar<long>(c, "SELECT count(*) FROM zentriq.discovery_port_profiles WHERE name = 'AI services' AND 11434 = ANY(tcp_ports)"));
        AiStore.Invalidate();
    }
}

public sealed class AiLiveFactAttribute : FactAttribute
{
    public AiLiveFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ZENTRIQ_TEST_AI")))
            Skip = "ZENTRIQ_TEST_AI not set (controlled AI installations on the CI runner: Ollama and n8n containers, a LangChain virtual environment with a running process, Claude Code installed with npm).";
    }
}

/// <summary>
/// Controlled test installations on the Linux CI runner (tests/ai-tools/setup.sh): the same collector commands the
/// agent and SSH run, executed locally, then the detector; and the server's network probe. Accuracy, false positives and
/// false negatives are written to ZENTRIQ_TEST_AI_REPORT.
/// </summary>
public sealed class Release176AiLiveTests
{
    private static Dictionary<string, string> RunCommands()
    {
        var outputs = new Dictionary<string, string>();
        foreach (var (k, cmd) in UnixCollector.LinuxCommands.Concat(UnixCollector.LinuxExtraCommands))
        {
            if (k is "updates") continue;
            var psi = new ProcessStartInfo("/bin/sh", ["-c", cmd]) { RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(120_000)) { p.Kill(true); continue; }
            outputs[k] = o.Result;
        }
        return outputs;
    }

    [AiLiveFact]
    public async Task Controlled_installations_are_detected_with_the_right_status()
    {
        var doc = UnixCollector.ParseLinux(RunCommands(), "Linux\nx86_64\n" + Environment.OSVersion.Version + "\n", "1.1.1.176");
        var found = AiDetector.Detect(doc, AiCatalog.Builtin).ToDictionary(x => x.Key);
        var catalog = AiCatalog.Builtin;
        var (net, probed) = await AiNetworkProber.ProbeAsync(System.Net.IPAddress.Loopback, [22, 5678, 11434], catalog, TimeSpan.FromSeconds(3), default);
        var (portOnly, _) = await AiNetworkProber.ProbeAsync(System.Net.IPAddress.Loopback, [22, 8000], catalog, TimeSpan.FromSeconds(2), default);

        // Expected: (case, key, check)
        var expect = new (string Case, string Key, Func<AiDetection?, bool> Ok, string Want)[]
        {
            ("Installed, not running AI application", "claude-code", d => d is { Installed: true, Running: false, AgentInstance: false }, "installed only"),
            ("Running AI application (n8n container)", "n8n", d => d is { Running: true }, "running"),
            ("Installed local LLM runtime (GPT4All, not running)", "gpt4all", d => d is { Installed: true, Running: false, ExecutionObserved: false }, "installed only"),
            ("Running local LLM runtime (Ollama, model loaded)", "ollama", d => d is { Running: true, NetworkReachable: true, ExecutionObserved: true } && d.Models.Count > 0 && d.Version is not null, "running + endpoint + loaded model"),
            ("Installed agent framework (LangGraph, idle environment)", "langgraph", d => d is { Installed: true, ExecutionObserved: false }, "installed only"),
            ("Framework used by an executing application (LangChain)", "langchain", d => d is { ExecutionObserved: true, AgentInstance: true }, "execution observed"),
        };
        var lines = new List<string>();
        var fails = new List<string>();
        foreach (var (name, key, ok, want) in expect)
        {
            found.TryGetValue(key, out var d);
            var pass = ok(d);
            var got = d is null ? "not detected" : $"{d.Status} (installed={d.Installed}, running={d.Running}, network={d.NetworkReachable}, executing={d.ExecutionObserved}, agent={d.AgentInstance}), confidence {d.Confidence}%, version {d.Version ?? "—"}{(d.Models.Count > 0 ? ", models " + string.Join(",", d.Models) : "")}";
            lines.Add($"| {name} | {key} | {want} | {got} | **{(pass ? "PASS" : "FAIL")}** |");
            if (!pass) fails.Add($"{name}: {got}");
        }
        var netOllama = net.SingleOrDefault(x => x.Key == "ollama");
        var netN8n = net.SingleOrDefault(x => x.Key == "n8n");
        var netPass = probed && netOllama is { NetworkReachable: true, Installed: false } && netN8n is not null;
        lines.Add($"| AI service reachable over the network | ollama, n8n | network reachable (identified by answer) | {string.Join(", ", net.Select(x => $"{x.Key} {x.Version}"))} | **{(netPass ? "PASS" : "FAIL")}** |");
        if (!netPass) fails.Add("network: " + string.Join(", ", net.Select(x => x.Key)));
        var portPass = portOnly.Count == 0;
        lines.Add($"| Open port without an AI service (22, 8000) | — | nothing | {(portOnly.Count == 0 ? "nothing" : string.Join(",", portOnly.Select(x => x.Key)))} | **{(portPass ? "PASS" : "FAIL")}** |");
        if (!portPass) fails.Add("port-only: " + string.Join(",", portOnly.Select(x => x.Key)));

        // False positives: anything detected that the setup did not install (the runner's own tools are listed, not failed).
        var expected = new HashSet<string> { "claude-code", "n8n", "ollama", "gpt4all", "langgraph", "langchain", "openai-sdk", "anthropic-sdk", "ollama-client" };
        var unexpected = found.Values.Where(x => !expected.Contains(x.Key)).ToList();
        var runnerTools = unexpected.Where(x => x.Category == "ai_sdk" || x.Evidence.All(e => e.Detail.Contains("/usr/") || (e.Detail.Contains("/opt/") && !e.Detail.Contains("/opt/zq-ai")) || e.Detail.Contains("/home/runner/."))).ToList();
        var fp = unexpected.Except(runnerTools).ToList();
        var agentFp = found.Values.Where(x => x.AgentInstance && x.Key != "langchain" && x.Key != "n8n").ToList();

        var report = "# AI tool detection — controlled installations (build 176)\n\n" +
                     "Linux CI runner: Ollama (container, model all-minilm loaded), n8n (container), Claude Code (npm, not running), GPT4All (Python runtime, not running), " +
                     "LangGraph in an idle virtual environment, and LangChain in a virtual environment with a running Python process that imported it.\n\n" +
                     "| Case | Signature | Expected | Observed | Result |\n|---|---|---|---|---|\n" + string.Join("\n", lines) + "\n\n" +
                     $"Accuracy: {lines.Count(l => l.Contains("**PASS**"))} of {lines.Count} cases.\n\n" +
                     $"Other detections (not set up by the test; tools and SDKs already on the runner image): {(runnerTools.Count == 0 ? "none" : string.Join(", ", runnerTools.Select(x => $"{x.Name} ({x.Status})")))}.\n\n" +
                     $"False positives: {(fp.Count == 0 ? "none" : string.Join(", ", fp.Select(x => $"{x.Name}: {x.Evidence.First().Detail}")))}. " +
                     $"Agent instances other than the running LangChain application and n8n: {(agentFp.Count == 0 ? "none" : string.Join(", ", agentFp.Select(x => x.Name)))}.\n\n" +
                     $"False negatives: {(fails.Count == 0 ? "none" : string.Join("; ", fails))}.\n";
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_AI_REPORT") is { Length: > 0 } path) await File.WriteAllTextAsync(path, report);
        Assert.True(fails.Count == 0 && fp.Count == 0 && agentFp.Count == 0, report);
    }
}
