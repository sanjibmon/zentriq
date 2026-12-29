# Inventory collection: agentless scanning and the Zentriq Agent

Zentriq collects inventory two ways. Most organisations use both: **agentless** for servers, network gear and
everything on the LAN; the **agent** for laptops, branch offices and hosts that agentless access cannot reach.
Devices reported by both are merged into one asset (SMBIOS UUID → serial number → MAC → host name → IP).

| | Agentless (credentialed scan) | Zentriq Agent |
|---|---|---|
| Install on device | nothing | `ZentriqAgent-x64.msi` (Windows) |
| Network direction | server → device (WinRM 5985/5986, DCOM/RPC 135 + dynamic, SSH 22, SNMP 161/UDP) | device → server (HTTPS 8444, outbound only) |
| Works off the LAN / over the internet | no | yes (publish port 8444 or a reverse proxy) |
| Credentials stored in Zentriq | yes (encrypted) | none (per-device certificate) |
| Freshness | as often as the scan schedule | live connection (online/offline within seconds), check-in every 5 min – 3 h and inventory every 30 min – 24 h (chosen at installation, changeable per agent), or *Collect now* (seconds) |
| Platforms | Windows, Linux, macOS, SNMP devices | Windows 10/11, Windows Server 2016+, Linux, macOS 12+ |

## Agentless scanning

How a scan probes addresses (ICMP, TCP, UDP, ARP, mDNS, SSDP, NetBIOS, DNS), reachability, port profiles, network
ranges, schedules and duplicate prevention: [discovery-engine.md](discovery-engine.md) (build 173).

1. *Discovery & Scans › Credentials › Add credential*. Types: Windows domain / local account, SSH password / key,
   SNMP v1 / v2c / v3 (build 174: v1, and v3 with SHA-2, AES-192 / 256 and a context name), Active Directory (LDAP bind). Optionally restrict each credential to the networks it belongs to.
2. *New scan*: targets (IP, CIDR, ranges, host names) **or** the computers of an Active Directory connection, and the
   credentials to try. **Without a credential a scan only finds devices** (address, name, open ports, MAC on the local
   subnet); it cannot read hardware, software or network details. The dialog warns and asks for confirmation.
3. For every responsive device the worker tries, in order: WinRM (HTTPS preferred when selected) → DCOM/WMI → SSH → SNMP.
   The first credential that works is used; a rejected credential is reported as *Credentials rejected* on the result.

What is collected: manufacturer, model, serial number, SMBIOS UUID, chassis, CPU, memory, disks and volumes
(BitLocker state), network adapters, OS and build, installed software (registry/dpkg/rpm, never `Win32_Product`),
installed updates, services, firewall/Secure Boot/TPM, antivirus (Security Center/Defender), logged-on user and local
administrators. SNMP: vendor, model, serial (ENTITY-MIB), firmware, interfaces and MACs.

### Deep inventory (build 175)

The same collector runs in the agent and over WinRM / SSH, so the device page looks the same either way.

| | Windows (WMI/CIM over WinRM, DCOM or the agent) | Linux (SSH or the agent) |
|---|---|---|
| Hardware | manufacturer, model, serial, SMBIOS UUID, BIOS, CPU, memory, disks, volumes, adapters with MAC and IP, architecture | the same from `/proc`, `/sys/class/dmi`, `lsblk`, `ip`; serial / UUID need root (agent) or the SSH *sudo* option |
| OS | name, edition (EditionID), version, build + UBR, feature update, install date, last boot, activation and product key channel | distribution, version, kernel, installation type, last boot |
| Software | name, version, publisher, install date, **install folder**, architecture | dpkg / rpm / pacman / apk packages; **rpm install time** (dpkg keeps none) |
| Services | name, state, start mode, **account it runs as, executable, PID** | systemd units: state and **unit-file state** (enabled, disabled, static, masked) |
| Processes | name, PID, parent, executable, memory, start time (largest 1 000) | name, PID, parent, user, memory, start time (largest 800) |
| Scheduled work | Task Scheduler tasks: folder, state, author; Microsoft's own marked *built-in* | systemd timers (next run, unit) and `/etc/cron.d` entries |
| Virtualization | VM platform (Hyper-V, VMware, KVM, Xen, VirtualBox, cloud); **Hyper-V host**: its VMs with state, generation and BIOS UUID | VM platform (`systemd-detect-virt`); **Proxmox VE, KVM / libvirt and Xen dom0 hosts** |

