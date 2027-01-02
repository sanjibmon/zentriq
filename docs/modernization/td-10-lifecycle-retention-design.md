# TD-10: retention of custodian names

Technical design, version 2, 2027-01-02. **For review. Nothing is implemented, no data is changed, no migration is written.** Implementation needs a separate approval of this design.
Technical design, not legal advice. Points marked ⚖ need confirmation from outside, see [section 11](#11-open-points).

## 1. What is decided

| Decided on 2027-01-02 | |
| --- | --- |
| Period | The name of a custodian stays **one year after the recorded return** |
| While assigned | The name stays |
| Afterwards | Name replaced by a code or removed. The lifecycle evidence stays |
| Legal hold | Stops it |
| Deleted devices | History stays; the same rule for names |
| New assignment | Each assignment has its own dates. Never calculated from the creation of the device |
| **Not allowed** | Deleting lifecycle events, device history or disposal evidence; any removal of names now |

**Changed from version 1:** history and evidence are not deleted at all, so their periods are no longer part of this design. Names have one year, not a choice of one to three.

## 2. What the program records today, and why it is not enough

| Situation | Recorded today | Consequence |
| --- | --- | --- |
| Back to stock | Event `returned` with the name | **The only recorded return** |
| Given directly from A to B | Event `assigned` with the name of B | The end for A can only be concluded from the next event |
| Retired or disposed while assigned | Event `stage` or `disposed` with the name | No return |
| Deleted while assigned | Only `deleted` in the inventory events | No return, no name in that event |
| Merged while assigned | Entries move to the kept device | Two custody histories in one device |
| Date of the return | Time of the entry. Nobody can enter an earlier date | A return entered late starts the year late |
| The person | Text. *R. Kumar* and *Ravi Kumar* are two people | No safe connection |
| **Field *Owner* of the device** (`assets.owner_name`) | Set at the assignment, **never cleared** | The former person stays visible in reports without limit ([TD-13](technical-debt.md)) |

**Conclusion:** the period cannot be calculated safely from today's events. Zentriq needs a record for each custody.

## 3. The rule

One **custody** = one person, one device, one start, one end. The year belongs to the custody.

> Remove the name on the first run after *end date + 1 year*, if the custody has ended, and no hold covers it.

- Dates are in the reporting time zone. Example: returned on 15 March 2027: the name is still there on 15 March 2028, and goes with the first run on or after 16 March 2028. 29 February ends on 28 February.
- The same person with two devices has two custodies with two dates.
- The same person gets the same device again: a new custody. The old one keeps its own date.

| What ends a custody | End date | Counts as return |
| --- | --- | --- |
| Return to stock | Date entered by the person who books it, at most today and not before the start. Standard: today | Yes |
| Given to another person | Date of the new assignment | **Proposed: yes**, it is a handover |
| Disposed | Disposal date | **Proposed: yes** |
| Retired while assigned | – | **Proposed: no.** The device may still be with the person. It goes on the list *Return not recorded* |
| Deleted while assigned | – | **Proposed: no.** The same list |
| Lost or stolen | – | No, until the case is closed by a person |
| Loan past its date | – | No |
| Person has left the company | – | No. The list shows it first |

**List *Return not recorded*:** an administrator confirms the date of the return, with a reason. Nothing is guessed. Without this list such names would stay for ever, which you excluded; therefore Zentriq reminds after 30 days and every month.

### Example: one laptop

| Date | Event | Custody | Name goes after |
| --- | --- | --- | --- |
| 1 Apr 2024 | Device created | – | Has no influence |
| 10 Apr 2024 | To Anna | 1 starts | – |
| 5 Feb 2027 | Directly to Ben | 1 ends, 2 starts | Anna: 5 Feb 2028 |
| 20 Jun 2027 | Ben returns it | 2 ends | Ben: 20 Jun 2028 |
| 1 Jul 2027 | To Anna again | 3 starts | – |
| 30 Aug 2027 | Retired, still with Anna | 3 open | On the list |
| 15 Sep 2027 | Return confirmed for 2 Sep | 3 ends 2 Sep | Anna: 2 Sep 2028 |
| 1 Oct 2027 | Device deleted | – | No change of any date |

On 5 February 2028 the first entry shows a code, while the third still shows *Anna*.

## 4. Data model

```mermaid
erDiagram
  CUSTODY ||--o| CUSTODY_IDENTITY : "until the period is over"
  CUSTODY ||--o{ LIFECYCLE_EVENT : "belongs to"
  CUSTODY ||--o{ CUSTODY_CHANGE : "every correction"
  RUN ||--o{ CUSTODY : "removed the name of"
  CUSTODY { uuid id  uuid device_id  date started_on  date ended_on  text ended_by  text code  timestamptz name_removed_at }
  CUSTODY_IDENTITY { uuid custody_id  text name  text email }
```

| Table (new) | Content | Protected |
| --- | --- | --- |
| `asset_custodies` | Device ID, device ID before a merge, start, end, how it ended, department and location at that time, code such as `C-7F3A91`, when and by which run the name was removed. **No name** | Only added to; the end is set once; corrections through a function |
| `asset_custody_identities` | Name and e-mail address, one row for each custody | Row goes at the end of the period. **This is the only removal** |
| `asset_custody_changes` | Corrections of a date: old, new, who, why | Only added to |
| `custody_retention_runs` | Every run, with numbers | Only added to |

- **The code is random** and different for each custody. Nobody can calculate the name from it, and nobody can see that two custodies were the same person. Version 1 left this open; separate dates for each assignment make one code for each custody the clean solution.
- **Lifecycle events** get the number of the custody. New events no longer contain the name, and show it through the custody.
- **Limited users** see custodies of their devices only, with the same row level security as the history.
- Device IDs without foreign key, so that the custody outlives the device.

## 5. Where else the name is

A name that is removed in one place and stays in five others is not removed.

| Place | Proposed |
| --- | --- |
| `asset_lifecycle_events.person` of old entries | Migration, section 8 |
| Reason and notes in events (free text) | **Cannot be found reliably.** New: hint at the input field. Old: a list of texts that contain the name of an expired custodian, decided by a person ⚖ |
| `assets.owner_name` | Cleared at the end of a custody |
| `lifecycle_people` (directory) | The person goes one year after the last custody has ended, if marked as left. Phone, title and manager when marked as left |
| `accessory_movements`, `nonit_history`, `equipment_requests` | Same rule, second step. **Your decision names devices only** |
| Audit log: `AssignedTo` in details, names as target | Cannot be changed because of the hash chain ([TD-12](technical-debt.md)). New entries: code instead of name. Old ones go with the audit retention. **Audit retention longer than one year keeps names longer than this rule** |
| Integration events, report files | 90 and 30 days already today |
| Archives, exports, files that people saved | Outside Zentriq. Exports without former names unless permitted |
| Backups | Section 9 |
| Name inside the device name, `LAPTOP-RAVI` | Not covered. Naming rule of your company |

**Not covered by your decision, and not changed by this design:** the administrator who made an entry (`actor`) and the person who wiped a device (`sanitized_by`). Both are evidence. See section 11.

## 6. How names are removed

1. The existing maintenance task runs daily, with the rights of the schema owner. The application has no right to remove an identity.
2. It selects ended custodies whose year is over, without a hold. Holds are locked during the run, as for inventory events.
3. In one transaction: delete the identity, clear the copies of section 5, set `name_removed_at`, write the run and the audit entry. If anything fails, nothing has happened.
4. **Afterwards it checks itself:** every custody of the run has no identity any more, and the number of lifecycle events and their checksum without names are unchanged. Otherwise the whole run is undone and reported.
5. Brake: more than 20 % of all identities, or more than 500, in one run needs a confirmation.

**Switching on:** off after the update. First a preview with numbers and the list of custodies, then approval by one administrator, and by a second one if your company wants that. Before that, no run.

## 7. Legal holds

| | Today | New |
| --- | --- | --- |
| Hold on a device, on all devices, on a period | Inventory events, daily figures, the device | Also names of custodies that touch the period |
| **Hold on one custody or one person** | – | Needed: disputes are about people. A person hold is a list of custodies, found by name and confirmed by hand |
| Exception with an end date | Yes | Also for names |

- A hold never restarts the year. After the release, a name whose year is over goes at the next run, **earliest after 30 days**, so that a mistake can be corrected.
- A hold on a name that is already removed is refused with a clear message.
- The search for a person is audited, because it is a use of personal data.
- The audit log itself still ignores holds ([TD-7](technical-debt.md)).

## 8. Migration

New migrations only. `V0063` and all earlier ones stay unchanged.

| Step | Content | Way back |
| --- | --- | --- |
| 1 | New tables, rights, functions. Nothing reads them | Drop them |
| 2 | New assignments and returns write custodies, old columns as well | Yes |
| 3 | Custodies are built from the old events. Every result is marked *recorded*, *concluded* or *unclear* | Yes |
| 4 | Report: number of custodies, unclear ones, ended more than one year ago, differences. **A person checks the unclear ones** | Yes |
| 5 | Pages, reports and API read custodies | Yes |
| 6 | **Separate approval:** names are removed from old events | **No.** Tested backup first |
| 7 | **Separate approval:** the periods are switched on | From the first run: no |

**Step 3 in detail**

| Old events | Result |
| --- | --- |
| `assigned` A … `returned` | Custody of A, *recorded* |
| `assigned` A … `assigned` B | Custody of A ends with the event of B, *concluded* |
| `assigned` A … retired | Open, on the list |
| Name only in `asset_lifecycle`, no event | Start from `assigned_at`, *unclear* if empty |
| `returned` without `assigned` | Start unknown, end recorded |
| Merged devices | By the original device (`origin_asset_id`), never mixed |
| Deleted before `V0063` | History is gone. Nothing to build |

**Step 6 is the critical one.** The history cannot be changed by anybody since `V0063`. The step needs one protected function that may do exactly one thing: replace `person` by the custody number, where the custody exists with the same name. Before
and after, a checksum over all other columns of every event is compared. **If you do not want any change of old entries**, the alternative is a protected view that hides expired names while they remain in the table. That is not removal ⚖.

**For large inventories:** time, locks and space have to be measured with 40,000 devices before approval. Steps 3 and 6 run in portions.

## 9. Backup and restore

| Question | Design |
| --- | --- |
| Are removed names still in backups? | **Yes,** until the backup expires. Standard today: 14 on the server, 30 at each destination. Shown in the preview |
| After a restore | Names would be back. The services start only after the run has been repeated |
| How does it know what was removed? | The dates are in the restored data, so the same rule finds them again. **Exception:** corrections and releases of holds made after the backup. They are also written to a small signed file outside the database, without names |
| Restore on another server | The file belongs to the backup destination. If it is missing, Zentriq says so, and applies the rule only |
| Backups kept for years | Longer than one year contradicts the rule. Warning in the settings ⚖ |
| A backup for a legal hold | Marked and kept apart |
| Condition | [TD-1](technical-debt.md) must be solved first: today a backup from before the update cannot be restored over the new database |

## 10. Audit

| Event | Content. **Never a name** |
| --- | --- |
| `custody.return_confirmed`, `custody.date_corrected` | Custody code, old and new date, reason, administrator |
| `custody.names_removed` | Run, rule, limit, number, number kept by holds, checksum before and after |
| `custody.run_failed`, `custody.run_stopped` | Reason |
| `custody.policy_changed` | Old and new, administrator; second person |
| `custody.hold`, `custody.release` | Code or device, reference |
| `custody.identity_viewed`, `custody.identity_searched` | Who, which custody, reason |

Each name has a complete proof without the name: when the custody ended, by which rule, and in which run it was removed.

### Tests before approval of the implementation

Dates: one day before and after the year, 29 February, time zone change. All rows of section 3. Two custodies of one device with different dates. Holds: before, during and after a run. Crash in the middle. Two runs at once. Restore of an old
backup. Limited users. Every place of section 5 searched for the name after a run. Event count and checksum unchanged. PostgreSQL 14 to 18. 40,000 devices.

## 11. Open points

**For your review**

| No. | Question | Proposal |
| --- | --- | --- |
| D1 | Does a direct handover to another person count as return? | Yes |
| D2 | Retired or deleted while assigned: wait for a confirmed return? | Yes, with the list and reminders |
| D3 | After the year: code, or nothing at all? | Code for each custody |
| D4 | Change old entries once (step 6), or only hide? | Change, after a separate approval |
| D5 | Accessories, non-IT assets and requests: the same rule? | Yes, as a second step |
| D6 | Names of administrators and of the person who wiped a device | Not in this step; wait for L5 |

**Legal and contractual, unresolved ⚖**

| No. | Question | Who |
| --- | --- | --- |
| L1 | Do lifecycle records count as books or vouchers, or only the invoices? | Tax, company law |
| L2 | Is one year enough for claims about devices that were not returned? General periods for claims can be longer; then a hold is needed in time | Legal |
| L3 | Does the minimum of one year in rule 8(3) of the DPDP Rules apply, and from which day does it count? | Data protection |
| L4 | Is a code with device and dates still personal data in small teams? | Data protection |
| L5 | How long must proof of data erasure name the person who did it? | Information security, customers |
| L6 | Do customer contracts, insurance, ISO 27001 or public funding ask for longer periods? | Contracts, finance |
| L7 | E-waste: which records must your company keep? | Environment |
| L8 | Employees or customers in other countries? | Legal |
| L9 | How long may backups with names be kept? | Data protection |
| L10 | Must employees be informed? | HR |

Sources so far: [assessment, section 2](phase3.1-milestone1-assessment.md). On 2 January 2027 the relevant part of the DPDP Rules was expected from 13 May 2027, and a proposal to apply it earlier had not been notified, according to
[one source of October](https://www.netscale.in/insights/dpdp-rules-it-build-before-may-2027/) and [one of December 2026](https://techsum.digital/insights/dpdp-rules-timeline-what-applies-when). For e-waste,
[Legal 500](https://www.legal500.com/intelligence/india/environment/the-e-waste-management-rules-2022) describes the record duty of large users as dropped in the 2022 rules.
