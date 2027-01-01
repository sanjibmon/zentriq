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

## TD-2: "Retire" on the device list does not set the lifecycle stage

Found 2027-01-01. `POST /assets/{id}/retire` sets the status of the device, but writes no lifecycle event, and the stage stays "in use". Asset Lifecycle and the device list then disagree.
Snapshots count the retirement correctly. Remedy: let the address use the same code as Asset Lifecycle.

## TD-3: finished jobs are never removed

Found 2027-01-01. No code was found that removes old rows from `jobs`, so the table grows. Remedy: a retention for finished jobs.

## TD-4: deleting many devices is slow

Found 2027-01-01. Deleting 500 of 40,000 devices took about 4.4 s, and the time for each device grows with the size of the inventory. `assets.merged_into` and `assets.replaced_by` refer to `assets`, but have
no index, so PostgreSQL reads the whole table for every deleted device. Not caused by the inventory events. Remedy: an index on each of the two columns.