**Command lines are never collected** (they often contain passwords and keys). Optional parts that an account may not
read (Task Scheduler, Hyper-V, other users' process paths) are left out without an error: *not collected* is shown,
never an empty list that would read as "none".

*Device › Processes & tasks* lists processes and scheduled tasks (built-in tasks hidden by default). *Hardware ›
Virtualization* shows the platform of a VM and the host it runs on, or the VMs of a host with a link to each guest's own
record. API: `GET /api/v1/assets/{id}/virtualization`.

**One device per VM.** A host's VM list never creates devices. A guest becomes a device when it is discovered or
inventoried itself and is then linked to the host by its SMBIOS UUID (both byte orders, as Windows and Linux show the
same VM differently). VMs read from vCenter, Proxmox, Nutanix and cloud accounts are linked the same way
([cloud-infrastructure.md](cloud-infrastructure.md)).

### Credentials and failed sign-ins (build 175)

* Secrets are encrypted at rest (AES-256-GCM), never returned by the API and never written to logs or results.
* A credential is sent only to addresses in its *allowed scope*; WinRM / SSH connections time out (scan timeout × 10,
  at least 15 s; every command 60 s, a whole device 3 min).
* **Lock-out guard**: after `discovery.max_credential_failures` rejected sign-ins in one scan (default **10**, `0` = no
  limit) a credential is not tried again in that scan, so a wrong password costs a few failed logons instead of one per
  host of the subnet. The scan log names the paused credential.
* A rejected credential gives the result *Credentials rejected*; the job continues, the device's stored inventory is
  not changed and no device is created from it.
* **Audit**: at the end of every scan, one `scan.credential_use` event per credential used: attempts, successes,
  rejections, errors and whether it was paused (names only, no secrets).
* SSH host keys are pinned per address **and port** (build 175), so two SSH servers behind one address (NAT,
  containers) are told apart. Port 22 keys pinned by earlier versions stay valid.

**Least privilege.**
* Windows: a member of the local *Administrators* group gives everything. Without it, add the account to *Remote
  Management Users* (WinRM) and grant *Enable account* + *Remote enable* on the WMI namespaces `root\cimv2`,
  `root\StandardCimv2`, `root\Microsoft\Windows\TaskScheduler` (and `root\virtualization\v2` on Hyper-V hosts) and
  registry read access; BitLocker, other users' process paths and some security settings still need an administrator.
* Linux: any account reads almost everything. For the serial number and SMBIOS UUID, tick *Read the serial number and
  BIOS UUID with sudo -n* on the SSH credential and allow only these two commands, for example
  `zqscan ALL=(root) NOPASSWD: /usr/bin/cat /sys/class/dmi/id/product_serial, /usr/bin/cat /sys/class/dmi/id/product_uuid`.
  No other command uses sudo; without the rule the two fields stay empty.

### Requirements on targets

* **Windows (WinRM)** – WinRM enabled (`Enable-PSRemoting` or GPO), TCP 5985 (or 5986 with a certificate) allowed from
  the Zentriq server. The account must be a local administrator or have remote WMI read rights (root\cimv2 and the
  registry). With IP addresses, workgroup machines or local accounts over HTTP, add the targets to the server's
  WinRM `TrustedHosts` or use HTTPS (Kerberos needs host names). Local accounts additionally need
  `LocalAccountTokenFilterPolicy = 1` (UAC remote restrictions), otherwise access is denied.
* **Windows (DCOM fallback)** – TCP 135 plus the dynamic RPC range, "Windows Management Instrumentation" firewall
  rules enabled.
* **Linux / macOS** – SSH reachable; any user works for most data. Serial number and SMBIOS UUID are readable only by
  root on Linux (`/sys/class/dmi/id`) – without them, merging relies on MAC and host name, unless the credential's
  *sudo -n* option is on (build 175, see *Least privilege* above). Commands are read-only.
* **SNMP** – v3 (authPriv, SHA-256 or stronger with AES) recommended; v2c and v1 only on trusted management networks.
* **Active Directory** – see below.

### Preparing Windows computers for agentless inventory (Group Policy)

With Windows Firewall on (the default), Windows computers answer nothing that agentless inventory can use. For
domain computers, one GPO linked to the computers' OU enables it:

1. *Computer Configuration › Policies › Administrative Templates › Windows Components › Windows Remote Management (WinRM) › WinRM Service*:
   **Allow remote server management through WinRM** = Enabled, IPv4 filter = `*` (or the Zentriq server address).
2. *… › System Services*: **Windows Remote Management (WS-Management)** = Automatic.
3. *… › Windows Defender Firewall with Advanced Security › Inbound Rules*: new rule, TCP **5985**, *Remote IP address* =
   the Zentriq server only.
4. Give the scan account rights: a domain group that is in the computers' local *Administrators* group (GPO
   *Restricted Groups* / *Local Users and Groups*), or remote WMI/registry read rights.
