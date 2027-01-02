# Patch Management

From build 1.1.1.114 the Zentriq Agent finds the operating system updates a device is missing and installs the
ones you choose, on Windows and Linux. Console: *Secure & remediate › Patch Management* (module *patch*, the
*Secure & remediate* section of an Advanced installation).

## How updates are found

| Platform | Source | How |
|---|---|---|
| Windows | The device's own Windows Update configuration: Windows Update / Microsoft Update, or **WSUS** when a Group Policy sets a WSUS server | Windows Update Agent (`Microsoft.Update.Session`), driven by PowerShell 5.1 as SYSTEM: updates that are not installed and not hidden |
| Debian, Ubuntu | The device's apt repositories | `apt-get update`, `apt list --upgradable`; packages from a `-security` suite are *Security Updates* |
| RHEL and its rebuilds, Fedora, Amazon Linux | The device's dnf / yum repositories | `check-update`; `updateinfo` marks security advisories and their severity |
| SUSE | The device's zypper repositories | `list-updates` (classified as *Updates*) |

Zentriq does not change where devices get their updates. With **patch staging** (build 152, below), deployments
and policies can instead install Windows updates that a staging server downloaded once, verified, scanned and tested.

* **Scans**: automatic every 24 hours (*Settings*: 1–168 hours, or off), and on demand (*Scan Now* on a device,
  *Scan All Devices* on the overview). A scan runs beside the agent's check-in, so the device stays reachable.
  A scan interrupted by a restart of the agent or the device runs again; an interrupted installation is reported
  as interrupted.
* Each update is stored with its KB number, classification (*Critical Updates*, *Security Updates*, *Definition
  Updates*, *Updates*, *Update Rollups*, *Feature Packs*, *Service Packs*, *Drivers*, *Tools*, *Upgrades* — by
  category ID, so it also works on non-English Windows), MSRC severity, product, release date, size, whether it may
  need a restart, its CVEs and its support link.
* Per device and update: *Missing*, *Failed* (the last installation failed; the error is shown), *Restart Pending*
  or *Installed*. An update that disappears from a device's scan counts as installed (by Zentriq, by Windows Update
  itself or by hand). On Linux, a newer version of a package replaces the older one.
* A scan that cannot run says why — for example *The Windows Update service is disabled on this device*, *The
  device cannot reach its update server*, or a policy that blocks Windows Update.

## Windows & OS updates and software updates (build 136)

*Missing Updates* shows three views:

| View | What |
|---|---|
| **Windows & OS Updates** | Windows itself (cumulative and security updates, servicing stack, .NET Framework, Defender definitions) and every Linux package update |
| **Software Updates** | Other **Microsoft software** offered by the device's Windows Update / Microsoft Update or WSUS (Office, SQL Server, Edge, Visual Studio …) and **third-party applications** with a newer version in winget (Chrome, Firefox, Zoom, 7-Zip, Notepad++ …) |
| All | Everything |

* Third-party applications are found with **winget** (App Installer), run by the agent as SYSTEM: `winget upgrade`
  lists installed applications with a newer version in the winget source. They appear with the classification
  *Applications*, the package id and the installed and new version. Microsoft Store applications are left out (they
  cannot be updated as SYSTEM). Installing runs `winget upgrade --id … --exact --silent`; the device is scanned again
  afterwards.
* winget is part of Windows 10 (1809+), Windows 11 and Windows Server 2025. On devices without it (Windows Server
  2019/2022, LTSC) the scan says so on the *Devices* tab and only Windows updates are reported.
* Microsoft software updates appear only when the device gets them from its update source (Microsoft Update turned on,
  or approved in WSUS); Zentriq does not change the device's update source.
* Approve, decline, deploy and policies work the same for both views; a policy includes third-party applications when
  *Applications* is ticked.

## Approve, decline, deploy

* *Missing Updates*: filter by state, platform, classification, severity and approval; search by title, KB, package
  or CVE. Select updates to **Approve**, **Decline** or **Reset**, or **Install** them.
