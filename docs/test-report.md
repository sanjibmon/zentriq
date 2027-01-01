# Test report

Latest: GitHub Actions run 53102856213, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.186` (pre-release, **unsigned**), package version **1.1.1.186**, commit `4dc40da`.
Results: unit + PostgreSQL integration tests **700 PASS** (712, 12 skipped: live SNMP, SSH and AI-installation tests
that need the Linux CI job, where they pass); installer acceptance **111 passed, 0 failed** (10 not run: need hardware,
a domain, a reboot or old Windows); upgrade suites **14/14**; Linux agent on 11 distributions **11/11**; macOS agent
**10/10**; Microsoft Defender scan of every file in every installer (signatures 1.469.66.0) **clean**.

New in build 186: **application shell, navigation and routing** (modernization Phase 2, web console only). Nine
navigation groups with the 34 existing pages, licence rules for each page instead of each group, breadcrumbs, search over
the existing APIs, theme choice, account and notification menus, an icon bar on tablets and a drawer on phones. Each
page's script loads when the page is opened (281 kB loaded first instead of 1,673 kB). All 62 addresses are kept. No API,
database, authentication, permission or licence change.

**Web console results.** ci-quick run 53085440557: frontend unit tests **227/227**, backend **712/712**, license server
**14/14**, **62/62** addresses opened in the browser, design system check with 0 accessibility violations. The run passed at
the fourth attempt; the first three failed only on package servers of Rocky Linux and openSUSE that did not answer.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `941dcb1ed8b3fa01256545363cc387d534179c264f7b6684842aee9fedf4dfd1` |
| Zentriq.msi | `db21836fe5c20d547a6169abb064e1e5b14bce4052289c0c373151e27bab7258` |
| ZentriqAgent-x64.msi | `00017d622951ea5cee53a8cc70b9a64f106adfff33554042ad1f4fe3d8f2f748` |
| zentriq-agent-macos-arm64.pkg | `b86921d3b580dd4379981b83b6da78bb85996e9622a557317a15d39b49c8a0a7` |
| zentriq-agent-macos-x64.pkg | `14c1a41bdd3ae93bd47d1c32c25f73b89b98ce65e4599856b1e58ad610abccf7` |
| Zentriq-1.1.1-msi-offline-kit.zip | `93d666fc220aeab28f308c489209dd32a1ac9ae7545199688f3455ec01d45b86` |
| Zentriq-1.1.1-docs.zip | `7b134b9798562bcd536c13ed8fa0fcfcd61a502a91d29c083e24ac5cdf08f4c6` |
| zentriq-agent-linux-x64.deb | `89c8e98046ca981814fcf116e02c1d09978a84824f5ce0dd3c9abe9fe2f35dc1` |
| zentriq-agent-linux-x64.rpm | `c65134aab6ed522ede180de01378e6fe3ea2cffafc5c1f89b06e3d819ee7bf6b` |
| zentriq-agent-linux-x64.tar.gz | `1f1c598b4cb2385efb729a038708ccbb03c46635be8043e67edb414f6892e123` |
| zentriq-agent-linux-arm64.deb | `4dac3e7f2c58dc8abe5976dc260720c2ce618d8cf0f6f23461b61568f8cfc3c4` |
| zentriq-agent-linux-arm64.rpm | `d1066f2f84afb0040f2add078c3f4ffcbb04e77234c2636a8e1af1526d2c2dd5` |
| zentriq-agent-linux-arm64.tar.gz | `95e0b000185ed3df287047212d6940682b15a2d4aaf4ec8b82132b38bcb89a0d` |

## Build 185

GitHub Actions run 53019014411, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.185` (pre-release, **unsigned**), package version **1.1.1.185**, commit `5005446`.
Results: unit + PostgreSQL integration tests **700 PASS** (712, 12 skipped: live SNMP, SSH and AI-installation tests
that need the Linux CI job, where they pass); installer acceptance **111 passed, 0 failed** (10 not run: need hardware,
a domain, a reboot or old Windows); upgrade suites **14/14**; Linux agent on 11 distributions **11/11**; macOS agent
**10/10**; Microsoft Defender scan of every file in every installer (signatures 1.469.58.0) **clean**.

