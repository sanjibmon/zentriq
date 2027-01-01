# Administrator guide

## Finding your way around the console

The menu has nine groups (since build 186): *Overview*, *Discovery & Intelligence*, *Asset Management*, *Infrastructure
Management*, *Endpoint Management*, *Security & Compliance*, *Remote Support*, *Insights & Automation* and
*Administration*. All pages, addresses and bookmarks from before still work. Some pages have a new display name:

| Until build 185 | Now |
|---|---|
| AI Tools | AI Asset Intelligence |
| Agents | Endpoint Agents |
| Software Licenses | Software License Management |
| Web Apps & Accounts | SaaS & Application Inventory |
| BitLocker (BitLocker Management) | BitLocker & Encryption |
| Activity Log | Activity & Events |

* **Locked pages.** A page the license does not include stays in the menu with a lock and the edition or add-on that
  includes it. Opening it explains how to get it. Pages of a section that is not installed on this server, and pages
  outside your role, are not shown.
* **Search** (*Ctrl+K*). Finds pages (also by their former names), devices, software, web applications, cloud and virtual
  resources and saved reports: only what your role and the license include.
* **Theme.** *Light*, *Dark* or *System* (follows the operating system), from the sun / moon button or the account menu.
  The choice is kept in the browser, not in the account. Printed pages are always light.
* **Small screens.** On tablets the menu starts as icons; on phones it opens with the menu button.

## Day-to-day commands (`C:\Program Files\Zentriq\tools\zentriqctl.exe`, elevated prompt)

| Command | Purpose |
|---|---|
| `zentriqctl status` | One-line health per component |
| `zentriqctl verify` | Full end-to-end check (services, PostgreSQL as the app role, schema, worker heartbeat, HTTPS readiness, license state, console page) – exit code 0/1 |
| `zentriqctl diagnose` | Writes a redacted `Logs\diagnostics-<time>.zip` for support (no secrets files, passwords masked) |
| `zentriqctl repair` | Re-runs provisioning with the saved settings (re-applies ACLs, roles, migrations, certificate binding, service recovery, scheduled tasks). Same as *Repair* in *Apps & features* |
| `zentriqctl backup` / `backup-verify` / `restore` | See [backup-restore.md](backup-restore.md) |

## Services

| Service | Account | Notes |
|---|---|---|
| Zentriq API (`ZentriqApi`) | `NT SERVICE\ZentriqApi` | HTTPS console + REST API. Delayed automatic start, restart after 5 s / 15 s / 60 s on failure |
| Zentriq Worker (`ZentriqWorker`) | `NT SERVICE\ZentriqWorker` | Durable jobs (discovery, reports, usage snapshots). Jobs survive restarts: leases expire and jobs are re-queued |
| PostgreSQL (`postgresql-x64-17`) | `NT AUTHORITY\NetworkService` | Bundled server, localhost only |

Both Zentriq services depend on the bundled PostgreSQL service. Stopping order for maintenance: API, Worker, PostgreSQL.

## Logs

`C:\ProgramData\Zentriq\Logs`: `api-*.log`, `worker-*.log` (JSON lines, daily files), `provision-*.log` (setup/repair),
`backup-*.log`, `maintenance-*.log`, `install-result.json` (last setup outcome). Secrets are redacted before writing.
Setup logs: `%TEMP%\Zentriq-Setup_*.log` (bootstrapper and MSI), `%TEMP%\install-postgresql.log` (PostgreSQL installer).

## Replacing the HTTPS certificate

1. Import the certificate (with private key) into *Local Computer › Personal* and note its thumbprint.
2. Run `Zentriq-Setup-x64.exe` → *Repair* is not enough to change settings; instead edit
   `C:\ProgramData\Zentriq\Config\zentriq.json`: set `"Https": { "CertificateThumbprint": "<thumbprint>" }`,
   then run `zentriqctl repair` (it validates the certificate and grants the API service read access to its private key).
3. To change the host name or port, edit `HostName`/`Port` in the same file, update the firewall rule
   (`Get-NetFirewallRule -DisplayName "Zentriq Console*"`), and run `zentriqctl repair`.

Self-signed certificate: setup adds it to *Trusted Root* on the server only. To avoid browser warnings elsewhere,
distribute `C:\ProgramData\Zentriq\Secrets\https.pfx`'s public certificate via Group Policy or replace it as above.

