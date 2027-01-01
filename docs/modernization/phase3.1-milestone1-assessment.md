# Phase 3.1, milestone 1: assessment before approval

Version 1, 2027-01-02. Branch `feature/phase-3.1-daily-asset-snapshot`, code at commit `0e3f11f`. **Nothing in the product was changed for this assessment.** All tests ran in throwaway databases with invented
devices. The legal parts are a technical assessment, not legal advice.

## 1. The 24-hour wait

### What it is

The wait decides **when a retired or disposed device goes back to *In use* by itself**. It is part of *reactivation*.

| Is it part of … | Answer |
| --- | --- |
| Identity reconciliation | No. Recognising the device happens at once, without a wait |
| Deleted device rediscovery | No. A deleted device has no record that could wait (section 3) |
| Creating a new record | No. The wait never creates or prevents a record |

- **Setting:** *Asset Lifecycle › Settings*, 0 to 8,760 hours, default 24, for all devices together.
- **Start:** the moment of the retirement, **not** the last contact.
- **Trigger:** an inventory of the agent or a scan. The short check-in of the agent changes nothing.
- **Recognised by:** agent ID, hardware UUID, serial number, network adapter. Never by name or IP address alone.

**Why 24 hours:** a device is usually still switched on when somebody retires it. Without a wait, its next inventory would undo the retirement. The value is a chosen default, not a measured one.

### Example

`PC-042` is retired on Monday at 10:00.

| Event | Record | Result |
| --- | --- | --- |
| Monday 14:00, inventory | Same record | Stays retired. Its inventory is updated, one note *seen again*, one alert (high) |
| Tuesday 09:00, inventory | Same record | Stays retired. No second note or alert |
| Tuesday 11:00, inventory (25 h) | Same record | *In use* again, event *reactivated*. First discovery and history stay. The licence must have room |

### Tested cases

Real identity and inventory code, 1, 23 and 25 hours after the retirement:

| The device comes back with | Before 24 h | After 24 h | Second record |
| --- | --- | --- | --- |
| The same agent | Stays retired | Reactivated | No |
| **Agent reinstalled** (new agent ID), same hardware | Stays retired | Reactivated | No. The old agent registration becomes *replaced* |
| Windows reinstalled, new name, same hardware | Stays retired | Reactivated | No |
| New network card | Stays retired | Reactivated | No |
| **New mainboard**, same agent, same name | Stays retired | Reactivated, and a review | No |
| New mainboard, same agent, other name | Old record stays retired | The same | **Yes, intended:** looks like a copied disk |
| New agent and new hardware, same name | Old record stays retired | The same | **Yes, intended:** another device |

**Can the wait create duplicates? No.** Both intended cases behave the same before and after 24 hours.

### Can an administrator override it?

| Situation | Today |
| --- | --- |
| Retired | Yes, at once: *Back to stock*, then assign it. Directly to *In use* is refused |
| **Disposed** | **No.** No change is allowed from *Disposed*, also by mistake |
| One device only | No. The setting is for all devices |

### Two weaknesses

1. **A retired device that is never switched off becomes *In use* again after 24 hours.** Tested with an inventory every 6 hours: retired at 6, 12 and 18 hours, in use at 24. It never came back; it never left. This is a
   **wrong classification**: it counts as *reactivated* and undoes the decision of a person.
2. **The same happens to disposed devices.** Tested: in use after 25 hours. A device with a proof of disposal should not return without a person.

### Recommendation (not implemented)

| Device | Recommended |
| --- | --- |
| **Retired, never away** | Stays retired. Alert *Still switched on after the retirement* |
| **Retired, was away and came back** | Reactivated automatically, if it was not seen for the waiting time after the retirement |
| **Disposed** | Never automatic. Alert, and an administrator confirms or leaves it |
| **Any, administrator** | *Back in use now* for one device, with a reason, audited. This is also the way out of *Disposed* |

- No change to the database structure is expected: the last contact and the retirement are both stored.
- **Stricter alternative:** always ask a person, also for retired devices. Safest for the decision, but a device in real use is missing from the counts and the licence until somebody reacts.
- **Remaining risk of the recommendation:** a retired device that lay in a cupboard for a week and is switched on to be wiped is reactivated. The alert shows it, and it must be retired again.