5. `gpupdate /force` (or wait for the refresh), then scan by **host name** (Kerberos) – or by IP with WinRM HTTPS (5986).

For a single computer: `Enable-PSRemoting -Force` in an elevated PowerShell, then allow 5985 from the Zentriq server.

**Firewalled hosts are still found.** Every address is probed with TCP, UDP (SNMP, NetBIOS, mDNS, SSDP), ICMP and,
on directly connected subnets, the ARP table at the same time (build 173). A host that answers any of them but no
inventory port is recorded as *Inventory unavailable* with its reachability (*Filtered* when every probed port is
blocked) and, on the local subnet, its MAC address. A host that answers nothing is *Unresponsive*, not offline. To
inventory it, open WinRM as above or install the agent. A device on another subnet that drops every probe of the port
profile cannot be detected without an agent.

## Active Directory

*Discovery & Scans › Active Directory › Add connection*:

| Field | Example |
|---|---|
| Domain controller IP address or host name | `192.168.1.2` or `dc01.corp.example.com` |
| Domain controller name (FQDN) | `dc01.corp.example.com` – used to check the LDAPS certificate when you connect by IP |
| User ID | `CORP\svc-zentriq` or `svc-zentriq@corp.example.com` (a `CN=…` DN works with LDAPS only) |
| Password | stored encrypted (AES-256-GCM); never shown again or returned by the API |
| Domain or OU (distinguished name) | `DC=corp,DC=example,DC=com` or `OU=Head Office,DC=corp,DC=example,DC=com` – leave empty and click *Test connection* to fill in the domain |
| LDAPS / port | LDAPS 636 (recommended; *Verify certificate* on) or LDAP 389, which is signed and sealed with Kerberos/NTLM |

*Test connection* signs in and reads the container without saving. *Sync now* reads, under that container,
**organizational units, users, groups and computers** (paged, read-only; nothing is written to AD):

* Computers: name, DNS name, operating system and version, enabled/disabled, last logon, OU – linked to the asset when
  it is in the inventory.
* Users: display name, login (sAMAccountName / UPN), e-mail, department, title, enabled/disabled, last logon,
  password last set, group memberships, OU.
* **Export** (build 143): the type shown — Computers, Users, Groups or OUs, with the search applied — to Excel or CSV,
  or all objects to one Excel file with a sheet per type. Computers include whether each is in the Zentriq inventory.
  Each export is recorded in the audit log (`directory.export`).
* Groups: name, description, e-mail; OUs: name and DN.

Objects deleted from AD disappear at the next sync. *Scan computers* starts a scan of the enabled computers in that
container (skipping those with no logon for N days) with the inventory credentials you select. An ordinary domain user
can read these attributes; no administrator account is needed for AD itself.

### Limitations of agentless collection (in this release)

* **Reachability** – only devices the server can reach at scan time are inventoried. Laptops that are off, asleep,
  on VPN split-tunnel, at home or in another site without routing are missed until they are reachable. Use the agent
  for them.
* **Firewalls and hardening** – Windows Firewall, endpoint protection or network ACLs commonly block WinRM/RPC; each
  network path must be opened and kept open.