New in build 185: **design system foundation** (modernization Phase 1, web console only). Central tokens for light and
dark (`frontend/src/styles/tokens.css`, approved palette navy #17334B, blue #2879C7, teal #159B94, background
#F1F5F9), self-hosted Inter 4.000 (weights 400-700, WOFF, OFL 1.1), the existing classes restyled from tokens, new
shared components (buttons, status badges, cards, tabs, form controls, loading / empty / error states, tooltips,
toasts), backward-compatible extensions of DataTable, Field, Modal and Confirm (dialog focus handling), a design-system
gallery for developers and CI (not shipped), and the first frontend tests. No API, database, authentication,
permission, licence, navigation or CSP change. Reference: `docs/design-system.md`.

**Web console results.** ci-quick run 53015065566: frontend unit tests (Vitest, React Testing Library, jsdom, axe-core)
**57/57**; the token contrast test checks 28 text and control pairs in both themes (WCAG 2.2 AA); browser checks of the
gallery (Chromium, light and dark at 1440, 820 and 390 px): **0 axe-core violations** including colour contrast,
**0 px** horizontal overflow, all four Inter weights loaded. The first browser run found four real issues (tab
`aria-controls` without panels, the loading button losing its name, the disabled status pill at 3.5:1, the dark
destructive button at 4.2:1), fixed before this release. Windows: acceptance T23 serves the installed console
(`/assets/index-Cb9L_xHw.js`, the same build); the MSI contains the four Inter files with the build's hashes and
`licenses/Inter-OFL.txt`.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `f78d42ae79a7fa9405aa982aba2f3bde11bbd211f59e07a9cda0d8463adc1609` |
| Zentriq.msi | `f39edbef3686d9a94fdc17bbe74f1a23a3a2b19bfe7de79ce3620043e3fec2e6` |
| ZentriqAgent-x64.msi | `feabd8c79331a39aa9dca3539f80d5547a97e47be22832b90da14d16e086af29` |
| zentriq-agent-macos-arm64.pkg | `65e32d49a50550dcd8879d34c0bb043366181b7f241041f2f5eb3c0de70a783f` |
| zentriq-agent-macos-x64.pkg | `4525a01f2cfb1a6f763de526fdc848c2c6897745b3a51e14c0001154f97e100e` |
| Zentriq-1.1.1-msi-offline-kit.zip | `c1173c4df2e6e1d7c45e29280d05fe0cd624ce13b763d3eacb1a8c1c62b06cae` |
| Zentriq-1.1.1-docs.zip | `a10ca9cef1f2af3626018bab3340f3583c6829e21352975e2224ef94c783497e` |
| zentriq-agent-linux-x64.deb | `cf9a05952e5cf1148ade5e7cfca64405cb333f5d43f843896994f6f8854d8dab` |
| zentriq-agent-linux-x64.rpm | `e4a2e52ccb924d47cb21e5847ba8bab73c39e54fc9168e1d15c592267bb40a4b` |
| zentriq-agent-linux-x64.tar.gz | `415f56199c5995501074706d1bd8c8c69165ad27a67275d7050cabdd69bd5b83` |
| zentriq-agent-linux-arm64.deb | `99bea80407cdc4e585f12598d6858bc62c28526540c21dca3572c8b7862db986` |
| zentriq-agent-linux-arm64.rpm | `cb8f622b459580e6e9aca61da2ff2980e313aa6d1e65fdc8e67946ab86590805` |
| zentriq-agent-linux-arm64.tar.gz | `f0c07343bd55fc9d51683557622688cfb30723144dcb1ce529ce59b7f2c65ecd` |

## Build 184

GitHub Actions run 52724891088, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.184` (pre-release, **unsigned**), package version **1.1.1.184**, commit `3bfbe73`.
Results: unit + PostgreSQL integration tests **700 PASS** (712, 12 skipped: live SNMP, SSH and AI-installation tests
that need the Linux CI job, where they pass); installer acceptance **111 passed, 0 failed** (10 not run: need hardware,
a domain, a reboot or old Windows); upgrade suites **14/14** (schema 61); Linux agent on 11 distributions **11/11**;
macOS agent **10/10**; Microsoft Defender scan of every file in every installer (signatures 1.469.37.0) **clean**.

Builds 181 to 183 were not published: each failed only on the new acceptance test T120, every time because of the
test script (a credential variable used before it was set; the first-discovery entry outside the newest 500 history
entries; PowerShell's array `Item` property hiding the entries being filtered). In each, the other 110 tests passed,
and in 182 and 183 the repeated scans already matched the existing asset.

New in build 184: **Enterprise asset intelligence, deduplication and reconciliation** (Phase 7). One identity resolver
for agents, credentialed scans and discovery weighs the agent identity, hardware UUID, serial (per manufacturer),
globally unique MACs, make and model, name and address; different hardware vetoes a match; an IP address alone never
identifies a known device (short-term evidence for 24 hours only after an adapter or the device's own inventory tied
it to the device); unclear evidence creates a record for review and is never merged. The automatic duplicate clean-up
merges only on conclusive evidence (same serial or globally unique adapter); records that share only a name become
review items, and "different devices" / "replacement" decisions are kept. New: IP and MAC history with first and last
seen, identities with last seen, a timeline per device (discovery, hardware, OS, software, network, AI applications,
agent, identity, status, lifecycle), a relationships view (host / VMs, switch ports, interfaces and addresses,
software, AI applications, agents, replacements, merged records), four scores with their reasons (identification
confidence, inventory completeness, discovery freshness, agent health), the **Asset Reconciliation** page (new,
updated, duplicate candidates, unknown devices, changed IPs, changed hardware, stale inventory) with a side-by-side
review (merge, different devices, replacement, dismiss; audited as `asset.identity_review`) and the device tab
*Identity & history*. Migration V0061 upgrades existing data (address history backfilled).

**Windows results** (acceptance T120, the agent's own machine): two discovery scans of it without credentials matched
the agent's asset (assets 1 → 1); identities agent, full name, MAC, serial, hardware UUID; scores identification 100,
completeness 89, freshness 100, agent health 100, each with reasons; history and relationships (agent, software,
interfaces) present; two records that share only a name were grouped as *needs review*, raised as a duplicate
candidate, decided "different devices" (audited, in both histories) and not asked again; reconciliation summary and
lists answer. T28 (WinRM scan after the agent) still updates the agent's asset (assets 1 → 1); T47 / T79 agent updates
pass with signed orders.

**Linux results** (ci-quick, live): five machines answering on one address (127.0.0.1, one SSH port each: the Ubuntu
runner, Debian 12, Rocky 9, Alma 9, openSUSE Leap 15.6), each inventoried twice over SSH: **5 assets, no duplicates,
no merges**; the second pass updated each (runner by hardware UUID, 100 %; containers by name, 65 %). The first run
of this test found a real defect: Docker containers report their host's hardware UUID, which merged a container into
the host. Containers are now never identified by the host's UUID or serial. Unit tests cover multiple addresses and
adapters, DHCP changes, duplicate host names, MAC changes, cloned VMs (with and without the agent identity), device and
mainboard replacement, agent reinstalls, placeholders, containers and the four scores; PostgreSQL tests cover repeated
scans, address and change history, ambiguous matches, merge and "different devices" decisions.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `91484a9a13af6f9c4b8480470ce957f08541545176841194bd161783dce955d1` |
| Zentriq.msi | `fe436f9da13810a7810c8676e182f7a1e1623621875a78d913397bb573d810eb` |
| ZentriqAgent-x64.msi | `c700467cf3c8fd0cfc24caf9eaba7119a63faf7d2cda5ad71c3f98174efc8055` |
| zentriq-agent-macos-arm64.pkg | `53b93f2b8c19af111145c2befd67d45b47864715987f79130438997867305a04` |
| zentriq-agent-macos-x64.pkg | `b0225f900150dafae1f5d6e51f49c753aeabb14fc18ae693f48eaa48868219b4` |
| Zentriq-1.1.1-msi-offline-kit.zip | `e678eac116d168f0446234910ba312eeb389242a90b9d92ce2739385a382de7a` |
| Zentriq-1.1.1-docs.zip | `2a5526690c7ef71eebcd8166735eb905770e826ff63647e818595c8a23d02398` |
| zentriq-agent-linux-x64.deb | `ceb7e7ed6947d72b908c15be7c8cafcd10bd4b21b23bb2cdc14355c41d36bc8d` |
| zentriq-agent-linux-x64.rpm | `e3c5b52861be2039c8b52ddf27d5630fac90836851ccf7238266d852d80d69aa` |
| zentriq-agent-linux-x64.tar.gz | `ba6e13b3b8e715b41faee6085515a862e836cf10389dee4822f49e56987b2aa4` |
| zentriq-agent-linux-arm64.deb | `c1a715001b15bdb4cee853a5aff1d0506baef286f03b53a5067f13402be7edbd` |
| zentriq-agent-linux-arm64.rpm | `888c1fa6886ed6ca365358d22e444038d9a3ef21fb1615d464afb80c10717a6b` |
| zentriq-agent-linux-arm64.tar.gz | `42a4925b9af8e726aaf7b6ad6e5cfbe21857cb93dd8a7084acbde2405d61ab34` |

## Build 180

GitHub Actions run 52596365864, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time and an Ubuntu job for the Linux agent. Release: `v1.1.1-build.180`
(pre-release, **unsigned**), package version **1.1.1.180**, commit `5b11492`.
Results: unit + PostgreSQL integration tests **687 PASS** (698, 11 skipped: live SNMP, SSH and AI-installation tests that
need the Linux CI job, where they pass); installer acceptance **110 passed, 0 failed** (10 not run: need hardware, a
domain, a reboot or old Windows); upgrade suites **14/14** (schema 60); Linux agent on 11 distributions **11/11**;
Microsoft Defender scan of every file in every installer (signatures 1.469.20.0) **clean**. **macOS agent: not built in
this run** (the macOS job got no GitHub runner and was cancelled before starting), so the two macOS packages are not
attached to this release; the macOS agent code is unchanged since build 176, where its 10 tests passed.

Builds 177 to 179 were not published: 177 and 178 showed that signed update orders failed with this installation's
ECDSA P-384 agent CA (agents refused every update, acceptance T47/T79); fixed in 178 and confirmed by T47/T79 in 179.
179 then failed only on a test-script issue in the new T119 check (reading empty lists in PowerShell), fixed in 180.

New in build 180: **Enterprise endpoint agent enhancement** (Phase 6), built on the existing agent (no second agent).
Agents send a health report with each check-in (last inventory run, its duration and size, inventory section errors,
upload errors, offline buffer, memory, free space, log warnings and errors, device clock, refused updates). The server
evaluates each agent as healthy, warning, unhealthy, offline or never connected, with the reasons, and the inventory
synchronisation as in sync, due, stale, failed, buffered on the device or never. Health changes are audited
(`agent.health`), and so are inventory uploads the server refuses. The *Agents* page shows registered, online, offline,
unhealthy and outdated agents, inventory sync, the version distribution and the most common problems, with health and
sync columns, filters and each agent's endpoint identity (agent ID, certificate thumbprint, serial number, SMBIOS
UUID); `GET /api/v1/agents/summary` gives the same totals. While the server cannot be reached, the agent collects the
inventory when it is due, keeps it on the device and sends it on reconnect. Update orders are signed with the
installation's agent CA; the Windows agent checks the signature against the CA that issued its own certificate before
it downloads anything, then checks the SHA-256 and the Authenticode publisher as before. Inventory collection stays
read-only. The existing console-started actions (deployment, patching, scripts, service control, uninstall) are
unchanged, as agreed.

**Windows results** (acceptance, the agent on this Windows Server 2022): T119 stopped the server to simulate a network
interruption; the agent kept a 20 KB inventory on the device, and sent it when the server came
back. The agent was then *healthy* and *in sync* with no problems or warnings, and the collection took 1.4 s. The
summary showed 1 registered, 1 online, 0 unhealthy, and the endpoint identity had serial number and SMBIOS UUID. T47 and
T79: console-requested and automatic agent updates were accepted with the new signed orders (1.1.1.180 → 1.1.2.180 in
place). Install, enrollment, silent/MSI/GPO-style install, mTLS (connections without a client certificate refused,
console paths not served on the agent port, TLS 1.0/1.1 refused), uninstall and tamper protection are covered by the
existing acceptance tests, all passed.

**Linux results**: the Linux agent passed on 11 distributions. It sends the same health report and now also keeps an
inventory while the server is unreachable. Its offline buffering and health have unit-test coverage only; there is no
live interruption test on Linux yet. Update-order signatures are checked by the Windows agent only; Linux agents are
updated by package and are not affected. Unit tests cover the health and sync rules (in sync, due, stale, failed,
buffered, never, offline, revoked, certificate, clock and collector cases), signature accept/reject cases with an
ECDSA CA created as setup creates it and an RSA CA, the health tracker, and stored health, audited transitions and the
dashboard list in PostgreSQL.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `251d7c57720fccedbaca5c9757fc2ff78739f366689458a8d5b5ef3bb3426808` |
| Zentriq.msi | `ee6d06a357df2226f672c57489505ce1339f0b425a31a2f1aa879c421e3b9822` |
| ZentriqAgent-x64.msi | `8f03917bbe6f41894e9ba5bfbb91a3fc868be9b7e7eb9e6b7a7becfdb014286d` |
| Zentriq-1.1.1-msi-offline-kit.zip | `1470324cc0895474300359ecb998d25af4e0c57042391c847f1b802984484a33` |
| Zentriq-1.1.1-docs.zip | `aac831080fe78ac51b073bbf11dafc1e0e02dabddf65f24ee47e8eb5671d82ff` |
| zentriq-agent-linux-x64.deb | `b6b65f2d33da4c5d9170498576dfeac850018818192ff4e33f7e65ce5925d4ba` |
| zentriq-agent-linux-x64.rpm | `23a7675880e92293efc4dc62ce8ee536181cd17099627246c5364b6fc1a36314` |
| zentriq-agent-linux-x64.tar.gz | `67a7565752729cfb6cdefb4ac68f2e25952ef9d6d89eea803eb8222c95d3f5e2` |
| zentriq-agent-linux-arm64.deb | `07281e11f15a67224d90ef9491e4d7baef186c4c9776c76107a02769c041f222` |
| zentriq-agent-linux-arm64.rpm | `73efc974e47a9bcc3cb9b7592005049138bfb4f4cbb11090ec99adf82d609dac` |
| zentriq-agent-linux-arm64.tar.gz | `9ca97a801291c766e85630f7e2c5c66744fabf89fe2ea63caf7af69b3eb3d02e` |

## Build 176

GitHub Actions run 51994682404, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.176` (pre-release, **unsigned**), package version **1.1.1.176**, commit `dfd4a45`.
Results: unit + PostgreSQL integration tests **674 PASS** (685, 11 skipped: live SNMP, SSH and AI-installation tests
that need the Linux CI job, where they pass); installer acceptance **109 passed, 0 failed** (10 not run: need hardware,
a domain, a reboot or old Windows); upgrade suites **14/14** (schema 59); Linux agent on 11 distributions **11/11**;
macOS agent **10/10**; Microsoft Defender scan of every file in every installer (signatures 1.467.186.0) **clean**.

New in build 176: **AI Tools — software intelligence and AI agent discovery** (Phase 5). A new section after Software
Inventory: AI desktop apps, coding assistants, local LLM runtimes, agent frameworks, agent runtimes and AI orchestration
platforms with installed / service registered / network reachable / running / execution observed flags, evidence,
confidence and history; a configurable signature catalogue (57 built-in signatures; custom signatures and switches
without agent or server updates). Collectors add per-user Windows programs, Store apps, listening ports, Python and
Node.js packages, editor extensions, containers and loopback AI endpoints; discovery adds the *AI services* port profile
with identification-only network probes. Software Inventory gains categories. A library, an open port, a desktop app or
a host name alone is never reported as an active agent.

**Windows results** (acceptance T118, the agent on this Windows Server 2022, controlled installations): LangChain in a
virtual environment with a running Python process → *execution observed* (89 %), LangGraph in the user's site-packages
→ *installed* (85 %), Claude Code installed with npm → *installed* (85 %); 80 Python, 3 Node.js and 34 Store-app
packages read; no desktop app or library classified as an agent; console filters, detection history and software
categories checked; a custom signature validated, applied to the stored inventory and removed (audited).

**Linux results** (ci-quick, controlled installations on the Ubuntu runner, collector commands and network probe run
live): 8 of 8 cases correct — Claude Code installed not running; n8n running and reachable; GPT4All installed not
running; Ollama running with a loaded model (version and model list from its local API); LangGraph installed only;
LangChain used by a running process (execution observed); Ollama and n8n identified over the network by their answers;
open ports without an AI service gave nothing. False negatives: none. False positives: none (the first run reported
Ollama's own `llama-server` worker as llama.cpp; worker processes are now folded into their runtime). Unit tests cover
the seven acceptance situations and the four never-rules.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `579409757c35a381dd22dbb9046d8ef21337a78302cc6327176597749b0d1a8b` |
| Zentriq.msi | `99c1bb2be1f8e3fdc8cda25622ff431f06277e44023964286cb260fdd6e32c27` |
| ZentriqAgent-x64.msi | `fa30b4da06b0f00d0ee3a7c6f872f5f2c695bbd5b6e61bba2f193f869bbbdbd7` |
| zentriq-agent-macos-arm64.pkg | `f572cf9956f589b44ed07643f220ffd218a0e05e13e70ea5b01e03b08198caaa` |
| zentriq-agent-macos-x64.pkg | `671cf8fd1757a233c2006112c1fc7060d3313bd9b432840d138821050a68a105` |
| zentriq-agent-linux-x64.deb | `19817b0472f3897abab19917f7875dce5796620bdcd4835e5a1146b27784f5e1` |
| zentriq-agent-linux-x64.rpm | `323872218d75c6d9e99b3fde845ce47dcd3ad62a96a0318a93538ce61517af82` |
| zentriq-agent-linux-x64.tar.gz | `3476a22c3a531652a513c15e825e9125da3671869b37f6e925cadf225fdfacf0` |
| zentriq-agent-linux-arm64.deb | `1d01c15249d5c33b676aadaee4e9da8c6d498a43bf4f4d18aad5c81f414953b3` |
| zentriq-agent-linux-arm64.rpm | `93b3f11236f51ed47b52b7d6c46f0ab588e3643db5712c3f90b5d5327fc84e08` |
| zentriq-agent-linux-arm64.tar.gz | `2021b2df57d635c1d3fafa5b9c8925baf3013ffb0b5c836e9a79f180604b1ae5` |
| Zentriq-1.1.1-msi-offline-kit.zip | `9e74894e0325974950822f3b377433fa1fab5cd8152195b17cfb5816a6e0d679` |
| Zentriq-1.1.1-docs.zip | `1a5ff7a1a739c1825a5c2d01a00362117ba05c5e2d72d9ed84b4ec973621011e` |

## Build 175

GitHub Actions run 51974483913, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.175` (pre-release, **unsigned**), package version **1.1.1.175**, commit `74a5b86`.
Results: unit + PostgreSQL integration tests **642 PASS** (652, 10 skipped: live SNMP and SSH tests that need the
simulators and SSH servers of the Linux CI job, where they pass); installer acceptance **108 passed, 0 failed** (10 not
run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 58); Linux agent on 11
distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every installer (signatures
1.467.184.0) **clean**.

New in build 175: **authenticated deep Windows and Linux inventory** (Phase 4). Windows: processes (no command lines),
Task Scheduler tasks, the account, path and PID of each service, software install folders, the virtual platform, and
Hyper-V hosts with their VMs (linked to each guest's own record by BIOS UUID, never duplicated). Linux: processes,
systemd unit-file state, timers and cron.d, rpm install times, Proxmox / KVM / Xen hosts, optional `sudo -n` for the
serial number and BIOS UUID. A per-scan credential lock-out guard (`discovery.max_credential_failures`, default 10), a
`scan.credential_use` audit event per credential, and SSH host keys pinned per host and port.

**Windows results** (acceptance T117, WinRM to this Windows Server 2022 with the T28 administrator credential): Windows
Server 2022 Datacenter 10.0.20348.6019, ServerDatacenter, Microsoft Corporation Virtual Machine; 74 applications (22
with an install folder), 244 services, 160 processes, 164 scheduled tasks; platform Hyper-V; a repeat scan gave the same
device, software and services; a wrong account gave auth_failed, the scan completed, the inventory was unchanged and
the use was audited; a standard (non-administrator) user gave auth_failed (informational). Unit fixtures: Windows 10,
11, Server 2016, 2019, 2022 and 2025; Hyper-V host; least-privilege partial inventory; repeatability.

**Linux results** (ci-quick, live over SSH, each target collected twice with identical results): Ubuntu 26.04.1 runner
with systemd (1230 packages, 221 services, 227 processes, 21 timers / cron entries, serial and UUID through `sudo -n`);
Debian 12 (169 packages), Rocky Linux 9.9 (166, rpm install times), AlmaLinux 9.9 (171) and openSUSE Leap 15.6 (174)
containers (no systemd, so no services). A wrong password was auth_failed with no data and the guard stopped retrying
after 2; a changed host key was refused before the password was sent; an unreachable port timed out. Unit fixtures:
Ubuntu, Debian, RHEL, Rocky, Alma, CentOS Stream, SLES; Proxmox and KVM hosts.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `f120c019b385bf87aa38ab2f717879e2a2f5e5276d967cf446de36fde786586a` |
| Zentriq.msi | `705b428307d0721794870a3fc8d8aef321092e38d11f6f4fc2e826635841385f` |
| ZentriqAgent-x64.msi | `19c6e1ea66215b5b690d1e4ee134e419f5861f797e7999804c6d162e6821e6cf` |
| zentriq-agent-macos-arm64.pkg | `19e7a5e20f531f8d96d199d97a6c8b16d5b2fbcf26bed0a76fbea364fae04ad7` |
| zentriq-agent-macos-x64.pkg | `4f11521abfe1bf2ebea082328908fbc8566d2d0c852940522bf1888d22e0a26b` |
| zentriq-agent-linux-x64.deb | `5d072beab8de6e16d91c807edc2c705acb325727c41c9016bdb14bb7c71feddc` |
| zentriq-agent-linux-x64.rpm | `7561d37b47864e6b69635687dd73b2d73516825740adc439a77bfd2ccc9f11fb` |
| zentriq-agent-linux-x64.tar.gz | `8851b2601d7686c27cff56c3489615904e8e5c0ded3019baf1efad3a1fe2941c` |
| zentriq-agent-linux-arm64.deb | `74ea0fc0327ba03651faab872b94e7949fd3bd2892aeae1df69b98efc0ebd9b2` |
| zentriq-agent-linux-arm64.rpm | `e9ffda5b8609aa66db85b662f1506ffcb6419321f6762d6f82ba8aee91bded67` |
| zentriq-agent-linux-arm64.tar.gz | `26da089c8b5acfa29a8c2a05fedc0555cd3f1b664c6aebce58594a24fd8c6316` |
| Zentriq-1.1.1-msi-offline-kit.zip | `3df378306783b58d3ccaaa24c58f1ab59ba0c0a8536dba78f8ba6b469566851d` |
| Zentriq-1.1.1-docs.zip | `40d0a9f0d7a842b6d41775412fa87ff05fe88bc106620fa756fa4b6842b93df0` |

## Build 174

GitHub Actions run 51954065065, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.174` (pre-release, **unsigned**), package version **1.1.1.174**, commit `9059d78`.
Results: unit + PostgreSQL integration tests **610 PASS** (616, 6 skipped: live SNMP tests that need the simulators
of the Linux CI job); installer acceptance **107 passed, 0 failed** (10 not run: need hardware, a domain, a reboot or
old Windows); upgrade suites **14/14** (schema 57); Linux agent on 11 distributions **11/11**; macOS agent **10/10**;
Microsoft Defender scan of every file in every installer (signatures 1.467.182.0) **clean**.

New in build 174: **network infrastructure and topology** (Phase 3). SNMP v1 credentials besides v2c and v3; SNMPv3
with MD5, SHA-1, SHA-256/384/512 authentication, DES, 3DES, AES-128/192/256 privacy and a context name, with clear
messages for an unknown user, a wrong key or a wrong privacy protocol. 22 built-in **vendor profiles** (Cisco,
HPE/Aruba, Juniper, Fortinet, Palo Alto, MikroTik, Ubiquiti, Dell, Arista, Extreme, Huawei, F5, Citrix, SonicWall,
Check Point, Synology, NetApp and generic VPN, wireless, NAS, SAN and load-balancer profiles) matched by sysObjectID
and sysDescr, plus custom profiles. VLAN membership per port (Q-BRIDGE, Cisco trunks), access points of wireless
controllers, and a **topology** of evidence-backed links (LLDP / CDP from one or both sides, controller tables, MAC
tables) with confidence, VLANs and filters by VLAN, subnet and location. New device types SAN and VPN appliance.
Tests: Release174Tests (unit, PostgreSQL topology, snmpsim vendor devices over v1 / v2c / v3 authNoPriv and SHA-512,
Net-SNMP snmpd authPriv SHA-1 / SHA-256 / SHA-512 with AES-128 including wrong key and wrong user) and acceptance
**T116** (SNMP v1 and v3 SHA-512 / AES-256 credentials stored and never returned, bad options refused, 22 profiles,
9 product lines identified, a custom profile validated, matched and removed, topology API filters). AES-192/256, DES
and 3DES and real vendor hardware were not tested live; vendor object IDs were checked against simulated data.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `96cfa96853aa7d6f18cb6079b48fc2fff1a36fcd16fed1c25da67f61b56b591d` |
| Zentriq.msi | `b6dfb5885af96a1541758e3e1a4890cca3de38e43bed4d0a4cf828de66f6297b` |
| ZentriqAgent-x64.msi | `1b81969476996bf57821176acc915436c89eae413eff793c80ecf234393b6127` |
| zentriq-agent-macos-arm64.pkg | `3ed88e93b51434e1d9e4949e60457a5fac721fb06f44c2a323c7bbb6302dd9e9` |
| zentriq-agent-macos-x64.pkg | `6dcf2cd74020d90f3f83dbbe946c2890784351be04fc76e93db45492ee66a68c` |
| zentriq-agent-linux-x64.deb | `a78b5b96cf683a831ef63634370438ac17dba537e055a9f8fc33c564a69d9ad9` |
| zentriq-agent-linux-x64.rpm | `1c9df1ce24b147ad2e439172d9b98ef8f6a732d4cc597104bc7847cfaf869e2e` |
| zentriq-agent-linux-x64.tar.gz | `381f1a2f707e6afa33510e6f0939a71568f43703b99e70e0410d94694b4ae991` |
| zentriq-agent-linux-arm64.deb | `d01a47a1d9b21c221d1272ab7e769b6c948adfd9de526880d9ccd63abd369339` |
| zentriq-agent-linux-arm64.rpm | `a56b1dd0672ce9f8ef59a60c9dd47a41f0252d75cdc3a585b8059e806430bbe4` |
| zentriq-agent-linux-arm64.tar.gz | `ab15692bb9a93431a44035120dca4c3539955cd815fb1c4fbfe963b65b8a4499` |
| Zentriq-1.1.1-msi-offline-kit.zip | `8f132c7947bea7d16c63b799718c5c2e894496a68d193f908a724586c7aaa5b5` |
| Zentriq-1.1.1-docs.zip | `afa1fdb1fead2099926150187f916ad145f58dd7a513d49d884e316327731250` |

## Build 173

GitHub Actions run 51927980395, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.173` (pre-release, **unsigned**), package version **1.1.1.173**, commit `45cfab8`.
Results: unit + PostgreSQL integration tests **601 PASS** (603, 2 skipped); installer acceptance **106 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 56);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.467.180.0) **clean**.

New in build 173: the **universal IP discovery engine** (Phase 1). Every address is probed with ICMP, TCP, UDP
(SNMP, NetBIOS, mDNS, SSDP, DNS, NTP), the ARP table, DNS and reverse DNS and HTTP(S) identification at the same
time, plus one mDNS/SSDP query of the local segment. Each address gets a reachability (online, partially identified,
filtered, unresponsive, offline, discovery error) with methods, response time, ports, services, host name, MAC, first
and last seen; blocked ping never makes a device offline. Built-in and custom **port profiles** (Standard, Quick,
Infrastructure, Servers), saved **network ranges** with location, VLAN and segment, **scheduled profiles** (hourly,
daily, weekly), MAC-first device matching (an IP address is evidence only), batched cancel, resumable scans, scan
retention and new indexes. New tests: Release173Tests (unit and PostgreSQL) and acceptance **T115** (two ranges in
one scan, a port 9100 service identified, found with ping and UDP off, 6 unrouted addresses unresponsive, no
duplicate asset, cancel of a /24 keeps 254 results, worker restart during a /25 scan resumes and completes 126).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `6a7a659be8700402701be86730786c55ba844f0a3831a6e972723bf16048d867` |
| Zentriq.msi | `3fab98d90b05f63a1026cd26667af32b93d66d88a7711109873b7d3de1da5013` |
| ZentriqAgent-x64.msi | `66a53a16365481b2299d5d120b928625993b3cae60b2ff888b9f2aa8d8541cb7` |
| zentriq-agent-macos-arm64.pkg | `81e5205c3b4bed275cc256cb3ba1265ecddc02215cd044d98723f0c938944ebf` |
| zentriq-agent-macos-x64.pkg | `598bcd7a5b73fec47ee7fce37ab5b25bad6d7adc7c8f3febc4cc61dc29f2baef` |
| zentriq-agent-linux-x64.deb | `54acf6bec7fd82090744300d33849d223292464558f5603b99788ac3fc851708` |
| zentriq-agent-linux-x64.rpm | `f00a6bb64a3a0e080f230da30907530d7bc3b3108efec22cda13cb1a3f0eab22` |
| zentriq-agent-linux-x64.tar.gz | `603df856e6425a895e46272917b1585b8ca2970346ceae19f552427d24011b9c` |
| zentriq-agent-linux-arm64.deb | `6a79b388d7f0f2e4db2bec95840f8890b077820f9815eea4522b05047ad896ad` |
| zentriq-agent-linux-arm64.rpm | `4c65299b437b58693d104506517632c14b6100dd4abd9e5baf0b303d0aea46ae` |
| zentriq-agent-linux-arm64.tar.gz | `413af5ce5d1ca3abec068fc80d5b6ae28a177fab7bc94ece2eba34a1fb137b52` |
| Zentriq-1.1.1-msi-offline-kit.zip | `f7c5cb62e967b913313395263a032c78ebb9afd44126f01105053d40ee2415ae` |
| Zentriq-1.1.1-docs.zip | `829426e0c185a51f5e614b5d9953b1f55c2b0edd60e5ba304203ce8790152fd7` |

## Build 172

GitHub Actions run 49075041250, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.172` (pre-release, **unsigned**), package version **1.1.1.172**, commit `3122c0f`.
Results: unit + PostgreSQL integration tests **589 PASS** (591, 2 skipped); installer acceptance **105 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 55);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.465.72.0) **clean**.

New in build 172: easier device browsing. **Agent column** in IT Asset Inventory: each device shows **Installed**
(with the agent version; the tooltip gives the install date and health) or **Not installed** (inventory comes from
scans), so devices found by a scan that still need the agent stand out, and the column can be filtered. **Previous /
Next on a device's page**: a device opened from the inventory list shows Previous and Next buttons and its position
(for example 7 of 120) to move device by device through the same filtered, sorted list, crossing page boundaries;
the list's own page buttons are unchanged.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `94eac6f6f48f4cac1133af3e34dec0f9602a4b410226f0acb59111867685e1f7` |
| Zentriq.msi | `92efb182cff5b78f9c09d20bd8f0dd9e53073e9e97aebdda18833f17db25dae8` |
| ZentriqAgent-x64.msi | `58cdf20306b831a42d4bc505621dfd9713d03d99fc4551d9dc41e894ac302bef` |
| zentriq-agent-macos-arm64.pkg | `df7ce94ef2fb786d26768bb0ceba735baecf82cc27d69f8e1ae92e920e3d8537` |
| zentriq-agent-macos-x64.pkg | `868671855a3af4f0d659f735ad0d45b8d64bf5b6ee5de22921c5ce41ed63f707` |
| zentriq-agent-linux-x64.deb | `ab5e9c23e903e5b3bf31063f54287d8b2c0b33cd07b32c6aea33e6fe8eea8542` |
| zentriq-agent-linux-x64.rpm | `be2c2defa3d73bab2080f2d2c4649c7b6f10840fe155d07ed640fb0d192035aa` |
| zentriq-agent-linux-x64.tar.gz | `6e1629eb5dc85f2db0a3ca899329ece63a5ef271edc24df05cdc9941020c9720` |
| zentriq-agent-linux-arm64.deb | `ea07e1a4656b8d7046cfb7f43f9ce085c036b861caff2c302ba0c3b35fd33e07` |
| zentriq-agent-linux-arm64.rpm | `f12cc2cb64eabbdf1ac233aafee0673324a5cdc194400591ef588ee1aebc560b` |
| zentriq-agent-linux-arm64.tar.gz | `18bb20cc5a38200ed701d2f85457f0b12d88df928f9cdc84cc7d2b5f670d7e67` |
| Zentriq-1.1.1-msi-offline-kit.zip | `f44c1a8bd7d43f4ab237a6492c349ab5c3c8c0492295bd0e8d447ada18a86e2d` |
| Zentriq-1.1.1-docs.zip | `4f97c6a9f2bfe72802af59b311375495945a399f0d621426f0bcadaca11b3a64` |

## Build 171

