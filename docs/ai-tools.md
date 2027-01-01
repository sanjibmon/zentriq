# AI Tools: software intelligence and AI agent discovery (build 176)

*Asset Management › AI Asset Intelligence* (directly after *Software Inventory*; called *AI Tools* until build 185) shows the AI software on inventoried devices:
AI desktop apps, AI coding assistants, local LLM runtimes, agent frameworks, agent runtimes and AI orchestration
platforms — with what was actually observed for each, the evidence, a confidence and the history. Every detection
belongs to a device (*device page › AI Tools*).

## What is collected

The same collectors run in the Zentriq Agent and over WinRM / SSH. Nothing is changed on the device.

| Source | Windows agent | Windows over WinRM | Linux agent / SSH |
|---|---|---|---|
| Installed programs (machine-wide) | uninstall keys | uninstall keys | dpkg / rpm / pacman / apk |
| Per-user programs (ChatGPT, Claude, Cursor, Windsurf …) | `HKEY_USERS\<SID>\…\Uninstall` of signed-in users | same | — |
| Store (MSIX / AppX) apps of every user | `AppxAllUserStore` | same | — |
| Python packages | site-packages of Python, Anaconda / Miniconda envs, and of running Python processes' environments | — | every `*.dist-info` / `*.egg-info` under `/`, `/home`, `/opt`, `/srv`, `/usr/local`, `/var/www` (50 s limit) |
| Node.js packages | global (`%APPDATA%\npm`, Program Files\nodejs) | — | global roots, plus known AI packages in application folders |
| Editor extensions | VS Code, VS Code Insiders, Cursor, Windsurf | — | same, plus VS Code Server |
| Processes, services | name, PID, path; Windows services | same | name, PID, user, executable, argv[0]; systemd units |
| Containers | `docker ps -a`, `podman ps -a` | — | same (needs root or the docker group) |
| Listening TCP ports | `MSFT_NetTCPConnection` with owning process | same | `ss -ltnp` |
| Local AI endpoints | read-only GET to 127.0.0.1 | — | read-only GET to 127.0.0.1 (curl / wget) |
| Network endpoints | — | — | — (server side, see below) |

**Privacy and safety.**
* Command lines are never collected. For Linux processes only argv[0] is read, and only when it is a full path. A
  virtual environment's `python` is a link to the base interpreter, so argv[0] is how the environment is known.
* For Python and Node.js processes on Linux, Zentriq reads the names of the `site-packages` folders the process loaded
  code from (its memory map). It reads no file contents, environment variables or arguments.
* Local endpoints are asked only on the loopback address, only when the port is listening, with read-only GETs (version,
  health and model list), 2 s and 8 KB each. No model file is read, listed from disk or downloaded.
* Discovery scans ask only identification endpoints (version or health paths) and never model lists.

**Network discovery.** With the built-in port profile **AI services** (TCP 1234, 3000, 5678, 7860, 8000, 8080 and
11434, plus Windows and Linux management ports), a scan sends one GET per identification endpoint of the catalogue to
the open ports. A service is reported only when its answer matches the signature, for example `"Ollama is running"`,
an Ollama `/api/version` JSON or an n8n page title. An open port alone never is. These detections have the source
*network* and are kept apart from the device's own inventory.

## Statuses and rules

| Status | Shown when |
|---|---|
| Installed | an installed program, registry key, package, Store app, extension or container exists |
| Service registered | a Windows service or systemd unit of the product exists |
| Network reachable | its endpoint answered locally, or over the network, with an identifying answer |
| Running | its process, running service or running container was seen |
| Execution observed | a running process uses an environment that contains the framework, or a runtime reports a loaded or served model |
| Unknown status | no status could be established |

Each detection keeps every flag; the list shows the strongest. Zentriq never classifies:
* **a Python (or Node.js) library alone as an active agent.** A package is *installed*. A framework is *in use* only
  when a running process has loaded code from its environment or was started from it. A running system interpreter
  (`/usr/bin/python3`, `C:\Program Files\Python312`) proves nothing about a package.
* **an open port alone as an AI runtime.** Ports are supporting evidence once the product is identified by something else.
* **a desktop app alone as an autonomous agent.** ChatGPT, Claude, Copilot, Gemini, Cursor, Windsurf, GitHub Copilot and
  Continue can be installed or running, but never *agent instances*.