* **Credentials** – privileged credentials must be stored centrally (encrypted, scoped, audited). Password changes
  break collection until the credential is updated. Local accounts are subject to UAC remote restrictions; NTLM over
  HTTP requires `TrustedHosts` or HTTPS.
* **Point in time** – data is only as current as the last scan; changes between scans are not seen.
* **Linux without root** – serial number and SMBIOS UUID are not readable unless the *sudo -n* option and rule are set;
  macOS application versions are not collected (application names only).
* **VMware ESXi and Hyper-V hosts over SSH / WinRM** – ESXi hosts and their VMs come from the vCenter / ESXi connection
  ([cloud-infrastructure.md](cloud-infrastructure.md)), not from SSH; Proxmox VMs from the Proxmox connection. Hyper-V
  VMs are read from the host's own WMI (above).
* **SNMP** – identity and interfaces only (no installed software); v2c communities travel in clear text.
* **Active Directory** – a computer object is not proof that the device exists or is online; stale objects are skipped
  by the *inactive for N days* filter.
* **SSH host keys** are trusted on first use. If a host's key changes (rebuild or attack), collection from it stops
  until an administrator clears the key under *Credentials › SSH host keys*.
* **Load and noise** – scans generate authentication attempts that security tools may alert on; agree scan windows
  with the security team.
* **Not supported yet** – agentless collection from Windows Server Core over DCOM without the WMI firewall rules,
  macOS/Linux agents, cloud APIs.

## Zentriq Agent

The agent runs on **Windows** (this section) and on **Linux** servers and desktops: see [linux-agent.md](linux-agent.md) for
the Linux packages, the one-line install command, how it identifies the distribution, edition and server or desktop,
and its tamper protection. Both use the same agent port, enrollment codes, settings and console actions.

### Server side

* The API listens on **8444/TCP** for agents (mutual TLS). Only `/api/agent/*` and `/downloads/*` are served on that
  port, so it can be published to the internet without exposing the console. Setup adds the firewall rule.
  Change the port in `C:\ProgramData\Zentriq\Config\zentriq.json` (`"Https": { "AgentPort": 8444, "AgentPublicUrl": "https://zq.example.com:8444" }`)
  and run `zentriqctl repair`.
* Each installation has its own **agent CA** (`Secrets\agent-ca.pfx`, readable by the API service only, included in
  backups). It issues one client certificate per agent (1 year, renewed automatically 30 days before expiry).

### Agent list: search, pages, actions on several agents

*Agents* shows 50 agents per page with a search box (device name, IP address, operating system, version). Tick agents
(across pages; the header box ticks the page) to **Update (n)** the selected agents that can update themselves,
**Collect (n)** inventory now, or set their **Schedule**. Agents already current, already updating, or installed before
console updates are skipped (the button says how many will be updated).

### Renamed computers

When a computer with the agent is renamed (and restarted, on Windows), its next check-in and inventory carry the new
name: the device, its agent and every list show it at once, and the device's change history records *Computer name*
changed from the old name to the new one. Nothing has to be done in the console; the agent keeps its enrollment.

### Updating agents