GitHub Actions run 48988933853, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.171` (pre-release, **unsigned**), package version **1.1.1.171**, commit `069452a`.
Results: unit + PostgreSQL integration tests **589 PASS** (591, 2 skipped); installer acceptance **105 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 55);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.465.62.0) **clean**.

New in build 171: choosing devices. **Install on chosen devices of one update**: in Patch Management, Missing
Updates, an update's device list now has a checkbox on each device that still misses or failed the update, a Find
box, quick selections (all missing, failed, or the devices found) and **Install On Selected**, next to Install On
All. **Type-ahead device search**: wherever devices are picked by name (Devices I choose in the Install and Deploy
dialogs, scripts, deployment groups and packages, patch staging, accessories), matching device names are suggested
from the first letter typed, with the IP address, operating system and department shown, keyboard selection, and
devices already chosen left out.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `3b2965f6c68b919c9a75d1d29d3402276259ea183f1b4c2007fca02c6e6d2565` |
| Zentriq.msi | `572bc5c0f9b4f5a5d7ef3d3add5875c65e4e350324be290efebffe80176bf834` |
| ZentriqAgent-x64.msi | `8c07ef98d00f7ea4e776ba6268b2a8a3bb551d2a8ee38c9ef2df45da03ae05f9` |
| zentriq-agent-macos-arm64.pkg | `0249ea66da39c407b83bd3e8826af0e21fd4eeb376438e86aa9ef59f3592bec4` |
| zentriq-agent-macos-x64.pkg | `be1346c1e3d989dfcd0f791c1c7598af0ed870c86a4cdcb680d0a877a69c7a4d` |
| zentriq-agent-linux-x64.deb | `1dc48e8674af6db56c23a1bb9812caf664100fdd02d36907a1fe6db15a193b5c` |
| zentriq-agent-linux-x64.rpm | `f23a03a11f3f9fbe1c0a9de1b10fe33a894989ee054186d2a21e210fa78c7db8` |
| zentriq-agent-linux-x64.tar.gz | `22b35f466e2c78833f95f6c27cab6ed80e87dd4f52da86892551d53510c8c350` |
| zentriq-agent-linux-arm64.deb | `8e30484e9d97a0f06a6edf5291e35e915c37e40868f202ebf667de02aaffad7c` |
| zentriq-agent-linux-arm64.rpm | `d1a67b97159579328c509d4ef88804636dc6942aa362817597b24a4e526f1ca5` |
| zentriq-agent-linux-arm64.tar.gz | `1e78a3b1c87efac0439bffc89e5737d5e329baca066009ad845744637bdb8db2` |
| Zentriq-1.1.1-msi-offline-kit.zip | `bb2902ec68c9ee48377cb5f8ae2d2ab641da0c3a749e374f1a9221c23809c3bf` |
| Zentriq-1.1.1-docs.zip | `a78bb793ec4adc6751fab060ca52b0d38a72a476bf87f3c527d5586219d3850d` |

## Build 170

GitHub Actions run 48964623188, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.170` (pre-release, **unsigned**), package version **1.1.1.170**, commit `aa6d2aa`.
Results: unit + PostgreSQL integration tests **589 PASS** (591, 2 skipped); installer acceptance **105 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 55);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.465.58.0) **clean**.

New in builds 169 and 170: offline ranges, column filters, repeat patching and Refresh everywhere. **Devices
offline**: the dashboard has a Devices offline chart (more than 7, 15, 30, 60 and 90 days, each opening the asset
list with that filter); the asset list filters by the same ranges; the reports have **Devices offline by time** and
**Devices offline more than 7/15/30/60/90 days** (the old 30+ days report keeps its schedules and pins) and an
**Offline for** column. **Column filters**: every list has a filter button in each column header to pick the values
to show, with the active filters shown above the list. **Patch again**: a patch deployment's device list lets you
select devices (all, failed or not done) and patch them again with the same updates or everything they still miss
(T114). Dashboard Customize puts the Add a Saved Report picker at the top; Refresh now also reloads saved-report
widgets, the print pages and My Account. Build 169's release stopped at the package audit (new advisories for
Microsoft.Extensions.Identity.Core and System.Text.Json, fixed by moving to 10.0.16; ci-quick now runs the same audit).
The Windows release no longer waits for a Mac runner: without one it is published without Mac packages and says so.
Build 170's first attempt failed on openSUSE only, where zypper reported a repository refresh error (106) after
installing the agent; the failed job was re-run and passed, and the test now accepts 106 when the package is
installed.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `16ea5bcf6c3667ec790a96a2052649451c6a6e5db062f88165cba69f30e694ce` |
| Zentriq.msi | `f1aac4ea8938e9cd5730fc4cd826f1a44ce4ed0db976f036826e841002d2f08d` |
| ZentriqAgent-x64.msi | `bbca4f54c4d561aa29abd0f8ab969e11ac7a3f4f1b888972b9b34b45a52f2fa0` |
| zentriq-agent-macos-arm64.pkg | `d040c711368c32542f54df5ae7fb4f98702c835daf3175b851f5a87005d56cc5` |
| zentriq-agent-macos-x64.pkg | `2638cdb20a46cb903bba6ca4d1e4c2fe6885e31c17e368349810ec028ab04187` |
| zentriq-agent-linux-x64.deb | `fb6700c6141fcb0fbed83e42eda6e1221734f134b7580716ddfb655014ffa65c` |
| zentriq-agent-linux-x64.rpm | `e8a6a95a4a457c8e55999f5b518bf0824ef8f5c826ce00cdd8faf2238c26973c` |
| zentriq-agent-linux-x64.tar.gz | `c0ab7286948247d4e3ec88e29df94cec7ad92f40b587957aa92aae9bbbcd91b3` |
| zentriq-agent-linux-arm64.deb | `cc91e8a69b613a5e4e33036a4dc33cee12c1949fb36790e2acfe7aac37350db6` |
| zentriq-agent-linux-arm64.rpm | `1098718823fbe2b3c1995cf7c36f1dcd666a309f7fdfa3ef5dc6581a171c574f` |
| zentriq-agent-linux-arm64.tar.gz | `9ca983978b0aaf10f33b024d61710410406e97c3e82beadf68a7a22b3f52d3f5` |
| Zentriq-1.1.1-msi-offline-kit.zip | `36faea398f7ba6b4973ab71839ca0a234d0758ddeea0481ecc26a3771c259138` |
| Zentriq-1.1.1-docs.zip | `72a381a34414f7eafd594b3db975cf467791f7204cc282bcaf15760a4a73c752` |

## Build 168

GitHub Actions run 48262706708, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.168` (pre-release, **unsigned**), package version **1.1.1.168**, commit `73e22d7`.
Results: unit + PostgreSQL integration tests **587 PASS** (589, 2 skipped); installer acceptance **104 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 54);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.465.8.0) **clean**.

New in builds 165 to 168: remediation from Vulnerability Management, a customizable Executive Summary and SSO Login.
**Remediate** (Vulnerability Management → Remediation plan): each line of the plan can be remediated from the plan
itself. Zentriq finds, per affected device, the update that fixes the finding (by its CVEs, the Windows cumulative
update, or the same software at the fixed version or later) and sends it as a patch deployment, either **directly
from the internet** or **through a remediation server** (the Windows or Linux patch staging server), where it is
downloaded, scanned and approved first; urgent remediations can be fast-tracked by someone allowed to approve.
**Only through the remediation server** makes every update, also in Patch Management, go through that server. The
findings are set to in progress and their history names the remediation (REM-number) (T112). **Executive Summary**:
no tagline; each user can choose, order and size the figures, pick a line, bar or number chart and 3, 6 or 12 months,
filter by status or area, and open any figure for its 12-month detail (T113). **SSO Login**: the sign-in page offers
SSO Login (Windows single sign-on with Kerberos) when it is turned on in Sign-in settings; Active Directory users can
still type their user name and password in the normal form, and Sign in with Microsoft stays (T113). Integrations ›
Channels lists channels by name only. Build 165's release stopped at the package audit (a security advisory for the
Negotiate package, fixed by moving to 10.0.16); builds 166 and 167 failed on test timing only (T112's order after
T50, T113's encoded text, T81's uninstall code), fixed in the tests.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `f4f05cf093a7615b8036f5bab806f499345c3c7e5dd51dfee7fa3581ce96dcd3` |
| Zentriq.msi | `044567669931f239d10b333f8a480518aaa1b24539fea0209b7fa43d0fea65f0` |
| ZentriqAgent-x64.msi | `61c267bed6da180585fb7b510fcd7a47da9328b50cc11973e64ff067ece93d9f` |
| zentriq-agent-macos-arm64.pkg | `3f0f0013dca753686e7f7a2e91058e7f2e0079bbe0d8f6cb81473b176c68fa7a` |
| zentriq-agent-macos-x64.pkg | `9187c8d6247b2e7785d427ae7a53cb242ccb37bc2ac6d59cd9327278215774b4` |
| zentriq-agent-linux-x64.deb | `99ecd771dcdef0d50a3f2a2b54f27043c9ce3eef78caa4b204085ffbc9bd85d5` |
| zentriq-agent-linux-x64.rpm | `7a8ca9e222984a3fc3b259f68c50cd3549621b2f9cd81c73c35ff9d06ac1e943` |
| zentriq-agent-linux-x64.tar.gz | `cc3da64ce1fab75827bdc16e3f38f44e56c823c2a3a5c51e3db9e3b1759eaae8` |
| zentriq-agent-linux-arm64.deb | `d89450e5064234208fb21d459387e679ec3f376bac6df6daa9f15408e171ff74` |
| zentriq-agent-linux-arm64.rpm | `73b464ada0ae361087b3e7a481eea6aeb2cfd618ee2ebcb87dbf73d759289eb3` |
| zentriq-agent-linux-arm64.tar.gz | `e1e78e8211d957c3d908a12f020116a670538359dbda96a625bba1becba37a94` |
| Zentriq-1.1.1-msi-offline-kit.zip | `a40148f878fde081bbc00a90a153322b728eec917775dcffe6578ad53fab970f` |
| Zentriq-1.1.1-docs.zip | `e2c19e39bf60acc0967a1ce97840cf78b72222a2648cec9bd81e3e993e49f3cf` |

## Build 164

GitHub Actions run 47617484327, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.164` (pre-release, **unsigned**), package version **1.1.1.164**, commit `d67d06a`.
Results: unit + PostgreSQL integration tests **581 PASS** (583, 2 skipped); installer acceptance **102 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 53);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.463.629.0) **clean**.

New in build 164: equipment requests from stock and the executive summary with goals. **Equipment requests**
(Asset Lifecycle → Requests): IT lists what people may ask for (a laptop or other device class, optionally only some
models, or an IT accessory) and whether IT approves first. People ask from **Request Equipment** in the Zentriq tray
on Windows, or IT enters a request in the console. An approved request reserves a matching asset in stock (status
Reserved) or a quantity of the accessory; when nothing is in stock it waits, Stock Needed shows the shortage, and
stock that arrives later is reserved automatically. The person is told in the tray and by e-mail, and the hand-over
assigns the asset or issues the accessory (T110). **Executive Summary**: 12 key figures of the licensed modules
(agent coverage, patch compliance, critical vulnerabilities, vulnerability SLA, security score, licence compliance,
reclaimed savings, warranty coverage, refresh due, missing assets, request turnaround, requests met from stock), each
with a goal (target, due date, owner), status (met, close, behind), the 12-month trend and a monthly e-mail to chosen
recipients; the page prints as a one-page report (T111).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `f00991e8475baef49aa4958555e5f3f21e5567e1ded4d0db0571b60e413876ed` |
| Zentriq.msi | `307c08e658859224e7207277e3bc5b36b9dc0898b3e2079be5ad090d563f5ad3` |
| ZentriqAgent-x64.msi | `884ce9015b84c94645e5960b72e279d1342ea24278eacb37596dccef7aa8fe0f` |
| zentriq-agent-macos-arm64.pkg | `bf86c8f234956e4f0e2216281f99eb39c5002ea8c0b55fb8cbc2eb3e420ad439` |
| zentriq-agent-macos-x64.pkg | `1c595279e3383b40c320fc38b4623ceea0ecdf859c02633ef7fa13c12f2be324` |
| zentriq-agent-linux-x64.deb | `f23317a2b796117d6704af3c65aacec85cd4b555fa94ca94b864d970f9566c37` |
| zentriq-agent-linux-x64.rpm | `89d1bfbb78315678808bc9bf66b0e74ad6be94ae89a6e1f101f54b8e6a83ad60` |
| zentriq-agent-linux-x64.tar.gz | `f43dcb842db6397ce03e6d115571875c71c56379a129c7b1be46368667a207e7` |
| zentriq-agent-linux-arm64.deb | `e8acbba9741c3fa3ebcf77cd2ac83602c60e2915995e551ac45db5def1ee2711` |
| zentriq-agent-linux-arm64.rpm | `ed666515d0501f1478c3569311274c88f135538baec9b81c958eb64a663ba911` |
| zentriq-agent-linux-arm64.tar.gz | `8f2d1db2a1c69ccdc238336357db3f8811098b9e5771b7b93e4aed5555247ea0` |
| Zentriq-1.1.1-msi-offline-kit.zip | `b4ce10d891554b220d98d81b0ca335e9921133d3c7e170028bc30db40bdea5f7` |
| Zentriq-1.1.1-docs.zip | `34d8a893de38d29ce7fd762b6bdfefc9faa79a6dedc78bd2be2b48f6fee00ae6` |

## Build 163

GitHub Actions run 47569950720, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.163` (pre-release, **unsigned**), package version **1.1.1.163**, commit `559204d`.
Results: unit + PostgreSQL integration tests **572 PASS** (574, 2 skipped); installer acceptance **100 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 52);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.463.622.0) **clean**.

New in build 163: licence reclamation and overlapping software (Software Licenses). **Reclamation**: rules per
product find installations nobody has used for a chosen number of days (software metering) or Microsoft 365 licences
of users who have not signed in or used the apps; a rule starts in preview, then approve-first or automatic. The
user is told first (a notice in the Zentriq tray on Windows, an e-mail to the device's custodian), using the software
during the notice period keeps it, and when the period ends the agent uninstalls it or Zentriq removes the Microsoft
365 licence (only when the connection allows it). The value of each reclaimed licence is saved and its allocation
freed; IT can also reclaim chosen devices from a product's page (T108). **Overlapping software**: 17 functions
(compression, PDF, remote access, …) show which applications do the same job and on how many devices; IT picks a
standard per function, blocks others for new installations and retires them, with a notice that names the standard
(T109). Runs 47545124041 (build 161) and 47557483059 (build 162) were not used: both failures were in the new tests
themselves (an error reply read as bytes; a subscription licence without an end date).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `3e0961736f8253577ecb4dea9a67b145e08ac915852b831a23291cdaf832f24a` |
| Zentriq.msi | `6b9be3866c5e7910e112f1c58b84a7ea8ba948745c432cc3be38301e8fe3e850` |
| ZentriqAgent-x64.msi | `46744ce94a895d4b626e30c96b911c45be68d9aca1d25e0257accd433a082eb8` |
| zentriq-agent-macos-arm64.pkg | `5074584f0c4adae5c56e9533b21b2e3e58bbac7f0d74f7c67d8eb30067a4f919` |
| zentriq-agent-macos-x64.pkg | `d5ec4b54d39f80ebb13bcae2629093960a2903605264846e107263a73daedd65` |
| zentriq-agent-linux-x64.deb | `d1e1de4d0b4b33396de691b8365bf20763e3f914f2c2ee72c94e668b3e4522c2` |
| zentriq-agent-linux-x64.rpm | `33aba96bc0caf06461f7e129dae985a6a2c2757210edb5f60ea6615d4bc33fde` |
| zentriq-agent-linux-x64.tar.gz | `5f32f6404e6a65dd61948ec0b3d9860b1b43dce40a3d443cc3711613c6bb0651` |
| zentriq-agent-linux-arm64.deb | `13af95fcaf323137e1beda961676bc3a8576f633517fdee6d64ba8fedf8044a9` |
| zentriq-agent-linux-arm64.rpm | `9b90cdc9de60ccdbd69514c2dd5519ba980454a432728394bddc62ce6331452c` |
| zentriq-agent-linux-arm64.tar.gz | `e2107f635aa28ce25a9e634b0b65277089ca3104c60ee33fa7f8457cfc502efe` |
| Zentriq-1.1.1-msi-offline-kit.zip | `049a342783ebc52632f60e63372c4d102dafd79f9623060bf97611945eb9c26b` |
| Zentriq-1.1.1-docs.zip | `cc5a081643e95b0b8d03663a448905e6ad4e4e08e09ddcebaa8c7cd94d09201a` |

## Build 160

GitHub Actions run 47042684657, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.160` (pre-release, **unsigned**), package version **1.1.1.160**, commit `0ad20b3`.
Results: unit + PostgreSQL integration tests **565 PASS** (567, 2 skipped); installer acceptance **98 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 51);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.463.581.0) **clean**.

New in build 160: patch staging for Linux updates (Phase 2). A Linux device with the Zentriq Agent becomes the Linux
staging server (self-signed certificate with a pinned key, HTTPS port of your choice, a store for root only). The
devices' own scans name each package file and its checksum: apt for .deb (the SHA-256 from the repository index,
also for unsigned `[trusted=yes]` repositories), dnf or yum for .rpm; zypper (SUSE) is not supported yet. The
staging server downloads each file, checks it, scans it with the customer's antivirus command and stores it. Test
machines install it first, a Linux health check follows, and production devices receive it only after approval,
each with a download ticket; every device checks a .deb against its own apt index and an .rpm with `rpm -K` before
installing. A package no device has described yet waits for a scan (the devices that miss it are asked to scan)
and fails after 24 hours (T107). `zentriq-agent --protection` now also says when the device has received a code for
all agents (T81). Runs 46976413838 (build 158; T107: apt printed no checksum for the unsigned test repository) and
47026372940 (build 159; T81: removal tried before the code for all agents arrived) were not used.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `fd122591671171cb201d3d905c5b2b3126a8eb8886002e9a430f5f850512657c` |
| Zentriq.msi | `b9bf3bbbbdfa70db08110c22bd4508a84bb58496aabd4b97dff246e0e1e79dc2` |
| ZentriqAgent-x64.msi | `3d7a543ac8fdabc66bce0f38a4584a4a58b6c419014418c0b00210905044a191` |
| zentriq-agent-macos-arm64.pkg | `e9bd46fe7c228e878a445373d8386ed8e0660e8e764932c10e4c34a4d64880ee` |
| zentriq-agent-macos-x64.pkg | `706137ce9fdc36d3e07e228b4fed703a438ea1aed56c8b0c43edbac09ec297c4` |
| zentriq-agent-linux-x64.deb | `0ce9fb5a3f1e7200414b03ff1d275a9e92eb89ad010533cfca38f9c273e36898` |
| zentriq-agent-linux-x64.rpm | `6a3532d8ea846709b858945f0e526898bde6c32732465f7ca8200dbe7028c136` |
| zentriq-agent-linux-x64.tar.gz | `6335425857d8c889757366f9849ac9cf8e01d1af9e8705dfa5d0e6dbfdb7dd15` |
| zentriq-agent-linux-arm64.deb | `2d6e2f1f3448e3a2dcb496709051edc774437f6c712c7d50024b0ea05e28dda7` |
| zentriq-agent-linux-arm64.rpm | `26434f9cf862a135ed80bfc19404412f04db37dc08224e06fb1c29dffd0371a4` |
| zentriq-agent-linux-arm64.tar.gz | `e1b6f08ca838cc1fce7ecbc3b226e3cf0d1adbca5538edc70be62f906e16c8cc` |
| Zentriq-1.1.1-msi-offline-kit.zip | `de40c0f2a29652dbf2dce44fd8c2003662f1ef7411ea2a8004c2fda11e8b1f09` |
| Zentriq-1.1.1-docs.zip | `d1f9ce71ece8d0c39cbbb7a8abc414d1f46693f9692569597957438f57dfd189` |

## Build 152

