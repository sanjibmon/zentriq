# Software License Management

Software License Management (software asset management) compares the software licences the organisation owns with
what is installed and used, and tells administrators when they differ or when a licence ends:

* **Software products** — the software you license, and the names it installs under (wildcards, exclusions,
  publisher). *Discover* suggests the commercial software found on your devices (about 40 well-known products:
  Microsoft Office, Visio, Project, Visual Studio, Adobe Acrobat and Creative Cloud apps, Autodesk, SOLIDWORKS,
  MATLAB, JetBrains, Tableau, TeamViewer and others) and lists the most installed programs that are not tracked.
* **Licences** — perpetual, subscription, volume, OEM, retail, enterprise agreement, trial, freeware and open source; counted
  per device, per user, per core, concurrent users or site-wide; quantity or unlimited; edition, version and downgrade
  rights; vendor, reseller, PO, invoice and contract numbers; purchase, start and end dates, support / maintenance end,
  automatic renewal and billing period; unit and total cost and currency; department and owner; the licence key
  (stored encrypted, shown as its last five characters; *Show* is audited).
* **Allocations** — a licence given to devices or users.
* **Cloud licences** — Microsoft 365 / Entra ID: licences bought, assigned and available per licence type, renewal and
  expiry dates, trials, subscriptions in their grace period or suspended, users with their licences, disabled or
  inactive users who still hold one (reclaim).
* **Windows & Office activation** — every Windows device reports whether Windows and Office are activated (channel:
  Retail, OEM, Volume MAK / KMS, subscription), the last five characters of the key and the OEM licence in its
  firmware. Where the device keeps the key in full, *View* shows it (see *Product keys* below).
* **Product keys** — the keys Windows devices keep (Windows, Office, other software), hidden until someone who manages
  licences chooses *View*.
* **Signed-in accounts and detection rules (build 148)** — the account each device user is signed in to software with
  (web-login / named-user licences: Microsoft 365, Autodesk, Adobe, Bentley, SketchUp and any software you add a rule
  for), licence keys found by your own rules, and the licence metric *Per Named Account*. See
  [Signed-in Accounts and Detection Rules](named-accounts-and-detection.md).
* **Alerts** — discrepancies and dates, in the console, the bell, an e-mail digest and the integration channels.

Console: *Secure & remediate › Software Licenses*. Permissions: **licenses.view**, **licenses.manage**. Licensed with
the *Secure* section (module *licenses*).

## Picking software from the inventory (build 130)

When you add a **software product**, *Name* is a list of the software found on your devices (with its publisher and the
number of devices): type to narrow it, pick an entry, and the name, the publisher and *Installed as* are filled in
(`7-Zip 23.01 (x64)` becomes the product *7-Zip*, found as `7-Zip*`). *Publisher* lists the publishers found. When you
add a **licence**, *Version* lists the versions of that product installed on your devices and *Vendor* the publishers
found. Every one of these boxes also takes a value that is not in the list — type it in.

## Product keys (build 130)

With each inventory a Windows device (Zentriq Agent 1.1.1.130 or later, or WinRM) reports the product keys it keeps:

| Key | Where it is read |
|---|---|
| Windows, firmware (OEM) | The key the manufacturer stored in the firmware |
| Windows, installed | The key Windows was installed or activated with. A device activated by a digital licence or by KMS holds a generic key that Microsoft publishes; it is marked as such |
| Office 2010 and earlier (installer package) | The Office registration |
| SQL Server (not Express, Developer or Evaluation) | The instance's setup key |
| Other software | A key or serial number the program stores with its uninstall entry, and — with the agent — under its own registry key (`SOFTWARE\<publisher>\<product>`: values such as *ProductKey*, *SerialNumber*, *LicenseKey*, *RegCode*) |

**Not available in full:** Office 2013 and later (Click-to-Run, Microsoft 365) and volume-activated (MAK / KMS)
Windows keep only the last five characters of the key on the device, and subscription software (Adobe Creative Cloud,
Autodesk, Microsoft 365) is licensed to an account, not by a key. For these the last five characters stay all there
is, and *View* is not offered.

