# Asset Lifecycle (IT assets)

**Asset Lifecycle** (build 80, section *Infrastructure*, Advanced edition since build 142) follows every IT asset from purchase to disposal. It applies to IT assets only; non-IT assets keep their own register.

It follows ISO/IEC 19770-1 (IT asset management) and the ITIL 4 IT Asset Management practice. Stages are as in ServiceNow HAM. Disposal records data sanitisation per NIST SP 800-88.

## Stages and statuses

| Stage | Statuses |
|---|---|
| Planned | Requested, Approved |
| On order | Ordered, In transit |
| In stock | New, Refurbished, Reserved, Awaiting deployment |
| In use | In use (not assigned), Assigned to a person, On loan (with return date) |
| In maintenance | Repair, Vendor RMA, Upgrade |
| Missing | Not seen (review), Lost, Stolen |
| Retired | End of life, Pending disposal |
| Disposed | Recycled, Sold, Donated, Returned to lessor, Destroyed |

**Allowed changes**

| From | To |
|---|---|
| Planned | On order, In stock, Retired |
| On order | Planned, In stock, In use |
| In stock | In use, In maintenance, Missing, Retired |
| In use | In stock, In maintenance, Missing, Retired |
| In maintenance | In use, In stock, Retired |
| Missing | In use, In stock, Retired, Disposed |
| Retired | Disposed, In stock |
| Disposed | Nothing (final) |

**Required details**
- *Retired* needs a reason.
- *Lost* and *Stolen* need a description.
- *Disposed* needs the disposal date and the data sanitisation method (Clear, Purge or Destroy, or *not required* for devices without storage), plus who removed the data and when.

**Effects on inventory and licensing**
- Retired and disposed assets leave the active inventory and stop counting for licensing; back to *In stock* restores them.
- Items Planned, On order or In stock do not count for licensing.

**Audit trail:** every change is in the asset's lifecycle history and in the audit log (`lifecycle.*`).

## Automatic changes
- **Existing devices:** every device found by discovery, an agent or Active Directory starts as *In use*. Existing devices became *In use*, or *Retired* if retired, at the upgrade.
- **New purchases:** *Add new assets* registers devices Zentriq has not seen yet, by serial number, as Planned, On order or In stock. When an agent or scan first finds a device with that serial number, the inventory is recorded on that item and it moves to *In use*.
- **Not seen:** a device in use that Zentriq has not seen for **60 days** (setting) becomes *Missing · Not seen* (alert `lifecycle.missing`). It returns to *In use* when seen again.
- **Retired device seen again:** an agent or a scan recognises it by its agent, hardware UUID, serial number or network adapter. It never gets a second record, and `lifecycle.retired_seen` (high) is raised.
  - **Still switched on:** it stays retired, however long it reports.
  - **Away and back:** after at least **24 hours** without contact (setting, 24 to 8,760) the first inventory of its agent puts it back to *In use*, with its first discovery and history. The licence must have room. Time in which the
    Zentriq server was not running does not count as absence.
  - **Seen only by a scan:** it stays retired.
  - **Disposed:** it stays disposed, always.
  - A new device that only has the same name or address is a new device.
- **Back by hand:** open the device and choose *Change stage* (retired) or *Back in service* (disposed), then *In use* or *In stock*. A reason is required, the licence must have room, and the audit log records `lifecycle.reactivate` with
  the user and the reason. Not in bulk and not through the upload.
- **History and proof of disposal:** entries of the lifecycle history cannot be changed or deleted, also not by the application. They stay when a device is deleted, and move with their origin noted when devices are merged.
  A **disposed device cannot be deleted.** When details of a disposal are changed, the earlier ones stay in the history. Nothing deletes the history by age; a retention needs a separate decision.
- **Reminders** (Integrations: e-mail, Teams, Slack, webhook, ServiceNow, Jira):
  - warranty ending in 30 days and ended (`lifecycle.warranty`)
  - contract reminder date and end (`lifecycle.contract`)
  - loan past its return date (`lifecycle.loan_overdue`)