*Agents › Update* (one device) or *Update N agent(s)* (all) – the agent fetches the package from this server over its
authenticated connection, verifies its SHA-256 and upgrades itself in place, keeping its enrollment. Agents installed
before this feature need the new MSI installed once (no enrollment code). Details: [upgrade.md](upgrade.md#agents).

### Deploying

1. *Agents › New enrollment code*: name, validity (1–365 days), optional maximum number of devices, the address
   agents should use (pre-filled with the address you opened the console with, e.g. `https://192.168.1.8:8444`; it
   must be reachable from the devices) and the suggested schedule (*check the connection every* 5 min – 3 h, *send
   inventory every* 30 min – 24 h). The **code has 20 letters and digits** (`AB12C-DE34F-GH56J-KM78N`; dashes optional,
   O/I/L are read as 0/1/1). The server address is given separately. While the code is active you can show it again
   (*Enrollment codes › Show code*, stored encrypted, viewing is audited). Revoked, expired and used-up codes can be
   deleted one by one or all at once (*Delete old codes*); devices enrolled with them are not affected.
2. Download the MSI from *Agents* (or `https://<server>/downloads/ZentriqAgent-x64.msi`) and install. The wizard asks for
   the **server**, the **code** and two drop-downs: *Check the connection every* (5, 15, 30 min, 1, 2, 3 h) and *Send
   inventory every* (30 min, 1, 2, 3, 6, 12, 24 h). Silently:
   ```
   msiexec /i ZentriqAgent-x64.msi /qn SERVERURL="https://zentriq.example.com:8444" ENROLLMENTCODE="AB12C-DE34F-GH56J-KM78N" CHECKININTERVAL=30 INVENTORYINTERVAL=180 [PROXYURL="http://proxy:8080"]
   ```
   `SERVERURL` accepts `server`, `server:8444` or `https://server:8444` (HTTPS only; port 8444 when none is given).
   Without the intervals the code's suggestion applies. Leave `PROXYURL` **empty** unless the device can reach the
   server only through an `http://` web proxy. Enroll later with
   `"C:\Program Files\Zentriq Agent\ZentriqAgent.exe" --enroll <code> --server <address> [--checkin 30] [--inventory 180]`.
   Old `ZQ1.…` codes from earlier builds still work until they expire.
3. The device appears under *Agents* within a minute and its inventory shortly after. If it does not, see
   `C:\ProgramData\Zentriq\Agent\Logs\agent.log` on the device; the *Agents* page lists the common causes.

**Why the code is short and still safe.** The code carries no server key. Before sending it, the agent asks the server
to prove that it knows the code: the server answers with an HMAC of a random challenge and the key pins it serves, keyed
with SHA-256 of the code. The agent accepts only if the key it actually saw in the TLS handshake is one of the proven
pins, so a device in the middle can neither learn the code nor pose as the server. The server stores only SHA-256 of
the code; 14 of the 20 characters are secret (70 bits) and enrollment requests are rate-limited.

**Mass deployment** with the tools you already use. *Asset Inventory › Deploy agent* lists the assets without an
agent, picks or creates an enrollment code and produces the ready-made content: a Group Policy startup script, the
Intune command-line arguments, the Configuration Manager install command. Zentriq does not push software itself.
* **Intune**: *Apps › Windows › Line-of-business app*, upload the MSI, arguments `SERVERURL="…" ENROLLMENTCODE="…" CHECKININTERVAL=30 INVENTORYINTERVAL=180`.
* **Configuration Manager**: application with the `msiexec /i … /qn SERVERURL=… ENROLLMENTCODE=…` command.
* **Group Policy**: a computer startup script running the same `msiexec` command from a share.

### Schedule, connection and last contact

* **Live connection** (agents from build 71 on): the agent keeps one connection to the server open at all times (a
  request on its mutually authenticated channel that the server holds for about 25 seconds and the agent renews at
  once). The device shows **Online** as soon as the agent connects, and **Offline** the moment the connection closes
  (agent stopped, device shut down or restarted, connection reset) — or within 45 seconds when it dies silently
  (cable pulled, Wi-Fi gone). Each gap is recorded as the device's *last outage*. Console requests (collect now,
  service actions, software removal, updates, remote support install) reach an online agent **within seconds**.
  *Agents* refreshes every 10 seconds and shows **Online**, or **Offline · how long** (time since the last contact).
  Agents of earlier versions are judged by their check-ins as before (update them from *Agents*). The IP address shown
  is the device's IPv4 address.
* Besides that, each agent **checks in** at its check-in interval (settings, certificate renewal, queued requests) and
  **sends its inventory** at its inventory interval: *every 5 min, 15 min, 30 min, 1 hour, 2 hours or 3 hours* and
  *every 30 min, 1, 2, 3, 6, 12 or 24 hours* (chosen at installation, in this order in the installer lists). Change them
  for selected agents or all agents with *Agents › Schedule*; defaults for new codes are in *Agents › Settings*.
* *IT Asset Inventory* shows **No contact** with the time of the last contact for an offline agent (later *Offline N
  days*); it refreshes every 30 seconds. When the agent reaches the server again, queued inventory is sent.
