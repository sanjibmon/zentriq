# Technical debt

Known problems outside the running phase. Each needs its own decision.

## TD-1: a backup cannot be restored over a database of a newer schema

| | |
| --- | --- |
| Found | 2027-01-01, during Phase 3.1, milestone 1 |
| Severity | High: it affects recovery after a failed or unwanted update |
| Data loss | None. The restore runs in one transaction, stops with an error and leaves the database unchanged |
| Status | Open. Not part of Phase 3.1 |

**What happens.** The restore uses `pg_restore --clean --if-exists --single-transaction`. It removes only objects that are in the backup. Objects that a later migration added stay, so the
schema and the primary keys they use cannot be removed, and the restore stops.

**Who is affected.** A restore fails when a migration that is newer than the backup created a table, view, function or type. Nearly every release with a database change has one.

| Installed version | Backups that cannot be restored |
| --- | --- |
| Schema 61 (builds 184 to 188) | All with schema 60 or older: build 180 and earlier |
| Schema 62 (planned) | All with schema 61 or older: build 188 and earlier |
| Other versions | In general, every backup with an older schema |

Exceptions are updates whose migrations only changed columns or settings, for example schema 44 to 45 (build 139). The command has been in the product since at least build 146. Earlier builds were not examined.

**Tested on PostgreSQL 16 with the options of the product:** 60, 59, 50 and 28 into 61, 60 and 61 into 62, and 53 into 54 fail. 62 into 62 and 44 into 45 work.

**Affected procedures**

- The way back in the upgrade guide: reinstall the previous version and restore the backup made before the update.
- Moving to a new server with a newer Zentriq version than the backup.

**Works today:** install the Zentriq version of the backup on a new server or with an empty database, restore there, then update.

**Possible remedy, to be designed and tested:** empty the schema inside the same transaction before the restore. In a test, emptying the schema first made 60 into 62 work. Open points: keep everything in one
transaction, so that a damaged backup cannot leave an empty database; the safety backup must have succeeded; an acceptance test that restores a backup of the previous release.

## TD-2: retiring without the lifecycle stage

**Solved on 2027-01-01** with Phase 3.1, milestone 1. `POST /assets/{id}/retire` and *Replacement* in Asset Reconciliation set only the status of the device; the stage stayed "in use". Both now use the code of
Asset Lifecycle. Existing records are corrected by `V0062`. The console was not affected: it always used Asset Lifecycle.

## TD-3: finished jobs are never removed

Found 2027-01-01. No code was found that removes old rows from `jobs`, so the table grows. Remedy: a retention for finished jobs.

## TD-4: deleting many devices is slow

**Solved on 2027-01-01** with Phase 3.1, milestone 1, for the three largest causes. PostgreSQL read whole tables for every deleted device, because three columns that refer to a device had no index.
The largest one, `asset_identifiers.asset_id`, was not in the first version of this entry.

Measured on PostgreSQL 16 with 40,000 devices, 120,000 identifiers and 800,000 software rows. Median of 4 rounds; tables rebuilt before each; order alternated.

| Operation | No index | `merged_into`, `replaced_by` | All three |
| --- | --- | --- | --- |
| **Delete 500 devices** | 9,576 ms | 4,943 ms | **1,377 ms** |
| Identifiers of 2 candidates (identity matching) | 45 ms | 55 ms | **2.5 ms** |
| Add 5,000 devices | 706 ms | 818 ms | 727 ms |
| Add 15,000 identifiers | 165 ms | 184 ms | 203 ms |
| Update *last seen* of 39,000 devices | 1,241 ms | 1,341 ms | 1,291 ms |
| Retire 500 | 58 ms | 59 ms | 61 ms |
| Merge 500 | 72 ms | 75 ms | 72 ms |
| Device list, first page | 2.1 ms | 2.2 ms | 2.3 ms |
| Count by category | 20 ms | 21 ms | 22 ms |

Time of the largest checks when deleting 500 devices, from `EXPLAIN ANALYZE`:

| Check | No index | All three |
| --- | --- | --- |
| `assets.replaced_by` | 3,403 ms | below 8 ms |
| `asset_identifiers.asset_id` | 2,920 ms | 8 ms |
| `assets.merged_into` | 2,259 ms | 30 ms |
| `sec_scores.asset_id` | 946 ms | 865 ms |
| Inventory events (trigger) | 77 ms | 47 ms |

- **Size:** 16 kB, 8 kB and 2.3 MB. The first two contain only the few rows with a value.
- **Cost:** adding identifiers took 23 % longer (38 ms for 15,000). Differences below 10 % in the other rows are within the spread of the measurement.
- **Open:** `sec_scores.asset_id` is now the largest part, see TD-5. 24 further columns that refer to a device have no index; they were empty in the test, so their effect is not known.

## TD-5: `sec_scores` has no index by device

Measured 2027-01-02. Deleting 500 of 40,000 devices takes 1.3 s with one security baseline and 6.5 s with five. An index on `asset_id` brings both to 0.3 s and makes writing the scores 47 % slower (334 to 492 ms for 40,000).
Not urgent, no wrong results. Details: [assessment, section 7](phase3.1-milestone1-assessment.md).

## TD-6: proof of disposal and custody is not protected

