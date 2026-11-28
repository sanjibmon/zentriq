# Signed-in Accounts and Detection Rules

From build 1.1.1.148 Zentriq tracks software that is licensed to a person's **account** — web-login or named-user
licences such as Adobe Creative Cloud, Autodesk, Bentley, SketchUp and Microsoft 365 — as well as software licensed
by **key**, for any software, not only a fixed list:

* **Detection rules** tell the agents where a program keeps the account signed in to it, or its licence key. Built-in
  rules cover Microsoft 365 Apps, OneDrive, Autodesk, Adobe, Bentley and SketchUp; administrators add their own for
  any other software.
* **Signed-in accounts**: at every inventory the agent reports, per device user, the account each program is
  signed in with.
* **Per named account** licences: a product counts the accounts in the vendor's list of assigned users (when you
  import it) or, without one, the accounts signed in on devices where it is installed — and shows, per account, whether
  it is assigned, signed in, and used (software metering).

Console: *Secure & remediate › Software Licenses › Signed-In Accounts* and *Detection Rules*. Permissions:
**licenses.view** (see), **licenses.manage** (rules, settings). Needs the Zentriq Agent 1.1.1.148 or later on Windows,
macOS or Linux (agentless WinRM inventory does not apply rules).

## How a rule finds an account or a key

| Look in | Path | Example |
|---|---|---|
| A file | A file path; `*` and `?` in any part. Windows: `%APPDATA%`, `%LOCALAPPDATA%`, `%USERPROFILE%`, `%PROGRAMDATA%`, `%PROGRAMFILES%`. macOS / Linux: `~/…` (each user's home), `%APPDATA%` = `~/Library/Application Support` (macOS) or `~/.config` (Linux) | `%APPDATA%\Vendor\Product\*\user.json` |
| A registry value (Windows) | `HKCU\…` (each user whose profile is loaded — signed in or recently signed in) or `HKLM\…` (the machine, also the 32-bit view); `*` in any part; the value name or `*` for every value | `HKCU\Software\Microsoft\OneDrive\Accounts\*` › `UserEmail` |
| A settings folder (search) | A folder searched with its subfolders, for programs whose exact file is not known: the usual settings files (xml, json, ini, cfg, dat, db, plist …) or the file types you give; folders named Cache, Logs, Temp and similar are skipped; up to 2 000 files of up to 1 MB per user | `%LOCALAPPDATA%\Bentley` |

* **Pattern** (optional): a regular expression; the group named `v` (or the first group) is the value. Without one a
  rule finds an e-mail address (accounts) or takes the registry value as it is.
* **Ignore**: addresses that are not the user's (support addresses, the vendor's own domain), comma-separated
  wildcards. Addresses such as `noreply@…`, `…@example.com` and image names (`logo@2x.png`) are always ignored.
* A **folder search** reports at most three addresses per user, the one found in most files first. The console shows
  the file each one was found in (*Signed-In Accounts* › an account), so a search can be narrowed to that exact file
  with a rule of your own.
* A **key rule** reads a file or a registry value and needs a pattern that captures the key. Keys go to *Product
  Keys* (kind *Detection rule*): stored encrypted, shown only on *View* to licence managers, each view audited.
* *Try It* in the rule editor runs the pattern on a sample you paste (a few lines of the file) before the rule goes
  to the devices.
* **Counts for products**: the software products (names, wildcards) whose named accounts the rule counts — an
  Autodesk account counts for AutoCAD, Revit and the other Autodesk products installed on that device.

**Privacy and safety.** Only the account or key a rule finds is sent, never file contents. Locations that hold
passwords or keys are never read, whatever a rule says: browser logins and cookies, Windows credential stores and DPAPI
keys, keychains, SSH, cloud CLI and certificate files (`.pem`, `.pfx`, `.key` …), password managers, the SAM and
SECURITY hives and LSA secrets, and Zentriq's own files. Each device applies the rules for at most 60 seconds per
inventory and reuses the result for 6 hours unless the rules change. Every rule change is in the audit log
(`licenses.detection_rule_create` / `_update` / `_delete`).