GitHub Actions run 46878077770, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.152` (pre-release, **unsigned**), package version **1.1.1.152**, commit `1d9fcbc`.
Results: unit + PostgreSQL integration tests **561 PASS** (563, 2 skipped); installer acceptance **97 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 50);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.463.570.0) **clean**.

New in build 152: patch staging for Windows updates (Patch Management › Staging). A Windows device with the Zentriq
Agent becomes the staging server: it downloads each update from the Microsoft Update Catalog, checks Microsoft's
signature, scans it with Microsoft Defender or the customer's own antivirus (command line or watched folder) and
keeps it in a store for SYSTEM and Administrators only. Test machines install the stored file first, a health check
follows after a watch period, and production devices receive the update from the staging server only after approval
(manual by default, optional auto-promote), over HTTPS with a pinned certificate, a per-device download ticket and a
SHA-256 check. Each deployment and policy chooses direct or staging for Windows updates (T106).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `95ff9552c8c484ed389206f3306771d7f6d48b6d7641655f36f781dbdbab0644` |
| Zentriq.msi | `fe01f9eafde7a004fb0d1a60c31e9205e16fcac70d11ae129e53cb7fb57a7a06` |
| ZentriqAgent-x64.msi | `af263dda8ee0bca9ba8ea3d287672ffdb117c7198c8c79f9a4f239455968e3ba` |
| zentriq-agent-macos-arm64.pkg | `290d2a0c4d73e6aef057b913701a1ff4230162e6c4c033b8607e61312064af36` |
| zentriq-agent-macos-x64.pkg | `1caf44e96c1d1bac49b2df7cb84b33ac592b3bbe1b0c98ff31382cf837099bd4` |
| zentriq-agent-linux-x64.deb | `d96d0bae9b55cadca4b4e5d978362185a5f83f08d4a5df8067c1945616eec553` |
| zentriq-agent-linux-x64.rpm | `e164237934ae2cc147f24fb620e55a6ed0df4524bbaed2553ee703f72d93c109` |
| zentriq-agent-linux-x64.tar.gz | `a34b33770435d133bf7b9a4e5abf724a004b12ae108b7f93e1ad0d30ec1b3314` |
| zentriq-agent-linux-arm64.deb | `6265e9088db7590925fad318567ce79010d7e1917304297b47513f540a74f3e0` |
| zentriq-agent-linux-arm64.rpm | `adaaa2883082c4020edb933341b0e55c05177f1e76e67ecb6ad7d00ebdd4bdc9` |
| zentriq-agent-linux-arm64.tar.gz | `80f76341c1f8b58b5bb87458a6ba4719f2fca9e5221b002d0f456e3efea300ed` |
| Zentriq-1.1.1-msi-offline-kit.zip | `fa0df858d0b5c14795e0d089647092715c79eef890e181035ecb975f17f1a5df` |
| Zentriq-1.1.1-docs.zip | `d44539b86c34eb19b72882b5b68263ceccb471ac359b8d1f8a93578d59c42a1e` |

## Build 151

GitHub Actions run 46164488838, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.151` (pre-release, **unsigned**), package version **1.1.1.151**, commit `e97a589`.
Results: unit + PostgreSQL integration tests **556 PASS** (558, 2 skipped); installer acceptance **96 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 49);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.463.512.0) **clean**.

New in build 151: the sign-in page says only "Session timed out. Please sign in again." after an idle timeout; the
Windows agent's data folder (queued inventory, logs, policies, scripts and packages) is for SYSTEM and Administrators
only, also everything inside; saved policies are sealed (HMAC-SHA256, key readable by SYSTEM only) and a policy
changed or deleted on the device is put back within seconds and reported to the console as tampering (T105);
`zentriqctl` shows whether the system drive is protected by BitLocker. Runs 46144105660 (build 149) and 46154039459
(build 150) stopped on T105 and were not used.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `023c5bc5f03d0d9191939cc5fe4e339f5047a4d10ba15a367be323ff80438edb` |
| Zentriq.msi | `86f23b44a5ce3831394618e157abd0c66ba42baa26939dba95a221c051e11c3f` |
| ZentriqAgent-x64.msi | `aa62f33cdb94d18cb3cc4750d23e8b42db4d7ad6f2b50ed1b98c8ad16aecf07a` |
| zentriq-agent-macos-arm64.pkg | `10a97bfc22c71f7e3627798253b285cb17611d1dfe0a2c42d636b732934f43c2` |
| zentriq-agent-macos-x64.pkg | `19dca0ec3c07d328e1b43ce05776007491f15e79019d53bdfe1f1a8cec4d0b96` |
| zentriq-agent-linux-x64.deb | `39f136af84ce35dc99746c13a1f81af72e68dc5d95207c28f5d9d92ef331c2a7` |
| zentriq-agent-linux-x64.rpm | `b60343015122de1677937e32c45a51d32a3c839e11ac8864b8d01979c03cdcf4` |
| zentriq-agent-linux-x64.tar.gz | `30bd875c1f5e3022228d350e2df82801551ac60641ed9b41c2d6763b67c586a1` |
| zentriq-agent-linux-arm64.deb | `4bdef65a01c5b269f24b11ddf105aeee35e8a1d13859189f5f9f65c2cb87e540` |
| zentriq-agent-linux-arm64.rpm | `1f1623b5a10f871e5f776573234c34e23799ae7701b4fd9b0aca66f0ae17699b` |
| zentriq-agent-linux-arm64.tar.gz | `485c58fdd7f1c23b733c09b860096df8647eb4d51ff6b3a3224d77beb2b5d321` |
| Zentriq-1.1.1-msi-offline-kit.zip | `d1bba310a986c67510eb4806b133f3aba073a3c8db21f030f98b12d1532bc161` |
| Zentriq-1.1.1-docs.zip | `22fa5f4635b9fa46deba8831242794a09e9562deed50e5f7a58c7c888e721dab` |

## Build 148

GitHub Actions run 46121080379, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.148` (pre-release, **unsigned**), package version **1.1.1.148**, commit `6d5a9dc`.
Results: unit + PostgreSQL integration tests **556 PASS** (558, 2 skipped); installer acceptance **95 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 49);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.463.506.0) **clean**.

New in build 148: signed-in accounts and licence keys for any software - detection rules (file, registry value or
settings-folder search; built-in rules for Microsoft 365 Apps, OneDrive, Autodesk, Adobe, Bentley and SketchUp, own
rules for any other software) that the Windows, macOS and Linux agents apply per device user; a licence metric *Per
Named Account (Web Sign-In)* counted against the vendor's list of assigned users or the accounts signed in on devices,
with per-account states (in use, not used, not in the vendor list); credential stores never read (T104). Also: the
Assistant finds a device named in a question even when its name has no digits (T103). Run 46112771384 (build 147)
stopped on these two tests and was not used.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `f7e1d0fd437ec2b142462ce0ceec9e13c2e2daa2b60b3378ed5a88d99a467add` |
| Zentriq.msi | `0fed174ea7cfd59bff9b204439517cc0e86a52b190f607a940f13824f3706182` |
| ZentriqAgent-x64.msi | `77eec635c8db7dfa8dfd1390d66cad09e5eb0e7b97ab3819294b8bb5708c013d` |
| zentriq-agent-macos-arm64.pkg | `5fa167c800f7859a20f90ad693556e28f2d174364d2f8640803a50c776de79b3` |
| zentriq-agent-macos-x64.pkg | `1d39f217414feddbb0b3315046dc671284b7950553ac17e0c704acd033656a2c` |
| zentriq-agent-linux-x64.deb | `e327340f3828bf49e66a6b13ce21992514c0ea7317f2f880895c118ffd95a55e` |
| zentriq-agent-linux-x64.rpm | `59baaf75e404cc21309f4cee01da8b7503d51288d9c1bce836763fad97fccf86` |
| zentriq-agent-linux-x64.tar.gz | `2d40be28d92f81c45fed8ece517269f8cf25b8a67c07f9477789a116f4d9fbca` |
| zentriq-agent-linux-arm64.deb | `94e5bf37cb525be267e15b69f0b0575806b83b9ffbbbe8bf815491f1f992cdf7` |
| zentriq-agent-linux-arm64.rpm | `6f4d27cfc4feeadfcc7b05bc22e23fc4729bb76918bc11215ed43d54b7d66775` |
| zentriq-agent-linux-arm64.tar.gz | `dcb06f004bfad2bfd29129e01015b648e06bd3aaf8cc3442abc50a680d3cebe2` |
| Zentriq-1.1.1-msi-offline-kit.zip | `b3cab987826c2e1e30c753bf7561fcd2659c1722a5f3dbef4e3415e099a5bf39` |
| Zentriq-1.1.1-docs.zip | `53fd37c4595dea976e8d1afe4c2a97ee9e3c43be41f4c22b31c9caff5945740d` |

## Build 146

GitHub Actions run 43735391843, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.146` (pre-release, **unsigned**), package version **1.1.1.146**, commit `95d8c66`.
Results: unit + PostgreSQL integration tests **539 PASS** (541, 2 skipped); installer acceptance **94 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 48);
Linux agent on 11 distributions **11/11**; macOS agent **10/10**; Microsoft Defender scan of every file in every
installer (signatures 1.463.315.0) **clean**.

New in build 146: the Zentriq Assistant - *Ask Zentriq* at the bottom right of every console page answers questions
about errors, settings and how-to from the built-in documentation (works offline), with Claude (the customer's own
Anthropic API key) or a local model (Ollama, LM Studio, vLLM) as options; read-only live checks of license, devices,
agents, scans and server health within the user's role and data scope; passwords, keys and codes removed before
anything is sent; questions audited and kept with ratings (T103).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `ac67ce09703e58b4f039ca4e5c8c6babde7f2788bc17fe96bb46b0ff0bb93042` |
| Zentriq.msi | `ba864fdefbf682c28bbdbc31b3c0285c1d9e42e5eba949e73c96c95f02e31f9a` |
| ZentriqAgent-x64.msi | `6a2fe8cc51a1cee2c43acf701a5125d80ca4aff58fcfa10075de3eb2b56ddf03` |
| zentriq-agent-macos-arm64.pkg | `8ef8cf4cb2b1d0f437435914a7edfef2fdfc8e33b49023fe753cef695d2a5cce` |
| zentriq-agent-macos-x64.pkg | `5f232e4b9d0aaf13932b0c600f2aed6fcb6c54eabb67bc53ee32c35a8fe54bb3` |
| zentriq-agent-linux-x64.deb | `85ffed7febfd377064838f4b13c0a601739527d3e74c9be02c5f5e91eeb6ef5a` |
| zentriq-agent-linux-x64.rpm | `548c09cef4ed296c9da93fcb66017405b9f01f037b7e385cc1ef7012118fd38f` |
| zentriq-agent-linux-x64.tar.gz | `d56ee239bd1caab3cb02165701791e9fcb61dc0b4f33e4a134d4ce7549848a5f` |
| zentriq-agent-linux-arm64.deb | `7828be827d6b27fd1606300bf334cf674e8c00537dd0b34ce9d9a820c35543a5` |
| zentriq-agent-linux-arm64.rpm | `85477a12301b6a02e6c50f79f1551a21980dc900880bf713be33c3c572d23ce4` |
| zentriq-agent-linux-arm64.tar.gz | `4fe56ec3fcfaed6e6f5e696544a9e0287a92ce9fb37527d2796256ba0726592c` |
| Zentriq-1.1.1-msi-offline-kit.zip | `93c207f304b5d5fbeaf39d993d1a4b036d83b237359b947c5e01365bb6b1b5c3` |
| Zentriq-1.1.1-docs.zip | `60514ca3f1089b8f143dbae5c9045f6baa0d8d7fd628d6bb9983770ca93da2e5` |

## Build 145

GitHub Actions run 43725730427, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time, an Ubuntu job for the Linux agent and a macOS job for the Mac
agent. Release: `v1.1.1-build.145` (pre-release, **unsigned**), package version **1.1.1.145**, commit `9390252`.
Results: unit + PostgreSQL integration tests **516 PASS** (518, 2 skipped); installer acceptance **93 passed, 0
failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 47, the
in-place upgrade now starts from `v1.1.1-build.141`); Linux agent on 11 distributions **11/11**; macOS agent
(Apple silicon, macOS 26) **10/10**; Microsoft Defender scan of every file in every installer (signatures
1.463.313.0) **clean**. Build number 144 was used by a first attempt that stopped because the old upgrade baseline
`v1.0.2-build.11` had been deleted.

New in build 145: Microsoft Defender no longer flags the setup: the cause was the 32-bit MeshCentral agent
(`MeshService.exe`, detected as `HackTool:Win32/Meshagent.MBZ!MTB`), which Zentriq never used; it and the MeshCmd
tools are left out, the build fails if they come back, every release is scanned with Defender before it is
published and a weekly workflow re-scans the latest release with new signatures. macOS agent for Apple silicon
and Intel Macs (signed-package install with one command from the console, launchd daemon, inventory with
applications, FileVault, firewall, Gatekeeper, SIP and local administrators, self-update).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `8f90f302e1609646a745e8f26665513a57298cf08525ebf6ea0961abf716304b` |
| Zentriq.msi | `044c94a2fb142c137a7bcd53ab34813f2d305795fb0a272cd74596945d085ba8` |
| ZentriqAgent-x64.msi | `c912433a6c011b956072b90668ceb5b0280a5a3e028f774f08b928662ac999cd` |
| zentriq-agent-macos-arm64.pkg | `274d4cb9952f723bfbb80be3ec4be7c250f0fbe3a31f7e1113df3e25bd7acef3` |
| zentriq-agent-macos-x64.pkg | `2881044057a6e9516dfbaed9238fd8211e3472032f90c1ad9937f94afcbbbb8e` |
| zentriq-agent-linux-x64.deb | `678e5f826cfbe67daefabed4c291df50c90dbc27e6f4323135c52125e8ff13fc` |
| zentriq-agent-linux-x64.rpm | `62c46ee4e77ebdcbe5d4a11d779eb3baafdf9f9c60fb5dcbbe9e4827b542a8f0` |
| zentriq-agent-linux-x64.tar.gz | `96e4b28a37369626b0eeb4eaffb9706b0ced6647a124314d494ad17637de9fcf` |
| zentriq-agent-linux-arm64.deb | `e8602aa8c35ac5102b6a22d3890782260f49b2a4208cff7c0c0b3138c0065e7d` |
| zentriq-agent-linux-arm64.rpm | `7e3f27f6ad9e845b3f7d3ee80ba18f58d62a6c33537c64073bf596b18d1d479f` |
| zentriq-agent-linux-arm64.tar.gz | `fd955b57791aae01efa671ebee4d86e45ee870b758d83ec6c279e4b786fc343a` |
| Zentriq-1.1.1-msi-offline-kit.zip | `c39894f105d1a55e21c77c0934893e10ad55251833d44a1d545612f193578eda` |
| Zentriq-1.1.1-docs.zip | `13947e9b8185e0c0c877ecafb827b9d5c92a6dd09e5cbdacc262a1b300ea298a` |

## Build 143

GitHub Actions run 43574961235, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time plus an Ubuntu job for the Linux agent. Release:
`v1.1.1-build.143` (pre-release, **unsigned**), package version **1.1.1.143**, commit `187e66c`. Results: unit +
PostgreSQL integration tests **516 PASS** (518, 2 skipped); installer acceptance **93 passed, 0 failed** (10 not run:
need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 46); Linux agent on 11
distributions **11/11**.

New in build 143: a Refresh button in the header of every console page (reloads the page's lists and counts without
a full reload); Active Directory discovered objects export (computers, users, groups and the other object types, one
type or all, to Excel or CSV, formula-safe, audited); Licensing page without the blank space (activation facts in the
top panel, Activate and Offline Activation side by side); IT Asset Inventory toolbar with search, Columns and IPv6 on
one line and the filters on a second; summary tiles that look clickable now open the matching filtered list (Patch
Management Missing Critical, Up To Date, Missing Updates, Restart Pending, Failed; Security Configuration compliant
and poor devices; Scripts & Remediation run outcomes; Integrations failed deliveries) and tiles that only show a
number (Software Usage) no longer look clickable.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `c1e12c549e5b0011f7588262e8ee27860bb3f9aeef7a682ecef5fe7535e2da0e` |
| Zentriq.msi | `d4166d0f85a963a1bf9d065d2a26969f3ffbd5f4a1e58adfa8338d90a5904f7f` |
| ZentriqAgent-x64.msi | `cfedab070c3aa064e33751acbb961150cf5a579a2e7895375506b4d5a1dff3ae` |
| zentriq-agent-linux-x64.deb | `3f20938156bd807958578315b7996051681bb39041004bb4a481431db7b32987` |
| zentriq-agent-linux-x64.rpm | `5b33cddd58998f20cc8aeef26682d8481159341218d82353b74c2b35c73a2984` |
| zentriq-agent-linux-x64.tar.gz | `9feea749addbde0d08450e419c4d41ccc97a8132c33016a46f9aa0cc728df8d0` |
| zentriq-agent-linux-arm64.deb | `f43c20bf0f77a9ca444f35cca0eafbb85591c1db227ab3eead1a1f6ce5e66ba3` |
| zentriq-agent-linux-arm64.rpm | `e31d59aa96e1637bc7f918735c24d6bda2b5647f3cb37ddcd3e75f201ede577d` |
| zentriq-agent-linux-arm64.tar.gz | `a6ae970d9995f25b9296861e14ab1de8ac130533a31026875f98e60a5c018d42` |
| Zentriq-1.1.1-msi-offline-kit.zip | `b029753608da8a6e9a43456496b14efc7b320710933856dd36977481ef1061e8` |
| Zentriq-1.1.1-docs.zip | `a45b645956ff424afbe289f552e07428eac513856d748de51600f78effe1e3c3` |

## Build 142

GitHub Actions run 43554163966 (attempt 2), workflow `windows-release`, on a GitHub-hosted **Windows Server
2022 Datacenter 10.0.20348** VM set to India Standard Time plus an Ubuntu job for the Linux agent. Release:
`v1.1.1-build.142` (pre-release, **unsigned**), package version **1.1.1.142**, commit `19b5838`. Results: unit +
PostgreSQL integration tests **516 PASS** (518, 2 skipped); installer acceptance **93 passed, 0 failed** (10 not run:
need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 46); Linux agent on 11
distributions **11/11**. Attempt 1 stopped during the in-place update suite because the GitHub-hosted runner lost
communication with the server (no test failed); the re-run of the Windows job passed everything.

New in build 142: editions — Standard (Overview, Discovery & Inventory, Security Pack, Insight & Admin), Advanced
(Standard plus Infrastructure and Secure & Remediate), Remote Support an add-on for either (licenses issued before
build 142 keep what they covered; T71 checks the Standard installation keeps the Security Pack and leaves out
Infrastructure, Secure and Remote); Licensing page with the license at a glance on top, without the plan table and
license server panels; cloud connection dialog with a "Before you start" guide per platform; software usage records
each launch (start, close, duration; Release142Tests); console review with screenshots and an axe-core contrast check
of every page (new `console-screens` workflow): column charts and the New scan target switch no longer collapse,
contrast of secondary text and status pills raised to 4.5:1, balanced tile rows, one-line tab bars, proper Title Case.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `d600c3c7761959a7d376eb66e7027028b8e00ea9350d8e303ee21ae151bd7a3b` |
| Zentriq.msi | `4e3c72793e99df2d731144553f194689a42c9a4865f7a2988dcc357e016bebd3` |
| ZentriqAgent-x64.msi | `2b107477da0b12c133b9b664edcdfbc08bb744bfb02eda3542a5029ef3167976` |
| zentriq-agent-linux-x64.deb | `ec987f9ba11756966bf55599945031bf87ce24f73d29814b5b8537558c3c2316` |
| zentriq-agent-linux-x64.rpm | `88a371828e215569b53d3e7171f379725d7c7dbfd6885532a7b80b6a6333e4cc` |
| zentriq-agent-linux-x64.tar.gz | `f25ca65c846ff049d191fd9cf0ac1a307640d7e51fdb2eba4ebb5167e4a88129` |
| zentriq-agent-linux-arm64.deb | `13d91b678694dce4584af6f5bc943ede1a2ec1954f016d9500533b85a3fe0492` |
| zentriq-agent-linux-arm64.rpm | `a8345ee16fde93d7ba5383a5fea89d55d0aea698af3703018b7a0e4cfa445977` |
| zentriq-agent-linux-arm64.tar.gz | `2d566e8dcc48e2f41c55f281f72fb0b0940c8bbb31179c3af7a8ae58a535e790` |
| Zentriq-1.1.1-msi-offline-kit.zip | `07060fdc4692a2a7e4042aa7e534349ce0d8796129cd96af3fbb9f6048a49250` |
| Zentriq-1.1.1-docs.zip | `8d2f7ef5baf0890bd8524bdea5fc69b58292cd99a4979716b82f2e95c2b5e463` |