* **an API host name alone as proof of an installed application.** DNS cache host names are not used.

**Agent instance.** An agent runtime or orchestration platform that is running or executing (OpenHands, Claude Code,
Codex CLI, n8n, Flowise, Dify, Langflow …), or an agent framework that a running application uses.

**Client libraries are not tools.** AI SDKs (openai, anthropic, google-genai, the Ollama *client* library, MCP SDK,
transformers) are detected as category *AI SDK (library)* and hidden unless you choose that category.

**Confidence (0–100).** Confidence is the strongest piece of evidence, plus 4 for each further independent kind of
evidence, plus 2 when the default port supports it. It is scaled by the signature's own confidence (high 1.0,
medium 0.9, low 0.75). Evidence weights:

| Evidence | Weight |
|---|---|
| Registry key | 95 |
| Identifying endpoint | 92 |
| Store app / extension | 92 |
| Program | 90 |
| Package, path, service, container | 85 |
| Network fingerprint | 85 |
| Process name | 80 |
| Environment in use | 75 |
| Generic endpoint | 60 |
| Default port | 50 |

**History.** A history entry is written when a product is detected, when its status or version changes, and when it is
no longer found.

## Software Inventory categories

Each program in *Software Inventory* has a category: Desktop applications, Server applications, Development tools,
Databases, Security, Backup, Virtualization, Container platforms, AI, System components and drivers, or Other. A filter
and a column show it. Programs an AI signature identifies are *AI*. API: `GET /api/v1/inventory/software?category=…`,
`GET /api/v1/inventory/software/categories`.

## Signature catalogue

The built-in catalogue (`backend/Zentriq.Inventory/Ai/AiSignatures.json`, version shown on *AI Tools › Signature
catalogue*) has 57 signatures in seven categories:

* **AI desktop apps:** ChatGPT, Claude, Microsoft Copilot, Microsoft 365 Copilot, Gemini.
* **AI coding assistants:** Cursor, Windsurf, GitHub Copilot, Continue.
* **Agent runtimes:** Claude Code, Codex CLI, Gemini CLI, Aider, OpenHands, AutoGPT, Goose.
* **Local LLM runtimes:** Ollama, LM Studio, LocalAI, vLLM, llama.cpp, GPT4All, Jan, Hugging Face TGI, NVIDIA Triton, KoboldCpp.
* **Agent frameworks:** LangChain, LangGraph, CrewAI, AutoGen / AG2, Semantic Kernel, LlamaIndex, Haystack, OpenAI Agents
  SDK, Claude Agent SDK, Google ADK, smolagents, Pydantic AI, Mastra, Agno, Letta, DSPy, CAMEL.
* **AI SDKs:** OpenAI, Anthropic, Google Gen AI, Ollama client, Vercel AI SDK, MCP SDK, Transformers.
* **Orchestration:** n8n, Flowise, Dify, Langflow, Open WebUI, AnythingLLM, LibreChat.

The engine is data-driven. Users with *scans.profiles* can add a signature, customise a built-in one (a custom
signature with the same key replaces it), or switch one off — all without an agent or server update.

Detections are recalculated from the stored inventories when you click *Apply to stored inventory*
(`POST /api/v1/ai/reevaluate`); otherwise they update at each device's next inventory. Every change is audited:
`ai_signature.created`, `.updated`, `.deleted`, `.enabled`, `.disabled` and `.reevaluated`.

### Signature format

```json
{
  "key": "ollama",                     // 2–64 lower-case letters, digits, hyphens
  "name": "Ollama", "vendor": "Ollama",
  "category": "local_llm_runtime",     // desktop_assistant | coding_assistant | local_llm_runtime | agent_framework | agent_runtime | orchestration | ai_sdk
  "os": ["windows", "linux", "macos"],
  "confidence": "high",                // high | medium | low
  "signatureVersion": "2026.12.1",
  "software":    [{ "name": "^Ollama( version .*)?$", "publisher": "optional pattern" }],   // installed programs
  "registry":    ["(?i)ollama"],                     // uninstall key names and Store package names
  "packages":    [{ "ecosystem": "pypi", "name": "vllm" }],   // pypi | npm | appx | vscode, exact name
  "executables": ["ollama", "ollama.exe"],            // process file names
  "paths":       ["\\\\AnthropicClaude\\\\"],         // file metadata indicators: executable paths, install folders
  "services":    ["ollama"],                          // Windows service / systemd unit
  "containers":  ["ollama/ollama"],                   // image repository, without tag
  "ports":       [11434],                             // supporting evidence only
  "endpoints": [{
    "port": 11434, "path": "/api/version",
    "contains": "\"version\"",                        // what identifies the answer
    "versionPattern": "\"version\"\\s*:\\s*\"v?([0-9][^\"]*)\"",
    "models": "models[].name",                        // model names in a JSON answer
    "loadedPattern": "\"name\"\\s*:",                 // a loaded / served model: execution observed
    "network": true,                                  // the server may ask it during discovery scans
    "requiresOther": false                            // a generic answer that confirms only with other evidence
  }],
  "versionPattern": "optional pattern for the matched version text"
}
```