* **Lost connection**: the agent retries after 1, 2, 4, 8 and then every 15 minutes, and at once when the network
  changes or the device wakes from sleep. If the server does not answer at its usual address it tries the server's
  other names and IP addresses (the server sends them at every check-in) and then **looks for the server on the local
  network** (UDP broadcast to port 8444; the server answers with its addresses). It connects only to a server that
  presents the pinned key, and keeps using the address that answered — so an agent finds the server again after a
  DHCP change of the server's address. Setup adds the firewall rule for UDP 8444 (local subnet).

### Tamper protection (uninstall, stop, disable)

* *Agents › Settings › Require a code to uninstall, stop or disable the agent* (on by default). Each device then keeps
  its protection data readable by **SYSTEM only** (`HKLM\SOFTWARE\Zentriq\Agent\Protection`), and nobody on the device —
  users, local administrators and domain administrators alike — can remove, stop or disable the agent without a code:
  * **Stop and Restart need a code.** *Stop* and *Restart* in the Services console (and `net stop`, `sc stop`,
    `Stop-Service`) are available. While protection is on, the request is held — the service shows *Stopping* — and a
    dialog opens on the desktop of each signed-in administrator: **"A code is needed to stop or restart the Zentriq
    Agent"**. Enter the device's code or the code for all and choose **Restart service** (it stops and starts again at
    once) or **Stop service** (it stays stopped until the device restarts, or `--enable`).
    Windows does not let a service refuse a stop request that has reached it (it would then accept no other request
    until it stopped). So with Cancel, a wrong code, or no code within two minutes (20 seconds when no administrator is
    signed in), the agent completes the stop and **starts again by itself at once** (a few seconds), and the attempt
    is reported like tampering. The agent cannot be kept stopped without a code;
  * *Startup type* (Disabled / Manual) in Services, `sc config` and `Set-Service` are refused;
  * its **registry key** (`HKLM\SYSTEM\CurrentControlSet\Services\ZentriqAgent`) and its **program folder** are
    read-only for administrators, so the startup type cannot be changed in the registry and the program cannot be
    replaced or renamed;
  * every two minutes the agent checks that this is still so. A change made behind its back (an administrator can take
    ownership of an object) is **undone** and reported: the audit log records `agent.tamper`, and administrators get a
    notification (at most one per device every 30 minutes);
  * a **watchdog task** (`\Zentriq\Zentriq Agent watchdog`, SYSTEM, at startup and every 15 minutes) sets the startup
    type back to Automatic and starts the service if it was disabled behind its back and the device restarted;
  * stops that are already authorized need no code: protection off or paused, a stop or disable with a code, console
    control (restart, disable), `--restart`, agent updates and Windows Installer (updates, uninstall with a code).
* **Codes.** *Agents › Agent code* creates **one random code for all devices** (16 characters, `ABCD-EFGH-JKMN-PQRS`),
  valid for **one hour**; creating a new one replaces it, *Cancel code* withdraws it. *Agents › Agent… › Show a one-hour
  code* gives a code that works on **that device only**. Both are audited. Online agents receive the code for all within
  seconds (only its hash), others when they next connect. On the device, as administrator
  (`"C:\Program Files\Zentriq Agent\ZentriqAgent.exe"`):

  | Command | Effect |
  |---|---|
  | `--uninstall <code>` | removes the agent (or *Apps › Zentriq Agent › Modify › Remove* and enter the code, or `msiexec /x {product} UNINSTALLCODE=<code>`) |
  | `--stop <code>` | stops the agent service until the device restarts (or until started again) |
  | `--disable <code>` | sets the service to Disabled and stops it; the device stays offline in the console |
  | `--pause <code>` | turns protection off for one hour, so Services can stop or disable the agent |
  | `--enable` | sets the service back to Automatic and starts it (no code needed) |
  | `--protection` | shows whether protection is on, paused or off |

  The command hands the code to the running service over a local pipe (administrators only); the service checks it as
  SYSTEM against the device's key or the code for all. Five wrong codes block further attempts for 15 minutes; every
  refused code is reported like tampering. Stopping, disabling and pausing with a code are recorded in the audit log
  (`agent.local_control`). When the agent starts again, protection returns by itself.