## Company profile

*System Settings › Company profile* holds the customer's company name, legal name, address, tax ID and primary
contact. Administrators (`settings.manage`) can edit it; changes are audited. When a production license that carries
licensee details is imported, empty profile fields are filled from it and *Licensing* shows the signed licensee.

## Discovery credentials, Active Directory and agents

Scan credentials, Active Directory discovery and the Zentriq Agent are described in
[agents-and-agentless.md](agents-and-agentless.md), including the limitations of agentless collection.

**Agent dashboard and health (build 180).** *Agents* shows registered, online, offline, unhealthy and outdated agents,
inventory synchronisation (in sync, due, stale, failed, buffered on the device) and the version distribution. Each agent
has a health (healthy, warning, unhealthy, offline, never connected) with the reasons, its own health report and its
endpoint identity (agent ID, certificate thumbprint, serial number, SMBIOS UUID). Agents keep an inventory while the
server cannot be reached and send it on reconnect, and accept only update orders signed by this server's agent CA.
Health changes are audited as `agent.health`. Details: [agents-and-agentless.md](agents-and-agentless.md#agent-dashboard-health-and-inventory-synchronisation-build-180).

**Asset identity and reconciliation (build 184).** Every observation (agent, credentialed scan, discovery) is matched
to one record by weighing agent identity, hardware UUID, serial, adapters, make and model, name and address; an IP
address alone never identifies a known device, and unclear evidence goes to review instead of being merged.
*Asset Reconciliation* shows new and updated assets, duplicate candidates, unknown devices, changed IPs and hardware
and stale inventory, with a side-by-side review (merge, different devices, replacement, dismiss; audited as
`asset.identity_review`). Each device has *Identity & history*: four explained scores (identification, completeness,
freshness, agent health), its identities and address history, relationships and one timeline. See
[asset-identity-and-reconciliation.md](asset-identity-and-reconciliation.md).

**Discovery engine (build 173).** Scans probe every address with ICMP, TCP, UDP (SNMP, NetBIOS, mDNS, SSDP, DNS,
NTP), DNS and the ARP table at once, and record a reachability for each address: online, partially identified,
filtered, unresponsive, offline or discovery error. Blocked ping never makes a device offline. *Discovery* has new tabs:
*Addresses* (latest evidence per address, first and last seen), *Profiles & schedules* (saved scans, hourly, daily or
weekly), *Port profiles* (which ports and UDP probes a scan uses; built-in Standard, Quick, Infrastructure and Servers)
and *Network ranges* (named ranges with location, VLAN and segment). See [discovery-engine.md](discovery-engine.md).

**Network infrastructure (build 174).** SNMP v1, v2c and v3 credentials (v3: MD5 / SHA-1 / SHA-2, DES / 3DES / AES-128 /
192 / 256, context name); vendor profiles for Cisco, HPE / Aruba, Juniper, Fortinet, Palo Alto, MikroTik, Ubiquiti, Dell
and others, plus your own (*Network Inventory › Vendor Profiles*); wireless controllers, load balancers, VPN appliances,
NAS and SAN arrays recognised; and a topology whose links are created only from evidence (LLDP / CDP from one or both
sides, controller access-point tables, MAC address tables) with the VLANs each link carries. See
[network-inventory.md](network-inventory.md).

**AI Tools (build 176).** *Asset Management › AI Asset Intelligence* lists AI desktop apps, coding assistants, local LLM runtimes,
agent frameworks, agent runtimes and AI orchestration platforms found by the agent, WinRM / SSH scans and (port profile
*AI services*) network probes — each as installed, service registered, network reachable, running or execution observed,
with evidence, confidence and history. A library, an open port, a desktop app or a host name alone is never reported as
an active agent. The signature catalogue is configurable (*AI Tools › Signature catalogue*). *Software Inventory* now
has categories (desktop, server, development, database, security, backup, virtualization, container, AI). See
[ai-tools.md](ai-tools.md).

**Scan history.** Click a scan's name to see the result for every device (open ports, how inventory was collected,
or why it was not). Finished scans can be deleted one by one, by selection, or with *Delete old scans…* (older than
N days). Deleting a scan removes its results and log only; devices it found stay in the asset inventory. A running
scan must be cancelled first.

