# TD-11: history of deleted devices

Design proposal, version 1, 2027-01-02. **For review. Not implemented.** Implementation waits for the merge decision of Phase 3.1 and a separate approval.

## 1. Purpose

A read-only page that answers: *Which device was this, what happened to it, who had it, and why is it gone?* It never restores, changes or deletes anything.

## 2. The main finding: what is left after a deletion

| Information | After a deletion today | Until |
| --- | --- | --- |
| Lifecycle history: dates, stages, assignments, reasons | **Yes**, since `V0063` | No limit |
| Internal ID of the device | Yes | No limit |
| Time of deletion, department, location, category, system | Yes, inventory events | **400 days** |
| Device name | Only in the audit log, at most 50 names for one deletion | Audit retention, default 1 year |
| **Serial number, asset tag, maker, model** | **No** | – |
| Purchase, invoice, warranty | No | – |
| Who deleted it | Audit log | Audit retention |
| Anything about devices deleted before `V0063` | Only inventory events since `V0062`, and the audit log | |

**Consequence:** a page on today's data could not search by serial number, name or tag, and after 400 days could not even say from which department the device was. Limited users could then not be given their part safely.

**Therefore the design has two parts:** a small **deletion record**, written from now on, and the page. Devices deleted before stay incomplete, and the page says so. Nothing is invented.

## 3. Deletion record (new table)

Written by the database itself in the same transaction as the deletion, so no way of deleting can avoid it.

| Group | Content |
| --- | --- |
| Device | Internal ID, name, serial number, asset tag, maker, model, category, system |
| Place | Department and location, ID and name at that time |
| Life | First seen, last seen, purchase date, in service since, retired on, stage at the deletion |
| Deletion | Time, who (user ID), reason, together with how many others, program part |
| Relation | Merged into or replaced by; IDs of merged records that went with it |
| Open custody | Code of the custody, **not the name** ([TD-10](td-10-lifecycle-retention-design.md)) |

- Only added to, like the history. Not for the application to change or delete.
- **No network addresses, no software, no user names.**
- Serial number and device name can lead to a person ⚖. How long the record is kept is open; it must not be longer than needed for the evidence.
- The keyed fingerprints of [TD-9](technical-debt.md) could use the same table. They are a separate decision.
- **New:** the reason becomes mandatory when a device is deleted. Today there is none.

## 4. The page

*Asset Lifecycle › Deleted devices.*

| Part | Content |
| --- | --- |
| Search | Name, serial number, asset tag, internal ID, certificate number |
| Filter | Deleted from and to, department, location, category, last stage, kind (deleted, merged and deleted), disposal evidence yes or no, legal hold, incomplete |
| List | Device, serial number, tag, last stage, deleted on, deleted by, department. 50 on a page |
| **Detail: device** | Deletion record, marked *Deleted on …, read only* |
| **Detail: history** | All lifecycle entries in order, with the original device of merged ones |
| **Detail: why it is gone** | Retirement, merge, replacement and deletion, with a link to the kept device |
| **Detail: custody** | Code, from, to, how it ended. Name only as in section 5 |
| **Detail: disposal** | Date, method, company, certificate, data removal; earlier versions |
| Export | CSV and PDF of one device, CSV of the list, at most 5,000 rows |

**About disposal evidence:** a disposed device cannot be deleted since `V0063`. Evidence appears here when a device was disposed, brought back and deleted later. Devices that are disposed and still exist have their own page; the search shows
them with a link, so that nobody has to know which case it is.

**Incomplete records** show a sign and the reason: *deleted before this version: serial number and name are not known*.

There is **no button** to restore, change, merge or delete. The pages are built without these functions, and the API has no address for them.

## 5. Permissions and personal data

| Permission | May see |
| --- | --- |
| *View asset lifecycle* alone | No access to this page |
| **New: *View deleted devices*** (`lifecycle.deleted.view`) | List, history, disposal. Custody by code only |
| **New: *View former custodians*** (`lifecycle.custodians.view`, from TD-10) | Also names, while they exist, each time with a reason |
| **New: *Export deleted devices*** (`lifecycle.deleted.export`) | Export. Names only with the permission above |

- Only *Administrator* gets the new permissions. Other roles receive them by hand. Existing permissions keep their meaning and their identifiers.
- **Limited users:** only devices whose department or location **at the deletion** is in their area. Enforced in the database, not only on the page. Incomplete records without this information: never visible to them.
- **Names:** one year after the recorded return, by the rule of TD-10. After that there is no name to show, for nobody. The deletion of the device changes no date.
- **Free text** of old entries can contain names. Until the decision in TD-10, section 5, reasons are shown only with *View former custodians*.

## 6. Access log

| Action | Audit entry |
| --- | --- |
| Search | `deleted_assets.search`: filters and number of results. Search words are kept, because they show who looked for what ⚖ |
| Open a device | `deleted_assets.view`: device ID |
| Show a name | `custody.identity_viewed`: custody code, reason |
| Export | `deleted_assets.export`: filters, number of rows, with or without names, checksum of the file |
| Refused | The same with the result *Denied* |

- **The entry is written before the data is sent.** If it cannot be written, there is no data.
- Opening the same device again within 10 minutes by the same user gives one entry. Names and exports always give one.
- The log entries contain no names of custodians.

## 7. API

Base `/api/v1/deleted-assets`. Only `GET`, except the two marked ones, which change nothing but the audit log.

| Request | Purpose |
| --- | --- |
| `GET ?q=&from=&to=&department=&location=&category=&stage=&page=` | List |
| `GET /{deviceId}` | Device, why it is gone, disposal |
| `GET /{deviceId}/history` | Lifecycle entries |
| `GET /{deviceId}/custody` | Custodies by code |
| `POST /{deviceId}/custody/{code}/reveal` `{"reason": "..."}` | The name, with audit entry |
| `POST /export` | File, with audit entry |

Unknown and not permitted devices give the same answer, 404, so that nobody can test whether a device existed.

**Read only is enforced three times:** no changing address in the API, a database role that may only read these tables, and the guards of the history.

## 8. Dependencies and order

| Step | Content | Needs |
| --- | --- | --- |
| 1 | **Deletion record** and mandatory reason | Approval. **Every deletion before this step loses name and serial number for good** |
| 2 | Page and API, custody by code, reasons hidden | Step 1 |
| 3 | Names with reason | TD-10 implemented |
| 4 | Export | Step 2 |

Backup: the new table is part of the normal backup. Hub and spoke: records need an ID of the installation later; device IDs are unique already.

## 9. Tests

All ways of deleting write one record: single, several, merged, duplicates clean-up, import. Two deletions at once. A refused deletion (hold, disposed) writes none. Limited users: own area, other area, department deleted meanwhile. 404 in both
cases. All addresses without permission. Names before and after their period. Audit entry missing: no data. Export with and without names. Every changing request refused. 100,000 deleted devices: list below 1 s. Keyboard and screen reader, as
for all pages.

## 10. Your decisions

| No. | Question | Proposal |
| --- | --- | --- |
| E1 | Deletion record as described? | Yes. Without it the page is of little use |
| E2 | Step 1 first, soon after the merge? | Yes, because lost data cannot be recovered |
| E3 | Reason mandatory for every deletion? | Yes |
| E4 | How long is the deletion record kept? ⚖ | Open. Until the decision: not deleted |
| E5 | Keep search words in the audit log? ⚖ | Yes |

**Until then:** please retire devices instead of deleting them. Everything about them then stays and can be found today.