## What is recorded per asset
- **Asset tag:** your organisation's own tag — typed on the asset, when adding stock, or in the bulk upload — or given automatically in your format (see *Asset tags* below). Unique across all assets.
- **Custom fields:** your own columns (see *Custom fields* below).
- **Custody:** assigned person and e-mail, since when, loan return date, department and location.
- **Purchase:** acquisition (purchase, lease, rental, donation, BYOD), date, cost, currency (default INR), vendor, invoice, purchase order.
- **Depreciation:** per device class (Policies) or per asset.
  - **Methods:** straight-line, double-declining balance, or none; useful life and salvage value.
  - **Values:** book value today and a yearly depreciation schedule.
  - **Defaults:**

    | Class | Useful life | Refresh after |
    |---|---|---|
    | Laptops | 48 months | 4 years |
    | Desktops | 60 months | 5 years |
    | Mobiles | 36 months | 3 years |
    | Servers | 72 months | 6 years |
    | Network | 84 months | 7 years |
    | Printers | 60 months | 6 years |
    | Virtual machines | not depreciated | — |

    Salvage value is 5 % (0 % for mobiles).
- **Lease:** lessor, start and end, monthly cost.
- **Warranty:** provider, type, start and end.
- **Contracts:** AMC, support, lease, insurance or warranty extension covering many assets, with a reminder N days before the end.
- **Disposal:** date, method, vendor, value recovered, sanitisation method, who and when, certificate reference.

## Asset tags (build 84)

*Policies › Asset tags*:

| Setting | |
|---|---|
| **Automatic, in our format** | New assets get the next tag when they are added (Add new assets), uploaded, or — if *Also tag devices found by agents and scans* is on — found by an agent or scan (hourly). Typed and uploaded tags are kept. *Give asset tags* on a selection uses the same format. |
| **Manual — we use our own tags** | Zentriq never gives a tag by itself. Tags are typed on the asset (Details), entered after each serial number in *Add new assets*, or given in the bulk upload. |
| **Tag format** | Tokens `{PREFIX}` (class prefix: LAP, DSK, MOB, SRV, VM, NET, PRN, AST — editable per class), `{ORG}` (organisation code, up to 10 letters / digits), `{LOC}` (location code, or the first letters of its name), `{YYYY}` `{YY}` `{MM}`, and exactly one running number `{SEQ}` / `{SEQ:n}` (n digits). Anything else: letters, digits and `. _ / -`. Examples: `{PREFIX}-{SEQ:6}` → LAP-000123 (default), `{ORG}-{PREFIX}-{SEQ:5}` → ACME-LAP-00123, `{ORG}/{YYYY}/{LOC}/{SEQ:4}` → ACME/2026/PUNE/0123. |
| **Start numbers at** | The first number for each new prefix / year / location (numbering runs separately for each). Existing numbering continues. |

Tags are up to 40 characters. Existing tags never change when the format changes.

## Custom fields (build 84)

*Policies › Custom fields*: your own fields on IT assets — text, number, date, list of values or yes / no, optionally required.
They appear on the asset's Lifecycle panel and in *Details*, are columns of the bulk upload template (with drop-down lists),
and are checked by type on save and upload. Deleting a field removes its values.

## People (build 84)

The **People** tab is a directory of the people IT assets are assigned to: name, e-mail, employee ID, job title, phone,
department, location, manager, status (Active / Left) and notes, with the IT assets, loans, accessories and book value
each person holds.

- **Add person**, **edit**, **remove** (only when the person holds nothing; otherwise mark them *Left*).
- **Bulk upload** from the People template; rows are matched by employee ID, then e-mail, then name.
- Assigning an asset suggests people from the directory (and fills their e-mail); a **new name** typed there is accepted
  and added to the directory. Renaming a person renames their assignments.
- Name, e-mail and employee ID are unique in the directory. Everyone who held an asset before build 83 was added.
- Department and location boxes everywhere offer **＋ Add new …**.

## Bulk upload (build 84)

**Asset Lifecycle › Bulk upload** (IT assets), **People › Bulk upload**, **Contracts › Bulk upload**:

1. **Download the Excel template** — the columns, an example row, drop-down lists (device types, stages, statuses,
   departments, locations, people, acquisition, depreciation, custom list fields) and an Instructions sheet.
2. Fill one row per item (.xlsx, or CSV with the same headings) and **Check file**: every problem is listed by spreadsheet
   row; nothing is saved.
3. **Upload**: all rows in one transaction — all or nothing.

IT asset rows are matched by **asset tag**, then **serial number**:

- **Existing asset:** only the filled cells change. A different stage, status or person is a lifecycle change with the
  normal rules (recorded in its history). Host name, make and model only fill what the inventory does not know.
- **New asset:** added to the register like *Add new assets* (default **In stock**; Planned, On order, In use or In
  maintenance can be given). It moves to In use by itself when an agent or scan finds the same serial number.
- The tag column sets your own tag; empty tags follow the tag settings.
- Options: update existing rows (or skip them); create departments and locations that do not exist yet. New people named
  in *Assigned to* join the directory.

Contract rows are matched by name; the *Asset tags* column adds assets to the contract. Up to 20,000 rows and 25 MB per file.

## Online warranty lookup (build 113)

Zentriq reads the warranty of **Dell, Lenovo and HP** devices from the manufacturer by serial number and fills the
warranty of the asset (provider, type of cover, start and end).

| Manufacturer | API key | Where to get it |
|---|---|---|
| Dell | Client ID and Client Secret (OAuth 2) | Dell TechDirect › APIs › Warranty API |
| Lenovo | Client ID | Lenovo account team / Lenovo Support API program |
| HP | Client ID and Secret (OAuth 2) | HP Developer Portal (developers.hp.com) › HP Warranty API › Get credentials (approved by HP; keys expire after 90 days by default) |

* **Keys:** *Asset Lifecycle › Settings › Online Warranty Lookup* (permission *settings.manage*). Secrets are stored
  encrypted with the installation's credential key and never shown again. *Test* checks a key with a device of that
  manufacturer (or a serial number you enter). The API address can be changed (for example a regional gateway).
* **Which devices:** IT assets whose manufacturer is Dell, Lenovo or HP (Hewlett Packard Enterprise servers are not
  covered) and that have a serial number. HP also uses the product number the Zentriq Agent reads from Windows
  (`SystemSKUNumber`, for example `2Z6A6EA#ABU`).
* **When:** new devices automatically and every 30 days again (*Settings*: 7–365 days; turn off for manual lookups
  only), failed lookups after a day, unknown serial numbers after 30 days. *Look Up Warranty* on *Warranty &
  Contracts* checks every device within a few minutes; on *IT Assets* select devices › *Look Up Warranty*; on the
  device's *Lifecycle* tab *Look Up Warranty* answers at once.
* **What is kept:** the cover that ends last is the warranty end; all covers (base warranty, ProSupport, Premier,
  Care Packs …) are listed on the device's *Lifecycle* tab (*Manufacturer Warranty*). Dell Digital Delivery and other
  non-hardware entitlements are left out.