## Asset inventory: collect now, addresses, services

* **Collect inventory now** (Asset Inventory, for selected assets or all; also on each asset and on the Dashboard):
  assets with an agent report within about 2 minutes (agents check in every 2 minutes); assets without an agent are
  collected agentlessly by a scan that uses every stored inventory credential (each still limited to its allowed
  networks and the approved scan scopes).
* **Addresses.** The inventory shows IPv4 addresses. To also show IPv6, tick *IPv6* on the Asset Inventory toolbar or
  *System Settings › Sign-in security › Show IPv6 addresses* (administrators).
* **Logged-on user** comes from the latest inventory (console user reported by Windows).
* **Agent** column (build 172): *Installed* with the Zentriq Agent's version (hover for when it was installed and its
  state) or *Not installed*, so after a discovery scan you see at once which devices still need the agent. The
  *Agent: with / without* filter and the column's own filter list the same devices.
* **Previous / Next** on a device's page (build 172): a device opened from Asset Inventory shows *‹ Previous*, its
  position (*12 of 340*) and *Next ›* next to *All assets*. They step through the list in the order and with the
  filters it was opened with, also across its pages, and keep the tab you are on (Hardware, Software …). *All assets*
  goes back to the list on the page reached. The list's own page buttons are unchanged. They follow the last device list
  opened in that browser tab; a device that is not in it (opened from a report or a link) shows no Previous / Next.
* **Type.** Laptop / desktop / physical server from the chassis; any virtual machine (Hyper-V, VMware, VirtualBox,
  KVM/QEMU, Xen, cloud VMs) is shown as *Virtual machine*, even when the hypervisor emulates a laptop chassis or battery.
* **Services: start, stop, restart** (asset › Services; permission `assets.control`, Administrators by default).
  On a device with the Zentriq Agent the agent does it at its next check-in — no credential needed. Without an agent,
  Zentriq connects over WinRM (5985) or DCOM/WMI and asks for an administrator account on the device (a stored
  credential or one typed for that action; a typed password is encrypted until the action runs and then deleted).
  Every action is audited and listed under *Recent service actions*. Services that would cut the device off from
  management or destabilise Windows (ZentriqAgent, WinRM, RPC, WMI, LSM, firewall/BFE, Event Log …) cannot be
  stopped from the console.

## Table columns

Each inventory table (IT Asset, Non-IT, Hardware, Software, Network, IT Accessories) has a **Columns** button.

- **Show and hide:** tick a column to show it; ticking an optional column adds it.
- **Rearrange (build 79):** drag a column in the list, or use the ↑ ↓ arrows. The selection column stays first and the actions column stays last.
- **Remembered:** the choice is kept per table in your browser.
- **Reset:** restores the default columns and order.

Report columns are ordered in the report builder.

## Dashboard

*Customize* (top right) shows, hides and reorders the charts and makes any of them wide; the layout is saved per user
(*Reset to default* restores it). *Add a Saved Report* (build 170) sits at the top of the Customize dialog, above the
list of charts; a report you add appears first in the list. Every chart is interactive: hover for values, click a slice, bar or colour to open
Asset Inventory filtered to exactly those devices (the filter is shown as a chip you can clear). Charts include device
type, inventory coverage, last contact / offline, **devices offline** (more than 7, 15, 30, 60 and 90 days; build 170),
operating systems, security posture, agent health, most installed
software, processor cores and models, memory, disk capacity, free disk space, manufacturers, discovery results and
licence use.

**Executive Summary** (build 164, next to the dashboard) shows the key figures with goals, status and 12-month trends,
printable and e-mailed monthly. See [Executive Summary](executive-summary.md).

### The four dashboards (build 187)

*Overview* has four more dashboards, built on the same data as the modules. They only show; nothing can be changed there.

| Dashboard | Shows | Areas (the role needs *View the dashboard* and at least one of them) |
| --- | --- | --- |
| Executive | Assets, endpoints, vulnerabilities, updates, licences, recent activity | Assets, vulnerabilities, security configuration, patches, licences, lifecycle |
| IT Operations | Agents, hardware, software, deployments, scripts, discovery | Assets, and where permitted patches, scripts, deployment, lifecycle |
| Security & Compliance | Findings, compliance, updates, BitLocker, administrator rights, USB | Vulnerabilities, security configuration, patches, Security Pack, assets |
| Asset Intelligence | Lifecycle, warranty, record quality, software, licences, SaaS, AI | Assets, lifecycle, licences, SaaS |