## Built-in rules

| Rule | Where | Counts for |
|---|---|---|
| Microsoft 365 Apps (Office) | `HKCU\Software\Microsoft\Office\16.0\Common\Identity\Identities\*` › `EmailAddress` | Microsoft 365, Office, Visio, Project |
| OneDrive | `HKCU\Software\Microsoft\OneDrive\Accounts\*` › `UserEmail` | Microsoft 365, OneDrive |
| Autodesk (Windows, macOS) | Search of `%LOCALAPPDATA%\Autodesk\Web Services` (the licensing agent's `WebServicesCache.xml`) | Autodesk, AutoCAD, Revit, 3ds Max, Maya, Inventor, Civil 3D, Navisworks, Fusion … |
| Adobe ID (Windows, macOS) | Search of `%LOCALAPPDATA%\Adobe\OOBE` | Adobe, Acrobat, Photoshop, Illustrator, InDesign, Premiere, After Effects … |
| Bentley (CONNECTION Client) | Search of `%LOCALAPPDATA%\Bentley` | Bentley, MicroStation, OpenRoads, OpenBuildings, STAAD, ProjectWise, SYNCHRO … |
| SketchUp / Trimble ID | Search of `%APPDATA%\SketchUp` | SketchUp, Trimble |

The vendors' own addresses are ignored. Vendors change where their programs keep the signed-in account; if a built-in
search finds nothing or the wrong address on your devices, open an account's *Found In* to see the file, and add a
rule of your own for the exact file (built-in rules can be switched off, and their products and ignored addresses
changed).

## Per named account licences

Set a product's *Counted* to **Per Named Account (Web Sign-In)**. In use is:

1. the accounts in the **vendor's list** — a web app linked to the product (*Vendor's list of assigned accounts*)
   holding the users the vendor's admin console exports (*Web Apps & Accounts › Import CSV*: Adobe Admin Console,
   Autodesk Account, Bentley User Management, Trimble Admin Console, or any other vendor), or
2. without a list, the distinct accounts **signed in on devices** where the product is installed (seen in the last
   30 days; one account on several devices counts once).

The product page lists every named account with its state:

| State | Meaning |
|---|---|
| In Use | Signed in on a device, and the device user ran the product within the unused period (Settings, 90 days) |
| Not Used | Signed in, but the product was not run by that user in the period — a seat to reclaim |
| Signed In (use not metered) | Signed in; the product has no *Used when running* programs, or the device does not meter |
| Assigned, Not Seen on a Device | In the vendor's list, never signed in on a managed device |
| Not in the Vendor List | Signed in on a device but not assigned in the vendor's list (another organisation's or a personal account) |

## Settings

*Software Licenses › Settings › Detect Signed-In Accounts and Licence Keys* (on by default). Turning it off tells
every agent at its next check-in to stop and deletes the accounts found so far.

## API

`GET /api/v1/sam/detection-rules`, `POST /sam/detection-rules`, `PUT|DELETE /sam/detection-rules/{id}` (built-in
rules cannot be deleted), `POST /sam/detection-rules/test {rule, text}`, `GET /sam/accounts?q=&ruleId=&assetId=`,
`GET /sam/products/{id}/accounts`; agents: `GET /api/agent/v1/detection-rules` (revision in every check-in).

## Tests

Unit tests (`Release147Tests`): file, folder-search and registry rules per user profile, keys from rules, refused
credential locations, rule validation, path variables on Windows and macOS, patterns and ignored addresses, UTF-16
files, the named-account metric; PostgreSQL test: accounts stored apart from the inventory document, counted once per
account, the vendor list taking over, removed when no longer reported or when detection is off. Windows acceptance
test T104.