All patterns are .NET regular expressions, matched without regard to case, with a 100 ms limit. A signature needs at
least one identifier other than ports.

## API

All endpoints need *assets.view* unless noted.

| Method | Path | |
|---|---|---|
| GET | `/api/v1/ai/summary` | Tiles: applications, AI-enabled endpoints, runtimes (running), frameworks (in use), services (running), running tools, agent instances, new in 7 days, average confidence, last detection; counts by category, status and OS |
| GET | `/api/v1/ai/detections` | Detections with every status flag, version, confidence, models, endpoints, first and last seen |
| GET | `/api/v1/ai/detections/{id}` | One detection with its evidence and history |
| GET | `/api/v1/ai/applications` | Per product: devices, installed, running, executing, network, agent instances, versions |
| GET | `/api/v1/ai/history?days=30` | New, changed and gone detections |
| GET | `/api/v1/ai/packages?ecosystem=pypi&q=` | Packages found on devices |
| GET | `/api/v1/assets/{id}/ai` | A device's detections with evidence, history and package counts |
| GET | `/api/v1/ai/signatures` | Built-in and custom signatures, on / off, devices per signature |
| POST | `/api/v1/ai/signatures/validate` | Checks a signature |
| POST, PUT, DELETE | `/api/v1/ai/signatures[/{key}]` | Custom signatures (*scans.profiles*) |
| POST | `/api/v1/ai/signatures/{key}/enabled` | Switches a signature off or on (*scans.profiles*) |
| POST | `/api/v1/ai/reevaluate` | Applies the catalogue to stored inventories (*scans.profiles*) |

The list endpoints take these filters: `location`, `department`, `deviceType`, `os`, `category`, `vendor`, `q` and
`status`. `status` is one of `installed`, `installed_only`, `running`, `service_registered`, `network_reachable`,
`execution_observed` or `agent_instance`.

## Data model (migration V0059)

| Table | Contents |
|---|---|
| `software_inventory` | New columns `category`, `registry_key`, `user_sid` |
| `software_packages` | Per device: ecosystem, name, version, location, user |
| `ai_signatures` | Custom signatures, and on / off switches of built-in ones |
| `ai_detections` | One row per device, product and source (*inventory* or *network*): name, vendor, category, version, the five status flags, overall status, agent instance, confidence, models, endpoints, signature version, first seen, last seen, last changed |
| `ai_detection_evidence` | Per detection: type, what it shows, detail, confidence |
| `ai_detection_history` | Detected / changed / removed events |

Applications, runtimes, frameworks, services and agent instances are all `ai_detections` rows, told apart by category,
status and `agent_instance`. Scoped users see only the detections of their devices (row-level security).

## Limitations

* **Windows agentless (WinRM)** reads programs, per-user programs of signed-in users, Store apps, processes, services
  and listening ports. Python and Node.js packages, editor extensions, containers and local endpoints need the agent.
* **Per-user Windows programs** are read only for users whose profile is loaded (signed in). Store apps are read for
  every user.
* **Over SSH without root**, other users' process paths, containers (without the docker group) and some packages are not
  visible. With the docker group the account is root-equivalent, so prefer the agent.
* **Node.js packages inside application folders** are looked for by name (`AiNodePackages` in the collector). Global
  packages are all listed. Python packages are all listed.
* **macOS:** desktop app signatures include macOS paths; the macOS collector does not yet read packages, containers or
  endpoints.
* **Execution observed** shows that a framework's environment is in use by a running process, or that a model is
  loaded. It does not show what the agent does.
* **Gemini** has no general Windows desktop app; that signature has medium confidence.