**Solved on 2027-01-02** with `V0063`. The lifecycle history can only be added to, outlives the device and keeps its origin in a merge. Disposed devices cannot be deleted, and earlier disposal details stay in the history.

## TD-7: broader legal holds

Found 2027-01-02. Legal holds protect inventory events, daily snapshots and the devices themselves, and no deletion by age exists for the lifecycle history. The clean-up of the audit log, the activity log, recordings and all other logs
still ignores holds. Until solved: set the retention of audit and activity log to *for ever* for a legal case and export the period. Design: [assessment, section 6](phase3.1-milestone1-assessment.md).

## TD-8: duplicates of retired devices from older versions

Versions before Phase 3.1 gave a retired device that came back a second record. [`phase3.1-duplicate-check.sql`](phase3.1-duplicate-check.sql) lists them, read only. A person decides about each pair. Process and risks:
[assessment, section 4](phase3.1-milestone1-assessment.md). Nothing is merged or deleted automatically.

## TD-9: identity of deleted devices

A deleted device that reports again is new. Proposal for a later phase: a small deletion note with keyed fingerprints, and a person who confirms the link. [Assessment, section 3](phase3.1-milestone1-assessment.md).

## TD-10: retention of custodian names

**State on 2027-01-02: policy, handover and pending return decided; design version 3 for review; nothing implemented.** A custodian's name stays one year after the recorded return of the device, longer under a legal hold. Lifecycle history and disposal evidence are not deleted.
[Design, version 3](td-10-lifecycle-retention-design.md), with open decisions D3 to D9 and legal questions L1 to L10. Today's events do not contain a return for every case, so each custody needs a record of its own. Needed before May 2027.

## TD-11: history of deleted devices cannot be seen

**State on 2027-01-02: decided as the first enhancement after the merge of Phase 3.1, evidence before the page. [Design, version 2](td-11-deleted-device-history-design.md). Not implemented.**
`V0063` keeps the history of a deleted device, but every page, report and API reads it through the device, which is gone. **Name, serial number and asset tag are lost with the deletion,** and this continues with every deletion until a deletion
record exists. Until then: after the installation of Phase 3.1 a legal hold on all devices blocks every deletion; before it, retire devices instead of deleting them.

## TD-12: custodian names in the audit log

Found 2027-01-02. Entries such as `lifecycle.reactivate`, `lifecycle.stage` and `lifecycle.person_create` contain names. The hash chain covers the whole entry, so a name cannot be removed from it. It goes only with the entry, by the retention of
the audit log (default 1 year). With a longer audit retention, names stay longer than TD-10 allows. Proposal: new entries contain the code of the custody.

## TD-13: the owner of a device stays after the return

Found 2027-01-02 in the code. The field *Owner* (`assets.owner_name`) is set at an assignment and never cleared. After a return, reports and the device list still show the former person, without limit. Older than Phase 3.1. Not corrected now, because no
product change is approved. Part of the TD-10 design, section 5.

## TD-14: Patch Staging reports "installed" although Windows installed nothing

**Found 2027-01-02. In published releases since build 152. Corrected in [release 189](https://github.com/sanjibmon/zentriq/releases/tag/v1.1.1-build.189); a trial on a real server is pending.**
The agent trusted only the exit code of DISM. On Windows Server 2025, DISM answers **0, "The operation completed successfully"**, for an `.msu` file that does not fit. Its own log says *not applicable* (0x800F081E), and the list of installed packages stays the same
([measured without Zentriq](https://github.com/sanjibmon/zentriq/actions/runs/53286068844)). Zentriq then showed *Passed: installed and healthy on every test machine*.
**How far it reaches (corrected on the same day; the first version of this entry said more):** after every installation the agent asks Windows which updates are missing. An update that the device needs therefore stays *missing*. Wrong are only results for updates that
do not fit the device, for example added with *From the Catalog*, and results when this second scan fails.
Correction: `wusa.exe` confirms the result; it tells *installed*, *already installed* and *not applicable* apart on both systems. Acceptance on Windows Server 2025: [passed](https://github.com/sanjibmon/zentriq/actions/runs/53297774559), 106 without a failure; the update that does not fit is now refused as *not applicable*. A real new installation through staging on 2025 was not possible on the test machine, because it already had all updates.

## TD-15: Patch Staging cannot install .msu files on Windows Server 2022

**Found 2027-01-02. In published releases since build 152. Corrected in release 189.**
DISM on Windows Server 2022 refuses every `.msu` file on a running system: *DISM does not support installing MSU files online* (error 50, [measured without Zentriq](https://github.com/sanjibmon/zentriq/actions/runs/53286059554)). Most Windows updates in the Microsoft catalog have this format.
The failure is shown (*DISM failed (0x00000032)*). Older Windows versions are probably affected too; not tested.
Acceptance test T106 passed on 2022 for the wrong reason. It now accepts only *not applicable*, and also installs an update that fits.
Correction: before build 26100 the agent uses `wusa.exe`. On Windows Server 2022 the [acceptance](https://github.com/sanjibmon/zentriq/actions/runs/53288994476) passed, 106 without a failure: Zentriq installed the .NET Framework update KB5139776 from staging, and Windows lists it.