* **From the console** you can always act on an agent: *Agents › Agent…* → **Pause protection** for 1–24 hours (then
  administrators on the device can stop or disable it in Services; protection returns by itself), **Resume protection
  now**, **Restart agent**, or **Disable agent** (the device stays offline until the service is enabled on the device
  with `--enable` or the agent is reinstalled). Online agents act within seconds; each request is in the *Activity Log*
  (*Agent control*) and the audit log.
* Turning protection off removes the key and all restrictions at the next check-in; a revoked agent drops its
  protection.
* This protects against users and administrators on the device. It is not a kernel-level protection: an attacker with
  full control of the machine can still interfere (and is reported when the agent can see it); combine it with your
  EDR's tamper protection where required.

* The **remote support agent** gets the same protection (Software Deployment › *Protect the remote support agent*,
  on by default), and **application control** (approved software, *Software Deployment*) runs in the agent, so a local
  administrator cannot turn either off without a code. See [Software Deployment](software-deployment.md).

### Automatic agent updates

* *Agents › Settings › Update agents automatically when this server has a newer agent* (off by default). When it is on
  and Zentriq on the server has been updated, every agent older than the agent package on the server **updates itself
  at its next check-in** — the same secure path as *Update* in the list: it downloads the package from this server over
  its mutually authenticated connection, checks the SHA-256 the server sent and installs it silently; the service
  restarts for a few seconds and the enrollment, certificate and history are kept.
* *At most N agents update at the same time* (default 25) spreads a large rollout over several check-ins. A failed
  update is not retried for 24 hours. Agents never downgrade.
* Automatic updates show as **Automatic update to … requested** in *Agents* and in the *Activity Log* (no requesting
  user). Agents installed before self-update existed still need the new MSI once.

### Agent dashboard, health and inventory synchronisation (build 180)

The top of *Agents* shows **Registered agents** (with how many never connected), **Online**, **Offline** (and how many
for more than 7 days), **Unhealthy** (with warnings and healthy), **Inventory in sync** (with stale or failed, and
inventories buffered on devices), **Outdated agents** and the last check-in of any agent, followed by the version
distribution and the most common problems. The same figures are available from `GET /api/v1/agents/summary`.

Each agent row has a **Health** and an **Inventory sync** column; the filter next to the search box shows only agents
with a given health or sync state, and search also matches serial number, SMBIOS UUID and certificate thumbprint.
Click the health of an agent for its problems, warnings, the agent's own report and its **endpoint identity** (agent ID,
certificate thumbprint and expiry, enrollment date, device name, serial number, SMBIOS UUID).

| Inventory sync | Meaning |
|---|---|
| In sync | an inventory was stored within the inventory interval (+15 min) |
| Due | older than the interval, not yet twice the interval |
| Stale | older than twice the interval: **unhealthy** |
| Failed | the server refused the last inventory (invalid, or licence device limit): **unhealthy** |
| Buffered on device | the server could not be reached; the device holds an inventory that is sent on reconnect |
| Never | the agent has not sent an inventory yet (unhealthy after 2 hours) |

**Health.** Offline and never-connected agents are shown as such. An agent in contact is **unhealthy** when its
inventory does not reach the server (stale, failed, uploads failing), its certificate has expired or expires within
7 days without renewal, its clock is more than 10 minutes off, or the operating-system or computer-system section of the
inventory fails. **Warnings** do not stop inventory: inventory due, certificate expiring within 30 days, a newer agent
version, a failed or refused update, less than 1 GB free on the agent's drive, more than 500 MB memory, 20 or more errors
in the agent log in 24 hours, tampering in the last 24 hours, clock 2–10 minutes off, other inventory sections failing.
Agents from 1.1.1.180 on send a small health report with each check-in (last inventory run and its duration and size,
section errors, last upload error, offline buffer, memory, free space, log warnings and errors, device clock, last
refused update); older agents are evaluated from what the server knows and show a warning until they are updated.
Changes between healthy, warning and unhealthy are written to the audit log (`agent.health`, *Failure* when unhealthy).

