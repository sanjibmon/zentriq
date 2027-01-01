# Daily asset snapshots: database design

Version 4, 2027-01-01. Implemented on the branch `feature/phase-3.1-daily-asset-snapshot`: `V0062__asset_daily_snapshots.sql` and its tests. **Not merged. Waiting for
review before milestone 2.** `V0062` has never run on a real database, so it was changed in place. There is no `V0063`.

Nothing calculates snapshots yet. The inventory events, however, are recorded from the moment `V0062` is installed.

## 1. Decisions

| Topic | Decision |
| --- | --- |
| Late snapshots | Up to 12 hours after the end of the reporting date. Then the date is *missed* |
| Recovery | Only by an administrator, for missed dates of the last 7 days, with a reason and an audit entry |
| Classification | `ORIGINAL` or `RECOVERED`, set by the database |
| Completed dates | Never changed or overwritten. Removed only by the retention: 1,100 days, at least 90 |
| Time zone | One explicit setting. Recorded dates are never calculated again |
| Retired and removed | Two separate figures, counted from events. A replaced device is retired |
| Inventory events | Written by two triggers on `assets`. Kept permanently, never changed |
| Names | Department and location names as they were on the date |
| Operating system | System family only |
| Limited users | No access to history, in the API and in the database |
| `kpi_snapshots`, restore process | Not changed |

## 2. Schema

**`asset_inventory_events`**: one row each time a device enters or leaves the active inventory. Section 5.

**`asset_snapshot_runs`**: one row for each reporting date.

| Columns | Content |
| --- | --- |
| `day` (key), `status` | `running`, `completed`, `failed`, `missed` |
| `classification` | Null until completed, then `ORIGINAL` or `RECOVERED`. Set by the database |
| `time_zone`, `period_start`, `period_end`, `deadline_at`, `is_transition` | Limits of the date. Calculated by the database |
| `events_from` | Since when inventory events exist. Later than `period_start`: the movements of the date are unknown |
| `attempts`, `started_at`, `finished_at`, `duration_ms`, `last_error`, `missed_at` | Execution |
| `taken_at` | When the state of the devices was read |
| `devices`, `row_count` | Control totals |
| `definition`, `baseline_id`, `vuln_checked_at`, `score_checked_at` | How and from what the figures were calculated |
| `recovery_requested_at`, `_by`, `_name`, `recovery_reason` | Recovery request |

**`asset_daily_snapshots`**: one row for each date, department, location, category and system family.

| Columns | Content |
| --- | --- |
| `day`, `classification` | Together the link to the run. Every row carries the classification, so no query can take a recovered date for an original one |
| `department_id`, `department_name`, `location_id`, `location_name`, `category`, `os_family` | As on the date. No foreign keys |
| State figures | Section 6 |
| `retired_population` | State: all records with the status *retired* |
| `added`, `returned`, `newly_retired`, `removed_merged`, `removed_deleted`, `removed_other` | Movements within the date. All six, or all null |

An unfinished run has no classification, so rows without a completed run cannot be saved.

**Functions**

| Function | Purpose |
| --- | --- |
| `asset_inventory_event()` | Trigger function that writes events |
| `asset_inventory_events_since()` | Start of the log: when `V0062` was installed |
| `asset_inventory_movements(from, to)` | The movements of a period. The only calculation of them |
| `request_asset_snapshot_recovery(...)` | Recovery request |
| `asset_snapshot_retention_days()`, `purge_asset_snapshots()` | Retention of snapshots. Events are not touched |
| `apply_snapshot_policies(role)` | Access rules, set again at every update |

## 3. Recovery

```
running -> completed (ORIGINAL)
running -> failed -> running ...        until 12 hours after the date
running, failed -> missed               after that, reported
missed  -> request by an administrator -> running -> completed (RECOVERED)
```

1. The worker marks the date as missed, writes `snapshot.missed` to the audit log and raises a notification.
2. An administrator asks for recovery. Conditions: the date is missed, it is one of the last 7 reporting dates, and a reason is given. The request and its audit entry
   are saved in one transaction.
3. The worker records the date within 24 hours. After that the request expires and must be made again. This prevents an old request from recording a much later state.
4. The result is final, like an original one.

**What a recovered date contains**

