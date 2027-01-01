# Daily asset snapshots: database design

Status: **approved on 2027-01-01 with changes. Milestone 1 (database) is implemented** in `V0062__asset_daily_snapshots.sql`. The migration is the
reference for tables and rules. The job, the calculation, the API and the console are not built yet.

## Approved decisions

| Topic | Decision |
| --- | --- |
| Late snapshots | Up to 12 hours after midnight in the reporting time zone. Then the date is *missed* |
| Missed dates | Only an administrator can ask for recovery, with a name and a reason. A recovered date stays marked |
| Completed dates | Never changed. Removed only by the retention (1,100 days, at least 90) |
| Names | Department and location names are stored as they were on the date |
| Operating system | System family only, no versions or exact names |
| Limited users | No access to history in the first release, in the API and in the database |
| `kpi_snapshots` | Not changed |

## Changed from the first proposal below

- A run has a state: *running, completed, failed, missed*, with attempts and the last error.
- The date recorded is the one that has **ended**. Right after midnight, "new today" would be almost zero.
- Figures that were not measured are null, never 0.
- The job key must contain the hour. The queue never runs the same key twice, so the proposed hourly retry would not have worked.
- The rules are enforced by the database itself: limits of a date, allowed changes of state, matching sums, rows only together with their completion.
- Access is set by `apply_snapshot_policies`, which the migrator calls last, because every update grants all tables to both roles again.

## Removing it again

An older Zentriq version refuses a newer database, and **an older backup cannot be restored over a newer database** (found in milestone 1; true for earlier
migrations as well; the restore stops and changes nothing). To go back from schema 62 to 61, run this as the schema owner, with the Zentriq services stopped. It deletes the recorded history only:

```sql
BEGIN;
DROP TABLE zentriq.asset_daily_snapshots, zentriq.asset_snapshot_runs;
DROP FUNCTION zentriq.apply_snapshot_policies(text), zentriq.asset_snapshot_run_guard(), zentriq.asset_daily_snapshot_guard(), zentriq.asset_daily_snapshot_complete(),
zentriq.request_asset_snapshot_recovery(date, uuid, text, text), zentriq.purge_asset_snapshots(), zentriq.asset_snapshot_retention_days();
DELETE FROM zentriq.schema_migrations WHERE version = 62;
COMMIT;
```

---

# First proposal (2027-01-01, replaced where it differs from the above)

## Decision needed

| No. | Question | Recommendation |
| --- | --- | --- |
| 1 | Approve the two tables and the daily job? | Yes |
| 2 | How long are daily rows kept? | 1,100 days, like the key figures of the Executive Summary |
| 3 | May users with a limited data scope see history? | Not in the first version, see *Data scope* |
| 4 | Is it accepted that history starts on the day of the update? | Yes. Past days cannot be rebuilt honestly, see *Limits* |

## Purpose

Show how the number and the state of the assets developed, for each department, location, category and operating system. Today this is not possible:

- `kpi_snapshots` has one value for each figure and day for the whole organisation, without a department or location. It stays as it is.
- The *asset growth* chart is rebuilt from the dates when devices were first seen and retired. It misses deleted and merged devices, and it
  cannot show a past department.

## Choice of the table

| Option | Rows for 20,000 devices and 1,100 days | Assessment |
| --- | --- | --- |
| One row for each device and day | 22 million | Every later question can be answered, but large, and it stores the history of single devices |
| One row for each figure and value (`metric, dimension, value`) | about 0.1 million | Small, but figures cannot be combined ("servers in Pune") |
| **One row for each combination of department, location, category and system** | **0.24 million (measured)** | All four filters of the dashboards work, also together. Recommended |

## Tables

```sql
-- One row for each finished day. Shows gaps, failures and how long a run took.
CREATE TABLE asset_snapshot_runs (
    day          date PRIMARY KEY,
    definition   smallint NOT NULL,              -- version of the figures' definitions
    devices      integer  NOT NULL,              -- control total, equals the sum of the rows
    row_count    integer  NOT NULL,
    duration_ms  integer  NOT NULL,
    taken_at     timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE asset_daily_snapshots (
    day            date    NOT NULL REFERENCES asset_snapshot_runs(day) ON DELETE CASCADE,
    department_id  uuid,                         -- null: unassigned. No foreign key, see below
    location_id    uuid,
    category       text    NOT NULL,
    os_family      text    NOT NULL,             -- 'unknown' when not known
    devices                 integer NOT NULL,    -- active devices
    with_agent              integer NOT NULL,
    inventoried             integer NOT NULL,
    seen_7d                 integer NOT NULL,
    first_seen              integer NOT NULL,    -- new on this day
    retired                 integer NOT NULL,    -- retired on this day
    vuln_open_findings      integer NOT NULL,
    vuln_critical_devices   integer NOT NULL,    -- different devices
    patch_scanned           integer NOT NULL,
    patch_compliant         integer NOT NULL,
    score_devices           integer NOT NULL,
    score_sum               integer NOT NULL,    -- average = score_sum / score_devices
    encryption_known        integer NOT NULL,
    encryption_on           integer NOT NULL
);
-- An expression index, so that a missing department or location is also unique. Works from PostgreSQL 14.
CREATE UNIQUE INDEX ux_asset_daily_snapshots ON asset_daily_snapshots (day,
    COALESCE(department_id, '00000000-0000-0000-0000-000000000000'), COALESCE(location_id, '00000000-0000-0000-0000-000000000000'), category, os_family);
CREATE INDEX ix_asset_daily_snapshots_location   ON asset_daily_snapshots (location_id, day);
CREATE INDEX ix_asset_daily_snapshots_department ON asset_daily_snapshots (department_id, day);
```

