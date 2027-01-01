# Inventory events: privacy and retention

Version 1, 2027-01-01. For the table `asset_inventory_events` (migration `V0062`). **This is a technical assessment, not legal advice.** Have your data protection or legal team confirm it.

## 1. What is stored

| Data | Personal? |
| --- | --- |
| Time, event type, status before and after, device ID, related device | Alone no. Together with the custodian in Asset Lifecycle a device can point to a person |
| Department, location, category, system family, source | No |
| `actor_kind`, `actor_id` | Yes, pseudonymous: the internal ID of the user who made the change |

Not stored: sign-in names, e-mail addresses, device names, IP addresses, serial numbers. When a user is deleted, the ID stays without a name.

**Names remain elsewhere**, unchanged by this phase: the audit log (e-mail address, source IP), Asset Lifecycle history (e-mail address of the actor, name of the custodian) and holds (free text of the reason).

## 2. The rules

| Rule | Content | In force | Consequence |
| --- | --- | --- | --- |
| DPDP Act 2023, section 8(7) | Erase personal data when the purpose is served, unless a law requires keeping it | May 2027 | No permanent retention |
| DPDP Rules 2025, rule 8(3) | Keep personal data, traffic data and **logs of the processing for at least one year** from the processing, for the purposes of the Seventh Schedule (requests by the State). Then erase, unless another law requires longer | May 2027 | Minimum of one year |
| DPDP Rules 2025, rule 6(1)(c), (e) | Logs of the access to personal data, kept for one year to find and investigate unauthorised access | May 2027 | Concerns the audit log in the first place |
| DPDP Act, section 7(i) | Processing for employment or to protect the employer from loss, without consent | May 2027 | Possible basis for recording who changed a device |
| CERT-In directions of 28 April 2022 | Keep logs of all ICT systems for 180 days, available in India | Since June 2022 | Met by 366 days. The place depends on your server |

**Is there a specific retention for processing logs? Yes:** rule 8(3), at least one year, and rule 6(1)(e), one year.

**Open points for your legal team**

- Whether rule 8(3) covers inventory events at all. They are logs about devices, with a user ID. We treat them as covered, because this is the safe reading.
- Commentators disagree on how far rule 8(3) reaches beyond requests by the State.
- The ministry proposed in January 2026 to shorten the transition, in particular for rule 8(3). On 2027-01-01 we found no notification that changed the dates. Check again before May 2027.

Sources: [text of the Rules](https://cadp.in/resources/official-texts/dpdp-rules-2025/), [official page](https://www.meity.gov.in/documents/act-and-policies/digital-personal-data-protection-rules-2025-gDOxUjMtQWa),
[status of the dates](https://dpdprules.org/timeline), [CERT-In guide](https://nhimg.org/cert-in-directions-2022-guide). The official page could not be opened from our tools; the text comes from the first source.

## 3. The retention

- **400 days by default.** One year plus a margin of 34 days, so that a late clean-up, a leap year or a request at the end of the year never falls short.
- **Setting:** *Audit Logs › Retention & export › Inventory events*, 366 to 3,650 days, permission *System settings*, audited. The database applies the same limits, whatever is saved.
- **Clean-up:** by the existing maintenance task with the rights of the schema owner, for whole days. No user and no program can delete events.

### Legal holds and exceptions

| | Legal hold | Exception |
| --- | --- | --- |
| Lasts | Until somebody releases it | Until a date |
| Needs | Reason; optional case number, device, period | The same, and the end date |
| Events | Not deleted | Not deleted |
| Device | **Cannot be deleted** either, because its history would go with it. Retiring is possible | Can be deleted |

- Holds cannot be changed or deleted. Adding and releasing are audited.
- A hold that is being saved during a clean-up is respected.
- **Not covered by a hold:** the audit log and the activity log, which have their own retention and export. For a legal hold, set their retention to *for ever* or export them as well.

### Secure deletion

1. The rows are deleted. The audit log records the limit, the number and how many a hold kept.
2. The table and its indexes are rewritten, so the deleted rows are no longer in their files. Checked on the files: 100,001 rows, 2.6 s. During the rewrite, changes of devices wait.
3. If the table is in use, it is not rewritten that day. The space is then reused step by step.

**What remains for a while:** the old file blocks on the disk until they are overwritten, PostgreSQL's transaction log until it is recycled, and **backups until they expire**. Therefore encrypt the
server's disks (BitLocker) and keep backups no longer than needed. After a restore, the next maintenance run deletes what is due.

## 4. Assessment

| Question | Answer |
| --- | --- |
| Purpose | Count retired, reactivated and removed devices correctly, and explain changes |
| As little as possible | No names; the department instead of the person; the daily figures need no person at all |
| Access | Limited users: none. Application: without the user ID. User ID: only the schema owner |
| Remaining risk | Somebody with owner rights can join the ID with the users table. This is intended for investigations |

## 5. Recommendations outside this phase

- **Audit log:** its setting allows 3 and 6 months. For India, do not choose less than one year.
- **Asset Lifecycle history** has no retention and contains names. Since `V0063` nothing can delete it, and it stays when a device is deleted. It needs its own decision ([TD-10](technical-debt.md)), because it is also the proof of
  custody and disposal.

Both are assessed in [the assessment before approval](phase3.1-milestone1-assessment.md), sections 2 and 6.