| Figures | Meaning |
| --- | --- |
| Devices, agents, inventory, updates, vulnerabilities, scores, encryption | State **at the recovery**, not on the reporting date |
| Added, returned, retired, removed | **Exact for the reporting date**, because they come from events with their time |

**Console** (milestone 3): recovered dates get a hollow marker and a dashed line, a legend entry, and a table row with the word *Recovered*. Colour is never the only sign. Tooltip:

> Recovered on 5 January 2027, 10:42. The daily snapshot of this date was missed. The figures show the devices at the time of the recovery, not necessarily on 3 January 2027.

The API always returns `classification`, `takenAt` and `recoveryReason` with a date. Totals and comparisons over several dates say when a recovered date is included.

## 4. Reporting time zone

- **Setting** `reporting.time_zone`, an IANA name such as `Asia/Kolkata`. On its first start the worker writes the time zone of the server into it. From then on only the setting
  counts, also when the server's time zone changes. When the server's zone has no IANA name, the worker writes `UTC` and raises a notification.
- **Accepted** are only names in PostgreSQL's `pg_timezone_names`. Short forms are refused: PostgreSQL reads `IST` as the time of Israel.
- **One source.** The limits of a date are calculated from the date and the zone and stored in the run. The worker gives both to every calculation. `current_date`, the session
  time zone and the local time of Windows are not used.
- **Changing it** (later in *System Settings*, permission *System settings*, audited) needs no update or restart.

**When snapshots already exist**

1. Recorded dates keep their zone and limits. Nothing is calculated again.
2. The date that is running at the time of the change is the first one in the new zone. It starts where the day before ended, so no event is lost or counted twice.
3. That date is therefore shorter or longer than usual and marked `is_transition`. Example: from India to New York it has 34.5 hours in winter, from India to Fiji (UTC+12) 17.5 hours. Charts
   mark it, because "added" and "retired" cover another length of time.
4. The change is refused while a date that has ended is not yet recorded or missed, and when the two zones are 24 hours or more apart. One date would then not exist.

Days with a change to or from summer time have 23 or 25 hours. They are normal dates.

## 5. Retired and removed devices

### What Zentriq records today

| How a device leaves | Code | Left behind | Enough for history? |
| --- | --- | --- | --- |
| Retired in Asset Lifecycle, or disposed | `LifecycleStore.ChangeAsync` | Lifecycle event with time; audit without IDs for bulk changes | Until the device is deleted |
| *Retire* on the device list | `POST /assets/{id}/retire` | Status and audit entry. **No lifecycle event, and the stage stays "in use"** | Only the audit entry |
| *Replacement* in Asset Reconciliation | `ReconciliationStore.DecideAsync` | `asset_changes` (365 days), audit | Until the device is deleted |
| Merged, by hand or automatically | `DuplicateAssets.MergeAsync` | Record with status `duplicate`; `asset_changes` of the kept device; audit | Partly |
| Deleted | `DuplicateAssets.DeleteAsync` | **Only an audit entry** with IDs and at most 50 names. No department, location or category | No |
| Excluded | The status exists, but no code sets it | | |

Further findings:

- Deleting a device also deletes its lifecycle events, changes and identity reviews.
- The audit entry of a deletion or merge is written after the change, in a separate step. It can be missing after a crash.
- The audit log is kept for one year by default, and can be set to three months.
- Merging moves the lifecycle events of the duplicate to the kept device. An old retirement can therefore appear at a device that was never retired.
- `retired_at` is cleared when a device comes back. Merging does not set it.

**Conclusion:** the present records cannot give a complete or reliable count, and a deleted device's department is lost. Only the status change itself is common to all ways.

### The event log

Checked first: `assets` had two triggers (`tr_assets_lifecycle_insert`, `tr_assets_lifecycle_seen`, `V0023`). They write to `asset_lifecycle` and `asset_lifecycle_events` and never change
`assets`, so they cannot cause a second event. The log records the **inventory status**. The stages of Asset Lifecycle (in stock, in maintenance, missing, disposed ...) stay in
`asset_lifecycle_events` as before.