* **Dates entered by hand or imported are kept** (the manufacturer's answer is shown next to them) unless *Replace
  warranty dates entered by hand or imported* is on.
* **Dashboard:** the *Warranty Expiry* widget (expired, within 30 days, 31–90 days, 3–12 months, more than a year,
  unknown; the next to end) and the highlight strip (devices in use or in stock out of warranty, warranties ending
  within 30 days). The *Warranty ending* integration event (30 days before, and on the day) is unchanged.
* The Zentriq server needs HTTPS access to the vendor's API (directly or through the system proxy).

API: `GET /api/v1/lifecycle/warranty` (keys without secrets, status per manufacturer, settings), `PUT /lifecycle/warranty/settings`,
`PUT /lifecycle/warranty/providers/{dell|lenovo|hp}`, `POST /lifecycle/warranty/providers/{vendor}/test`, `POST /lifecycle/warranty/lookup`
(`assetIds` — up to 50 answered at once — or `all`), `GET /lifecycle/warranty/assets/{id}`, `GET /lifecycle/warranty/expiry`.

## Equipment requests from stock (build 164)

People ask IT for a device or an accessory; IT approves, Zentriq reserves what is in stock and IT hands it over. Each
step is recorded on the asset (or the accessory stock) and the person is told.

**Request catalogue** (*Asset Lifecycle › Requests › Request Catalogue*): what people may ask for.

| Field | |
|---|---|
| Name, category, description | What people see in the tray |
| Taken from | An **IT asset in stock** of a device class (laptop, desktop, mobile, …), optionally only models like a pattern (`Latitude 54*`, `ThinkPad T14`: `*` is any text; without `*` the text may appear anywhere in the model or in manufacturer and model) — or an **IT accessory** (IT Accessories stock) with the most a person may ask for at once (1–50) |
| Approval | *IT approves each request first* (default), or approved at once (IT only hands it over) |
| Offered | Off hides it from the tray; requests already made go on |

**Asking**

* **From the tray** (Windows): *Request Equipment* lists the catalogue with *In stock* or *Not in stock — may take
  longer*; the person says what it is for (and how many, for accessories) and sees their requests, with *Cancel
  Request* while they are open. The menu appears when the tray setting *Request Equipment* is on (Software Deployment ›
  Self-Service › Tray Icon) and the catalogue has items. The request is for the person in *People* whose e-mail starts
  with the Windows account name (`CONTOSO\anna.rao` → `anna.rao@…`), else for the device's custodian, else for the
  Windows user; their location is used first when reserving.
* **By IT** (*New Request*): for a person from *People* (or a new name), with e-mail, location and *needed by*. A request
  entered by IT is approved at once.
* One open request per person and item.

**States**

| State | |
|---|---|
| Waiting for approval | Asked for an item that needs approval. Integration event **Equipment requested** (`lifecycle.request`) for e-mail, Teams, Slack, ServiceNow, Jira… |
| Waiting for stock | Approved, nothing free in stock. Every 5 minutes (and *Reserve Now*) Zentriq reserves stock for these, oldest first (*needed by* first) |
| Ready to hand over | **Reserved**: an IT asset in stock (*New*, *Refurbished* or *Awaiting deployment*, of the class and models; at the person's location first, *Awaiting deployment* first, then the longest in stock) becomes **In stock · Reserved**; for an accessory the quantity is held at a location with enough free stock (stock minus what other requests hold) |
| Handed over | **Hand Over**: the IT asset is assigned to the person (In use · Assigned; another asset in stock can be chosen instead, which releases the reserved one) or the accessory is issued from stock (movement *Issue*, reference REQ-number; serial numbers are taken from stock when not given). Needs *Manage IT Accessories* for accessories |
| Declined | With the reason the person sees |
| Cancelled | By IT or by the person in the tray; what was reserved goes back to stock (the asset to its earlier status) |

**Telling the person:** when the request is ready, waits for stock, is declined or cancelled by IT — a notification in
the tray of the device it was asked from (Windows agent) and an e-mail when the e-mail is known and e-mail is set up.
How the person was told is shown on the request.

**Stock Needed** lists the items requests are waiting for: waiting, free in stock, planned or on order (IT assets) and
**to order**. Adding IT assets to stock (*Add new assets*) or receiving accessories fills them within 5 minutes.

The tiles show requests waiting for approval and for stock, ready to hand over, handed over in 30 days, the average days
from request to hand-over and the share handed over without waiting for stock (90 days); the last two are also key
figures of the [Executive Summary](executive-summary.md).

## Console
**Asset Management › Asset Lifecycle**
- **Requests** (build 164): equipment requests from stock and the request catalogue (see above).
- **Overview:** assets per stage, book value, warranty and contracts ending, refresh due, missing assets, and items needing attention (no tag, not assigned, no warranty, overdue loans), plus recent changes.
- **IT assets:** filters (stage, status, class, department, location, warranty), sort, column chooser.
  - Bulk actions: change stage, give tags, add to contract, look up warranty, print labels.
- **People:** everyone holding IT assets, with their returnable IT accessories.
  - **Handover form** and **Return form (leaving)**: printable, or save as PDF; signatures for the employee and IT.
- **Warranty & Contracts:** manufacturer warranty per vendor with *Look Up Warranty*; contracts (create, edit, delete; assets covered).
- **Refresh planning:** candidates (past refresh age, warranty ended, operating system out of support, for example Windows 10) and a five-year replacement budget forecast.
- **History:** every lifecycle change.
- **Settings:** warranty API keys (Dell, Lenovo, HP); tag prefix, depreciation, useful life, salvage %, refresh age per class; currency; not-seen days; automatic tags.

**Device page › Lifecycle tab** (also `/lifecycle/assets/<id>`):
- stage track
- custody, purchase, book value and warranty
- manufacturer warranty (covers, ship date) with *Look Up Warranty*
- Assign / Check in / Change stage / Dispose / Details
- depreciation schedule and history

**Labels:** QR code (opens the asset in Zentriq), tag, name and serial. Laid out for A4 label sheets of 3 × 8 (70 × 37 mm).

## Reports
- **Data sources:** *IT asset lifecycle* (one row per asset, about 50 columns) and *IT asset lifecycle history*.
- **Built-in reports:**
  - IT asset lifecycle register
  - IT assets by lifecycle stage
  - Warranty ending in 90 days
  - IT asset value and depreciation
  - IT assets by custodian
  - IT asset disposal register
  - IT asset lifecycle history

## API (`/api/v1/lifecycle`, module *lifecycle*)

| Method | Path | |
|---|---|---|
| GET | `/meta`, `/summary` | stages, policies, settings; dashboard figures |
| GET | `/assets?stage&status&class&departmentId&locationId&warranty&person&refresh&untagged&q&sort&page` | list |
| GET / PUT | `/assets/{id}` | detail (history, contracts, schedule) / details (row version) |
| POST | `/assets/{id}/stage`, `/assets/{id}/return`, `/stage` (bulk) | stage changes |
| POST | `/stock` | add Planned / On order / In stock items by serial number |
| POST | `/tags` · GET `/labels?ids=` | asset tags; labels with QR SVG |
| GET / POST / PUT / DELETE | `/people`, `/people/{id}` · GET `/people/suggest?q=` | people directory (list merges what each person holds) |
| GET / POST | `/import/{assets\|people\|contracts}/template` · `/import/{kind}?dryRun=&update=&createMissing=` | Excel template; upload (body = .xlsx / .csv) |
| POST / PUT / DELETE | `/fields`, `/fields/{id}` | custom fields |
| PUT | `/settings` | currency, not-seen days, `tagMode`, `tagFormat`, `tagOrg`, `tagStart`, `tagDiscovered` |
| GET | `/people`, `/people/holdings?person=` | custody |
| GET / POST / PUT / DELETE | `/contracts`, `/contracts/{id}`, POST `/contracts/{id}/assets` | contracts |
| GET | `/refresh`, `/events` | refresh candidates and forecast; history |
| PUT | `/policies/{class}`, `/settings` | *settings.manage* |
| GET / POST / PUT / DELETE | `/request-items`, `/request-items/{id}` | request catalogue (with stock free, on order, open and handed-over requests) |
| GET | `/requests/summary`, `/requests?state=open\|submitted\|waiting_stock\|reserved\|fulfilled\|done\|all&q=&person=` | equipment requests |
| POST | `/requests`, `/requests/{id}/approve\|deny\|cancel\|fulfil`, `/requests/allocate` · GET `/requests/{id}/candidates` | create (IT), decide, hand over; reserve now; IT assets that could be handed over |

**Permissions:** reading needs *assets.view*; changes need *assets.manage*.

## Tests
- **Build 164 (equipment requests):** unit tests (model patterns, account names, catalogue validation, messages),
  PostgreSQL tests (a laptop asked from the tray for the person found by the Windows account, approved and reserved at
  their location, a request entered by IT reserved at once, another waiting for stock and reserved when a cancelled one
  releases its laptop, hand-over assigns it; declining needs a reason; accessories reserved from free stock, issued on
  hand-over and reserved when stock is received) and the Windows acceptance test T110 (tray request, approval,
  reservation, notice on the device, hand-over; an accessory without approval cancelled from the tray).
- **Build 113:** unit tests for the Dell, Lenovo and HP answers (sign-in, excluded entitlements, product number), PostgreSQL test of the lookup (no key, key stored encrypted, warranty filled, hand-entered dates kept and replaced when set, background due list) and the Windows acceptance test T89.
- **Unit tests:** book value (straight-line, declining balance, none), schedule, allowed transitions.
- **PostgreSQL tests:**
  - assign / loan rules, return, retire (reason), disposal requires sanitisation, final stage, event history
  - a stock item is deployed when first seen; not-seen devices become Missing and come back
  - tags by class prefix
- **Windows acceptance test T72:**
  - stock item with tag and depreciation; duplicate serial refused
  - loan without date refused; assign, people and handover, return
  - stale edit refused (409); contract; refresh candidate; QR label
  - retire, then disposal refused without sanitisation and accepted with it
  - history and the disposal register report
