# TD-11: history of deleted devices

Design, version 2, 2027-01-02. **Not implemented.** Decided: first enhancement after the merge of Phase 3.1, **evidence first, page afterwards**. Until then: [temporary restriction](#3-temporary-restriction).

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

**Therefore the evidence comes first:** a deletion record written by the database, then the page. Devices deleted before stay incomplete, and the page says so. Nothing is invented.

**Where devices are deleted today:** one place in the program (`DuplicateAssets.DeleteAsync`), used by *Delete* for one or several devices. Merging does not delete. But 92 tables are emptied together with a device, so the evidence must be
saved by the database **before** the deletion, and not by the program.

## 3. Temporary restriction

**From the installation of Phase 3.1 until TD-11 is ready: one legal hold on all devices.** It exists already, needs no change of the program, and is enforced in the database.

*Audit Logs › Retention & export › Legal holds and exceptions › Add hold*

| Field | Value |
| --- | --- |
| Kind | Legal hold, until it is released |
| Reason | Temporary restriction: no deletion of devices until TD-11 |
| Case or document number | TD-11 |
| Device ID, dates | **Empty** = all devices |

| Tried on a complete database on 2027-01-02 | Result |
| --- | --- |
| Delete one device, as the application | Refused |
| Delete one device, as the owner of the database | Refused |
| Delete all devices | Refused; all still there |
| Retire a device | Works |
| Merge duplicates | Works |

- The console answers *Nothing was deleted* and proposes to retire instead. The attempt is in the audit log.
- **Side effects:** while the hold is active, inventory events and daily snapshots are also not deleted by their retention. For some months this is only a little space.
- **Limits:** whoever has *System settings* can release it; this is audited. It does not protect against somebody who changes the database with the guards switched off. Table spaces, backups and old deletions are not affected.
- **Release it** when the deletion record is installed, with the reason *TD-11 installed*. Real legal holds are separate entries and stay.

**Today, on the version in use (before Phase 3.1), this hold does not exist.** There, only a working rule helps:

1. Nobody deletes devices. Use **Retire**.
2. Look at *Users, Roles & Groups* who has *Change* for the IT asset inventory, because this permission includes deleting, and reduce it to the people who need it.
3. If a device really must go: first export it, with its lifecycle history, as a report, and write down who, when and why.

Technical enforcement on the version in use would need a change of that version. We do not propose it now.

## 4. Deletion record

### Rules

| Rule | How |
| --- | --- |
| No deletion without record | A trigger **before** the deletion, in the same transaction. If the record cannot be written, the device stays |
| For every way | In the database, so also for programs and direct access |
| Cannot be changed | The same guard as for the lifecycle history: no change, no deletion, no emptying of the table, also for the owner |
| Reason required | At least 5 characters, by the dialog and the API. Without reason the database refuses |
| Who | User ID from the signed-in user; never only a name |
| Several devices | One record for each, with a common number |
| Merged records that go with it | One record for each, linked to the kept device |
| Unresolved custody | Deletion refused ([TD-10](td-10-lifecycle-retention-design.md)) |
| Disposed device, legal hold | Refused, as since Phase 3.1 |

### Content

| Group | Content |
| --- | --- |
| **Identity** | Internal ID, name, serial number, asset tag, maker, model, category, system, hardware ID as fingerprint only |
| **Place** | Department and location, ID and name at that time |
| **Life** | First seen, last seen, purchase date, in service since, retired on, stage and status at the deletion |
| **Purchase and contract** | Order and invoice number, supplier, warranty end. No amounts |
| **Deletion** | Time, reason, user ID, common number, program part |
| **Relation** | Merged into, replaced by, records that went with it |
| **Custody** | Codes of all custodies with start, end and state. **No names** |
| **Checksum** | Number of lifecycle entries and a checksum over them at this moment. So it can be proved later that the history is complete |

- The lifecycle history and the custodies are not copied. They stay in their own protected tables, and the record points to them.
- **Not stored:** network addresses, software, user names of the device, free notes.
- Serial number and device name can lead to a person. How long the record stays is open ⚖ (E4). Until the decision: not deleted.
- The keyed fingerprints of [TD-9](technical-debt.md) could use the same record. Separate decision.

### Table

`asset_deletion_records`: number, `device_id` (only once), `batch_id`, `deleted_at`, `deleted_by`, `reason`, the columns above, `history_count`, `history_checksum`. No foreign key to the device. Row level security by department and location at
the deletion. The application may read, never write.

### Migration and compatibility

| Point | |
| --- | --- |
| New migration only | `V0063` and earlier stay unchanged |
| Devices deleted since `V0062` | A record is made from the inventory events that still exist, marked *incomplete*. Name and serial number stay empty |
| API | `DELETE /assets/{id}` and `POST /assets/delete` need a reason. **Programs that delete without reason get an error** |
| Old agents | Not affected |
| Speed | One more row for each deleted device. To be measured with 5,000 devices at once |
| Way back | Table and trigger can be removed; the records are exported before |

### Tests before the page is built

Every way of deleting writes a record. Record fails: device stays. Crash in the middle: both or nothing. 5,000 devices at once. Two people delete the same device. Record cannot be changed by application, limited user or owner. Checksum still right
after a year of use and after a restore. Deletion without reason, with open custody, with hold, disposed: refused, no record.

## 5. The page

*Asset Lifecycle › Deleted devices.*

| Part | Content |
| --- | --- |
| Search | Name, serial number, asset tag, internal ID, certificate number |
| Filter | Deleted from and to, department, location, category, last stage, kind (deleted, merged and deleted), disposal evidence yes or no, legal hold, incomplete |
| List | Device, serial number, tag, last stage, deleted on, deleted by, department. 50 on a page |
| **Detail: device** | Deletion record, marked *Deleted on …, read only* |
| **Detail: history** | All lifecycle entries in order, with the original device of merged ones |
| **Detail: why it is gone** | Retirement, merge, replacement and deletion, with a link to the kept device |
| **Detail: custody** | Code, from, to, how it ended. Name only as in section 6 |
| **Detail: disposal** | Date, method, company, certificate, data removal; earlier versions |
| Export | CSV and PDF of one device, CSV of the list, at most 5,000 rows |

**About disposal evidence:** a disposed device cannot be deleted since `V0063`. Evidence appears here when a device was disposed, brought back and deleted later. Devices that are disposed and still exist have their own page; the search shows
them with a link, so that nobody has to know which case it is.

**Incomplete records** show a sign and the reason: *deleted before this version: serial number and name are not known*.

There is **no button** to restore, change, merge or delete. The pages are built without these functions, and the API has no address for them.

## 6. Permissions and personal data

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

## 7. Access log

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

## 8. API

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

## 9. Dependencies and order

| Step | Content | Needs |
| --- | --- | --- |
| 0 | **Temporary restriction**, section 3 | Installation of Phase 3.1 |
| 1 | **Deletion record** and mandatory reason | Merge of Phase 3.1, separate approval |
| 2 | Page and API, custody by code, reasons hidden | Step 1 |
| 3 | Names with reason | TD-10 implemented |
| 4 | Export | Step 2 |

Backup: the new table is part of the normal backup. Hub and spoke: records need an ID of the installation later; device IDs are unique already.

## 10. Tests of the page

All ways of deleting write one record: single, several, merged, duplicates clean-up, import. Two deletions at once. A refused deletion (hold, disposed) writes none. Limited users: own area, other area, department deleted meanwhile. 404 in both
cases. All addresses without permission. Names before and after their period. Audit entry missing: no data. Export with and without names. Every changing request refused. 100,000 deleted devices: list below 1 s. Keyboard and screen reader, as
for all pages.

## 11. Your decisions

| No. | Question | Proposal |
| --- | --- | --- |
| E1 | Deletion record first, before the page | **Decided: yes** |
| E2 | First enhancement after the merge | **Decided: yes** |
| E3 | Reason mandatory for every deletion | **Decided: yes** |
| E4 | How long is the deletion record kept? ⚖ | Open. Until the decision: not deleted |
| E5 | Keep search words in the audit log? ⚖ | Yes |
| E6 | Temporary restriction by a legal hold on all devices, right after the installation of Phase 3.1? | Yes |