- **Each user sees only their own areas.** Cards of areas outside the role are left out. Areas outside the licence are named
  at the end of the page. A role limited to some devices sees figures for those devices.
- **The (i) next to a figure** says how it is calculated. Click a figure or a bar to open the devices or records behind it.
- **No data** means that there is nothing to measure yet. **Not available** means that the server did not answer; *Try
  again* asks once more. 0 always means zero.
- **Updated:** the figures load when the page opens, with *Refresh*, and every 5 minutes while the browser tab is visible.
- **Filters (build 188):** *Department*, *Location*, *Category* and *Operating system* above every dashboard. They work together,
  apply to all four dashboards, and are in the address, so a filtered page can be shared. *Clear filters* shows all devices again. They need
  *IT Asset Inventory: see* and never show more than the role allows.
  - A card marked **Not filtered** is not about single devices: licences, SaaS, scans, the audit log. It always shows everything.
  - Lists opened from a filtered dashboard show the same devices and say so at the top. *Show all devices* removes the filter there. Exports of the
    activity log and of vulnerabilities contain all devices.
  - IT Operations also has a period for changes and new devices; the software list on Asset Intelligence has its own three filters.
- **Print / PDF** prints the page in light colours.

**Start page (build 188).** After signing in, the **Executive Dashboard** opens. Users without its areas start on the first dashboard their role and
licence allow, then on the Dashboard above, and without any dashboard on the first page they may open. The Dashboard is unchanged, in the menu and
at `/dashboard`.

**Two executive pages.** The *Executive Dashboard* shows the state now. Goals, targets, changes and 12-month trends are only on the
*Executive Summary*.

#### Devices with security problems (build 188)

Counts different active devices. A device with several problems counts **once** in the total and once in each of its reasons, so the reasons add up to more
than the total. *Only this* is the number of devices that would have no problem left if that one were solved.

| Reason | Counted when | Area |
| --- | --- | --- |
| Critical / high vulnerability | at least one open or in-progress finding of that severity | Vulnerabilities |
| Known exploited vulnerability | an open finding, of any severity, that is known to be exploited | Vulnerabilities |
| Failed high-severity check | fails a high-severity check of the default baseline | Security configuration |
| Missing security update | misses a critical or security update, or its installation failed | Patches |
| Disk encryption off, firewall off, antivirus not active | the inventory of a Windows device says so. Unknown is not a problem | Assets |
| Administrator to remove | a local administrator that the privilege policy does not allow | Endpoint privilege |

The figure covers only the areas of your role and licence. The card names the others, because the real number can then be higher. Two users can therefore
see different numbers.

#### USB policy coverage (build 188)

*Security & Compliance* shows the Windows devices whose agent can control USB drives: policy **enabled** (block, read-only, report only), **switched off** or
**not configured**. **A policy is not proof that it works**, so enforcement is counted separately: *proven* (the device reported that it applied the current policy to
a drive), *failed*, *received, not proven* (no drive was connected since the policy changed), *waiting* for the policy, and *report only*.

#### "Other" and "All others" (build 188)

*Other* is a department, location or system with that name (for systems also: unknown). **All others** adds up the smaller ones that have no bar of their own.
*Unassigned* has none. Each opens exactly its devices. Before build 188 the first two were one bar.

#### SaaS applications by owner (build 188)

On *Asset Intelligence*: applications for each owner and without an owner, as in *SaaS & Application Inventory*, which has the filter *Without an owner*. Names that
differ only in capitals or outer spaces count as one owner.

## Offline devices

*Last contact* on Asset Inventory and on each asset shows **Online** when the device's agent checked in within 30
minutes, otherwise **Offline N days** since the last agent check-in, scan response or inventory (amber under 7 days,
red from 7 days). Filter with *Last contact: Offline more than 1, 7, 15, 30, 60 or 90 days* (build 170); the dashboard
tile *Offline 7+ days* and each bar of the *Devices offline* chart open that list. The same ranges are built-in reports
(*Devices offline more than 7 … 90 days*, *Devices offline by time*) and the report column *Offline for*.

## Software uninstall