```sql
CREATE TABLE asset_inventory_events (
    id              bigserial   PRIMARY KEY,
    occurred_at     timestamptz NOT NULL DEFAULT clock_timestamp(),
    event_type      text        NOT NULL CHECK (event_type IN ('created','retired','replaced','returned','merged','excluded','deleted')),
    device_id       uuid        NOT NULL,       -- assets.id. No foreign key: the event outlives the device
    from_status     text,                       -- assets.status before; null: there was no record
    to_status       text,                       -- assets.status after; null: the record is gone
    related_id      uuid,                       -- merged: the record that was kept; replaced: the device that replaced it
    -- As they were at that moment. Names, because departments and locations can be renamed or deleted.
    department_id   uuid,
    department_name text,
    location_id     uuid,
    location_name   text,
    category        text        NOT NULL,
    os_family       text        NOT NULL,
    asset_source    text,                       -- assets.source: agent, discovery, manual, lifecycle ...
    actor           text,                       -- who did it, as far as the program says so; null: automatic or unknown
    application     text,                       -- application_name of the connection
    CHECK ((event_type = 'created') = (from_status IS NULL)),
    CHECK ((event_type = 'deleted') = (to_status IS NULL)),
    -- A device that had already been retired can still be linked to its replacement; nothing else repeats a status.
    CHECK (event_type = 'replaced' OR from_status IS DISTINCT FROM to_status)
);
```

**Event types**

| Event | Status before → after | Cause | `related_id` |
| --- | --- | --- | --- |
| `created` | none → active (or retired, for an import) | Discovery, agent, by hand, purchase, import | |
| `retired` | active → retired | Asset Lifecycle (retired or disposed), *Retire* on the device list | |
| `replaced` | active → retired | *Replacement* in Asset Reconciliation | The new device |
| `replaced` | retired → retired | A device that had already been retired is linked to its replacement. Recorded, but no movement | The new device |
| `returned` | retired → active | Back to stock | |
| `merged` | active → duplicate | Merge by hand, in reconciliation or automatic | The kept record |
| `excluded` | active → excluded | No code does this today | |
| `deleted` | any → none | Deletion, one event for each record, also for merged records deleted with it | |

**Examples** (names shortened)

| event_type | from → to | related_id | department | actor |
| --- | --- | --- | --- | --- |
| created | – → active | | Finance | |
| retired | active → retired | | Finance | anna@… |
| replaced | active → retired | new device | Finance | anna@… |
| returned | retired → active | | Finance | anna@… |
| merged | active → duplicate | kept record | Finance | system:duplicates |
| deleted | active → – | | Finance | anna@… |

### The triggers

```sql
CREATE TRIGGER tr_assets_inventory_event AFTER INSERT OR DELETE ON assets
    FOR EACH ROW EXECUTE FUNCTION asset_inventory_event();
CREATE TRIGGER tr_assets_inventory_event_status AFTER UPDATE OF status, replaced_by ON assets
    FOR EACH ROW WHEN (OLD.status IS DISTINCT FROM NEW.status OR (NEW.replaced_by IS NOT NULL AND NEW.replaced_by IS DISTINCT FROM OLD.replaced_by))
    EXECUTE FUNCTION asset_inventory_event();
```

| Operation on `assets` | Result |
| --- | --- |
| `INSERT` | One `created` event for each row. None for `ON CONFLICT DO NOTHING` |
| `UPDATE` of `status` or `replaced_by`, when the value really changes | One event |
| Any other `UPDATE`, such as *last seen* or the host name | The trigger does not run |
| `DELETE` | One `deleted` event for each row |
| Rollback | The events go with it |

- **No duplicates.** The two triggers never run for the same operation. Concurrent changes of one device wait for each other, so each event starts with the status the previous one ended with.
- **Same transaction.** If the event cannot be written, the change of the device is undone as well. This is intended, and it means that a fault in this table stops adding and retiring devices.
- **Actor.** Programs state the name with `InventoryActor.SetAsync` for the running transaction. For limited users the database finds it itself. Null means automatic or not stated, for example
  a change made directly in the database. The name comes from the program, so the audit log stays the proof of who did something.
- **Time.** The moment of the change itself, not the start of the transaction.
- **Rights.** The function runs with the rights of the schema owner, so a limited user can retire a device without access to the log. It refuses to work for any other table; otherwise a
  program could forge events through a temporary table.