* **Install on chosen devices of one update** (build 171): click an update to see the devices that miss it. Tick
  devices (or *Select: All Missing*, *Failed*, or *Found* after typing part of a name in *Find a device in this list*)
  and choose *Install On Selected…*; *Install On All N Device(s)…* still installs it everywhere it is missing.
* *Devices*: every device with the Zentriq Agent with its last scan, missing updates (critical / security marked),
  failures and restarts pending. Open a device to see its updates, install selected ones or *Install All Missing*.
* **Deploy** to devices, device groups (from Software Deployment), departments or all devices. With *Devices I choose*,
  typing part of a device name, IP address or serial number lists the matching devices with the Zentriq Agent at once
  (name, IP address, operating system and department; arrow keys and Enter, or a click, add one; build 171). Each
  device installs only what it is missing; *Install all missing* takes the chosen classifications and leaves declined updates out.
* Restart: **Restart when the updates need it** (signed-in users get a notice; *Settings*: 1–240 minutes, own
  message) or **Do not restart** (the device is shown with *Restart Pending*).
* After installing, the agent scans again, so the console shows the new state at once. *Deployments* lists every
  deployment with its progress per device; waiting devices can be cancelled. Offline devices install when they next
  connect (up to 7 days).
* **Patch again from a deployment** (build 170): open a deployment, select devices (tick them, or *Select: All*,
  *Failed* or *Not Done* for failed, skipped, expired or cancelled devices) and choose *Patch Selected…* with **the same
  updates again** or **everything they still miss**. The deploy dialog opens with those devices, so the source
  (direct or the staging server), restart and note can be chosen as for any deployment.
* Windows: download and installation through the Windows Update Agent as SYSTEM (EULAs accepted). Linux: only
  upgrades of installed packages (`apt-get install --only-upgrade`, `dnf upgrade`, `yum update`, `zypper update`);
  the package manager runs under the agent's own application control exemption.

## Automatic deployment (policies)

A policy installs the missing updates it covers on its devices in a **maintenance window**, once per window:

* platform; classifications; severities (none: any); *only approved updates*; *wait N days after the release*;
* devices, device groups, departments or all devices;
* days of the week, start time (server time) and length (1–24 hours; it may run past midnight);
* restart behaviour.

Declined updates are never installed by a policy. Offline devices install when they next connect.

## Patch staging (build 152)

*Patch Management › Staging*. Installing updates straight from the internet on every device means a faulty update
reaches production at once. With staging, each Windows update goes through a separate path first:

```
Microsoft (catalog / Windows Update) ──once──▶ STAGING SERVER: download → verify Microsoft's signature → antivirus → store (SHA-256)
                                                   │ HTTPS 8445, ticket per device
                    ┌──────────────────────────────┼──────────────────────────────┐
                    ▼                              ▼                              ▼
               TEST MACHINES  ──healthy──▶  soak period  ──approve──▶  PRODUCTION (same file, same SHA-256)
```