## Build 141

GitHub Actions run 43469315922, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time plus an Ubuntu job for the Linux agent. Release:
`v1.1.1-build.141` (pre-release, **unsigned**), package version **1.1.1.141**, commit `097b27c`. Results: unit +
PostgreSQL integration tests **508 PASS** (510, 2 skipped); installer acceptance **93 passed, 0 failed** (10 not run:
need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 45); Linux agent on 11
distributions **11/11**.

New in build 141: help text in the console has its own look for each kind of thing — numbered steps with a title,
menu paths as chips, button names, values and file names, commands in a terminal box with a Copy button, tips and
warnings — instead of bold text everywhere. Build 140 (same product code) was not released: acceptance T54 waited
only 4 minutes for an alert that the busy worker sent after 4 min 15 s; the test now waits up to 8 minutes.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `8a17ad33052a4bdf4f368371738f6b9e63b496a6847b9c49b0356fe8c16631fc` |
| Zentriq.msi | `39dabdda8a91319fedce2a7ba3090c67bde7c7b97800e9c8dabec5874a2dc8ef` |
| ZentriqAgent-x64.msi | `c60e8ffdd5acc86b014895466e919befca3659e5ef48014d80240a31e5fd7a9b` |
| zentriq-agent-linux-x64.deb | `30dfb4e6ccd56e8054a755e0db7ff371eec0301e743a72e132e002dece922356` |
| zentriq-agent-linux-x64.rpm | `16f326194b383adb5c2af47ab7601ecc66349e05f93478b4ee2b667e36cf35a9` |
| zentriq-agent-linux-x64.tar.gz | `a997992e6a6029be6080eec614553f7e5543dbc28ac614eb5c030384075bb128` |
| zentriq-agent-linux-arm64.deb | `be4420e00eccbcb6df6b0132adf4014122ebc2ae4b9b0cf690e4581f5006d232` |
| zentriq-agent-linux-arm64.rpm | `689f5c21df8afde941ead8f576fe451c850e100d1dabff07948d9858424da13e` |
| zentriq-agent-linux-arm64.tar.gz | `04a7b1af5f18d31c4c5b3e250c9795b818b8d3e27680f2c2ecefa7f0db664528` |
| Zentriq-1.1.1-msi-offline-kit.zip | `24d720c65e784c08f00cb0cfa036e3e7c753200edc17fa6ce9203e8e30ae68c4` |
| Zentriq-1.1.1-docs.zip | `042dad2ada184de628e525f3f938e045b87a810dd86754947c81509c185e0d9f` |

## Build 139

GitHub Actions run 43434856768, commit `aa048df`, release `v1.1.1-build.139`: unit + integration **508 PASS**,
acceptance **93 passed, 0 failed**, upgrades **14/14**, Linux **11/11**. Sign-in page: the Zentriq logo above the
organization's logo; the Zentriq / directory account switch centred.

## Build 138

GitHub Actions run 43396329750, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time plus an Ubuntu job for the Linux agent. Release:
`v1.1.1-build.138` (pre-release, **unsigned**), package version **1.1.1.138**, commit `0836fda`. Results: unit +
PostgreSQL integration tests **508 PASS** (510, 2 skipped); installer acceptance **93 passed, 0 failed** (10 not run:
need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 45); Linux agent on 11
distributions **11/11**.

New in build 138: sign-out after inactivity (Settings › Security, 0-720 minutes, default 30): typing, clicking or
scrolling in any console tab is activity, pages refreshing on their own are not; warning one minute before; enforced by
the server from the idle time each request reports (T102).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `dd6bc652817a844bc0750af67226de5fcafe5f071d7e1c223647064dab90de46` |
| Zentriq.msi | `e96b087f75b115a9b72d34fef263b4ed8c50619635a6f9360c514dfd5535fa48` |
| ZentriqAgent-x64.msi | `67a9e03b0cac22999233ec179e8074e0202f10d6b529457f07df4d6e66beab72` |
| zentriq-agent-linux-x64.deb | `d31e1860e72359f97fe81f01d8da45382ba41d8b936c8734c4be8ddbc591ffad` |
| zentriq-agent-linux-x64.rpm | `f86a52e610ad3b2c2710e9a13537a1bd8ada6ea287545b7f17c0abf542b966bb` |
| zentriq-agent-linux-x64.tar.gz | `509e34224cec82f14c89dc003d58f4b3b537cb90d44a21eab5bdbda1711f3b22` |
| zentriq-agent-linux-arm64.deb | `49520f42b52ee81ac20e286a2f00d1099be8777e73e7f408557291cef2d1a10e` |
| zentriq-agent-linux-arm64.rpm | `573da9c28a96b6b8f68482d7b00c0e371c19a009e812ff2c6391a94638338574` |
| zentriq-agent-linux-arm64.tar.gz | `26a196848b3fe221567157348c9d3110080e63f2a0959bc714c6e6a0520edd6f` |
| Zentriq-1.1.1-msi-offline-kit.zip | `99a7788cfb3171fa96047f82c848d5297cccd380addfd476a8adb9aca38d80ed` |
| Zentriq-1.1.1-docs.zip | `df316d63991c9fc9c8cc48e0304cf87714e331a366de73d0e7fb52c318b3a617` |

## Build 137

GitHub Actions run 43375071807, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time plus an Ubuntu job for the Linux agent. Release:
`v1.1.1-build.137` (pre-release, **unsigned**), package version **1.1.1.137**, commit `395c2ed`. Results: unit +
PostgreSQL integration tests **492 PASS** (494, 2 skipped); installer acceptance **92 passed, 0 failed** (10 not run:
need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 44); Linux agent on 11
distributions **11/11**.

New in build 137: the agent list has a search box, 50 agents per page, and actions on selected agents (Update,
Collect inventory, Schedule); the Active Directory / LDAP connection test names the cause when it fails (port closed,
LDAPS chosen on plain-LDAP port 389, no LDAPS certificate on the domain controller, untrusted certificate, name
mismatch, wrong user name or password); saving refuses LDAPS on 389/3268 and LDAP on 636/3269.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `39a0f96e7e4b99abefd9bd6e849b54f2b96cf04a21d9933a0bdb14924537034b` |
| Zentriq.msi | `0c96b23164628daff6c210c57cf5b925ffdb3cf33282023097d98bba3fe73507` |
| ZentriqAgent-x64.msi | `a2564ff3ad0d55b1c75d5162ba16836c14f4c0e8cc0f5069f06a80aef44c62cb` |
| zentriq-agent-linux-x64.deb | `f7e794b71925c466ca1411df6aa55dfedbad0e04eb68fd93970f54ad2f033fb3` |
| zentriq-agent-linux-x64.rpm | `9802800a636491e9a9035af02a12df04f8b73b663119557e47636e4b6b6a8acf` |
| zentriq-agent-linux-x64.tar.gz | `240fc6b76b26fbe4af6e10649b1894e2ab42233c1850da703ea48e347b6a2d66` |
| zentriq-agent-linux-arm64.deb | `d6af54f85bb75204927b7648ece52b413e21f04adfc1cac961e4f97a6dc0bc30` |
| zentriq-agent-linux-arm64.rpm | `7f1ce57b607ee1d082ee6a949cfc3cd82a3a5f099873b727af8e39d28aa492cc` |
| zentriq-agent-linux-arm64.tar.gz | `d3ce3d9278df5306084b17b1c1d7e88dd318ec20b6f7a2dd56272b4fbc8fef9c` |
| Zentriq-1.1.1-msi-offline-kit.zip | `6a25234b3ce0a21f72736ee7cd4437b12b3fff990cdf083f71f39057dc628d6d` |
| Zentriq-1.1.1-docs.zip | `3773fa88d58f1d70c2a19d4439ddb8f32fdc9fc48c486cd1036c93fff415ef15` |

## Build 136

GitHub Actions run 43266189157, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM set to India Standard Time plus an Ubuntu job for the Linux agent. Release:
`v1.1.1-build.136` (pre-release, **unsigned**), package version **1.1.1.136**, commit `b22364a`. Results: unit +
PostgreSQL integration tests **492 PASS** (494, 2 skipped); installer acceptance **92 passed, 0 failed** (10 not run:
need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 44); Linux agent on 11
distributions **11/11**.

New in build 136: data scope per role and group (locations, departments, device groups; PostgreSQL row-level security
for scoped users' connections only), access rules per user (expiry, sign-in hours, allowed networks), MFA required per
role, directory groups mapped to Zentriq groups (T101); Patch Management splits Windows & OS updates from software
updates (Microsoft software from Windows Update / WSUS, third-party applications through winget — the CI runner,
Windows Server 2022, has no winget and the scan says so); renamed computers recorded in the change history.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `65d127bb8d9c263c91d48795c3391baf58bf01c24e41040d95b0772ac1ff3909` |
| Zentriq.msi | `2e83160ef69be684140c20663671dc32612e015309938f9015b7b12fec430399` |
| ZentriqAgent-x64.msi | `41f64c05498594292c16a7b7e21064deabbe26382d4bf1cd3c40443d9bc1cd49` |
| zentriq-agent-linux-x64.deb | `c07a9f882849312b990b927890bf0b6aedb7fd00b915c01ddeacbeb805838144` |
| zentriq-agent-linux-x64.rpm | `090c92f7eef41cf70a9694327b1ca1e3c4e338d1f4a09be5932a34bacd0f070a` |
| zentriq-agent-linux-x64.tar.gz | `ff4d02d670fc58f96a7d421cb47ce96bdf58265b8753654adbd9cfb8576e47aa` |
| zentriq-agent-linux-arm64.deb | `9ede18a6e91510c3e15da3fc9ca4447a6bd676cbd8612b0a44ed21dd22fd0487` |
| zentriq-agent-linux-arm64.rpm | `70505f7444e9ae3bf575e418630072471eb037754b980df680fa856db38e6b80` |
| zentriq-agent-linux-arm64.tar.gz | `30e8b64f07add2479339d0761b85a1d9f30d8d6c111b9177f1faa3f4a0f3811a` |
| Zentriq-1.1.1-msi-offline-kit.zip | `c5108b325ecab0191478c2e8ea1cdd42443135321dc8e656fdd4e1db3b6554a7` |
| Zentriq-1.1.1-docs.zip | `5d74ace66097cb5d813b82138d292a76ee1dfc61e7bb37e0b8e2844f465ac3b0` |

## Build 135

GitHub Actions run 43235973527, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM **set to India Standard Time (UTC+05:30)** plus an Ubuntu job for the Linux agent. Release:
`v1.1.1-build.135` (pre-release, **unsigned**), package version **1.1.1.135**, commit `0dd9b6e`. Results: unit +
PostgreSQL integration tests **487 PASS** (489, 2 skipped); installer acceptance **91 passed, 0 failed** (10 not run:
need hardware, a domain, a reboot or old Windows); upgrade suites **14/14** (schema 42); Linux agent on 11
distributions **11/11**. No "Offset=05:30" error in any server log.

New in build 135: on servers outside UTC, times reach PostgreSQL as UTC — Active Directory sync and the AD computer
scan (lastLogonTimestamp, pwdLastSet: "Cannot write DateTimeOffset with Offset=05:30:00"), report and backup schedules,
scheduled scripts, Hyper-V dates, and every time in API and agent JSON. The AD panel says how a sync went when it
finishes. Emptying a search box shows all rows again without pressing Search (24 lists). MeshCentral 1.2.5 runs with
patched `node-forge` 1.4.3, `compression` 1.8.2 and a bundled `image-size` 2.1.0: no high-severity findings left
(9 moderate in `glob`/`minimatch`). The release acceptance suite now runs in India Standard Time.

Run 43219999387 (build 134) was not released: T48 failed (90 passed, 1 failed) — saving a report schedule returned
500 in India Standard Time (next run computed with the local offset). Fixed with the backup schedule's same pattern.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `7f6edc7a57920ab77a11e9095bcc4a236d63efcd3a2464ba2f399caafbf6b473` |
| Zentriq.msi | `fad05fc08d19798ae868bff983200134686e45f8460bcd520afaafad2b4dc9cc` |
| ZentriqAgent-x64.msi | `452a1d980b9d1396a54480dcb2b6b5ac23f42bdba1c8b13b0505fba86fb468f0` |
| zentriq-agent-linux-x64.deb | `745097f6c118fca86009a38075fb17fd786c5d99525352a3f93e4bb8bc7002c6` |
| zentriq-agent-linux-x64.rpm | `cb721aee4c9cb9d19f5e4ad2acadc63114f047826155345cf6dbbe31cbcd6390` |
| zentriq-agent-linux-x64.tar.gz | `7aeb49b19ff2ea42f835e78eae2c6b38b9da3d73e16984bb3e7cd7ad650771ec` |
| zentriq-agent-linux-arm64.deb | `9b5d8d47dbf68ad39d4d71202c76811955af5c57d4c1a0709c8e9ceae5fa0313` |
| zentriq-agent-linux-arm64.rpm | `e7aa79546b5e39e7b2dfc5841f0e07e1fecd6e4ab1385b4f0d84e8b8be1d0b29` |
| zentriq-agent-linux-arm64.tar.gz | `b2df355e8094b8156e438a313ab265dbb1849de5e3aa62565dac5190e0b0c84f` |
| Zentriq-1.1.1-msi-offline-kit.zip | `0d2f2f054a24c29b900c14965f0b35d4198764498cf3f293390bf2a42bad2ae3` |
| Zentriq-1.1.1-docs.zip | `6e1a9e39714765edc1f99487f4e76e755c1487d252f399bf39f54beec2232972` |

## Build 133

GitHub Actions run 43199242180, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM plus an Ubuntu job for the Linux agent. Release: `v1.1.1-build.133` (pre-release,
**unsigned**), package version **1.1.1.133**, commit `7fa7a73`. Results: unit + PostgreSQL integration tests **482 PASS**
(484, 2 skipped); installer acceptance **91 passed, 0 failed** (10 not run: need hardware, a domain, a reboot or old
Windows); upgrade suites **14/14** (schema 42); Linux agent on 11 distributions **11/11**.

New in build 133 (go-live hardening): the console and agent port accept only TLS 1.2 and 1.3 (T100); console sessions
end 12 hours after signing in; signed agents accept only update packages signed by the same publisher; DigiCert
KeyLocker signing mode and configurable signature details in the build; dependency audit in the quick build. The first
audit found 12 known vulnerabilities (4 high) in the dependencies of the bundled MeshCentral 1.2.5; the web console and
.NET packages have none.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `fd9df6653c073fbb8fd42256142f1e8f53b10dfbf42f128e41ddd0343a134836` |
| Zentriq.msi | `14cfeaab2148306c18c0a1872592394a0ef97d668d56ba54489ad8312a22d044` |
| ZentriqAgent-x64.msi | `cf7cb3bdaf905711c4bd7aa348168928e44acba2cc2c88bd09ee03017330807c` |
| zentriq-agent-linux-x64.deb | `25251e575b8b9c543e582f163c52cb77ba2a6bbf9b047b6da40ce2fd7068345a` |
| zentriq-agent-linux-x64.rpm | `cd82064e9cd266f1509d4ad886e5375c91f58edb73335db77dbc720b1db17e33` |
| zentriq-agent-linux-x64.tar.gz | `0186a60b0a1729cf70633b3b91a415ba25280891e2bf2cb0932a27a4b789af4d` |
| zentriq-agent-linux-arm64.deb | `311e249351fba0a55bd0fa775dbd77857ddd01b133a9fb916b6d08f4558c035d` |
| zentriq-agent-linux-arm64.rpm | `0cff5bb77b29402f43d5e61a72d0b22a56a2d561511bb526c4c488be18681315` |
| zentriq-agent-linux-arm64.tar.gz | `669c654ed226bfa943b4b0699671902aa6014060f66c603562fddc59e067ebda` |
| Zentriq-1.1.1-msi-offline-kit.zip | `c490f0ec44f1726b97cfbed47618103580ab2d6ee6b76adc33dcee7666f67f01` |
| Zentriq-1.1.1-docs.zip | `0e41879485b114e37f312ce5f63e3d4a9d994bb7063ee829ff9bbfbc2dcb33b7` |

## Build 132

GitHub Actions run 43182444766, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM plus an Ubuntu job for the Linux agent. Release: `v1.1.1-build.132` (pre-release,
**unsigned**), package version **1.1.1.132**, commit `9f6b98e`. Results: unit + PostgreSQL integration tests **479 PASS**
(481, 2 skipped); installer acceptance **90 passed, 0 failed** (10 not run: need hardware, a domain, a reboot or old
Windows); upgrade suites **14/14** (schema 42); Linux agent on 11 distributions **11/11**.

New in build 132: the Device Experience page has no tagline under its title.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `5178bebe8ac262438a9d34bc0df97969b46708dda931e709bb1bb9e8ebc6474c` |
| Zentriq.msi | `159041582298af17db0f63bdf91b52e61ceeed0e8a5f5f006891c6c4a29debf6` |
| ZentriqAgent-x64.msi | `52bcf9a9ed079425d7811923bdfb79af52c0c9e2f25729738c1553a20c11d73c` |
| zentriq-agent-linux-x64.deb | `46dbb0bb93acebfc5da8c2a1a0dcbc5541da4a69feee377578a016ee64c68b9a` |
| zentriq-agent-linux-x64.rpm | `50c14d7511645267b6f49617a1bf1a50af2f266ef6626579a1d1b6d3ed713b18` |
| zentriq-agent-linux-x64.tar.gz | `e42eb11db5dc8e713e053a490773c735f8a730cfb110e1c8922f7434dc71f145` |
| zentriq-agent-linux-arm64.deb | `9bcffd0eb0b6dc26e9661ddbf00367e2c1fe28f7dcdff53a90a92da83838bf38` |
| zentriq-agent-linux-arm64.rpm | `e6cc8c16de9522e16648a8fb81dfda38c5f92a1c3ef1d099007d6091bf10f1b9` |
| zentriq-agent-linux-arm64.tar.gz | `fc485565e30d117968c4cb6da708ad14942b4b5d6c189d6632741f4936e33c6a` |
| Zentriq-1.1.1-msi-offline-kit.zip | `9353a7d98e1225c56dd00fb7681129c11da75090bb2a3053317e6db00c3e2081` |
| Zentriq-1.1.1-docs.zip | `02137eb7e032e4bd9915eff9e5fff0f6d6624e10828f548e053ee85f80fea562` |

## Build 131

GitHub Actions run 43161426091, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM plus an Ubuntu job for the Linux agent. Release: `v1.1.1-build.131` (pre-release,
**unsigned**), package version **1.1.1.131**, commit `c006e34`. Results: unit + PostgreSQL integration tests **479 PASS**
(481, 2 skipped); installer acceptance **90 passed, 0 failed** (10 not run: need hardware, a domain, a reboot or old
Windows); upgrade suites **14/14** (schema 42); Linux agent on 11 distributions **11/11**.

New in build 131: product keys found during inventory are kept encrypted, hidden by default and shown on request
(audited) — *Software Licenses › Product Keys* and View on the Activation tab for Windows and Office (T99); the product
and licence dialogs offer the software, publishers and versions found in the inventory as pick lists, with free typing
still possible; licence type **Retail**. See [Software license management](software-license-management.md).

Run 43148045322 (build 130) was not released: T92 failed (89 passed, 1 failed). An automatic patch scan was running
when the agent was installed again and enrolled under a new registration; the scan stayed *running* under the replaced
registration and blocked every new scan of the device. Fixed: when an agent checks in, open scans and queued work of an
earlier, no longer active registration of the same device are taken over (scans and queued work are queued again,
installs and scripts already sent are marked failed).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `0f6141fa127a22cfaa0faa2e3305a73f314078cbe399c0fd2d108a2b3d92e671` |
| Zentriq.msi | `ea09f40d79f0e200c958bb4a2c67fcd48c78ea97d2540e10492368bbab33196f` |
| ZentriqAgent-x64.msi | `d66695388ae30d540c513f2cc5b0f2cfe4aeafd7b58fc39b1117719267c0a9d4` |
| zentriq-agent-linux-x64.deb | `34e6005bcf43dfd0eafea34ce721d7ed681a9136a92681837c88071203ab47fb` |
| zentriq-agent-linux-x64.rpm | `24d44872541a1604ce5b0e0ae076c503b618f177d97dfd2529f568a244184c27` |
| zentriq-agent-linux-x64.tar.gz | `efa64eef20d6f3bf4a8c2fe8323c469114109e56fd8ca5a939d27d3ba6781d76` |
| zentriq-agent-linux-arm64.deb | `747602a9a782370aa64a7c606365b73ec3fce8db48bde5ce3c58a8a0950fd257` |
| zentriq-agent-linux-arm64.rpm | `9fcb20659a2c643ce371b5a254f7adbc6621e1e1cbd2619f11e9de375c811499` |
| zentriq-agent-linux-arm64.tar.gz | `dff94e6d8c58da56bf3a3fd436f193ad8c7cb80b43e7d7de9aeaa1f67a3431d7` |
| Zentriq-1.1.1-msi-offline-kit.zip | `cbc7c70c4dda3b02e1d8438f59a92e9af456942db3a8ae3c9f562f1dd4fe2034` |
| Zentriq-1.1.1-docs.zip | `815bf52af9ccac60ce9380adac7bd4aeaeddb8b082cfe70aa9689a3c66ded4e9` |

## Build 129

GitHub Actions run 43084157690 (attempt 2), workflow `windows-release`, on a GitHub-hosted **Windows Server 2022
Datacenter 10.0.20348** VM plus an Ubuntu job for the Linux agent. Release: `v1.1.1-build.129` (pre-release,
**unsigned**), package version **1.1.1.129**, commit `3259a52`. Results: unit + PostgreSQL integration tests **464 PASS**
(466, 2 skipped); installer acceptance **89 passed, 0 failed** (10 not run: need hardware, a domain, a reboot or old
Windows); upgrade suites **14/14** (schema 41); Linux agent on 11 distributions **11/11**.

New in build 129: the Security Pack is part of the **Advanced** edition (no longer a separate add-on); the privilege
management, BitLocker and USB control pages have no tagline or intro boxes; the side menu has no dividing lines between
or inside modules, module icons on tiles, the open module as a gradient card and the active page as a highlighted pill.

Run 43066420069 (build 128) was not released: T92 failed — the patch scan kept running after Windows Update was disabled
because the service stayed *stop pending*, so the watchdog (which waited for *stopped and disabled*) never fired, and the
test's diagnostics read a field that does not exist. Fixed: the watchdog ends the scan as soon as the service is
disabled; the diagnostics print whatever fields the actions have. The first attempt of run 43084157690 passed every test
but GitHub's artifact service failed the upload (HTML error page), so publishing was skipped; the failed job was re-run
on the same commit, so the installers were rebuilt (Linux packages unchanged).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `9578f14b8b9e5c4080dee28852331da04ba5adfa66598207a3bfd2086abd8b70` |
| Zentriq.msi | `0d1fab359ae8f0a862b8d497e2ceb669f3126f0a9773f9e4fc8026edaf902297` |
| ZentriqAgent-x64.msi | `bc49d5ca4dba3262fd1de41aa8367a2976ba6d96dc475b0b7ba469b2b995e653` |
| zentriq-agent-linux-x64.deb | `dc3ac125606e845519960ab6d0532182bb03a842c8303bd8d55d47b21231c2ab` |
| zentriq-agent-linux-x64.rpm | `edc241bf332a88bc6acc5ca169b070022e0fefafad3072d02f33497ca984c38c` |
| zentriq-agent-linux-x64.tar.gz | `adf1f66eab86115e597a640252a80fef4e56570eaf54537d29d4f81c05dffcaa` |
| zentriq-agent-linux-arm64.deb | `ca091768dea4a8f0cfa94b1e3ae5e438aa27f39e5861d9f4e1f1233fe48e70a3` |
| zentriq-agent-linux-arm64.rpm | `1ee1a6d9eb175c4be817d4d29e730092b64e76ddbf8ca2e17b6619b5e8cc52a6` |
| zentriq-agent-linux-arm64.tar.gz | `78c10a946c4c7c6641056db7716873dfe4e2b38941f65aa16d703a759cb53562` |
| Zentriq-1.1.1-msi-offline-kit.zip | `960a6b55e8b64aa81c8fe875393228cde8f393ee1eec90c343f21eb438330f67` |
| Zentriq-1.1.1-docs.zip | `fa4508628d10a80e463a3392a3710c36dd4606c4b48320bde3e3cceb9c1c2eb4` |

## Build 127 (Release 4)

GitHub Actions run 43023450337, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022 Datacenter
10.0.20348** VM plus an Ubuntu job for the Linux agent. Release: `v1.1.1-build.127` (pre-release, **unsigned**), package
version **1.1.1.127**, commit `175a853`. Results: unit + PostgreSQL integration tests **464 PASS** (466, 2 skipped);
installer acceptance **89 passed, 0 failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade
suites **14/14** (schema 41); Linux agent on 11 distributions **11/11**.

New in build 127 (Release 4, Security Pack — separately licensed): endpoint privilege management (T96), BitLocker
management (T97), USB device control (T98). See [Security Pack](security-pack.md).

Runs 42954492328, 42968208381, 42982533057, 42995851817 and 43009387543 (builds 122–126) were not released; each stopped
at failed acceptance tests, fixed before the next run:

| Build | Failed | Fixed |
|---|---|---|
| 122 | T97, T98, T68, T92 | BitLocker added a recovery password to a decrypted system drive before the TPM check (and the reason did not reach the console); USB writes recorded at 0 bytes and before the agent had the policy; live connection deaf for 15 s after a wake; reversed outage; patch scan hung after Windows Update was disabled |
| 123 | T98, T92 | USB drive letters of GPT disks (Storage provider); interrupted patch scans handed out but not confirmed were never requeued |
| 124 | T98 | **The test model matched the runner's own virtual disks (including C:)**: test devices now by exact device ID, the disk Windows runs from is never restricted; block also takes a disk offline where turning the device off needs a restart |
| 125 | T98 | Strict-mode error in the new safety check of the test |
| 126 | T68 | Outage of zero length when a check-in arrived before the live connection reopened |

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `55927377ee8ccf4f981a00c4e6a84d757de81d3ba73dc1d344903f4bf01f67eb` |
| Zentriq.msi | `d0a063056b3ced3108e4dc37fe4c6d021667c94cf462d9562c52b13c5e839416` |
| ZentriqAgent-x64.msi | `c1e5466de6a49a3c382f383346de51e1a91614579f5fcf3c60299456c446c66f` |
| zentriq-agent-linux-x64.deb | `4cdef44bc41be5a62735925376da7e5832e08f1892e0e00db2afe6541af2218a` |
| zentriq-agent-linux-x64.rpm | `6fa9c8e448583c3c4e1c8f7ec7ea4bb74ee01092768a7bed38e8266b6e3248e2` |
| zentriq-agent-linux-x64.tar.gz | `ef5a5ff9128c709a0a61bd5da347edd2ebca4457f592c80b5d364c0741a31a16` |
| zentriq-agent-linux-arm64.deb | `92cc4829d512a16dd3dc7363edaf4be26c532fe5457df92f0d03d3373c775038` |
| zentriq-agent-linux-arm64.rpm | `9d8beae08f863923bc40b54fc33a89e7b4288722e45111483b918b73196784f4` |
| zentriq-agent-linux-arm64.tar.gz | `512369aded786c89a3bf61678dec8c138062914144a8e92107470d32dca2829e` |
| Zentriq-1.1.1-msi-offline-kit.zip | `3d9b335832d3ec200d09603e22cd8128dd52b2f838e01f1fccd0611eeaa02ca9` |
| Zentriq-1.1.1-docs.zip | `25d2e6c8d2724806d576abe0bcb863e05d95eaf0f1c261f41e93c7bde2b6fb0d` |

## Build 121 (Release 3)

GitHub Actions run 42932627468, workflow `windows-release`, on a GitHub-hosted **Windows Server 2022 Datacenter
10.0.20348** VM plus an Ubuntu job for the Linux agent. Release: `v1.1.1-build.121` (pre-release, **unsigned**), package
version **1.1.1.121**, commit `0ce61b2`. Results: unit + PostgreSQL integration tests **459 PASS** (461, 2 skipped);
installer acceptance **86 passed, 0 failed** (10 not run: need hardware, a domain, a reboot or old Windows); upgrade
suites **14/14** (schema 40); Linux agent on 11 distributions **11/11**. (Run 42920619424 for build 120 stopped at the
last step of the new test T95 — a strict-mode error in the test script; fixed, no product change.)

New in build 121 (Release 3):

* **Software metering**: Windows and Linux agents record the programs run in users' sessions (minutes, launches, per
  user and day); Software Licenses › Software Usage, used / unused installations per product with the possible saving,
  Uninstall from unused devices, programs per device, alert for installations not used for 90 days; Settings: on/off,
  days without use.