## 2. Asset Lifecycle history: retention

### Personal data and why it is there

| Where | Field | Purpose | Evidence of |
| --- | --- | --- | --- |
| History (`asset_lifecycle_events`) | `person` | Who had the device | Custody, assignment, return |
| | `actor` (e-mail address) | Who recorded it | All changes |
| | `reason` (free text) | Why | Retirement, disposal; can contain anything |
| | `detail`: wiped by, disposal company, certificate | Proof of erasure and hand-over | Disposal |
| Record (`asset_lifecycle`) | Custodian, e-mail address, date; wiped by; changed by; notes; own fields | The present state | Custody, disposal |
| People (`lifecycle_people`) | Name, e-mail address, employee number, title, phone, manager, department, location | Choose custodians | No evidence, a directory |
| Devices (`assets.owner_name`) | Owner | Display | No |
| Contracts | Created by | Traceability | Purchase |
| Accessories | Person, recorded by | Issue and return | Custody |
| Requests | Person, e-mail address, Windows user | Handle the request | Partly custody |
| Non-IT assets history | Recorded by | Traceability | Custody, disposal |
| Identity reviews | Decided by | Traceability | Identity |

### Rules and periods

| Source | Content | Meaning here |
| --- | --- | --- |
| [Companies Act, section 128(5)](https://ca2013.com/128-books-of-account/) | Books and vouchers: at least 8 financial years | Purchase, sale and write-off of devices. 9 years from the disposal covers the current year and 8 more |
| [CGST Act, section 36](https://taxinformation.cbic.gov.in/content/html/tax_repository/gst/acts/2017_CGST_act/active/chapter8/section36_v1.00.html) | 72 months from the due date of the annual return; longer during proceedings | Shorter than 9 years |
| [Limitation Act 1963](https://incometaxindia.gov.in/Acts/Limitation%20Act,%201963/102120000000006031.htm) | 3 years for most claims from contracts and for movable property | A dispute about a device that was not returned: who had it |
| DPDP Act, section 8(7); Rules, rule 8(3) | Erase when the purpose is served, unless a law requires more; logs at least one year | In force from May 2027. Names must not stay for ever |
| DPDP Act, section 17(1)(a) | Exception for enforcing a legal claim | Supports holds |
| [NIST SP 800-88 Rev. 2](https://csrc.nist.gov/pubs/sp/800/88/r2/final) | Record the erasure: method, tool, check, who signed | Who wiped the device belongs to the proof |
| E-Waste Rules 2022 | Hand over to registered companies | Keep company and certificate |
| Your contracts, ISO 27001, customers, insurance | Not known to us | **Please name periods that are longer** |

**For your legal or finance team to confirm:** that these records count as vouchers at all, or only the invoice in your accounting; the 3 years for names; the 9 years for disposal.

### Recommended policy: two clocks

1. **The fact** (device, date, stage, certificate, company) stays as long as it is evidence.
2. **The name** goes earlier. It is replaced by a pseudonym: an identifier made with a secret key. One can still see that two entries concern the same person, but not who.

Both are settings of their own, separate from the 400 days of the inventory events.

| Record | Business purpose | Proposed period | At the end |
| --- | --- | --- | --- |
| Assigned, returned, transferred | Custody, disputes | Name: **3 years after the return.** Fact: 9 years after the disposal | Name → pseudonym, later deleted with the device's file |
| Current custodian | Custody today | While assigned | Becomes history |
| Retired | Why it left use | 9 years after the disposal. Actor: 3 years | Actor → pseudonym |
| **Disposed, wiped, certificate, company** | Proof of erasure and disposal | **9 years after the disposal, including who wiped it** | Deleted, with an entry in the audit log |
| Purchase, invoice, warranty, contract | Accounting | 9 years after the disposal or the end of the contract | Deleted |
| Stage changes, automatic entries, *seen again* | Explain the state | 3 years | Deleted |
| Free text (reason, notes) | Context | As the entry | Pseudonymising is not possible safely: remove the text with the name, except for disposals |
| Person who left | Directory | 3 years after the last return, never while holding a device | Phone, title, manager: after 90 days. Rest → pseudonym |
| Accessories issued and returned | Custody | As devices: 3 years for names | Name → pseudonym |
| Requests | Handle and explain | 1 year after completion | Deleted |
| Identity reviews | Explain merges | 3 years | *Decided by* → pseudonym |
| Reports and archives already made | Copies | 1 year, or the hold | File deleted |
| Backups | Recovery | Your backup period | Expire. After a restore the policy runs again |

**Settings proposed:** names 1 to 10 years (default 3), disposal evidence 8 to 30 years (default 9), other events 1 to 10 years (default 3), and *off*. **After an update it is off** until an administrator has seen a preview with
numbers and switched it on.

### Access to old personal data

Today everybody with *View asset lifecycle* sees all names of all years for the devices in their scope, in the console, in reports and in exports. Recommended: names older than one year only with a new permission
*View historical custodians*; every use in the audit log; exports without names unless the permission is there.

### Holds and exceptions

The same rule as for inventory events: a hold on a device, **a person** or a period stops deletion **and** pseudonymisation. Holds on persons do not exist today. An exception ends on a date.

### Integrity: two problems found

| Finding | Tested | Consequence |
| --- | --- | --- |
| **Deleting a disposed device deletes its proof of disposal:** stage, certificate, company and the whole history | Yes | Only *deleted* in the inventory events and the name in the audit log remain |
| **The history can be changed.** The database account of the application may change and delete history entries | Yes | An error or an attacker with that account could rewrite custody evidence. No function of the console does so, except moving entries when devices are merged |

Recommended, in this order and **before** any retention:

1. Refuse to delete a disposed device while its evidence is due; offer it only with a separate permission and a reason. Nothing old is changed.
2. Make the history append-only for the application, as it is for the inventory events. Merging moves entries through one protected function that notes the original device.
3. Retention only through the maintenance task of the owner, with a preview and an audit entry.

**Until then: do not delete disposed devices, and export the log of disposals regularly.**

## 3. Deleted devices that are discovered again

### The limit

A deleted device that reports again becomes a **new** device with a new ID. It is counted as *new*, not *rediscovered*. Tested: the agent of a deleted device that is still installed creates a new record at its next inventory.

### Can something existing recover the identity?

| Source | Still there after the deletion | Enough? |
| --- | --- | --- |
| Identifiers, addresses, identity reviews, Asset Lifecycle history | No, deleted with the device | No |
| Inventory events | Yes: old ID and dates | No hardware data |
| Audit log | Yes: IDs, and up to 50 names | Names only. Not allowed as proof |
| **Agent registration** | Yes: agent ID and name, but the link to the old device is emptied | No. It proves that the agent was known, not which device it was |
| Scan results, network tables | Yes, without the link | Addresses only |

**Conclusion: no safe recovery is possible for devices deleted so far.** For those we must not guess.

### Recommendation for a later phase

When a device is deleted, keep a small **deletion note**: old ID, date, and keyed fingerprints of agent ID, hardware UUID, manufacturer with serial number, and real network adapters. No names, no plain serial numbers.

| On a return | Behaviour |
| --- | --- |
| Agent ID, UUID or serial number matches exactly one note | New record, marked *previously deleted*, with the old ID. An administrator confirms or refuses the link |
| Only the network adapter matches | Hint only |
| Several notes, or a contradiction (same serial, other UUID) | No link, a review |
| Only the name or the IP address matches | **Nothing. Never** |

- Nothing is merged. The old history is gone with the deletion; the link only explains it. The old audit entries stay as they are.
- Keep notes 400 days, with holds. A fingerprint is still data about a device that can lead to a person, so it needs a period.
- **Better for everyday work:** retire instead of delete. Everything then works already today.

## 4. Duplicates from the old behaviour

Before Phase 3.1 a retired device that was seen again got a second record.

**How many:** not known. We have no access to your data, and no estimate would be honest. The file [`phase3.1-duplicate-check.sql`](phase3.1-duplicate-check.sql) counts and lists them. It only reads; the database refuses changes inside it.
It works on your present version (schema 61) and on this branch. In a test with 40,000 devices it took 1.7 s.

**Correction:** the design document said that nothing proves which records belong together. That was wrong. For devices recognised by hardware, Zentriq wrote *seen again* on the old record **with the ID of the new one**.

### How pairs are classified

| Class | Evidence | Proposed action |
| --- | --- | --- |
| 1 | Same UUID or serial number, new record made after the retirement | Join after a look |
| 2 | Same UUID or serial number, both existed before | Check: may be a clone |
| 3 | Only the network adapter, or only the note | Check by hand |
| 4 | One identity equal, another different | **Do not join** |

Values on more than two records, known placeholders and equal names are ignored. Tested with one real pair and five traps:

| Case | Result |
| --- | --- |
| Real pair | Class 1 |
| Shared docking station adapter | Class 4 |
| Copied virtual machine | Class 4 |
| Placeholder serial number | Not listed |
| Same name, other hardware | Not listed |
| Replacement with the same name, other UUID | Not listed |

### Risks of automatic joining

Joining cannot be undone. Wrong pairs mix custody and disposal evidence of two devices. Typical causes: docking stations and USB adapters, copied virtual machines, placeholder serial numbers, swapped mainboards. Therefore: **no automatic joining.**

### Proposed process

1. Run the check, look at the numbers together.
2. Make a backup and test it.
3. A person decides for each pair, starting with five pairs of class 1.
4. For an approved pair: old record *Back to stock*, then *Merge* the new record **into the old one**, then assign the custodian again.
5. Check both records and the audit log. Classes 2 and 3 individually, class 4 not at all.

Step 4 was tested on this branch: the old record keeps its first discovery, invoice and ID, takes over the custody history, and the next inventory goes to it. It needs two inventory events (*reactivated*, *merged*), which a daily figure of
that day will show. **Not possible when the old record is *Disposed*.** These pairs wait for the decision in section 1.

## 5. Integration tests with real agents

### What ran and what did not

| Level | State |
| --- | --- |
| Resolver, inventory and lifecycle code on a real database | **Ran:** 23 tests on PostgreSQL 14, 16, 17 and 18; the cases of section 1 |
| Real API and console functions, without an agent | **Ran:** 40 checks |
| Real agents in earlier release builds: enrolment, inventory, offline and back, reinstallation, revocation, update | **Ran, but for other builds**, and never with a retired device |
| **Real agent with this branch** | **Not run. All tests below are pending** |

### Environment

- Separate virtual machines: one server, two Windows clients, one Linux client; a Mac only if one is available (it is not a condition).
- Own network, own certificate authority, own trial licence, empty database, invented names. No connection to your server.
- The server is installed from a build of this branch that is not published.
- Waiting times are tested with the setting at 1 hour, and once with the real 24 hours. Test data may also be dated back, **only in this database**.
- After each test: number of devices, device ID, stage, registrations, inventory events, lifecycle history, alerts, audit log.

### Tests

| No. | Scenario | Expected |
| --- | --- | --- |
| RA-01 | Retire a device, agent continues | Same ID, retired, one note, one alert, no event *reactivated* |
| RA-02 | Agent stopped, started again after the waiting time | Same ID, in use, exactly one *reactivated* |
| RA-03 | Agent never stopped, past the waiting time | Today: reactivated. After approval of section 1: stays retired |
| RA-04 | Agent continues after the reactivation: 3 inventories | No further events, last contact moves |
| RA-05 | Retire and bring back twice | Two pairs of events in the right order |
| RA-06 | Uninstall and reinstall the agent on a device in use | Same ID, old registration *replaced* |
| RA-07 | The same on a retired device, before and after the waiting time | Same ID; retired, then in use |
| RA-08 | Reinstall Windows or Linux, other name | Same ID |
| RA-09 | Change the network card; change the IP address | Same ID, no event |
| RA-10 | Change UUID and serial number of the virtual machine, same name | Same ID, one review |
| RA-11 | Copy the virtual machine with its agent, run both | Two devices, a review, no mixing |
| RA-12 | Cut the network during an inventory, reconnect | Sent once, no duplicate, no event |
| RA-13 | Server off for 30 minutes, then on | Agent reconnects, inventory complete |
| RA-14 | Network cut over the waiting time of a retired device | As RA-02 |
| RA-15 | Two agents enrol at the same time for the same hardware | One device, one active registration |
| RA-16 | Agent and network scan see a retired device at the same time | One device, one *reactivated* |
| RA-17 | Delete a device, agent continues | New ID, *created*; old events unchanged |
| RA-18 | Licence full when a retired device returns | Stays retired, clear message, works after room is made |
| RA-19 | Dispose a device, agent continues | Today: reactivated after the wait. After approval: stays disposed |
| RA-20 | Update an existing server of build 187 with agents to this branch | No new devices, no lost agents, stages corrected |

**Passed when** all 20 pass on Windows, RA-01 to RA-10 and RA-12 also on Linux, results are reported separately, and every failed or skipped test is named. **Before running them we need your yes for a test build of this branch** in
the isolated environment.

## 6. Logs and legal holds

### Which logs contain personal data

| Log | Personal data | Retention today | Must be held | Hold works today |
| --- | --- | --- | --- | --- |
| Audit log | E-mail address, IP address, target | Setting, **3 months to for ever** | Yes | **No** |
| Activity log | Who did what on which device | Setting, 3 months to for ever | Yes | **No** |
| Inventory events | User ID | 400 days, setting | Yes | **Yes** |
| Asset Lifecycle history | Names, e-mail addresses | None | Yes | Only against deleting the device |
| Remote sessions and recordings | Person, screen content | Recordings 90 days | Yes | **No** |
| USB, privilege and application control events and requests | Windows user | 365 days for the two event logs of USB and privilege | Yes | **No** |
| Software use | Use per device | 400 days | On request | **No** |
| Device changes, device experience | Device, indirectly a person | 365 days; 120 to 400 days | On request | **No** |
| Integration messages, reports | Content of other logs | 90 days; 30 to 365 days | Copies | **No** |
| Log archives and exports | Copies of audit and activity | Setting | Yes | **No** |

### Findings

1. **The clean-up deletes audit records although a hold covers all devices.** Tested: one old audit record, one active hold, record deleted. From the code, the same applies to the activity log and the other logs marked *No*.
   The guide says so for the audit and activity log; a hold is therefore **not yet a complete legal hold**.
2. **The retention of the audit log can be set to 3 or 6 months.** Less than one year does not fit rule 8(3) of the DPDP Rules, and 3 months does not fit the 180 days of CERT-In.
3. **Limited users with *View audit logs* see the whole audit log,** including devices outside their scope. From the permissions and the code; the test database held no rows to show it.
   Until decided: do not give this permission to limited users.
4. **The activity log can be changed by the account of the application.** The audit log cannot: it can only be added to, and its entries are chained.
5. Access is otherwise appropriate: retention and holds need *System settings*, reading needs *View audit logs*, all changes are audited. But the same person can set a short retention **and** release a hold.

### Until a solution exists

For a legal case: add the hold, **and** set the retention of audit and activity log to *for ever*, **and** export the period, **and** keep a backup and the recordings outside the normal period.

### Recommended solution (not implemented)

1. **One check for all clean-ups,** inside the database: no deletion of a record that a hold covers by device, person or period. Without an answer from the check, nothing is deleted.
2. **Audit log:** it is a chain, so only its oldest part may go. A hold therefore stops the clean-up at the first record it covers. Everything after it stays too. The chain and the protection against changes remain as they are.
3. **Holds also on persons and on log types,** including recordings, archives and exported files.
4. **Minimum of the audit log:** 1 year. An existing shorter setting is shown as a warning and not changed silently.
5. **Activity log append-only,** deleted only by the maintenance task.
6. **Own permission for holds,** separate from *System settings*. Optional: a second person for the release.
7. **Limited users:** only audit entries of devices in their scope, or none.

Every step only adds protection. None gives the application more rights.

## 7. Deletion and `sec_scores`

| Item | Present |
| --- | --- |
| Content | One row per security baseline and device |
| Primary key and only index | `(baseline_id, asset_id)` |
| Foreign keys | `asset_id` → devices, `baseline_id` → baselines, both *delete with the parent* |
| Deletion | Only through the foreign key. No code of its own |
| Plan for each deleted device | `Seq Scan on sec_scores, Filter: $1 = asset_id, Rows Removed by Filter: 39999`, 2.6 ms |

**Cause:** the index begins with the baseline. A search by device alone reads the whole table, once for each deleted device.

Measured on PostgreSQL 16, 40,000 devices, median, in milliseconds:

| Devices deleted at once | 1 baseline | 1 baseline, index on `asset_id` | 5 baselines | 5 baselines, index |
| --- | --- | --- | --- | --- |
| 1 | 32 | 34 | 38 | 25 |
| 10 | 61 | 37 | 168 | 38 |
| 100 | 307 | 83 | 1,267 | 82 |
| 500 | 1,323 | 292 | **6,501** | 301 |

- **Cost of the index:** writing all 40,000 scores took **492 ms instead of 334 ms** (+47 %, 4 alternating rounds). Scores are rewritten at every evaluation. Size 4.9 MB for 40,000 rows.
- **Acceptable today? Yes.** Deleting is rare, one device takes about 0.04 s, and 500 devices with one baseline 1.3 s. It becomes noticeable with several baselines **and** hundreds of devices at once.
- **Correct and safe? Yes.** No orphaned scores are possible. No security problem found.

| Option | Effect | Regression risk |
| --- | --- | --- |
| **Index on `asset_id`** | Solves it in all cases | Evaluation writes slower, see above |
| Turn the primary key round to `(asset_id, baseline_id)` | No additional index | Evaluation and overview search by baseline; would need a second index after all |
| Delete the scores first in the code | Helps only on that path | Two places to maintain, other paths stay slow. Not recommended |

**Recommendation:** a separate, small change (TD-5): the index on `asset_id`, when several baselines are in use or together with the next change of the database. Not in milestone 1.

## 8. Outstanding risks

| No. | Risk | Weight | Until solved |
| --- | --- | --- | --- |
| 1 | Deleting a disposed device deletes its proof | **High** | Do not delete disposed devices |
| 2 | Holds do not protect audit, activity and other logs | **High** in a legal case | Steps in section 6 |
| 3 | A retired or disposed device that stays switched on is reactivated | **Medium** | Switch off and uninstall the agent when retiring. Or a longer wait |
| 4 | Lifecycle history can be changed by the application account | Medium | Regular exports |
| 5 | No real agent was tested with this branch | Medium | No release before section 5 has passed |
| 6 | Audit log visible to limited users with the permission | Medium | Do not grant it to them |
| 7 | Unknown number of old duplicates | Medium | Run the check |
| 8 | Deleted devices count as new | Low | Retire instead of delete |
| 9 | Restoring a backup of an older version over an existing database fails (TD-1) | Known, separate | Restore into an empty database of the same version |
| 10 | Legal periods not confirmed | Medium | Your legal team, before May 2027 |

Risks 1, 2, 4 and 6 existed before Phase 3.1. **Risk 3 is new with this branch:** before, such a device got a second record instead. It should be decided before a
release.

## 9. Completed and pending tests

| Completed in this round | Result |
| --- | --- |
| Return of a retired device: 7 cases at 1, 23 and 25 hours | As in section 1 |
| Never switched off; disposed; override by an administrator | Two weaknesses found |
| Deleted device reports again | New record, no identity left |
| Duplicate check: 1 real pair, 5 traps, schema 61 and 62, write attempt refused | As in section 4 |
| Joining a pair by hand | Works, except for disposed |
| Hold against the clean-up of the audit log; changing and deleting history | Weaknesses confirmed |
| `sec_scores`: 1 and 5 baselines, 1 to 500 devices, with and without index, cost of writing | As in section 7 |

| Completed earlier for milestone 1 | Result |
| --- | --- |
| Automatic tests of the branch | 741 server, 265 console, 14 licence server: passed |
| Database tests on PostgreSQL 14, 16, 17, 18 | 23 passed on each |
| Real API workflow | 40 passed |

| Pending | Needs |
| --- | --- |
| RA-01 to RA-20 with real agents | Your yes for a test build |
| Number of duplicates on your system | You run the check, or give us the result |
| Everything recommended in sections 1, 2, 3, 6 and 7 | Your decision; nothing is implemented |
| Limited user reading the audit log, with rows | Together with the change |
| Milestone 2 | Your approval |