*Software Inventory › select an application* lists the devices that have it. With the permission `software.uninstall`
(Administrators) you can uninstall it from one device, from selected devices, or from all devices (typing UNINSTALL to
confirm). The Zentriq Agent on each device removes it silently at its next check-in: Windows Installer products with
`msiexec /x {ProductCode} /qn`, other installers only if they register a silent uninstaller (QuietUninstallString);
otherwise the result says so. Devices without an agent are skipped (there is no agentless uninstall). The Zentriq
Agent itself and the .NET Framework cannot be uninstalled from the console. Results appear in the Activity Log and the
application disappears from the inventory once removed.

## Activity Log

*Insights & Automation › Activity & Events* (*Activity Log* until build 185) lists every service start/stop/restart and software uninstall requested from the console:
device, action, how it ran (agent or WinRM/WMI), result, detail and who asked. Each asset's Services tab links to its
own log. All of these are also in the audit log. *Download CSV* exports a date range; how long entries are kept and
scheduled exports are described in [Log retention and export](log-retention.md).

## Moving data

PostgreSQL data can be placed on another volume at installation. To move the Zentriq data folder later: stop the
services, move the folder (preserving ACLs, e.g. `robocopy /E /COPYALL /MOVE`), set
`HKLM\SOFTWARE\Zentriq\Console\DataDirectory`, run `zentriqctl repair --data-dir <new path>`.

## Uninstalling

*Apps & features › Zentriq › Uninstall* (or `Zentriq-Setup-x64.exe /uninstall /quiet`) removes program
files, services, firewall rule and scheduled tasks. It **does not delete** customer data, backups, secrets, the
certificate or the PostgreSQL server/database, so a later installation continues with the same data and trial.

Complete removal (irreversible – take and export a backup first):
1. Uninstall Zentriq as above.
2. Uninstall *PostgreSQL 17* from *Apps & features* (if it was installed for Zentriq) and delete its data folder.
3. Delete `C:\ProgramData\Zentriq` and `HKLM\SOFTWARE\Zentriq`.
4. Remove the Zentriq self-signed certificate from *Local Computer › Trusted Root*.

## Account and access

* **Signed-in accounts and licence keys** (build 148): *Software Licenses › Signed-In Accounts* shows the account each
  device user is signed in to software with (Microsoft 365, Autodesk, Adobe, Bentley, SketchUp, and any software you add
  a *Detection Rule* for); products counted *Per Named Account* compare the vendor's list of assigned users with who
  signs in and uses the software. See [named-accounts-and-detection.md](named-accounts-and-detection.md).
* **Zentriq Assistant** (build 146): *Ask Zentriq* at the bottom right of every page answers questions about errors,
  configuration and how-to from the documentation and, read-only, from this server. Documentation search by default;
  Claude (your API key) or a local model in *System Settings › Zentriq Assistant*. See [assistant.md](assistant.md).
* **Refresh** (build 143): every page header has a *Refresh* button that reloads the page's lists and figures without
  leaving the page; filters, search and paging stay as they are. From build 170 it also reloads saved reports on the
  dashboard, the print pages (asset labels, hand-over form) and *My account*.
* **Choosing devices** (build 171): wherever devices are added one by one (patch, script and software deployments, device
  groups, staging test machines, IT accessories), typing part of a device name, IP address or serial number lists the
  matching devices at once, names that start with what you typed first; pick one with a click or the arrow keys and
  Enter. Where only devices with the Zentriq Agent can be used, only those are offered.
* **Column filters** (build 170): every list has a filter button in each column header. It lists the values shown in
  that column with how many rows have each; tick the values to keep (*Only* keeps one, *All* / *None*, a search box for
  long lists). Active filters appear as chips above the list with *Showing N of M* and *Clear filters*. Filters work on
  what the cells display, so they apply to every list; on lists with pages they filter the rows of the current page.
* **Counts that open lists**: a summary tile with an arrow opens the list it counts with the matching filter (for example
  *Patch Management › Missing Critical / Security* opens the devices missing critical or security updates); tiles that
  only inform do not react to the pointer.
* Sign-in sessions: HttpOnly, Secure, SameSite=Strict cookie. A session ends after the inactivity time below and 12
  hours after signing in at the latest. Login attempts are rate limited.