- **Protection.** Programs can only read. Changing, deleting and emptying are refused even for the schema owner, as long as the owner does not remove the protection.
- **Bulk changes** made with disabled triggers, or a restore of single tables, are not recorded. A normal Zentriq restore brings the events back with the devices.

### Definitions

Each device is counted **at most once for each date**, by comparing its status before its first and after its last event of the date. The last departure decides how it left.

| Figure | Before | After | Meaning |
| --- | --- | --- | --- |
| `added` | No record | Active | New in the inventory |
| `returned` | Not active | Active | Back in the inventory |
| **Retired** `newly_retired` | Active | Left by `retired` or `replaced` | Formally retired or disposed, or replaced by another device |
| **Removed** `removed_merged` | Active | Left by `merged` | Merged into another record. Not a retirement |
| `removed_deleted` | Active | Left by `deleted` | Deleted from the inventory |
| `removed_other` | Active | Left by `excluded` | Removed without a formal retirement |

- **Removed** is the sum of the last three. A replaced device is never in it.
- **Retired population and retirements are different figures.** `retired_population` is how many retired records exist. `newly_retired` is how many were retired on that date. The population also
  changes through deletions, returns and imports, so its difference between two dates is not the number of retirements.
- Retired now and deleted later: one retirement, on the first date. Deleting an inactive record is no movement.
- Retired and deleted on the same date: retired. Retired and brought back on the same date, or created and removed on the same date: nothing.
- The movement counts for the department, location and category that the device had at that moment.

**Checks.** When a date is completed, the database compares its movements with the events and refuses a difference. In addition, for the whole organisation:
devices yesterday + added + returned - retired - removed = devices today. Milestone 2 logs a difference. It does not hold for one department, because devices also move between departments.

### What cannot be recovered

- **Everything before the update.** The log starts with the migration. Movements before it stay unknown (null) and are never filled in from `retired_at` or the audit log.
- The date of the update itself is incomplete, so its movements are null.
- A retired device that is seen again gets a **new record** today. It counts as *added*, not as *returned*.
- A change made before midnight but saved only after the snapshot was taken is in no date. The balance check shows it.
- Movements before `V0062` can be looked up for single devices in the audit log, as far as it goes back. They are not added to the figures.

### Recommended separately, not in this phase

*Retire* on the device list should also set the lifecycle stage. Today Asset Lifecycle still shows such a device as "in use".

## 6. Metric definitions

State figures count active devices at `taken_at`. Null means not measured.

| Figure | Source and rule |
| --- | --- |
| `devices` | `assets.status = 'active'`, with items in stock and on order |
| `not_deployed`, `missing` | `asset_lifecycle.stage`: planned, on order, in stock; missing |
| `with_agent` | At least one active `agent_registrations` row |
| `inventoried` | `assets.inventory_status = 'success'` |
| `seen_7d` | Later of `assets.last_seen_at` and the agent's check-in, within 7 days before `taken_at` |
| `retired_population` | `assets.status = 'retired'` |
| `added` … `removed_other` | `asset_inventory_movements()`, section 5 |
| `patch_capable`, `patch_scanned` | Agent can install updates; last scan successful |
| `patch_compliant` | Scanned, no critical or security update missing or failed. Null when nothing was scanned |
| `vuln_assessable` | With a software inventory |
| `vuln_open_findings`, `vuln_critical_devices` | `vuln_findings` open or in progress. Null when never evaluated |
| `score_devices`, `score_sum` | `sec_scores` of the default baseline. Null when never evaluated |
| `encryption_on`, `_off`, `_unknown` | Windows devices with an inventory |

## 7. Access and audit

| Who | Runs and snapshots | Events |
| --- | --- | --- |
| Application (worker, unrestricted users) | Read; add; change a run within the rules | Read only |
| Limited users | Nothing | Nothing |
| Owner | Cannot change a completed date with normal commands | Writes through the trigger |

- **Recovery** needs *System settings* (`settings.manage`) and access to all devices. No new permission. The API refuses limited users, and the database refuses them as well.
- **Audit entries:** `snapshot.missed`, `snapshot.recovery_request` (date, reason), `snapshot.recovery_denied`, `snapshot.recovered` (date, time), `snapshot.failed` (last attempt), and the existing
  `settings.update` for the time zone with old and new value.