* **Device Experience**: score 0–100 per device from start-up time, crashes and hangs, blue screens, unexpected
  shutdowns, service failures, processor / memory pressure, disk space, battery and uptime; fleet page with trend,
  problems, applications that crash most; device tab with events and resources.

| ID | Test | Result |
|---|---|---|
| T95 | Software metering and Device Experience | **PASS** — zq-meter-app.exe metered (3 min, runneradmin); product installation used; score 100 (good), 10 samples; metering turned off and on again on the device |

Tests added: `Release120Tests` (the agent's recorder, system programs not metered, the score, catalogue programs) and
`Release120DbTests` (usage and experience stored with the inventory, sent twice without duplicates, used / unused /
recent installations).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `2c2226250e8ba94da93a680481bf7a09322ca1f769b3c92d426f75ae1f8db8c1` |
| Zentriq.msi | `660dd0eeecabfb798acedba887f00d50da5607511a71b48ab8c78dd439a87a0c` |
| ZentriqAgent-x64.msi | `52391f9d2f1de1276a17d3adb3dc2eac8613c761ab6cab65c30d7f5ccf00fac9` |
| zentriq-agent-linux-x64.deb | `85845001ee75b2f4d9a8541d77f21f4470ca096f3b4859abaa8365bb4e698b5d` |
| zentriq-agent-linux-x64.rpm | `334c6c74d82dd342af2026b9030d3b3effda2ac2e59ae4bd4cf4031d927fb866` |
| zentriq-agent-linux-x64.tar.gz | `30d8bbfa402d115967d47abe2d78a6ecd3c0f82d6012fdb24296909524cd2bbf` |
| zentriq-agent-linux-arm64.deb | `01c41538c4ab9471eb35cd645e5d94720f0d2bc6b25da4eea75360b3f5b9e2dc` |
| zentriq-agent-linux-arm64.rpm | `4d52795462b6dcfa6fc4f06bf1e81a6a561998b74037f08a05ebdb23c3860fd9` |
| zentriq-agent-linux-arm64.tar.gz | `0ac45733402e6f4de7d26f7c24ce682954c35fbad68a2a97db1a0cab32022e79` |
| Zentriq-1.1.1-msi-offline-kit.zip | `97d3e00d0ab69da58326ef64f75244845f9a19bea5376415b338d5817ea27649` |
| Zentriq-1.1.1-docs.zip | `904f5844be20f51c3188c4794c835eeeafb3e9aea67fd844226228896cb9c50d` |

## Build 119 (run 42868622076, commit `a5ab68e`)

Results: 448 PASS (2 skipped); acceptance 85/0; upgrade 14/14; Linux 11/11.

New in build 119:


* Console menu: each module is a heading with an icon that opens and closes its pages (one module open at a time; the
  module of the current page opens by itself); pages stay in boxes, indented under the heading.
* Network Inventory: switches, routers and neighbours open inside Network Inventory (`/network/devices/{id}`).
* Remote sessions are compact: Desktop, Files (and Terminal when allowed) only; registry, software, events, details,
  console, Intel AMT and plugins are hidden and their rights not granted.
* Licences: addresses that do not answer are never added; addresses answered only by refused connections (routers,
  firewalls) with no name, MAC or device type are listed in the scan result but not added; devices without an agent
  that did not answer their last scan stop counting until they answer again; agents always count.
* A scanned address that an agent reports as another adapter of its device is merged into that device (one licence).
* Filters stay until cleared (per browser); page controls at the top of every paged list as well.
* Printers: recognised by SNMP device identifier (about 20 makers) without the Printer-MIB, model from the printer
  name, more printer web pages, ports 9101/9102, longer SNMP wait.
* Tray: Get Remote Help has its left margin (build 118 had none). The screenshot shows the problem box and the
  request list still running past the right edge; fixed on `dev/ui-119` for the next build.

PostgreSQL test added: `Release119DbTests` (unreachable device without agent takes no licence and counts again when it
answers; agent device always counts; Wi-Fi address of an inventoried laptop merged into it). Unit tests: printer makers
recognised by device identifier, compact remote session flags (`hide=53`) and rights.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `1743088abf1720a93f8fcab52deee338b576ca37439b0cf1b4a7b7adbdb0c3e6` |
| Zentriq.msi | `2c8b263110d740692d1f0b82e6fae48a5199c1b4ee6da1c14f11f351f56c82e6` |
| ZentriqAgent-x64.msi | `8876cc333bf9ff177f44d54fe752963f008e80283d614185611e54624e04680a` |
| zentriq-agent-linux-x64.deb | `f3f92f9460c2add7175aa508671bb29f9b640a6cf7c59dd0344e1ba96d48161a` |
| zentriq-agent-linux-x64.rpm | `0cc62996500c805fe2064a9f12eace8405d420242b1d990511c4a82b31de7fcd` |
| zentriq-agent-linux-x64.tar.gz | `be0765f18b3a02b33b41a7e619eeae52ae2ced64d2812c05d3c68333c8cdcd16` |
| zentriq-agent-linux-arm64.deb | `7161d43f851ed0308d0fd94758318ec7d0a2f884c7feb30d03a7b02e8c174638` |
| zentriq-agent-linux-arm64.rpm | `a1cd9921dd85852f180ddd2c018ae42de26f2a2dc6bbab132167e7e2f90c98d9` |
| zentriq-agent-linux-arm64.tar.gz | `0466ad38039e69d178a8439c0d6cedd0de15f2b8cfb4d47a84d75bdbe9210373` |
| Zentriq-1.1.1-msi-offline-kit.zip | `470a19bbadff62d5670f39eab497960db02a67c97f37a65f14bf2368d4cca5a6` |
| Zentriq-1.1.1-docs.zip | `a5937539dcdb8c9e7a086da9511bbbc926ed0bbe9db8863ce2b0feb3d3eebb4e` |

## Build 118 (run 42365189724, commit `45e353f`)

Results: 439 PASS (2 skipped); acceptance 85/0; upgrade 14/14; Linux 11/11.

* Tray icon of the Windows agent for every signed-in user: **Software Center** (software IT offers, installed by the
  agent as SYSTEM without administrator rights, optionally after approval in the console), **Get Remote Help** (help
  requests in Remote Support › Help Requests with Connect, Take and Close), **Device Information** and **Check In
  Now**. Console: Software Deployment › Self-Service (offered packages, requests to approve, tray settings).
* Console: menu items in boxes; every add / edit window rebuilt in titled sections with aligned fields (devices,
  accessories, IT assets, Non-IT assets, patch policies and installs, scripts, runs and schedules, licences and
  products, web apps, deployment rules, packages, groups and deployments, security baselines and exceptions).
  Screenshots of the windows are taken in every quick CI run (`ci-quick-logs/screens`).

| ID | Test | Result |
|---|---|---|
| T94 | Tray icon: started on the user's desktop; Software Center installs offered software without administrator rights (and after IT approval); Get Remote Help reaches Remote Support; device information | **PASS** — tray running for the signed-in user; installed without approval and after approval; help request #1 in Remote Support and closed; agent 1.1.1.118 |

PostgreSQL tests added: `TrayDbTests` (offered packages per platform and device group, install at once without a second
job, request and approval, missing package file, help request numbers, tray settings).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `d190df666936884cedb03524f2cab6886b8fce9a9e1cd7bac0d5a60a22163ed0` |
| Zentriq.msi | `0ec845703c0acd747c8f817606f5e30492f65eaa3d968808b3af26dbb1182e7a` |
| ZentriqAgent-x64.msi | `2450ffabffd6396c3900871d25b1040d7cf55a79dac552f5fc77678812c1729a` |
| zentriq-agent-linux-x64.deb | `b95aaa8185d5592513d7892d4b7a2f57860537a6b473ecfbe8f86d6ea86980bc` |
| zentriq-agent-linux-x64.rpm | `6003aeb5eaf2e9f552f9a333935ed73db52b43138d78a9339ccae6d1ecafe85d` |
| zentriq-agent-linux-x64.tar.gz | `ba6abcfb88579f6cc411becde09f07146a248297c7e85e4937150254e60782a1` |
| zentriq-agent-linux-arm64.deb | `6eba4e8034a97011c0356ea4b41a0d0a5127fd8bd45c67fc0b98e6a216ea994c` |
| zentriq-agent-linux-arm64.rpm | `9d6ca6999f382249526dfd70135120b0ca3b9cf102ca4b029ee7ef8c3e8972ea` |
| zentriq-agent-linux-arm64.tar.gz | `d4a10124f28b0460e0b6cb5c2d5fee4ba1fccd0ad128a0c920e75431cb891910` |
| Zentriq-1.1.1-msi-offline-kit.zip | `f9aa903ee08876c39162f3543523bc93110f824a409e7f71adc6eb33ff11ad28` |
| Zentriq-1.1.1-docs.zip | `942e0577cbd46bf568c58aaff0dc3af2b7ed83453ebd2c70881356f6e340191e` |

## Build 117 (run 42353554714, commit `678aa0d`)

New in build 117:

* Console: menu sections in title case (Discovery & Inventory, Remote Support, Secure & Remediate, Insight & Admin),
  brighter menu, section headings and "Asset Intelligence"; darker secondary text in the light theme; fields side by
  side line up (boxes at the bottom of their row, check boxes centred on the boxes).
* Application control: the block message comes back only when a person starts the installer again; retries by the
  software, an updater, a script, a task or a service are stopped without a new message for 4 hours (also for
  re-unpacked copies, by product name and version).

| ID | Test | Result |
|---|---|---|
| T83 | Application control on Windows, now also: after the message was closed, a retry started by a script host is stopped without a new message | **PASS** |

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `77c912979dd1f8eda5d8f95e8da2c226c9c7e1de0df43ffb62d979f3ccb929fb` |
| Zentriq.msi | `a7201e6b7e28dd2370194cabc49f2169dd1fe789a6e5c3966c625740e5698543` |
| ZentriqAgent-x64.msi | `23fdabded5d43c5a5b7375840ebe70bf8d39a62def544e2a22df75f69b11ee2e` |
| zentriq-agent-linux-x64.deb | `b8d554140d7fded5bda785a1d47846acb0715efb830fe54c94dbc60de2e4dd29` |
| zentriq-agent-linux-x64.rpm | `cf954f0167d8c5be5d7da36f230bd115152045de8edcf7c495843a4d988bba59` |
| zentriq-agent-linux-x64.tar.gz | `3cba50cfc49c9aebef1c33e6b0385f6e910863687025f1d112b0dbdc9d249957` |
| zentriq-agent-linux-arm64.deb | `4f1d8dce4cf47686b2c815ed9fd7229aa6c5d23ae39a63dd43ab3b1e7058475d` |
| zentriq-agent-linux-arm64.rpm | `46eb1d4791037125a60764e9c7e58de4032c3c0db33427c0037cf850f91ecada` |
| zentriq-agent-linux-arm64.tar.gz | `0b7b80b8a6ba81cfe5a0c94645706bc0f8928dad08cd11a9f5ab0d56a3d7719a` |
| Zentriq-1.1.1-msi-offline-kit.zip | `0dd84f81f5db84b5e2fb3a1a407e82bf93ce1195b7519316e3414f7ccb3860a4` |
| Zentriq-1.1.1-docs.zip | `ac820b66e11f1c069d7ffe9137942d1cb7c0fbc865486a50df5857a02f88e6c4` |


## Build 116 (run 42343815521, commit `da6a40f`)

New in build 116 (Release 2 of the Endpoint Central comparison; builds 114 and 115 failed T92 / T93 and were not
released — fixed: a scan was lost when the agent restarted, the Disk Space Report script printed nothing):

* **Patch Management** — the agent scans for missing updates (Windows Update Agent: Windows Update or WSUS; apt, dnf,
  yum, zypper on Linux), every 24 h and on demand; missing updates with classification, severity, CVEs and devices;
  approve / decline; deployments to devices, groups, departments or all with restart behaviour; automatic deployment
  policies with a maintenance window; device patch state (missing, failed, restart pending, installed).
* **Scripts & Remediation** — script library (PowerShell, Command Prompt, Bash, sh, Python) with 12 ready-made
  scripts; runs as SYSTEM / root with parameters, time limit, output and exit code per device; checksum checked by
  the agent; remediations (detection, fix, check) and schedules; can be turned off; everything audited.
* Long agent actions (patch scans and installations, scripts) run beside the check-in; one interrupted by a restart
  is scanned again or reported as interrupted.

| ID | Test | Result |
|---|---|---|
| T92 | Patch management: real Windows Update scan of the runner (0 missing), device state, policy validation, a deployment of an update the device does not miss is skipped with the reason, settings validation, activity log without the payload | **PASS** |
| T93 | Scripts: PowerShell as NT AUTHORITY\SYSTEM with parameters, exit code 3 and stderr kept; ready-made Disk Space Report; remediation (remediated, then compliant); 10-second time limit; turned off; ready-made scripts cannot be deleted | **PASS** |

Not testable on the build VM: installing real Windows updates (the runner was up to date), a Linux patch scan on the
11 distributions (the Linux agent's parsers are unit-tested with real apt, dnf, dnf 5 and zypper output).

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `a12078e6d80e181107861a54e3e25af83b42800167864b2afc42668b8bebf899` |
| Zentriq.msi | `081987ed90921000633b49cd2154fe433411d585ab91d1eea33289e681531b48` |
| ZentriqAgent-x64.msi | `d06f81e9f7450c493e560bc98a36428510e79f557a9b8eb3c89d2a0c04eecf36` |
| zentriq-agent-linux-x64.deb | `07fade1270c94739a090112e74de99a221f01a106134f74c224c4654cb28549a` |
| zentriq-agent-linux-x64.rpm | `141e9e46a60a17c6240a375ec26fd18364eb604ab40412fa839dae92de748d36` |
| zentriq-agent-linux-x64.tar.gz | `1f285e318cf081853a77200be6ee621e6a037e48d56555b7ed1a16480ec9dbf6` |
| zentriq-agent-linux-arm64.deb | `93d77c94f5e5e9d5db78c31a063f9a26cd77163328b62075d4a12a2e0e158092` |
| zentriq-agent-linux-arm64.rpm | `65b1e21d9bd3bcbb36791757ad44f30a851a9f3adff855beea8fd4afd5abcadd` |
| zentriq-agent-linux-arm64.tar.gz | `3061b0a562c3d391dcac620007e54903241f93ca6628df7cd652ff8ffc0f5508` |
| Zentriq-1.1.1-msi-offline-kit.zip | `caf99975a560fcf45e270677eae761d1c025739ae344668d0810b13e5c4557e5` |
| Zentriq-1.1.1-docs.zip | `8d3520acc310e20d7afedf55c4e6cd6899d6408f00ea490b7ba92e3365920d2a` |


## Build 113 (run 42253237747, commit `23fed34`)

New in build 113 (Release 1 of the Endpoint Central comparison):

* **Online warranty lookup** — Dell, Lenovo and HP API keys under *Asset Lifecycle › Settings* (stored encrypted),
  *Look Up Warranty* in *Warranty & Contracts*, for selected IT assets and on the device's Lifecycle tab; automatic
  lookup every 30 minutes for new and due devices; manual and imported dates are kept unless overwriting is turned on;
  dashboard widget *Warranty Expiry* and highlights. The agent now reports the system SKU (HP product number).
* **Remote session recording** — *Remote Support › Settings*: on/off, all devices or device groups, retention (90 days
  by default); the consent prompt and privacy bar show "(session recorded)"; *History* has *Play* (desktop and
  terminal player) and *Download*; every playback is audited (permission *remote.recordings*).
* **Console sign-in with Active Directory (LDAP/LDAPS) and Microsoft Entra ID (OpenID Connect)** — *Users, Roles &
  Groups › Sign-in*; directory groups mapped to roles; *Directory Account* and *Sign In With Microsoft* on the sign-in
  page; local accounts and two-step verification unchanged.

| ID | Test | Result |
|---|---|---|
| T89 | Warranty lookup: keys stored encrypted, a made-up Dell key is explained (HTTP 401), devices of other makers are skipped, expiry overview | **PASS** |
| T90 | Session recording: settings validated, the engine is configured to record, recordings list and playback protected, turned off again | **PASS** |
| T91 | Directory sign-in: *Sign In With Microsoft* redirects with PKCE, a forged callback is refused, an unreachable domain controller is explained, group mapping added and removed, local sign-in keeps working | **PASS** |

Also: the live remote engine test now starts MeshCentral with recording on and checks the recorded technician account.
Not testable on the build VM: a real vendor warranty answer (no real keys), a recorded desktop session (no device with
a screen), sign-in against a real domain controller or Entra tenant.

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `35932adf439513d1da8428840f99d45191f1b7a1a90be8d0b3c1ca629159cc79` |
| Zentriq.msi | `2fee7403108e5a47deca87362f7db3df1ed31b17349251c498eedb5a9a1ddda4` |
| ZentriqAgent-x64.msi | `db00a58fc4a8a440811db9a2eea7449990fc3630b244d2bff2392c5e33607570` |
| zentriq-agent-linux-x64.deb | `c66e29cbb5d39b47ff49e5087c8d957ee3c360f15cd9e94c84d7aeb54edb8c6e` |
| zentriq-agent-linux-x64.rpm | `5767a14036eed5f42a6a8ebef4f34b1f438cc5cd207d4686f9ced849e30ad38a` |
| zentriq-agent-linux-x64.tar.gz | `2685ab9d6ceb6117d01c9ab553b43ce0d41ad8ffaa77bdb211ee7c5514afc2cd` |
| zentriq-agent-linux-arm64.deb | `c9bf9a13d5178ebbea7835dc83d2c80ec0b98555fa2a04ad08570d8a02ff861a` |
| zentriq-agent-linux-arm64.rpm | `ea5032333c49014f0b5c6bb692b2e67c79ebf464cadfb82e3775fa5668d01b53` |
| zentriq-agent-linux-arm64.tar.gz | `a6968ee37268d9a9265d09b1b3f259318c79081959e1dfc60e10b6c499558329` |
| Zentriq-1.1.1-msi-offline-kit.zip | `0cecf31a83cc180de98d74a5bbc6d25f5dcf929a91f0e95a303fb5381dbd0d53` |
| Zentriq-1.1.1-docs.zip | `f2889c164de75cd418d501e93c82320224fd20d2e4480d6c095bd174281ae4c9` |


## Build 112 (run 42094367710, commit `4d6c8cb`)

New in build 112 (build 111 failed two new acceptance tests and was not released):

* **Software License Management** — products and how their installations are found, licences (perpetual, subscription,
  volume, OEM, enterprise, trial, freeware), allocations, the licence position per metric, Microsoft 365 cloud licences,
  Windows and Office activation reported by the agent, expiry tracking, alerts (bell, e-mail digest, integration events)
  and dashboard highlights.
* **Web Apps & Accounts** — catalogue of 87 SaaS apps, use seen on devices (DNS cache; only known apps are kept),
  Microsoft Entra single sign-on apps and their accounts, CSV import of user lists, orphaned and inactive accounts,
  shadow IT.
* **Network inventory** — connected devices register (every MAC address on an access port with IP address, IEEE
  vendor, type, switch port, VLAN and moves), subnets and IP address use, IP conflicts, unknown device events.
* Every word on buttons, tabs and menus starts with a capital letter; Title Case for tiles, panels, dialogs and column headers.

| ID | Test | Result |
|---|---|---|
| T86 | Software licenses: Windows activation reported by the agent (ServerDatacenter, Volume:GVLK, licensed); a product found in the inventory with a subscription of 0 licences ending in 5 days raises a shortfall and a high expiry alert; renewal resolves both | **PASS** |
| T87 | Web apps: catalogue (87 apps), CSV import of 2 accounts, the leaver's admin account orphaned with a high alert | **PASS** |
| T88 | Network: connected devices, subnets, MAC vendor status and notifications respond | **PASS** |

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `99ffc629f96be4544cf6fc74c773fd168599d820cac63bda8a9dac31b6cafcc0` |
| Zentriq.msi | `6c6ef461ea212f8d964547d1aa2a97d3e5afd1ee45be051fbbcf1d0cc3336d71` |
| ZentriqAgent-x64.msi | `75cfab8754f4b3a6a7430aafd51acadceffdc274dcb71b608e3dba802edaf266` |
| zentriq-agent-linux-x64.deb | `d9508077092cb25e9c06144a7ed378f2af68deddbd0b481902bc5ca2ee80f691` |
| zentriq-agent-linux-x64.rpm | `890b6e6f3d039c911290c239c03b2d0b760115df26d1a3dcae634da997d45e7f` |
| zentriq-agent-linux-x64.tar.gz | `ffc2a67b67788e7c540af60d315ea0c55a9db1bf558a672c78caf0ea5c70c176` |
| zentriq-agent-linux-arm64.deb | `68c35b7b5f5acbbcd30852595ebce027d844ccba3bf57eec5f8a473c57f27cb6` |
| zentriq-agent-linux-arm64.rpm | `7cb3db5e19077d384da9fd170e275ddb02596581cc85680a94ef59b2f5e10a2b` |
| zentriq-agent-linux-arm64.tar.gz | `6e286a71d2a9b3e27fae47f390ae99719dc50a779dca7ff96a9b3ba1ad54bbe2` |
| Zentriq-1.1.1-msi-offline-kit.zip | `df779f3bbdd780e2446c1b8124dc2c3f5b16845c8b44a00454723955bcf9df6a` |
| Zentriq-1.1.1-docs.zip | `b2d7c72dbedd5af81ecf5d8c5622d2e231c8521f315be1c999df01f52f78580a` |

## Build 110 (run 41966535331, commit `b1c1df3`)

New in build 110: console polish and Software Deployment refinements.

* Software Deployment: no tagline; Title Case tabs and tiles (also on the other modules); every tile opens its tab
  (Blocked / Found Installed open *Events* filtered); shorter, compact text across the console; darker text colours
  for readability.
* *Found on Devices*: click a row to see which devices have the software and approve it for one device, a device
  group or all devices.
* The blocking message on Windows appears once per attempt: closed means closed; retries by downloaders,
  bootstrappers or scheduled tasks are stopped silently; running the installer again shows it again.
* Requests and events carry the full installer details (product, version, publisher, installer type, file, size,
  SHA-256, MSI codes, signature, download origin, parent process and command line) and the device (OS, IP,
  department, agent version, last seen); Linux requests carry the repository's package information.

| ID | Test | Result |
|---|---|---|
| T83 | Windows application control: audit reports; block stops the installer within 2 s with the message, **once per attempt** (second start while open: no second message; closed: does not return; run again: shown again); request with **20 installer details** and the device's OS; approved for this device by SHA-256: runs | **PASS** |
| T82, T84, T85 | Catalogue and inventory approval, push deployment, remote support agent protection | **PASS** |

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `7f677b4195d6230e9ed071b29b07f3125d8545f07c9620e1979d109a84c8c92f` |
| Zentriq.msi | `5097fbc5ed121521e70b0ce9a48043d80a43a9fddb107e398592f262cde2d1a6` |
| ZentriqAgent-x64.msi | `e9d8b9da03ff66e27b482af7abdd7342da36c1fb33aa4962842ca033b5f2834d` |
| zentriq-agent-linux-x64.deb | `428455c83f4fbc7bd24bf7f2a5a88a1524e6f34646fa95e6563b8211e9099c67` |
| zentriq-agent-linux-x64.rpm | `2c510a7e20ad2218c69cfd1468e37d9ebbb6c137b25a567e7718badc64889cab` |
| zentriq-agent-linux-x64.tar.gz | `52084b4ffce1f2a2aaca86509d4f93e0eccb544d681cfff3b71571d9a5a36282` |
| zentriq-agent-linux-arm64.deb | `64439dac491b9ed9f2573804fb5cd4cffa373479e8f1079a10424d4defed09cd` |
| zentriq-agent-linux-arm64.rpm | `183565aae75dcfde0a15e6588761c23b64ee84544aa23dce096bf29380d6ac5c` |
| zentriq-agent-linux-arm64.tar.gz | `90d85a462838fecb1a57a8fc7215916f385cd234aadd058642b6acf77b73b8d3` |
| Zentriq-1.1.1-msi-offline-kit.zip | `cdd9bcdd92b109cb28433c250ed956f6aee21a0f07523866aabb1ba23e04a18c` |
| Zentriq-1.1.1-docs.zip | `5b11ae878ca021d94b7b58c53b2c1c7b369b8ef28ed32d4ca12bcc21c49b0837` |

## Build 109 (run 41934323520, commit `968c267`)

New in build 109: **Software Deployment** (Secure module) and **remote support agent tamper protection** (builds 104-108
failed only in the CI test harness or on test timing and were not released).

* Standard software catalogue (201 well-known applications for Windows and Linux) from which administrators build the
  organisation's approved software list; own catalogue entries; approve from the catalogue, from the installed
  inventory or from a user's request; block rules for all devices, a device group or one device, with expiry.
* Application control per organisation or device group: off, audit (report) or block. Windows: installers are stopped
  before they run, the user sees the message and can request approval; optional WDAC (opt-in, audit first). Linux:
  dpkg/apt and dnf refused through package-manager hooks, zypper reported. Unapproved software found in inventory is
  reported and can be removed automatically.
* Push deployment of MSI/EXE/DEB/RPM packages with per-device status, retry and uninstall.
* Policy changes reach online agents within seconds and the agent reports them at once; the agent's hooks and WDAC
  policy go only with the agent, which needs the uninstall code.
* Remote support agent (ZentriqRemoteSupport) protected like the Zentriq Agent: stop, disable, delete and reconfigure
  refused for local administrators; reinstalled automatically if removed; released from the console.

| ID | Test | Result |
|---|---|---|
| T82 | Catalogue (201 entries), approve from catalogue and inventory, block rule, test, settings; audit mode reaches the agent within seconds | **PASS** |
| T83 | Windows application control: audit reports, block stops the installer within 1 s with the message, approval request from the message, approved installer runs | **PASS** |
| T84 | Push deployment: upload, install with per-device status, failing package reported and retried, uninstall; WDAC audit for a device group | **PASS** |
| T85 | Remote support agent tamper protection: stop refused (exit 5), disable and delete refused, console shows protected, lifted when protection is off | **PASS** |
| A01-A05 | Linux application control: Ubuntu 24.04 (apt), Debian 12 (dpkg -i), Rocky 9 and Amazon Linux 2023 (dnf) block; openSUSE 15.6 (zypper) reports | **PASS** |

| File | SHA256 |
|---|---|
| Zentriq-Setup-x64.exe | `5453bd0d8af76206473563c1fd5217131470586da3b4bf9bea513bd5a171df18` |
| Zentriq.msi | `3abba4f425bc03a3707c848027d8b97ac081355c641471bcf82d93e340aeb452` |
| ZentriqAgent-x64.msi | `353180652fb1e80bbe0ffd8ecc5c322a1b012ef99ae30bfb76e4df0fec4e6bc0` |
| zentriq-agent-linux-x64.deb | `5c9273be44bfa2e7e2b16761f790551a1fa6aecf41bd6cad73be83930c7cdeb4` |
| zentriq-agent-linux-x64.rpm | `0ad3841a0e1e9e2bf0bfcbe8c53efc8f028d220ec354741e2b0682ad16749d35` |
| zentriq-agent-linux-x64.tar.gz | `759882744c91f174631e6430c1fa7661cca3a4b17d9d52a37685e6ebe4d9cd9f` |
| zentriq-agent-linux-arm64.deb | `73e713d1064073c104554769b0b6e496d20da702049580790ac85ccdea8f899b` |
| zentriq-agent-linux-arm64.rpm | `1c4855906dfba0fc95277dfe164170ed6e228846d26fddc61580349793ed3057` |
| zentriq-agent-linux-arm64.tar.gz | `8527c06775a7a80c0a796c63038ede201c2cd662c9b678a0ed29958932bd3eb0` |
| Zentriq-1.1.1-msi-offline-kit.zip | `909b8a048538a694af4781cbee0fbdc1b8d900653e5b450bd46c5cbe2c1306b5` |
| Zentriq-1.1.1-docs.zip | `403f4e2d0a3095a3173958e42a275f9d8668608343222a6c3de6b291b416efe6` |

Previous: build 103 (run 41283941378): 369 PASS, 2 skipped; acceptance 72 passed; Linux 11/11.

New in build 103: Zentriq trusts the **production license signing key** `zentriq-prod-2026-11` (fingerprint
`SHA256:56:39:37:29:89:E5:08:18:1F:DC:2A:CB:94:7D:64:1A:8B:C4:93:A6:E6:A6:3D:44:21:11:67:BB:32:F8:94:81`, confirmed by
the key owner); the development key `zentriq-dev-2026-10` is revoked. A unit test pins the fingerprint.

New in build 102: **Zentriq Agent for Linux** (builds 100-101 failed only on test assertions and were not released).

* Packages for x64 and ARM64: `.deb`, `.rpm` and `.tar.gz` (self-contained, systemd service `zentriq-agent`), served by
  the server and attached to the release. One-line install command in *Agents › New enrollment code* (downloads from
  the agent port trusting only the pinned server key, checks the SHA-256, installs and enrolls).
* Identifies the distribution and its family, version / LTS, **edition** (e.g. Ubuntu Server, RHEL Server, Fedora
  Workstation, SLES / SLED) and **server or desktop** (stated edition, meta-packages, display manager / graphical target
  / sessions, chassis), desktop environment, kernel and package manager; plus the full inventory (hardware, packages,
  services, users, security settings).
* Same features as Windows: live connection, schedules, service start / stop / restart, package uninstall, self-update
  per platform and format, remote support agent for Linux, tamper protection (package removal and `systemctl stop`
  refused without a code, watchdog timer), Linux checks SL-01 to SL-13 in Security Configuration.

| ID | Test | Result |
|---|---|---|
| T81 | Ubuntu 24.04 in WSL against the installed server: console install command, enrollment, inventory (Ubuntu Server, Server), live connection, 11 Linux checks evaluated, package uninstalled through the console, removal refused without a code and done with one | **PASS** |
| D01-D11 | Ubuntu 24.04 / 22.04 (desktop), Debian 12 (deb, tar.gz), Rocky 9, AlmaLinux 9, Oracle Linux 9, RHEL UBI 9, Fedora 41, openSUSE Leap 15.6, Amazon Linux 2023: install, identify, collect, remove | **PASS** |
| T53 | Security configuration with 43 checks (30 Windows + 13 Linux) | **PASS** |

**License server** (separate product, workflow `license-server`): release `license-server-v1.1.0-build.13`,
`Zentriq-LicenseServer-Setup-1.1.13.msi` (SHA256 `ebabe8222cc0570a87373f44274bd7c06320e54932079fbd4483b98179215f68`).
One Setup for Windows Server instead of the zip and command prompt: it installs the server and its own PostgreSQL as two
Windows services and opens a browser setup wizard (owner, signing key created or imported, key backup and product
entry, who can reach the server: this computer only, or HTTPS with Let's Encrypt or your certificate). The key unlocks
by itself after a restart; daily database backups. Tests: 14/14 (Linux, incl. the wizard), Windows Setup test 7/7.

| ID | Test (license server Setup, Windows Server 2022) | Result |
|---|---|---|
| S01 | Silent install: services (server as its own virtual account), loopback-only listeners, portal leads to the wizard, data folder closed | **PASS** |
| S02 | Wizard: owner, key ceremony, product entry, encrypted backup, finish only after the backup is confirmed | **PASS** |
| S03 | Subscription offline file, perpetual online + check-in, customer license file bound online, tampering rejected | **PASS** |
| S04 | Both services stopped and the server started: database starts as dependency, key unlocked without a prompt | **PASS** |
| S05 | Public mode with own certificate: service restarts itself, HTTPS with that certificate, wizard 404 from the network, port taken by another program reported (server keeps running), back to local | **PASS** |
| S06 | Daily and on-demand database backups | **PASS** |
| S07 | Uninstall keeps the data; reinstall continues with the same key and licenses | **PASS** |

New in build 99 (builds 96-98 did not pass acceptance and were not released):

* **IT accessories: add categories.** The category field offers *+ Add category…*; the *Categories* button adds,
  renames and deletes categories (in use: refused). Categories are kept in their own table (migration V0031, 15
  built-in categories plus the ones already used).
* **Agents: no "Tampering blocked" message** on each device; only *Protection paused* is shown.
* **Agent service Stop / Restart with a code.** Stop and Restart in the Services console (and `net stop`, `sc stop`,
  `Stop-Service`) are no longer greyed out. While tamper protection is on, the request is held (*Stopping*) and a code
  dialog opens for each signed-in administrator: with the device's code or the code for all agents, **Restart service**
  restarts it and **Stop service** stops it. Windows does not let a service refuse a stop it has received (an SCM test
  in build 97 showed that a refused stop leaves the service unable to take any request, error 1061), so without a code
  (cancel, wrong code, two minutes) the agent completes the stop and starts again by itself at once, and the attempt is
  reported as tampering.

| ID | Test | Result |
|---|---|---|
| T78 | Stop without a code: held (StopPending), wrong code refused, cancelled → started again at once (new process); code + Restart → restarted (new process); code + Stop → stopped; disabling refused; console pause / resume; device code and code for all | **PASS** |
| T67 | Uninstall protection; stop without a code held and started again | **PASS** |
| T69 | IT accessories incl. built-in and added categories | **PASS** |
| T29, T47, T60, T79 | Revocation, updates and remote support with the new service host | **PASS** |

New in build 95: **license files validated by the license server**. Zentriq sends the customer a signed license file
bound to no server; *Licensing › Import license file* checks the signature, has the Zentriq license server validate it
(license active, newest file, activation free) and only then activates the license, bound to that server. Air-gapped
servers use the same file on the license server's offline page. The license server, its signing code and tool and its
documentation moved out of the customer product (`licensing/`); customer packages carry only customer documentation
(no test report, no code-signing notes).

| ID | Test (license server, Windows local edition) | Result |
|---|---|---|
| L08 | License file for the customer: validated and bound by the server; a reissued file replaces the old one | **PASS** |
| L01-L07 | Setup and key ceremony, start, sign-in, subscription and perpetual licenses, online/offline activation, tamper detection, backup | **PASS** |

New in build 94: **key ceremony** for the production license signing key (generated on the license server's own
machine; ECDSA P-256; encrypted PKCS#8 with AES-256 and PBKDF2-SHA256 600,000 iterations; owner-only file; SHA-256
fingerprint; ceremony record; sign/verify self-test at every start); **Verify file** in the license portal and test
files for license generation; **local edition for Windows** (`Zentriq-LicenseServer-Local-win-x64-1.1.1.zip`:
self-contained server, portable PostgreSQL 17, `zls setup | start | stop | status | backup | key-info`); Zentriq
accepts `http://localhost` as license server address for local testing.

| ID | Test (local license server, Windows PowerShell 5.1) | Result |
|---|---|---|
| L01 | Setup: own PostgreSQL, key ceremony (encrypted key, owner-only ACL, public entry, record), owner account | **PASS** |
| L02 | Start in the background; portal and offline activation page answer | **PASS** |
| L03 | Owner signs in; portal shows the ceremony's key id and fingerprint | **PASS** |
| L04 | Subscription license (3 years): offline file verified with its entitlements | **PASS** |
| L05 | Perpetual license: online activation; support extension arrives with the next check-in | **PASS** |
| L06 | A changed license file is rejected (bad signature) | **PASS** |
| L07 | Database backup and stop | **PASS** |

New in build 93: licensing by **IT devices** (per device, network devices included), **non-IT packs** (250 / 500 / 1,000 /
2,000 / 4,000 / unlimited), **cloud and VM instances** and **remote support technicians**; IT accessories unlimited.
Trial 30 / 50 / 10 / 1; **free tier** 25 / 25 / 5 / none (Standard edition). Subscriptions for 1, 3 or 5 years, perpetual
licenses with yearly (multi-year) support. **Online activation** with a license key, daily check-ins with a 30-day lease,
deactivation; offline activation kept for air-gapped servers. New **Zentriq License Server** (`licensing/`, released as
`Zentriq-LicenseServer-1.1.1.zip`): activation API, offline activation page, license portal.

| ID | Test | Result | Detail |
|---|---|---|---|
| T81 | Licensing plans and online activation | **PASS** | plans and metrics reported; bad key 400, http address 400, unreachable server 502 with a clear message; still Trial |
| T24 | Trial limits | **PASS** | limits: devices 30, nonit_assets 50, cloud_instances 10, technicians 1 |

New in build 92: the product is named **Zentriq Asset Intelligence** (console, installer artwork and package
description); **Re-run** for finished scans (a new scan with the same targets, exclusions, credentials and options);
agent commands on the device: `--checkin-now`, `--collect-now`, `--diagnose`, `--restart`.

| ID | Test | Result | Detail |
|---|---|---|---|
| T80 | Agent check-in and diagnosis commands | **PASS** | `--checkin-now`: Checked in (last check-in updated in the console); `--diagnose`: no problem (server key matches); `--restart`: running again |
| T34 | Scan re-run and history | **PASS** | re-run started a new scan with the same name and targets, the original kept; delete single and by age |

New in build 90: **agent tamper protection for stop and disable** — while protection is on, nobody on the device (local
or domain administrators included) can stop, disable or reconfigure the agent service, change its registry key or its
program folder; changes made behind its back are undone and reported; a watchdog task restarts it after a reboot;
`--stop`, `--disable`, `--pause <code>` with a one-hour code (device code or code for all), `--enable`; console control per
agent (pause / resume protection, restart, disable, one-hour device code). **Automatic agent updates** (optional, off by
default, limit of simultaneous updates).

| ID | Test | Result | Detail |
|---|---|---|---|
| T78 | Agent stop and disable protection | **PASS** | Services, sc.exe and the registry refused; program folder read-only; watchdog task present; wrong code refused and reported (audit + agents list); stop with the device code and `--enable`; disable with the code for all and `--enable`; protection back each time; console pause allowed Stop-Service, resume refused it again |
| T79 | Automatic agent update | **PASS** | off by default; an agent installed at the older version updated itself to 1.1.2.90 without a console request |
| T67 / T47 / T29 | Uninstall protection, console update, revocation | **PASS** | unchanged behaviour |

New in build 88: the *Cloud & Infrastructure › Add connection* dialog is laid out in numbered sections (Platform grouped
into Public cloud and Virtualization, Connection, Sign-in, Scope, Synchronisation) on one aligned two-column grid, checked
for all nine platforms at desktop and narrow widths. No API or database change.

New in build 87: **role-based access per area** (dashboard, IT inventory, non-IT inventory, IT accessories, lifecycle, cloud,
activity log, reports each with their own see / change permissions; menus, pages, dashboard widgets, report data sources and
the API all follow them), **built-in roles** (IT Asset Manager, Non-IT Asset Manager, Non-IT Asset Viewer, Asset Lifecycle
Manager, Cloud Administrator, Security Analyst), **custom roles** and **user groups**, with rights applied to signed-in users
at their next request; and **log retention and export**: audit and activity logs kept one year by default (90 days to 10
years or for ever), archived before removal, scheduled exports every 3, 6 or 12 months, export a period now, copies to a
backup destination, CSV downloads.

| ID | Test | Result | Detail |
|---|---|---|---|
| T76 | Roles and groups | **PASS** | 7 built-in roles (read-only); custom role through a group: non-IT, dashboard and reports only (12 other areas refused, report sources: nonit_assets); no privilege escalation; role in use cannot be deleted; switching the group to the viewer role applied to the live session without signing out |
| T77 | Log retention and export | **PASS** | defaults 1 year; 30 days refused; export of 30 days (audit + activity) with checksum and manifest; scheduled half-year archive made; audit and activity CSV downloads |
| T55 | API tokens | **PASS** | existing and new tokens with *Export reports* reach report data |
| — | Unit / PostgreSQL tests | **PASS** | report sources need their area's permission; built-in roles and group grants; audit entries removable only by the database owner through the purge function, never the last 90 days, removal recorded with the last hash; archives contain exactly the period with formula-safe CSV and checksums; retention cut-offs and scheduled periods |

## Build and packaging

| Step | Result |
|---|---|
| `build.ps1` (.NET SDK, NuGet audit, warnings-as-errors for vulnerable packages, web console `tsc` + Vite build) | PASS |
| `test.ps1` – unit + PostgreSQL integration tests | PASS – total=45 passed=45 failed=0 |
| `package-windows.ps1` – server publish, Zentriq Agent (.NET Framework 4.8) build, ZentriqAgent-x64.msi, Zentriq.msi (ICE validation), Burn bundle, checksums, manifest | PASS |
| Code signing | NOT RUN – no signing certificate configured; artifacts are unsigned (Windows shows "Unknown publisher" / SmartScreen "Run anyway") |

New unit/integration tests in 1.1: Windows (WMI/registry), Linux (SSH output) and SNMP inventory mapping; enrollment
code format and server key pin; agent CA issue/validate/weak-key refusal; credential encryption bound to its record;
inventory persistence against PostgreSQL (agent + agentless records of one device merge into one asset, software list
replaced) and the trial's 30-device total cap.

## Release artifacts (SHA-256)

```
8c15c803ff8b3fc15ab82f5b9081dc5fb02db3d02ba519423552bd5f1a45a9ce  Zentriq-1.1.1-docs.zip
5c31f1c8ed049f89524aebbbc2fa5b7715d18e65614dfc5070b1bd90b57680cd  Zentriq-1.1.1-msi-offline-kit.zip
01f8c9708436a15671e38adb404232b2f679f2fffc5a5abaf198175da0589711  Zentriq-Setup-x64.exe
58db92aa1b30856263f83b2c6ade65b128f6d7b84d8733da3e83b9fbbe40dd1a  Zentriq.msi
daee1c325419159263c2cb78f9729eefe2cf3a85c05f5857f54101b1b61b3a76  ZentriqAgent-x64.msi
```

License server (separate release `license-server-v1.0.0-build.3`):

```
08049bd29fe1e8bc9fa12e9fb10c948febf6d477534b458f8ebe9991066fc237  Zentriq-LicenseServer-1.0.0.zip
28b5caf2aecf9667d174793dd724c2b53836c64eee7a8ed0d41257e8c1c270f6  Zentriq-LicenseServer-Local-win-x64-1.0.0.zip
```

## Installer acceptance (tests/installer/Invoke-InstallerAcceptance.ps1)

| ID | Test | Result | Detail |
|---|---|---|---|
| T01 | First-time installation (silent, answer file) | **PASS** | exit 0 in 2 min |
| T02 | PostgreSQL provisioned as a Windows service | **PASS** | running, loopback-only |
| T05 | API and worker services running under virtual accounts | **PASS** | ready: {"status":"ready","checks":{"database":"ok","schemaVersion":4,"expectedSchemaVersion":4,"initialized":true,"worker":"ok"}} |
| T03 | Database migrations applied | **PASS** | schema version 4 |
| T06 | Trial initialized for 14 days | **PASS** | expires 10/26/2026 05:43:12 |
| T04 | First administrator can sign in | **PASS** | signed in as admin@ci.zentriq.test |
| T07 | HTTPS certificate is valid and trusted on the server | **PASS** | TLS OK, firewall rule present |
| T22 | Start menu and Desktop shortcuts use the Zentriq icon | **PASS** | Start menu + Desktop shortcuts with zentriq.ico |
| T23 | Web console sign-in page is served (not the placeholder) | **PASS** | index + /assets/index-XBtEI3Cc.js (266 KB) |
| T08 | zentriqctl verify (end-to-end health) | **PASS** | all checks passed |
| T09 | Service restart does not reset the trial | **PASS** | trial unchanged |
| T10 | Repair keeps data and trial | **PASS** | repaired; trial unchanged; sign-in works |
| T11 | Encrypted backup and deep restore validation | **PASS** | zentriq-20261012-054348-ci.zbak (32 KB) |
| T12 | Tampered/unsigned license is rejected | **PASS** | rejected with 422 |
| T24 | Trial: every module enabled, 30 devices in total | **PASS** | limits: {"devices":30} |
| T25 | Company profile can be edited and read back | **PASS** | profile saved (Zentriq CI Private Limited) |
| T26 | Agent: enrollment code, MSI download from the console, silent install, inventory received | **PASS** | runnervmtn0fv: 73 applications, 16 GB RAM, health online; MSI signature: NotSigned |
| T27 | Agent port serves only the agent API and requires a client certificate | **PASS** | / 404, /api/v1 404, no cert 401, console port 404, firewall rule present |
| T28 | Agentless WinRM inventory with a stored credential; merges with the agent record | **PASS** | 172.17.96.1 via WinRM: 73 applications; assets 1 -> 1; Inventoried runnervmtn0fv over WinRM with credential 'ci-local-admin' (73 software items). |
| T29 | Agent revocation is enforced and uninstall removes the agent | **PASS** | revoked agent refused; uninstalled cleanly |
| T13 | Upgrade to the next release preserves data and trial | **PASS** | now 1.1.1 (database reports 1.1.1); trial unchanged |
| T14 | Logs contain no administrator password or connection-string passwords | **PASS** | 39 log files scanned |
| T15 | Uninstall removes the program but keeps customer data | **PASS** | program removed; data, backups and PostgreSQL kept |
| T16 | Reinstall reuses existing data without resetting the trial | **PASS** | data reused; trial unchanged; sign-in works |
| T17 | Restart of Windows (trial persists across reboot) | **NOT RUN** | CI runners cannot reboot mid-job; covered by T09/T10/T16 persistence checks. Run manually on a VM. |
| T18 | Trial expiry enforcement end-to-end (clock moved past 14 days) | **NOT RUN** | Covered by unit tests (LicenseEvaluator); not run against an installed server. |
| T19 | Valid commercial license activation end-to-end | **NOT RUN** | Requires the vendor private key; signer + verifier covered by unit tests. Run manually with docs/licensing.md. |
| T20 | AD/OU scan in a test domain | **NOT RUN** | No Active Directory domain on CI runners. |
| T30 | Agentless SSH (Linux) and SNMP collection against real devices | **NOT RUN** | No Linux/SNMP targets on the Windows CI runner; parsers covered by unit tests. Run manually. |
| T31 | Agent over the internet through a firewall/reverse proxy | **NOT RUN** | CI runs agent and server on one machine. Run manually with a published port 8444. |
| T21 | Interactive wizard (UI) walk-through | **NOT RUN** | Silent install exercises the same provisioning; UI pages need a manual run on a VM. |

Notes:
* T28 scans the CI machine itself; for that self-scan the test sets `DisableLoopbackCheck` (NTLM refuses authentication
  to a machine's own DNS alias). An earlier run without it failed with "Access is denied", which is how this
  limitation was found; it does not apply to scanning other machines.
* T26 originally failed: the enrollment code appeared in the agent MSI log (`RegAddValue`). Fixed by writing the
  code through a hidden deferred custom action; the test now asserts the code is absent from the log.
* The trial-policy migration for existing 1.0.x installations (250/25/50/50 → 30 devices) was verified on
  PostgreSQL 16 locally (old trial row updated, immutability trigger re-enabled). Upgrading a real 1.0.2 installation
  to 1.1.0 was **not** run in CI (CI upgrades 1.1.0 → 1.1.1).

## Not yet verified

| Item | Status |
|---|---|
| Interactive wizards (server and agent MSI dialogs) on a VM | NOT RUN – silent installs exercise the same actions |
| Upgrade from the published 1.0.2 build to 1.1.0 | NOT RUN in CI (migration verified on PostgreSQL directly) |
| Agentless SSH (Linux/macOS), SNMP, Active Directory sync/scan against real systems | NOT RUN – parsers unit-tested; AD connection errors tested (T37) |
| Password reset e-mail delivery through a real SMTP server | NOT RUN |
| Setup on Windows Server 2016, and refusal on Server 2012 R2 | NOT RUN – CI has Windows Server 2022 only |
| Firewalled-host detection (ARP/ICMP) on a real LAN | NOT RUN |
| Agent over the internet / through a reverse proxy, proxy (`PROXYURL`) | NOT RUN |
| Agent on Windows 10/11 clients and Server 2016/2019 | NOT RUN – CI used Windows Server 2022 |
| Windows reboot persistence | NOT RUN |
| Trial expiry and valid commercial license end-to-end | Unit tests only |
| Signed installers / SmartScreen behaviour | NOT RUN – needs a code-signing certificate |
| Installation with an existing PostgreSQL server | NOT RUN |