* **Sign out after inactivity.** *System Settings › Sign-in security › Sign out after inactivity (minutes)*: any value
  from 1 to 720 (e.g. 5, 10, 15; default 30), or 0 for never (the 12-hour limit remains). Activity is typing, clicking,
  scrolling or moving the mouse in any console tab of the browser; pages that refresh on their own (dashboards, agent
  and remote-session lists) do not keep the session open. One minute before the limit the console asks *Are you still
  there?* with **Stay signed in**; at the limit it signs out and the sign-in page says why. The server enforces the
  limit as well (the console reports the time since the last activity with every request), so a closed laptop lid, a
  sleeping computer or a frozen tab does not keep a session open. Each such sign-out is in the audit log as
  `auth.session_ended` with reason `idle`. The change applies to sessions already open within 30 seconds. Remote
  sessions open in their own window and are not affected; the console behind them still signs out when unused.
* **Two-step verification (MFA).** Each user turns it on under *avatar › My account & MFA › Set up authenticator app*:
  scan the QR code with **Microsoft Authenticator**, **Google Authenticator** or any TOTP app (or type the key shown),
  then enter the 6-digit code. From then on every sign-in asks for the current code.
  *System Settings › Sign-in security › Require two-step verification* makes it mandatory: users without MFA must set
  it up at their next sign-in and cannot use anything else until they do (the server grants no permissions to such a
  session). Set it up for your own account first.
* **Lost phone.** An administrator opens *Users, Roles & Groups › Edit / Reset MFA* for that user; the user signs in
  with the password and sets MFA up again. Locked-out last administrator: on the server run
  `zentriqctl reset-password --email admin@company.com --disable-mfa` (elevated).
* **Forgotten password.**
  * With e-mail configured (*System Settings › E-mail (SMTP)*: server, port 587 STARTTLS or 25, optional user/password,
    sender, console address used in links; *Send test*), the sign-in page offers *Forgot password?*. The user receives
    a one-time link valid for 30 minutes (configurable). Users with MFA must also enter an authenticator code to
    reset. The answer never reveals whether an address has an account; at most three links per user per hour.
  * Without e-mail, an administrator sets a new password under *Users, Roles & Groups › Edit*, or on the server:
    `zentriqctl reset-password --email user@company.com` (prompts for the new password; unlocks the account and signs
    out existing sessions).
* RBAC is enforced by the API for every endpoint; the UI only hides what the API would refuse.

## Data scope, access rules and MFA per role (build 136)

### Data scope — which devices a role works on

*Roles › New role / Edit › Data scope* and *Groups › Edit › Data scope*: tick **locations**, **departments** and
**device groups** (from Software Deployment). Nothing ticked means all devices.

* A scoped role sees only the devices in one of the ticked locations, departments or device groups, and everything that
  belongs to those devices: hardware and software inventory, change history, agents, patches, vulnerabilities,
  scripts, deployments, remote sessions, Security Pack data, dashboards and reports. A device outside the scope does not
  exist for them (404); they cannot change it, delete it or move it out of their scope.
* A Zentriq group with a scope replaces the scope of its roles for its members (for example the built-in *IT Asset
  Manager* role through a group *Kolkata IT* limited to the Kolkata location).
* Scopes add up: a person with several roles or groups sees the devices of all of them, and **any role given without a
  scope gives all devices**.
* People whose access is limited cannot change roles, groups, directory mappings or what other users may see.
* Non-IT assets and IT accessories are not scoped (they have their own permissions).
* How it works: PostgreSQL row-level security. Connections of a scoped user switch to the role `zentriq_app_scoped`
  (created by Setup), which sees only that user's devices; everything else (agents, the Worker, unrestricted users)
  uses the normal connection and is not affected. Setup must run once after the upgrade (it always does).

### Access rules per user

*Users › Edit › Access rules*:

| Rule | Effect |
|---|---|
| Access expires | After this time the user cannot sign in, and open sessions end at their next request (contractors, temporary staff). Shown as *Expired* in the list. |
| Sign-in hours | Days and a time range in the **server's** time zone; a range past midnight (22:00–06:00) belongs to the day it starts. Outside the hours sign-in is refused and open sessions end. |
| Allowed networks | Addresses or ranges (`192.168.10.0/24`, `10.1.2.3`, IPv6). From any other address sign-in is refused and open sessions end. Behind a reverse proxy the proxy must pass the client address. |