**Offline buffering.** When the server cannot be reached and an inventory is due (or *--collect-now* is run), the agent
collects the inventory anyway and keeps it in `C:\ProgramData\Zentriq\Agent\Queue` (readable by SYSTEM and
Administrators only; the newest replaces an older one). It retries after 1, 2, 4, 8 and then every 15 minutes, and on
network changes; when the server answers again the kept inventory is sent first, so the console sees the device as it
was while offline. The gap is recorded as the agent's last outage. The Linux agent does the same in `/var/lib/zentriq-agent/queue` (root only).

### Signed update orders (build 180)

Every update order the server gives an agent carries a signature made with this installation's **agent CA** over the
target version, the package's SHA-256 and the platform. The Windows agent (1.1.1.180 and later) checks, before it
downloads anything, that the signature is valid and that the signing CA is the one that issued its own certificate; an
order that does not verify is refused, reported in the agent's health (*Update refused by the agent*) and in its log.
After the download the SHA-256 is checked and the package's Authenticode publisher must match the installed agent's.
A compromised network path or a different server therefore cannot push an agent package, even with a valid TLS connection.

### Least privilege

Inventory collection is read-only: it reads WMI/CIM, the registry, the file system and process and service lists and
changes nothing on the device. The agent service runs as LocalSystem because other modules that administrators can use
from the console (software deployment and uninstall, patching, scripts, service restart, tamper protection) need it;
every such action is started from the console by a user with the required permission and recorded in the Activity and
Audit logs. The agent opens no listening port (except the optional patch-staging cache) and accepts work only over its
own outbound, mutually authenticated connection.

### How it works

* Service `ZentriqAgent` (LocalSystem, delayed start, below-normal priority, restart on failure). Requires .NET Framework 4.8.
* On enrollment the agent creates an RSA-2048 key, sends only a certificate request, and stores the issued certificate
  in *Local Computer › Personal* with a non-exportable key. The enrollment code is deleted from the registry.
* The server certificate is accepted when it is publicly trusted for the name **or** matches the pinned key; pins are
  refreshed at every check-in (so a renewed self-signed certificate is picked up while the old one is still valid).
* *Revoke* in the console blocks the agent immediately (its certificate is no longer accepted) and the agent removes
  its certificate. Uninstall removes the certificate and state (logs are kept in `C:\ProgramData\Zentriq\Agent\Logs`).
* Troubleshooting: `ZentriqAgent.exe --status` (server, other addresses, schedule, offline since, protection), `--protection`,
  `--collect inventory.json` (local only), and the commands below.

### A device is not contacting the server

Run these on the device in an elevated Command Prompt or PowerShell (`"C:\Program Files\Zentriq Agent\ZentriqAgent.exe" …`).
They work with tamper protection on and need no code (the *Agents* page shows them under *A device is not contacting
the server?*):

| Command | What it does |
|---|---|
| `--checkin-now` (also `--once`) | asks the running agent service to contact the server **now** (live connection and check-in, queued console work) and prints the result, e.g. *Checked in.* or the reason it failed |
| `--collect-now` | the same, and sends inventory now |
| `--diagnose` | checks the service and its startup type, enrollment, the agent certificate, each known server address (name resolution, TCP port, TLS and the pinned server key), tamper protection, then checks in; ends with *What to fix* |
| `--restart` | restarts the agent service (allowed with tamper protection; it contacts the server within a minute) |
| `--enable` | sets the service to Automatic and starts it after it was stopped or disabled with a code |

When the service is not running, `--checkin-now` and `--collect-now` check in from the command window instead. The
log is `C:\ProgramData\Zentriq\Agent\Logs\agent.log`.

### Agent limitations (this release)

* The Windows agent needs .NET Framework 4.8 (not present by default on Server 2016/2019; Windows 10 1903+/11 have it). Linux servers and desktops use the [Zentriq Agent for Linux](linux-agent.md); Macs use the [Zentriq Agent for macOS](macos-agent.md) (build 145).
* Remote control is not part of the agent (see [remote-support.md](remote-support.md)); software deployment, patching and scripts are separate modules started from the console.
* If the server's self-signed certificate is replaced by a new self-signed one **after** the old one stopped working,
  agents must be re-enrolled; use a CA-issued certificate for internet-facing deployments.
* The enrollment code is readable by local administrators of the device between installation and first start of the
  service (seconds); it is limited by validity and use count and can be revoked.