Rules:

- **Only sums that can be added up.** A percentage or an average is never stored, only its two parts. Otherwise a filtered total would be wrong.
- Every device is in exactly one row of a day, so *devices* and *vuln_critical_devices* count each device once in any total.
- **Devices with security problems is left out on purpose.** That figure depends on the rights of the user who looks at it.
- **No foreign key** to departments and locations. Deleting a department must not change the past. The console shows "Deleted department" for it.
- The figures use the definitions of the dashboards. `definition` rises when one changes, so the chart can mark the break.

## Schedule

- A new job type `asset-snapshot` in the existing job queue, queued by `Housekeeping`. No new service and no database extension (pg_cron).
- Once a day, after midnight in the server's time zone. The day's row says: state at the moment of `taken_at`.
- Nothing else waits for it. Priority is below scans and deliveries.

## No duplicates

1. The job key `asset-snapshot:<day>` lets the queue accept one job for each day.
2. An advisory lock in the transaction stops two workers from writing at once.
3. The primary key of `asset_snapshot_runs` refuses a second finished run of a day.
4. The unique index also covers rows without a department or location. A normal unique constraint would let those in twice. PostgreSQL 15 has
   `UNIQUE NULLS NOT DISTINCT` for this, but Zentriq supports customers' own servers from version 14, where the migration would fail.

## Failure and recovery

- One transaction writes the day's run and all rows, and compares the sum with the number of active devices. Any error leaves nothing behind.
- The queue repeats a failed job three times. After that it shows in the job list like other failed jobs, and the next hour tries again until the day ends.
- **A missed day stays a gap.** It is not filled with the values of another day. The chart interrupts the line and says so.
- Repeating a day on purpose deletes that day's run and its rows in the same transaction, then writes them again. Only for the current day.
- Both tables are in the normal database backup.

## Retention

The nightly clean-up deletes runs older than the limit; their rows follow through `ON DELETE CASCADE`. Setting `snapshots.retention_days`, 1,100 by default,
at least 90.

## Data scope

**Important:** the row-level security of the data scope only covers tables with an `asset_id`. These tables have none, so without a further
measure a user who is limited to one location could read the history of all.

- First version: PostgreSQL row-level security on both tables. The role for limited users gets no policy, so it reads nothing, even when an API has an error.
  The console says that history is not available for a limited access.
- Later, if needed: limits by location and department can be applied to the rows. Limits by device group cannot, because a sum does not
  say which devices are in it.
- API: read-only, needs `dashboard.view` and `assets.view`, and for the findings, updates and score columns the permission and the licence of those areas.

## Measured

Test database with 20,580 devices, 15 departments, 5 locations. PostgreSQL 16 in a container with 2 processors.

| Measurement | Result |
| --- | --- |
| Rows for one day | 221 |
| Calculating and writing one day | 0.12 s |
| 1,100 days | 243,100 rows, 66 MB with indexes |
| One year for the organisation | 26 ms |
| One year for one department | 5 ms |

The prototype used the columns above, with `UNIQUE NULLS NOT DISTINCT` in place of the expression index, without the table of runs, and with the encryption columns
empty: they come from the inventory document and add time. The number of rows depends on
how many departments and locations are used together, not on the number of devices. With 200 departments and 50 locations expect several thousand rows a
day. Partitions are not needed at this size. They would be worth a look above about 20 million rows.

## Migration and rollback

**Migration.** A new file `V0062__asset_daily_snapshots.sql`, run by the existing migrator under its lock and in one transaction. It only creates the two tables, indexes
and policies. No existing table is read, changed or locked, and there is no data to convert. Expected time: below one second.

**Rollback.**

| Case | Step |
| --- | --- |
| The job causes trouble | Set `snapshots.enabled` to false. No new release is needed |
| Return to the earlier version of Zentriq | Restore the backup that the installer makes before an update. This is the normal way, because the earlier version refuses a database with a migration it does not know |
| Remove the feature in a later release | A new migration drops the two tables. Nothing else refers to them |

An applied migration is never edited: the migrator checks its checksum.

## Limits

- History starts on the day of the update. The table `asset_changes` does not record earlier departments or the earlier security state of a device, so values for
  past days would be guesses.
- A device that changes department counts for the new one from the next day. Past days stay.
- Changes during a day are not visible.

## Tests planned with the implementation

Sum of the rows equals the device count; a second run adds nothing; two workers at once; an error in the middle leaves no rows; rows without a
department are not doubled; a limited user reads nothing; retention; a gap in the chart; update from the previous release with data; restore.

## After approval

1. Migration and job. 2. API and tests. 3. Chart on the **Executive Summary**, where the trends are. Effort: one release.