The rules apply to local, Active Directory and Microsoft accounts; API tokens stop working when the account expires.
You cannot save rules for your own account that would sign you out at once.

### Require MFA for a role

*Roles › role › Require multi-factor authentication* (built-in roles too: open the role and tick it). Members who have
not set up an authenticator app must do so at their next sign-in, as with the organisation-wide setting. Microsoft
accounts use Microsoft's MFA.

## Roles, groups and custom roles

*Users, Roles & Groups* has three tabs.

**Areas and permissions.** Every console area has its own *see* and *change* permission, so a role can open one area
and nothing else: menus, pages, dashboard widgets, report data sources and the API all follow it.

| Area | See | Change | More |
|---|---|---|---|
| Dashboard | `dashboard.view` | | widgets show only the areas below the user may see |
| IT asset inventory (devices, hardware, software, network, agents, discovery results) | `assets.view` | `assets.manage` | `assets.control`, `software.uninstall`, `agents.manage`, `directory.manage` |
| Discovery & scans | | | `scans.run`, `scans.profiles`, `credentials.manage` |
| Activity log | `activity.view` | | |
| Non-IT asset inventory | `nonit.view` | `nonit.manage` | |
| IT accessories | `accessories.view` | `accessories.manage` | |
| Asset lifecycle (stages, people, contracts) | `lifecycle.view` | `lifecycle.manage` | |
| Cloud & infrastructure | `cloud.view` | `cloud.manage` | |
| Remote support | `remote.start` | `remote.manage` | `remote.unattended` |
| Vulnerabilities | `vuln.view` | `vuln.manage` | `vuln.except` |
| Security configuration | `security.view` | `security.manage` | |
| Reports & Analytics | `reports.view` | `reports.design` | `reports.export`, `dashboards.share` |
| Administration | | | `users.manage`, `settings.manage`, `licensing.manage`, `backup.run`, `audit.view`, `jobs.view`, `integrations.manage` |

Departments and locations are shared by the inventories: anyone who can see one of the inventories can pick them, and
anyone who can change one can maintain them. A report data source needs the *see* permission of its area (for example
*Non-IT assets* needs `nonit.view`), so a non-IT user's reports can only use non-IT data, including scheduled reports
(checked again at each delivery).

**Built-in roles** (read-only; *Duplicate* makes an editable copy):

| Role | For |
|---|---|
| Administrator | everything |
| IT Asset Manager | IT inventory, accessories and lifecycle, activity log, dashboard, reports |
| Non-IT Asset Manager | only the non-IT inventory (add, change, upload), its dashboard widgets and reports |
| Non-IT Asset Viewer | read-only non-IT inventory, its dashboard widgets and reports |
| Asset Lifecycle Manager | procurement to disposal: lifecycle, people, contracts, IT accessories; dashboard, reports |
| Cloud Administrator | cloud and virtual infrastructure; dashboard, reports |
| Security Analyst | vulnerabilities and security configuration, read access to the IT inventory; dashboard, reports |
| Roles from earlier versions | unchanged: where they could see assets they now see every inventory area |

**Custom roles.** *Roles › New role* (or *Duplicate*): tick *See* / *Change* / *More* per area. Examples:

* *Facilities — non-IT assets*: Dashboard, Non-IT *see + change*, Reports *see + design + export*.
* *Store keeper*: IT accessories *see + change*, Dashboard.
* *Finance / auditors*: Asset lifecycle *see*, Non-IT *see*, Reports *see + export*, Audit log.
* *Helpdesk*: IT inventory *see*, Remote support *start sessions*, Activity log, Start / stop services.
* *Cloud team*: Cloud *see + change*, Reports.

You can only give permissions you hold yourself, built-in roles cannot be changed, and a role cannot be deleted while
a user or group has it.

**Groups.** *Groups › New group*: a name, its roles and its members (for example *Facilities team* with the Non-IT
Asset Manager role). Members get the group's roles in addition to their own; a user can be in several groups and the
user list shows roles "via" groups. At least one active administrator must remain.

**Changes apply immediately.** When a role, a group or a user's roles change, the affected users' next request uses the
new rights (nobody is signed out). A user without dashboard access lands on the first page they may open.
* Every security-relevant action is written to the audit log (`/api/v1/audit`).