- **Retention:** snapshots are kept for 1,100 days. Inventory events are kept permanently, and no program can delete them. They need about 220 bytes each, so 100,000 events take about 22 MB.
- **Personal data:** events contain the sign-in name of the person who made the change. If your rules limit how long such names may be kept, this needs its own decision.
- The audit entries above are written by the program, so they come with milestones 2 and 3.

## 8. Migration and way back

- One migration, `V0062`: three tables, and two triggers on the existing table `assets`, which is otherwise not changed. With 20,000 devices it took 0.13 s.
- PostgreSQL 14 to 18. Nothing needs a newer version than 14.
- No past events or snapshots are created.
- An older Zentriq refuses a newer database, and an older backup cannot be restored over it ([TD-1](technical-debt.md)). The way back is this script, run by the schema owner with the
  services stopped. **It deletes all recorded events and snapshots.** A test runs it and compares the database with the state before.

```sql
BEGIN;
DROP TRIGGER tr_assets_inventory_event ON zentriq.assets;
DROP TRIGGER tr_assets_inventory_event_status ON zentriq.assets;
DROP TABLE zentriq.asset_daily_snapshots, zentriq.asset_snapshot_runs, zentriq.asset_inventory_events;
DROP FUNCTION zentriq.apply_snapshot_policies(text), zentriq.asset_snapshot_run_guard(), zentriq.asset_daily_snapshot_guard(), zentriq.asset_inventory_event(),
zentriq.asset_inventory_movements(timestamptz, timestamptz), zentriq.asset_inventory_events_since(),
zentriq.request_asset_snapshot_recovery(date, uuid, text, text), zentriq.purge_asset_snapshots(), zentriq.asset_snapshot_retention_days();
DELETE FROM zentriq.schema_migrations WHERE version = 62;
COMMIT;
```

**Cost of the triggers**, PostgreSQL 16, median of 4 runs:

| Operation | Without | With |
| --- | --- | --- |
| Add 20,000 devices in one statement | 1.7 s | 3.3 s (0.08 ms for each device) |
| Retire 20,000 devices in one statement | 0.3 s | 1.7 s (0.07 ms for each device) |
| Update *last seen* of 20,000 devices | 0.31 s | 0.32 s |
| Delete 500 devices | 4.4 s | 4.2 s (no measurable difference) |
| Calculate the movements from 162,000 events | | 0.2 s |

Deleting is slow for another reason, see [TD-4](technical-debt.md).

## 9. Tests

`AssetSnapshotDbTests`, 14 database tests, passed on PostgreSQL 14.25, 16, 17.12 and 18.7.

| Area | Test |
| --- | --- |
| Every way out | Lifecycle retirement, disposal, *Retire*, replacement, merge, chain of merges, single and bulk deletion, return, exclusion: one event each, counted once |
| No false events | Ordinary updates, repeated status, `ON CONFLICT`, removed link to a replacement |
| Transactions | Rollback, savepoint, failed statement; an event that cannot be written undoes the change |
| Concurrency | Two people retire one device; 1,000 random changes on four connections: exact balance, no gap and no double in any device's events |
| Protection | Writing, changing, deleting, emptying, switching off and forging through a temporary table are refused |
| Limited users | No access to the three tables, also when rights are given back by mistake; their own retirement is recorded with the name |
| Movements | Unknown stays null; wrong figures are refused; limits of the date |
| Recovery | 7 days, 24 hours, reason; cannot be recorded as original |
| Time zone | Short names refused; India, New York, Fiji; 24 hours apart refused; 23 and 25 hours; old dates unchanged |
| Snapshots | Final, complete, one worker only, names, retention |
| Update | Everything that existed is unchanged; the script above removes everything again |

The tests were tested as well: 12 protections were removed one at a time, and each time a test failed. One gap was found this way and closed.

Backup and restore into an empty database and over the same version keep all events, without doubling them, and recovered dates stay recovered.

## 10. Milestones

| Milestone | Content |
| --- | --- |
| 1 | `V0062`, actor names in the existing ways to change devices, tests. **Done, in review** |
| 2 | Time zone setting, job, calculation, missed dates, clean-up, measurement with 20,000 devices |
| 3 | Read-only API, recovery API, chart with recovered and transition dates |