* *Software Licenses › Product Keys* lists every key found: device, product, kind, where it was found and the key as
  `•••••-ABCDE`. *Software Licenses › Windows & Office Activation* offers *View* on the rows whose key the device
  keeps in full.
* **View** needs the permission **licenses.manage**, shows the key until *Hide* or until you leave the tab, and is
  recorded in the audit log (`licenses.device_key_view`, with the product and the device).
* The keys are stored encrypted (AES-256-GCM with the installation's credential key, each bound to its row) in their
  own table; they are never part of the stored inventory document, of reports or of exports. A key that is no longer
  on the device is removed with its next inventory.
* *Settings › Collect Product Keys* (on by default). Turning it off deletes the keys collected so far and stores no
  more.

## Licence position

For every product, what is **in use** is counted by its metric and compared with the licences **owned** (the sum of
the active licences that have not ended; a licence without a quantity, a site licence, freeware and open source are
unlimited):

| Metric | In use |
|---|---|
| Per device | Devices on which it is installed |
| Per user | Users signed in on those devices (a device without a user counts once) |
| Per core | Processor cores of those devices |
| Concurrent | Not measured (installations are listed) |
| Per named account (build 148) | The vendor's list of assigned accounts (linked web app) or, without one, the accounts signed in on devices where it is installed |
| Cloud subscription | Licences assigned in Microsoft 365, or the active accounts of its web app |

| Position | Meaning |
|---|---|
| Compliant | Enough licences |
| Under-licensed | More in use than owned — with the number short and the cost to close the gap (average unit cost) |
| Unlicensed | In use, no valid licence (none recorded, or all ended) |
| Over-licensed | More than 25 % unused (Settings) — with the possible saving |
| Not measured / No licence needed / Not in use | Concurrent licences; free software; nothing installed |

## Expiry and alerts

The worker evaluates everything every 15 minutes (and *Evaluate Now*, renewals and imports do it at once):

| Alert | Severity |
|---|---|
| Under-licensed product | High when 10 or more, or 20 % or more, short; otherwise medium |
| Unlicensed product | Medium |
| Licence ends within its warning days (30 by default, per licence) | High within 7 days, medium before; low when it renews automatically |
| Licence ended | High |
| Support / maintenance ending or ended | Low / medium |
| Microsoft 365: more assigned than bought; subscription in its grace period, suspended, trial ending | High |
| Windows or Office not activated / not genuine | Medium |
| Over-licensed (possible saving) | Information |

A new alert is announced once: in the **bell** for users who can see Software Licenses, in one **e-mail digest** to
the recipients in *Settings* (uses the SMTP settings), and as the integration events *license.compliance*,
*license.expiring* and *license.not_genuine* (Teams, Slack, e-mail, webhook, ServiceNow, Jira — *Integrations &
Automation*). An alert resolves itself when the problem is gone (for example after *Renew*); it can be dismissed.
The **dashboard** shows a highlight strip with the products under-licensed or unlicensed, licences expired or ending,
Microsoft 365 problems and devices not activated.

## Software metering (build 121)

Devices with the Zentriq Agent 1.1.1.121 or later (Windows and Linux) record **which programs run, for which user and
for how long**, so licences of software nobody uses can be reclaimed.

* **What is recorded**: once a minute, the programs running in signed-in users' sessions — the program file and the
  user only, never window titles, documents or keystrokes. Per program, user and day the agent keeps the minutes the
  program was running (several windows count once) and how often it was started. Programs of Windows (the Windows
  folder), of Zentriq and, on Linux, of system accounts and the shell are not recorded. The totals of the last 8
  days are sent with every inventory; the device keeps 35 days, the server 400 days.
* **Which program is which product**: each software product has the program files that count as using it
  (*Used when running*, e.g. `winword.exe`, wildcards allowed). Products from the licence catalogue come with them
  (Office, Visio, Project, Acrobat, AutoCAD, Revit, SOLIDWORKS, MATLAB, JetBrains IDEs and about 30 more); add them to
  your own products under *Edit Product*.
* **Used / unused**: an installation is *Used* when one of its programs ran in the last 90 days (*Settings*, 14–365),
  *Unused* when not, although the device has been metering for longer than that, and *Too early to tell* otherwise
  (metering started recently, or the agent is older).
* **Software Usage** tab: the licensed products with installations used and unused and the possible saving (unused ×
  average licence cost), and every program used in the period (devices, users, time running, launches, last use; click
  for the devices and users, and **Each launch**: when the program was started and closed, how long it ran, on which
  device and by whom — newest first, up to 500; build 142).
* **Each launch (build 142)**: a launch is the time a program had at least one process in a user's session, from the
  process start (or the first sample) to the last sample with it running; several windows or processes of the program
  are one launch, and a launch still running shows *Running*. Times are sampled once a minute, so they are accurate to
  about a minute and programs open for less than a minute may be missed. The device keeps 35 days, the server 400 days.
  Agents from build 142 report launches; older agents report daily totals only.
* **Product page**: *Unused Installations* tile, *Last Used* and *Use* per installation, a filter, **Reclaim N Unused**
  (the users are told first, see *Licence reclamation*) and **Uninstall Now** (permission *software.uninstall*; the
  agent removes the software at once, as for *Software Inventory*).
* **Device page › Experience**: the programs used on the device in the last 30 days, and *Recent Launches* (last 7
  days, each with its start, close and duration).
* **Alert** (information): "Product: N installation(s) not used for 90 days", with the possible saving.
* **Settings › Software Metering**: on by default; turning it off tells every agent at its next check-in to stop and
  to delete the totals it keeps.

## Licence reclamation (build 161)

*Software Licenses › Reclamation* takes back licences nobody uses, so they can be given to someone else instead of
buying new ones.

**Rules.** Each rule looks after one software product:

| | Installed software | Microsoft 365 |
|---|---|---|
| Finds | Installations not used for *N* days (14–730, default 90) on devices that have been metering for at least that long. The product needs its programs for metering (*Used when running*). Servers are left out unless the rule includes them. | Users holding one of the product's licence types who are **disabled** (left the company), **inactive** (no sign-in for *N* days) or either. |
| Told | The signed-in user, by a notification of the Zentriq tray (Windows agent of build 161 or later), and the device's custodian (Asset Lifecycle) by e-mail when e-mail is set up. | Nobody (the account is not used). |
| Kept | When a program of the product runs during the notice period. | When the user signs in during the notice period. |
| Taken back | The Zentriq Agent uninstalls it (as *Uninstall* in Software Inventory). The device's allocations of the product are released. | The licence is removed from the user in Microsoft 365 (see below). |

* **Mode**: *Preview only* (lists what the rule would take back and does nothing — start with this), *Approve each
  licence first* (licences wait in *Waiting for Approval*), or *Automatic*.
* **Notice period**: 0–60 days (default 7) between telling the user and taking the licence back.
* **Never for these users**: device users (`DOMAIN\name`) or Microsoft 365 users (`name@company.com`). **Exclude** on a
  licence keeps that device or user out for good (*Remove Exclusion* undoes it).
* **At most per run**: how many new licences a rule takes on in one run (default 50). Rules run every 15 minutes
  (*Run Now* runs them at once).

**Where each licence stands**: *Preview*, *Waiting for Approval*, *User Told* (with the date it will be taken back),
*Being Removed*, *Reclaimed* (with the value saved: the unit cost of the product's licence), *Kept (Used Again)*,
*Excluded*, *Failed* (with the reason; **Retry** sends it again at once) or *Cancelled* (no longer installed or held,
the rule was deleted, or cancelled by hand). The tiles show what was reclaimed in the last 12 months and its value.

**On the product page**, **Reclaim N Unused** takes back the unused installations shown there in the same way: the
users are told, and the software is removed after the notice period you choose unless it is used.

**Microsoft 365**: Zentriq removes licences only when the connection allows it. Edit the connection, turn on
*Allow Zentriq to Remove Licences*, and give its app registration the Microsoft Graph application permission
**LicenseAssignment.ReadWrite.All** (admin consent). Without them a licence fails with the reason and nothing is
changed in the tenant. A licence assigned through a group cannot be removed from the user (remove the user from the
group in Entra ID).

**Permissions**: *licenses.view* to see it; *licenses.manage* for rules and decisions. Approving the removal of
installed software, a rule that removes it (approve-first or automatic) and *Reclaim* on the product page also need
*software.uninstall*.

**Audit**: `licenses.reclaim_rule_create`, `licenses.reclaim_rule_update`, `licenses.reclaim_rule_delete`,
`licenses.reclaim_approve` (also for automatic rules, by `system:reclamation`), `licenses.reclaim_retry`,
`licenses.reclaim_exclude`, `licenses.reclaim_include`, `licenses.reclaim_cancel`, `licenses.reclaim_choose`,
`licenses.reclaim_run`. The notice and the uninstall on each device are in the *Activity Log* (kinds *notice* and
*uninstall*).

## Overlapping software (build 161)

*Software Licenses › Overlapping Software* shows applications that do the same job installed side by side — four PDF
tools, three ways to zip a file, several remote access tools — so the organisation can settle on one and stop paying
for (and protecting) the others.

**Functions.** 17 built-in functions, each with the applications of the software catalogue that do that job (and a few
of its own): PDF readers and editors, file compression, screen capture, remote access, meetings and chat, password
managers, office suites, notes, cloud storage sync, text and code editors, file transfer, SSH clients, database tools,
business intelligence, media players, image editors and web browsers. A function has an **overlap** when two or more
of its applications are installed. *Do Not Check* switches a function off (web browsers are off by default: several
browsers are normal). Your own catalogue entries (Software Deployment) replace the built-in entry of the same key.

**Per application**: the devices it is installed on (click for the list with user, department and last use), how many
of them used it in the last 90 days (software metering), the licensed product with the same installations and its
licence cost, and the decision:

| Decision | Meaning |
|---|---|
| **Standard** | The application to use for this job (one per function; choosing another makes the old one *Also Allowed*) |
| **Also Allowed** | Kept on purpose (a team needs it) |
| **Retire** | To be replaced by the standard |

**Retiring** an application:

1. **Block New Installs** adds block rules to application control (as *Block* in the software catalogue; permission
   *deploy.manage*). Devices refuse new installations where application control is on; what is installed stays.
2. **Remove from N** (needs a standard; permission *software.uninstall*) takes it back through licence reclamation: the
   signed-in users are told that the standard replaces it and when it will be removed (notice period, default 14
   days), then the Zentriq Agent uninstalls it. Using it in the meantime does **not** keep it. Progress is under
   *Reclamation*. Zentriq makes a software product for the application if there is none (no licence needed).

The tiles show the functions with overlaps, the devices with two or more applications for the same job, the
applications to retire and the licence cost of their installations.

Audit: `licenses.overlap_function`, `licenses.overlap_decision`, `licenses.overlap_retire`, `appcontrol.block_catalog`.

## Microsoft 365 / Entra ID

*Cloud Licences › Connect*: an app registration with the Microsoft Graph **application** permissions
Organization.Read.All, User.Read.All, Application.Read.All, GroupMember.Read.All (optional AuditLog.Read.All for the
last sign-in, which needs Entra ID P1) and admin consent, and a client secret. Zentriq only reads (unless the connection allows licence reclamation, build 161). Every 6 hours (and
*Sync Now*) it reads:

* licences bought and assigned (`subscribedSkus`) and the subscriptions' renewal / expiry dates (`directory/subscriptions`);
* users with their licences, whether the account is enabled and the last sign-in;
* single sign-on applications and the users assigned to them (into Web Apps & Accounts).

Every paid licence type gets a software product and a subscription licence kept current by the sync (quantity from
Microsoft 365, end date = next renewal or expiry). Free and self-service licences are left out.

## API

| Endpoint | |
|---|---|
| `GET /api/v1/sam/summary`, `/sam/highlights` | Tiles, dashboard highlights |
| `GET/POST /api/v1/sam/products`, `GET/PUT/DELETE /sam/products/{id}`, `/sam/products/{id}/installations`, `POST /sam/products/preview`, `GET /sam/discover`, `POST /sam/products/from-catalog` | Products |
| `GET/POST /api/v1/sam/licenses`, `GET/PUT/DELETE /sam/licenses/{id}`, `POST /sam/licenses/{id}/renew`, `POST /sam/licenses/{id}/key`, `POST /sam/licenses/{id}/allocations`, `DELETE /sam/allocations/{id}` | Licences |
| `GET /api/v1/sam/cloud`, `/sam/cloud/users`, `POST/PUT/DELETE /sam/cloud/connections…`, `POST …/{id}/sync` | Microsoft 365 |
| `GET /api/v1/sam/activation`, `POST /sam/activation/key` | Windows / Office activation; the full key of a row where the device keeps it (audited) |
| `GET /api/v1/sam/keys?application=&q=&assetId=`, `POST /sam/keys/{id}/reveal` | Product keys found on devices (hidden); one key in full (audited) |
| `GET /api/v1/sam/inventory/software`, `/sam/inventory/versions?productId=` or `?name=` | Software, publishers and versions found in the inventory (pick lists) |
| `GET /api/v1/sam/alerts`, `POST /sam/alerts/{id}/dismiss`, `POST /sam/evaluate`, `GET/PUT /sam/settings` | Alerts, settings |
| `GET /api/v1/sam/usage?days=`, `/sam/usage/program?exe=`, `/sam/usage/device/{assetId}` | Software metering |
| `GET /api/v1/sam/reclaim/summary`, `/sam/reclaim/products`, `GET/POST /sam/reclaim/rules`, `PUT/DELETE /sam/reclaim/rules/{id}`, `GET /sam/reclaim/items?state=&productId=&ruleId=&q=`, `POST /sam/reclaim/items` (product page › Reclaim: `productId`, `assetIds`, `noticeDays`), `POST /sam/reclaim/items/decide` (`approve`, `retry`, `exclude`, `include`, `cancel`), `POST /sam/reclaim/run` | Licence reclamation (build 161) |
| `GET /api/v1/sam/overlaps`, `/sam/overlaps/{function}/apps/{app}/devices`, `PUT /sam/overlaps/{function}` (`enabled`), `PUT /sam/overlaps/{function}/apps/{app}` (`decision`: `standard`, `allowed`, `retire` or null; `note`), `POST /sam/overlaps/{function}/apps/{app}/block` (`groupId`), `POST /sam/overlaps/{function}/apps/{app}/retire` (`noticeDays`) | Overlapping software (build 161) |

## Tests

Unit tests (licence position per metric, wildcards and the licence catalogue, activation channels), PostgreSQL tests
(position, alerts opened, resolved by a renewal and re-opened when a licence ends, activation, in-app notification,
Microsoft 365 sync with licences, renewal dates, users and products, more assigned than bought) and the Windows
acceptance test T86 (activation reported by the agent, shortfall and expiry alerts, renewal). First released in
build 1.1.1.112; software metering in build 1.1.1.121 (unit tests of the agent's recorder, PostgreSQL test of used,
unused and recent installations, acceptance test T95); product keys, pick lists and the licence type Retail in build
1.1.1.130 (unit tests of the key decoding and of what counts as a key, PostgreSQL test of the encrypted storage,
acceptance test T99). Results: [test report](test-report.md).