| Stage | What happens | If it fails |
|---|---|---|
| Waiting / Downloading | The staging server takes the update (new Windows updates that devices miss, automatically; or sent from *Missing Updates* › *Send to Staging*; or *From the Catalog* by update id) and downloads its files from the Microsoft Update Catalog (or the address a device's Windows Update Agent reported) over HTTPS | *Download Failed* (retry) |
| Verified | Authenticode signature of Microsoft Corporation, or the SHA-1 the catalog publishes in the file name | *Blocked* |
| Scanned | Microsoft Defender (`MpCmdRun -Scan -ScanType 3`), or the customer's antivirus: a **command-line scanner** (program, arguments with `{file}`, exit codes that mean clean) or a **watched folder** (a copy is placed there; removed or changed within the wait time = detection) | *Blocked* (and `patch.stage_blocked` in the audit log) |
| Stored | By SHA-256 in the store (default `%ProgramData%\Zentriq\PatchStore`, SYSTEM and Administrators only) | — |
| Testing | Installed on the **Windows test machines** that miss it (devices and device groups chosen in *Settings*), from the staging server; after the restart a **health check**: no crash or unexpected shutdown (Kernel-Power 41, EventLog 6008, BugCheck 1001), at most *N* critical events in the System log, chosen services running | *Test Failed* (the reason and the machine) |
| Watching | The soak period (default 3 days); at its end every test machine is checked again | *Test Failed* |
| Passed → Approved | Someone approves it (or automatically, when *Approve automatically* is on) | — |

* **Not Tested**: no test machine misses the update (another Windows version or product). Add a test machine like the
  devices that need it, or approve with **fast-track** (signature and antivirus done; testing or soak skipped — for
  urgent security fixes). *Retry* tests again (without downloading again) or downloads again after a block.
* **Deployments and policies** choose where Windows updates come from: *each device's own source* (Windows Update /
  WSUS, as before) or *the staging server* (only approved updates; Defender definition updates still come from the
  device's own source, several a day). The default is set in *Staging › Settings*. A policy through the staging server
  installs nothing while the staging server is not ready.
* Devices download from the staging server over **HTTPS** with its own certificate (self-signed RSA 3072, key pin sent
  by the Zentriq server) and a **ticket** the Zentriq server issues for that device (HMAC-SHA256, 8 days). The device
  checks the file's **SHA-256** against the tested file, then installs it. `.cab` files: **DISM** (`/Online /Add-Package`). `.msu` files: DISM on Windows 11
  24H2, Windows Server 2025 and later (several files of one update, such as checkpoint cumulative updates, are applied in
  order), and the result is **confirmed by the Windows Update Standalone Installer** (`wusa.exe`), because DISM there
  reports success also for an update that does not fit. Older Windows versions: `wusa.exe`, because their DISM cannot
  install `.msu` files on a running system; the *Windows Update* service must not be disabled. An update that does not fit
  fails with *Not applicable to this device*.
* Linux packages go through their own staging server from build 160 (below). winget applications through the staging
  server follow in a later build.

### The staging server

A Windows device with the Zentriq Agent of build 152 or later, chosen in *Staging* › *Set Up the Staging Server*. The
agent creates the certificate (*Local Computer › Personal*, "Zentriq Patch Staging"), binds the port (default 8445) in
HTTP.sys, adds the firewall rule "Zentriq Patch Staging", and reports its address, key pin, antivirus and free space.
Removing the role removes the binding and the rule; stored files stay.

| | Minimum | Recommended |
|---|---|---|
| OS | Windows Server 2022 Standard | Windows Server 2025 Standard |
| CPU / memory | 4 vCPU, 8 GB | 8 vCPU, 16 GB |
| Disks | 80 GB system, 200 GB for updates | 120 GB, 500 GB |
| Network | 1 Gbps; outbound HTTPS to Microsoft (`*.windowsupdate.com`, `catalog.update.microsoft.com`, `*.delivery.mp.microsoft.com`), outbound to the Zentriq agent port (8444); inbound 8445 from managed devices |

About 5 GB per Windows version per month kept (default: files kept 90 days after they are no longer needed). One server
covers about 2,000 devices on one site. Not on the Zentriq server, a domain controller or a test machine.

## Patch staging for Linux (build 160)

Linux packages have their own staging server, a **separate Linux machine** (virtual or physical) next to the Windows
one, and their own test machines. The pipeline, states, approval, fast-track and the choice per deployment and policy
(*Linux packages from*: each device's own repositories, or the Linux staging server; default in *Staging › Settings*)
are the same as for Windows.

```
Linux devices' scans ──name the files──▶ LINUX STAGING SERVER: download from the repositories → checksum from the signed index → antivirus → store (SHA-256)
                                              │ HTTPS 8445, ticket per device
                        ┌─────────────────────┼──────────────────────┐
                        ▼                     ▼                      ▼
              LINUX TEST MACHINES ─healthy─▶ soak ─approve─▶ PRODUCTION: each device checks the file against its own repository data, then installs it
```

| Step | Linux |
|---|---|
| Which files | While a Linux staging server is set up, each Linux agent's scan names the package files every upgrade downloads: apt `--print-uris` (the package and the new dependencies it pulls in, each with the **SHA-256 / SHA-512 from the repository's signed index**; for a repository without a signed index, `[trusted=yes]`, apt prints none and the SHA-256 is taken from the device's apt index with `apt-cache show`); dnf / yum `repoquery --location`. Reports of all devices are merged (other architectures, other dependencies). No extra downloads on the devices. |
| Download and verify | The Linux staging server downloads each file once from the address the devices named (HTTP or HTTPS) and checks it against the index checksum (.deb). An .rpm carries the vendor's signature itself; its digests are checked when `rpm` is installed on the staging server. Devices that report different checksums for the same file block the package. |
| Antivirus | **Microsoft Defender for Endpoint** (`mdatp scan custom --path`; default), **ClamAV** (`clamscan`), a command-line scanner (`{file}` in the arguments, clean exit codes) or a watched folder. |
| Store | By SHA-256, default `/var/lib/zentriq-agent/patch-store` (root only, 0700). |
| Test | On the **Linux test machines** (chosen with the Windows ones in *Settings*; Windows updates are tested on the Windows machines only). Health check: the systemd units that must be active (*Linux units that must be active*), journal entries of priority critical or higher since the installation (at most *N*), new crash reports in `/var/crash`; failed units are reported. |
| Install | The device downloads the files it needs (HTTPS, key pin, ticket, SHA-256 of the tested file), then checks each against **its own repository data**: a .deb must have exactly the SHA-256 that its own signed apt index lists for that version (`apt-cache show`); an .rpm must carry a valid signature from a key the device trusts (`rpm -K`). Anything else is refused. apt: the files apt itself names for the upgrade must all be on the staging server (otherwise the package is refused with the missing file names; it is stored after the next scan of such a device). Installed with `apt-get install` / `dnf install` / `yum install` of the local files. |

* **Not supported:** SUSE (zypper cannot name the files of an upgrade); SUSE devices are skipped by deployments through
  the staging server and keep installing from their own repositories. yum devices need `yum-utils` (repoquery).
* A package no device has named files for yet waits in the queue (*Waiting for a device's scan…*) and the devices that miss it
  are asked to scan; once a scan names its files it is downloaded. After a day without such a scan it fails with that reason
  (send it to staging again after the next scan).
* Test machines should cover each distribution, version and architecture in production: a package passes for the
  architectures of the test machines that installed it.

### The Linux staging server

A Linux device with the Zentriq Agent for Linux of build 160 or later (apt or dnf / yum), not the Windows staging
server, chosen in *Staging* › *Linux Staging Server* › *Set Up*. The agent creates a self-signed ECDSA P-256 certificate
(root-only in its data folder, 5 years), listens on the port (default 8445), opens it in ufw or firewalld when one of
them is active (otherwise allow it in your firewall) and reports its address, key pin, antivirus and free space.

| | Minimum | Recommended |
|---|---|---|
| OS | Ubuntu 22.04, Debian 12 or RHEL 9 compatible, 64-bit | Ubuntu 24.04 LTS or RHEL 9 |
| CPU / memory | 2 vCPU, 4 GB (ClamAV: 4 GB more) | 4 vCPU, 8 GB |
| Disks | 40 GB system, 100 GB for packages | 60 GB, 300 GB |
| Network | outbound to the repositories the devices use (mirrors, internal repositories), outbound to the Zentriq agent port (8444); inbound 8445 from managed Linux devices |

## Only through the remediation server (build 168)

With *Vulnerability Management › Remediation Plan › Remediation Route* set to **Only through the remediation server**,
nothing is installed directly from the internet: a deployment from each device's own source is refused ("Updates are
installed through the remediation server only"), new deployments take the staging server, and automatic deployment
policies install through it whatever their own setting. Vulnerability remediation (*Remediate…* on the remediation plan)
uses the same staging server, called the **remediation server** there. Defender definition updates still come from each
device's own source.

## Permissions

| Permission | |
|---|---|
| `patch.view` | See Patch Management (new; the *Patch Manager* role has it) |
| `patch.approve` | Approve and decline, policies and settings |
| `patch.deploy` | Scan devices and install updates |

## Requirements and limits

* The Zentriq Agent of build 1.1.1.114 or later (older agents are listed and skipped; update them in *Agents*).
* Windows: the Windows Update service must not be disabled. Third-party application updates need winget and the
  Zentriq Agent of build 1.1.1.136 or later.
* Linux: zypper updates are not classified as security updates yet, and SUSE devices cannot install through the staging
  server (build 160).

## Audit

`patch.scan`, `patch.deploy`, `patch.deploy_cancel`, `patch.approve`, `patch.decline`, `patch.approval_reset`,
`patch.policy_create`, `patch.policy_update`, `patch.policy_delete`, `patch.settings`; staging (build 152):
`patch.staging_server`, `patch.staging_server_remove`, `patch.staging_settings`, `patch.stage`, `patch.stage_approve`,
`patch.stage_fasttrack`, `patch.stage_reject`, `patch.stage_retry`, `patch.stage_blocked` (by the staging server),
`patch.health_check`; the Linux staging server (build 160) uses the same entries with its platform. Device actions (scan, install, health) appear in the *Activity Log*.

## API

`GET /api/v1/patches/summary`, `GET /patches` (filters `q`, `platform`, `classification`, `severity`, `approval`,
`state`), `GET /patches/{id}/devices`, `POST /patches/approval`, `GET /patches/devices`, `GET /patches/devices/{id}`,
`POST /patches/scan`, `POST /patches/jobs`, `GET /patches/jobs`, `GET /patches/jobs/{id}`, `POST /patches/jobs/{id}/cancel`,
`GET|POST /patches/policies`, `PUT|DELETE /patches/policies/{id}`, `PUT /patches/settings`; jobs and policies take
`source` (`direct` or `staging`). Staging: `GET /patches/staging`, `PUT|DELETE /patches/staging/server`,
`PUT /patches/staging/settings`, `GET|POST /patches/staging/items`, `GET /patches/staging/items/{id}/tests`,
`POST /patches/staging/catalog`, `POST /patches/staging/decide` (`approve`, `reject`, `retry`, `fastTrack`),
`POST /patches/staging/health`; build 160: `PUT /patches/staging/server` takes `platform` (`windows` or `linux`),
`DELETE /patches/staging/server?platform=linux`, `GET /patches/staging/items?platform=linux`, and the overview returns
`linuxServer` and `linuxCounts`; scans of Linux agents carry `downloads` per update. Agent port: `POST /api/agent/v1/patches`, `POST /api/agent/v1/patches/health`,
`GET /api/agent/v1/staging/config`, `GET /api/agent/v1/staging/work`, `POST /api/agent/v1/staging/report`,
`POST /api/agent/v1/staging/status`.

## Tests

Unit tests (classification and severity mapping, update ids, maintenance windows, apt / dnf / dnf 5 / zypper output),
PostgreSQL tests (scans, failed installations and restarts, deployments send only what is missing, declined and
delayed updates, Linux versions, policies once per window, automatic scans) and the Windows acceptance test T92.
Staging (build 152): download tickets, catalog answers, antivirus and DISM helpers, validation, the pipeline from
download to approval and deployments of the stored file (PostgreSQL), and acceptance test T106 (the runner as staging
server and test machine: a real catalog download, a customer scanner that blocks, Defender, tickets, DISM, health
check, approval). Linux staging (build 160): apt `--print-uris` and dnf `repoquery --location` output, apt index and
`rpm -K` checks, Defender for Endpoint and ClamAV output, validation, the Linux pipeline next to the Windows one
(PostgreSQL), and acceptance test T107 (Ubuntu in WSL as Linux staging server and test machine with a local apt
repository: the scan names the file and its index checksum, a blocking scanner, a clean scan, tickets, the apt index
check on the device, the Linux health check, approval and the production installation of the same file).
