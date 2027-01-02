# TD-10: retention of the lifecycle history and of personal data

Design proposal, version 1, 2027-01-02. **For decision. Nothing is implemented, no data is changed, and no migration is written.**
This is a technical design, not legal advice. Periods marked ⚖ need confirmation from outside, see [section 12](#12-unresolved-legal-and-contractual-questions).

Your guidance: names must not stay for ever; history and disposal evidence are not deleted now; three years is the provisional assumption for the history; personal data gets its own policy.

## 1. Summary

| | Proposal |
| --- | --- |
| Basic idea | Two things with two clocks: **the fact** (device, date, change) and **the person** (name, e-mail address) |
| How | New table for persons. The history points to it with a random number. Deleting the person's row makes the history anonymous without touching it |
| History | 3 years after the device has left (provisional) |
| Names | 1 year after the return of the device, adjustable from 1 to 3 years |
| Disposal evidence | Longer than the history: 9 years ⚖ |
| Holds | On a device, a person or a period. They stop both clocks |
| After an update | Everything **off** until an administrator has seen a preview and switched it on |

**Four findings that shape the design:**

1. **The audit log also contains custodian names,** for example in `lifecycle.reactivate` and `lifecycle.person_create`. It is protected by a hash chain over the full content, so a name in it cannot be replaced. It can only go with the
   whole entry, by the audit log's own retention (default 1 year). With *for ever* there, names stay whatever this design does.
2. **The history of deleted devices is not visible.** Since `V0063` it is kept, but every page, report and API reads it through the device, which is gone. Today only somebody with database access can use this evidence.
3. **Free text can contain names** (reason, notes). Software cannot find them reliably.
4. **The history cannot be changed by anybody** (`V0063`). Any retention needs a new, narrow and audited exception to this rule.

## 2. Where the data is today

| Place | Personal data | Kind |
| --- | --- | --- |
| `asset_lifecycle_events` | `person`, `actor` (e-mail address), `reason`, `detail` (`sanitizedBy` of earlier disposals) | History, protected |
| `asset_lifecycle` | Custodian, e-mail address, `sanitized_by`, `updated_by`, notes, own fields | Present state |
| `lifecycle_people` | Name, e-mail address, employee number, title, phone, manager, notes | Directory |
| `accessory_movements`, `nonit_history`, `equipment_requests` | Person, recorded by, notes | History, not protected |
| `assets.owner_name`, `asset_identity_reviews.decided_by_name` | Name | Present state |
| `audit_events` | User, and custodians in the details | Hash chain |
| Copies | Integration events and deliveries (90 days), report files (30 days), audit archives, exports, backups | Copies |

## 3. A: Separating evidence from personal data

```mermaid
flowchart LR
  E[Lifecycle history<br/>device, date, change,<br/>certificate] -- random number --> P[Person record<br/>name, e-mail address]
  E --> X[Free text<br/>of its own]
  P -. deleted after its period .-> G[History stays,<br/>shows: Former custodian 7F3A]
  X -. deleted after its period .-> G
```

| Part | Content | Life |
| --- | --- | --- |
| Fact | Device, date, from, to, kind, certificate, company, method, **random number of the person** | Long |
| Person record (new) | Number, name, e-mail address, role (custodian, recorded by, wiped by), first and last use | Short |
| Free text (new) | Reason and notes of an entry | As the person |

Three ways were compared:

| Way | For | Against |
| --- | --- | --- |
| 1. Replace names inside the history | Small change | Opens the protected history for changes for ever. Every replacement changes evidence |
| **2. Person records of their own (recommended)** | The history itself stays untouched. Deleting one row is enough and easy to prove | New table, all readers must be adapted |
| 3. Encrypt each name, later destroy the key | Would also cover copies | The keys are in the same database and backup, so old backups could still be read. Keys outside mean new infrastructure and a risk for all evidence |

**Free text:** new entries get a hint *do not enter names*. The text goes with the person record. Exception: disposals, where the reason is part of the evidence.

## 4. B: Retention of lifecycle events

The clock starts when the device has **left**: disposed or deleted, otherwise retired. While a device is in use, its history stays. Without this rule a laptop used for five years would lose its first assignment.

| Entries | Proposed | Adjustable |
| --- | --- | --- |
| Assigned, returned, stage changes, retired, reactivated, contract | 3 years after the device has left | 1 to 10 years |
| Automatic entries, *seen again* | 3 years after the entry, earliest when the device has left | 1 to 10 years |
| Disposal and everything in section 7 | See section 7 | |
| A device brought back | The clock stops and starts again when it leaves again | |
| A merged record | The clock of the device it was merged into | |

Deletion is by whole device file, not by single entries, so that no half history remains.

**Three years is also the general limitation period for many civil claims ⚖.** A claim can be filed on the last day and arrive later. Recommended for discussion: 3 years plus 3 months.

## 5. C: Retention of names

| Data | Proposed | Reason |
| --- | --- | --- |
| Present custodian | While assigned | Needed every day |
| Former custodian in the history | **1 year after the return**, adjustable 1 to 3 years | Long enough for a handover, an audit and most questions |
| *Recorded by* (administrator) | 1 year after the entry, as the audit log | The audit log is the proof of who did something |
| Who wiped the device | With the disposal evidence | Part of the proof, section 7 |
| Person who left the company | Phone, title, manager: 90 days. Name: with the last former custody | Never while the person holds a device |
| Accessories and non-IT assets | The same rule as devices | Same purpose |
| Requests | 1 year after completion | |

**This differs from the earlier assessment,** which proposed three years for names, to match claims about devices that were not returned. Both are possible:

| | 1 year (proposed) | 3 years |
| --- | --- | --- |
| For | Least personal data; easier to justify | Name is available for a late claim |
| Against | For a later dispute a hold must be set in time | Three years of names of all former custodians for a few cases |

A device that was **not returned** is the real case for a claim. Recommended in both variants: the name stays as long as the device is *missing* or the return is open.

**Not less than one year:** the new data protection rules in India contain a minimum of one year for personal data and logs of its processing, in our reading from 13 May 2027 ⚖.

## 6. D: Pseudonymous, then anonymous

| Stage | What is shown | Who can find the name |
| --- | --- | --- |
| Normal | Name | Everybody with *View asset lifecycle* |
| After 90 days from the return | *Former custodian 7F3A* | Only with the new permission, section 11 |
| After the period | *Former custodian 7F3A* | Nobody. The person record is deleted |

- **Random numbers, not calculated ones.** The earlier assessment proposed a number calculated from the name with a secret key. This is weaker: whoever has the key and a list of employees can calculate the names again. Corrected here.
- **The same number for the same person** within one installation, so that one can see that two devices had the same custodian. When the person record is deleted, this link could still point to somebody who is known from elsewhere, for
  example the only person of a department. Stricter option: a new number for every custody. To be decided.
- **Is it then anonymous in the legal sense?** Device name, department and date can still lead to a person in small teams ⚖. We therefore call it *names removed*, not *anonymised*. Device names with a user name in them, such as `LAPTOP-RAVI`,
  need a naming rule, not software.

## 7. E: Disposal certificates and evidence

| Part | Proposed |
| --- | --- |
| Certificate number, company, date, method, device, serial number, value | 9 years after the disposal ⚖ (8 financial years and the running one) |
| Who wiped the device | The same period. Option: only *Administrator, verified*, with the name for 3 years ⚖ |
| Earlier versions of the details (`previousDisposal`) | With the evidence |
| Former custodians of this device | By the shorter clock of names. **The evidence does not extend them** |
| Certificate **files** | Zentriq stores only the reference today. The file is where you keep it, with your retention |

Until approval: `V0063` stays as it is. Disposed devices cannot be deleted, and no evidence expires.

## 8. F: Legal holds and exceptions

| | Today | Proposed |
| --- | --- | --- |
| Hold on a device or a period | Inventory events, daily figures, the device itself | Also history, person records and free text |
| **Hold on a person** | Does not exist | All records of this person: custody, accessories, requests, directory |
| Exception with an end date | Inventory events | The same for history and names |
| Audit log | Not covered ([TD-7](technical-debt.md)) | Needs TD-7. Without it a hold is incomplete |

- A hold stops deletion **and** the removal of names. It wins over every period.
- When it is released, waiting data goes at the next run, earliest after **30 days**, so that a wrong release can be corrected.
- A hold cannot bring back what is already deleted. The dialog must say this.
- The reason of a hold can contain names. It is kept 3 years after the release ⚖.

## 9. G: Proof of every run

| Proof | Content |
| --- | --- |
| Preview | Number of devices, entries, names and holds, before the first run and at any time. No change |
| Two people (option) | One prepares, another one approves the first run |
| Audit entry of each run | Time, rule and version, limit, numbers, what holds kept. **Never the names** |
| Deletion list | Random numbers and dates of deleted person records, without names. Needed after a restore, section 10 |
| Protection | Only the maintenance task of the owner can run it, through one function. The application cannot. The guard of `V0063` allows exactly this function |
| Stop | If more than 20 % of all entries would go in one run, it stops and asks |

## 10. H: Backup and restore

| Question | Answer |
| --- | --- |
| Do backups still contain the names? | **Yes,** until they expire (default: 14 on the server, 30 at each destination). Single names cannot be removed from an encrypted backup |
| After a restore | The names would be back. The retention must run **before** users can sign in, and use the deletion list |
| Where is the deletion list? | A list only in the database would be restored to its old state as well. It must also be written outside the database, to the data folder and the backup destination |
| Long-term backups | One yearly backup kept for 10 years defeats every period. Recommended limit for backups with personal data: 12 months ⚖ |
| A backup made for a hold | Mark it and keep it apart, until the hold is released |
| Dependency | [TD-1](technical-debt.md): restoring backups of older versions must work first |

Audit archives, exported reports and files sent to people are outside Zentriq's control. The guide must say so.

## 11. I and J: Existing data, API and console

### Existing data

| Step | What happens | Can be undone |
| --- | --- | --- |
| 1 | New tables. New entries use them | Yes |
| 2 | Report: how many names, which clocks have already run out. Nothing is changed | Yes |
| 3 | Person records are made from the existing names. The old columns stay and still count | Yes |
| 4 | Comparison of every entry, old and new | Yes |
| 5 | **Decision of its own:** empty the old columns | **No.** Backup first |
| 6 | Switch on the periods | From the first run on: no |

- Names in the history are plain text. *R. Kumar* and *Ravi Kumar* cannot be joined safely. Proposal: join only with an equal e-mail address, otherwise separate records.
- Step 5 changes rows of the protected history once. Before it, a checksum of all facts without names is calculated, and compared afterwards.
- New migrations only. `V0063` and all others stay unchanged.
- Time and locks for large inventories have to be measured.

### API and console

| Part | Change |
| --- | --- |
| New permission *View former custodians* | Names after 90 days. Not in any existing role except Administrator |
| Every look at such a name | Reason required, entry in the audit log |
| Device page | *Former custodian 7F3A*, with *Show name* for those who may |
| **New page: history of deleted and disposed devices** | Closes finding 2. Search by serial number, tag, certificate. Limited users: only devices of their departments and locations, from the department noted at that time |
| Reports and exports | Without former names, unless the permission is there. Scheduled reports: never |
| Integration messages | *Last custodian* only for the present one |
| API | `person` can become null, and a new `personRef` appears. **Programs that use the API must be able to handle null** |
| Settings | Periods, preview, next run, last result. Permission *System settings* |
| Request of a person | Export of everything about one person; correction; early removal unless a hold or a period prevents it ⚖ |

## 12. Unresolved legal and contractual questions

None of these is decided. Please have your legal, tax and data protection advisers confirm them.

| No. | Question | Who |
| --- | --- | --- |
| L1 | Do lifecycle records count as books or vouchers of the company (8 financial years), or only the invoices in the accounting system? | Tax, company law |
| L2 | Do three years for claims fit your employment contracts, and when does the period start? | Legal |
| L3 | Does the minimum of one year in rule 8(3) of the DPDP Rules apply to custody records at all? | Data protection |
| L4 | Is *names removed* (section 6) enough as erasure under the DPDP Act? | Data protection |
| L5 | How long must proof of data erasure be kept, and with the name of the person who did it? | Information security, customers |
| L6 | Do customer contracts, insurance, ISO 27001 or public funding ask for longer periods? | Contracts, finance |
| L7 | E-waste: which records must your company keep as a user of devices? | Environment, legal |
| L8 | Do other countries apply, for example for employees or customers in the EU? | Legal |
| L9 | How long may backups with names be kept? | Data protection |
| L10 | Is a works agreement or information of the employees needed? | HR |

What we found on 2 January 2027, as a starting point for your advisers:

- DPDP Rules: the relevant part is expected to apply from 13 May 2027. A proposal of January 2026 to apply the retention rule earlier had not been notified, according to [one source of October](https://www.netscale.in/insights/dpdp-rules-it-build-before-may-2027/)
  and [one of December 2026](https://techsum.digital/insights/dpdp-rules-timeline-what-applies-when). One year is a **minimum**; after it the data has to be erased unless another law requires more.
- E-waste: [Legal 500](https://www.legal500.com/intelligence/india/environment/the-e-waste-management-rules-2022) describes the record duty of large users as dropped in the 2022 rules. The earlier assessment was less precise here. Keeping the
  company and the certificate remains a good proof, but perhaps not a duty.
- Company and tax law: sources in the [assessment, section 2](phase3.1-milestone1-assessment.md).

## 13. Order and effort

| Package | Content | Needs |
| --- | --- | --- |
| 1 | Page and API for the history of deleted and disposed devices | Your approval only. No retention |
| 2 | Person records for new entries; 90-day display; permission | Approval of sections 3, 6, 11 |
| 3 | Holds on persons, and TD-7 | |
| 4 | Migration of old names, steps 2 to 4 | Tested backup, TD-1 |
| 5 | Preview, then periods | Answers to L1 to L6 |

Package 1 is useful at once and deletes nothing.

## 14. Your decisions

1. Separate person records (way 2)?
2. Names: 1 year after the return, or 3?
3. History: 3 years after the device has left?
4. Disposal evidence: 9 years, with or without the name of who wiped the device?
5. Same number for the same person, or a new one for every custody?
6. Package 1 before the rest?
