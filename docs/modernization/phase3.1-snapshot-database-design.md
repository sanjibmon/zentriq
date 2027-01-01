# Daily asset snapshots: database design

Version 3, 2027-01-01. **Waiting for approval.**

- Version 2 is implemented on the branch `feature/phase-3.1-daily-asset-snapshot` in `V0062__asset_daily_snapshots.sql` and tested. It is not merged.
- This version adds the decisions of 2027-01-01 (evening) on recovery, time zone and retired devices. **They are not implemented yet.** `V0062` has never run on a real
  database, so it will be changed in place. There is no `V0063`.

## 1. Decisions

| Topic | Decision |
| --- | --- |
| Late snapshots | Up to 12 hours after the end of the reporting date. Then the date is *missed* |
| Recovery | Only by an administrator, for missed dates of the last 7 days, with a reason and an audit entry |
| Classification | `ORIGINAL` or `RECOVERED`, set by the database |
| Completed dates | Never changed or overwritten. Removed only by the retention: 1,100 days, at least 90 |
| Time zone | One explicit setting. Recorded dates are never calculated again |
| Retired and removed | Two separate figures, counted from events |
| Names | Department and location names as they were on the date |
| Operating system | System family only |
| Limited users | No access to history, in the API and in the database |
| `kpi_snapshots`, restore process | Not changed |

## 2. Schema: changes to version 2

**`asset_snapshot_runs`**

| Column | Change |
| --- | --- |
| `capture_kind` | Removed |
| `classification` | New: null until completed, then `ORIGINAL` or `RECOVERED`. The guard sets it from the recovery request; a value sent by a program is replaced |
| `is_transition` | New: the date is longer or shorter than a normal one, because the time zone was changed |
| `events_from` | New: since when the event log exists. Later than `period_start`: the movements of the date are unknown |
| `period_start` | Is the `period_end` of the day before, when that day has a row. Otherwise midnight |

**`asset_daily_snapshots`**

| Column | Change |
| --- | --- |
| `classification` | New, `NOT NULL`. Every row carries it, so a query on this table alone cannot mistake a recovered date for an original one |
| `first_seen`, `retired` | Replaced by the next line |
| `added`, `returned`, `retired`, `removed_merged`, `removed_deleted`, `removed_other` | New: movements of the date. All null when the log did not cover the whole date |

The foreign key becomes `(day, classification) REFERENCES asset_snapshot_runs (day, classification) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED`. An unfinished run has no
classification, so rows without a completed run cannot be saved. It replaces the separate trigger for this.

**`asset_inventory_events`**: new, see section 5.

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
  time zone and the local time of Windows are not used. In version 2 the retention still uses `current_date`; this will be corrected.
- **Changing it** (later in *System Settings*, permission *System settings*, audited) needs no update or restart.

**When snapshots already exist**

1. Recorded dates keep their zone and limits. Nothing is calculated again.
2. The date that is running at the time of the change is the first one in the new zone. It starts where the day before ended, so no event is lost or counted twice.
3. That date is therefore shorter or longer than usual and marked `is_transition`. Example: from India to New York it has 34.5 hours, from India to Fiji (UTC+12) 17.5 hours. Charts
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

### Proposal: one small event log, written by the database

```sql
CREATE TABLE asset_inventory_events (
    id              bigserial PRIMARY KEY,
    occurred_at     timestamptz NOT NULL DEFAULT now(),
    device_id       uuid NOT NULL,            -- no foreign key: the event must outlive the device
    from_status     text,                     -- null: the record was created
    to_status       text,                     -- null: the record was deleted
    related_id      uuid,                     -- merged into, or replaced by, this device
    replaced        boolean NOT NULL DEFAULT false,
    department_id   uuid, department_name text,
    location_id     uuid, location_name   text,
    category        text NOT NULL,
    os_family       text NOT NULL,
    CHECK (from_status IS NOT NULL OR to_status IS NOT NULL),
    CHECK (from_status IS DISTINCT FROM to_status)
);
CREATE INDEX ix_asset_inventory_events_time ON asset_inventory_events (occurred_at, device_id, id);

CREATE FUNCTION asset_inventory_event() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = zentriq, pg_temp AS $$
DECLARE a assets%ROWTYPE;
BEGIN
    IF TG_OP = 'DELETE' THEN a := OLD; ELSE a := NEW; END IF;
    INSERT INTO asset_inventory_events (device_id, from_status, to_status, related_id, replaced, department_id, department_name, location_id, location_name, category, os_family)
    VALUES (a.id, CASE WHEN TG_OP <> 'INSERT' THEN OLD.status END, CASE WHEN TG_OP <> 'DELETE' THEN NEW.status END,
            CASE WHEN TG_OP = 'UPDATE' THEN COALESCE(CASE WHEN NEW.status = 'duplicate' THEN NEW.merged_into END, CASE WHEN NEW.replaced_by IS DISTINCT FROM OLD.replaced_by THEN NEW.replaced_by END) END,
            TG_OP = 'UPDATE' AND NEW.status = 'retired' AND NEW.replaced_by IS DISTINCT FROM OLD.replaced_by,
            a.department_id, (SELECT name FROM departments WHERE id = a.department_id), a.location_id, (SELECT name FROM locations WHERE id = a.location_id), a.category, COALESCE(a.os_family, 'unknown'));
    RETURN NULL;
END $$;
CREATE TRIGGER tr_assets_inventory_event_row AFTER INSERT OR DELETE ON assets FOR EACH ROW EXECUTE FUNCTION asset_inventory_event();
CREATE TRIGGER tr_assets_inventory_event_status AFTER UPDATE OF status ON assets FOR EACH ROW WHEN (OLD.status IS DISTINCT FROM NEW.status) EXECUTE FUNCTION asset_inventory_event();
```

- A trigger on `assets` catches every way, also future ones, in the same transaction. **No existing program code changes.**
- It stores no device names. Department and location names are stored as they were.
- Programs cannot add, change or delete events. Limited users cannot read them, but their own actions are recorded.
- Who did it and why stays in the audit log.

### Definitions

Each device is counted **at most once for each date**, by comparing its status before its first and after its last event of the date.

| Figure | Before | After | Meaning |
| --- | --- | --- | --- |
| `added` | No record | Active | New in the inventory |
| `returned` | Retired or another inactive status | Active | Back in the inventory |
| **`retired`** (A) | Active | Not active, left by retirement | Formally retired or disposed, or replaced in Asset Reconciliation |
| **Removed** (B) `removed_merged` | Active | Not active, left by merging | Duplicate record. Not a retirement |
| `removed_deleted` | Active | Not active, left by deletion | Deleted from the inventory |
| `removed_other` | Active | Not active, excluded | Not used today |

- **Replacement counts as retired**, because the existing rule says so: *"The older device was retired and linked to the device that replaced it."*
- A device that is retired and deleted later counts once, on the day of its retirement. Deleting an inactive record changes no figure.
- Retired and deleted on the same date: retired. Retired and brought back on the same date: not counted. Created and removed on the same date: not counted.
- The event counts for the department, location and category that the device had at that moment.

```sql
WITH e AS (
    SELECT device_id,
           (array_agg(from_status ORDER BY id))[1]      AS first_from,
           (array_agg(to_status   ORDER BY id DESC))[1] AS last_to,
           (array_agg(COALESCE(to_status, 'deleted') ORDER BY id DESC) FILTER (WHERE from_status = 'active'))[1] AS left_as
      FROM zentriq.asset_inventory_events WHERE occurred_at >= @start AND occurred_at < @end GROUP BY device_id)
SELECT count(*) FILTER (WHERE first_from IS NULL AND last_to = 'active')                                   AS added,
       count(*) FILTER (WHERE first_from <> 'active' AND last_to = 'active')                               AS returned,
       count(*) FILTER (WHERE first_from = 'active' AND last_to IS DISTINCT FROM 'active' AND left_as = 'retired')   AS retired,
       count(*) FILTER (WHERE first_from = 'active' AND last_to IS DISTINCT FROM 'active' AND left_as = 'duplicate') AS merged,
       count(*) FILTER (WHERE first_from = 'active' AND last_to IS DISTINCT FROM 'active' AND left_as = 'deleted')   AS deleted,
       count(*) FILTER (WHERE first_from = 'active' AND last_to IS DISTINCT FROM 'active' AND left_as = 'excluded')  AS other
  FROM e;
```

**Check:** devices yesterday + added + returned - retired - removed = devices today. This must hold for the whole organisation between two original dates. It does not hold for one
department, because devices also move between departments. A difference is logged and does not stop the snapshot: the state is read some minutes after midnight.

### What cannot be recovered

- **Everything before the update.** The log starts with the migration. Movements before it stay unknown (null) and are never filled in from `retired_at` or the audit log.
- The date of the update itself is incomplete, so its movements are null.
- A retired device that is seen again gets a **new record** today. It counts as *added*, not as *returned*.
- A transaction that started before midnight and ends after the snapshot is not in the figures of that date. The check above shows it.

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
| `added` … `removed_other` | `asset_inventory_events`, section 5 |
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
- **The trigger** runs with the rights of the schema owner. This is needed so that a limited user can retire a device without access to the log. It has a fixed search path, takes no input
  from the user and only adds rows.
- **Retention:** events are kept as long as snapshots. One function, callable only by the application, removes both.

## 8. Migration and way back

- One migration, `V0062`. It adds three tables. **New against version 2:** two triggers on the existing table `assets`. The table itself does not change, but creating a trigger locks it for a
  moment. Services are stopped during an update.
- Cost, measured: 20,000 new devices in one statement took 2.6 s instead of 1.8 s.
- No past events or snapshots are created.
- An older Zentriq refuses a newer database, and an older backup cannot be restored over it ([TD-1](technical-debt.md)). The way back is this script, run by the schema owner with the
  services stopped. It deletes the recorded history. For version 2:

```sql
BEGIN;
DROP TABLE zentriq.asset_daily_snapshots, zentriq.asset_snapshot_runs;
DROP FUNCTION zentriq.apply_snapshot_policies(text), zentriq.asset_snapshot_run_guard(), zentriq.asset_daily_snapshot_guard(), zentriq.asset_daily_snapshot_complete(),
zentriq.request_asset_snapshot_recovery(date, uuid, text, text), zentriq.purge_asset_snapshots(), zentriq.asset_snapshot_retention_days();
DELETE FROM zentriq.schema_migrations WHERE version = 62;
COMMIT;
```

Version 3 also drops the two triggers, `asset_inventory_event()` and `asset_inventory_events`.

## 9. Tests

Version 2 has 8 database tests, passed on PostgreSQL 14, 16, 17 and 18. They stay, adapted. Added with version 3:

| Area | Test |
| --- | --- |
| Classification | A program cannot choose it. Rows with another classification than their run are refused. An original date cannot be recovered |
| Recovery | Day 7 is accepted, day 8 refused. A request expires after 24 hours. A reason is needed. The movements are exact, the state is from the recovery |
| Time zone | Short and unknown names are refused. Same result with another session time zone. India to New York and to Fiji: no gap, no overlap, marked. 24 hours apart is refused. Summer time: 23 and 25 hours. Old dates unchanged |
| Every way out | Lifecycle retirement, disposal, *Retire* on the list, replacement, merge by hand and automatic, single and bulk deletion, through the real program code |
| No double counting | Retired then deleted, same date and later; retired and returned; created and removed; merged into a device that is merged again; deletion of a device with merged records |
| Balance | After a random series of 1,000 movements the balance is exact |
| Event log | Survives deleting the device and the department. Cannot be written or changed by programs. A limited user can retire a device and cannot read the log |
| Unknown | Movements of a date that the log does not cover completely are null, not 0 |
| Update | Objects that existed before are unchanged, except the two triggers on `assets` |

**Already tried** in a throwaway database: the event log and the calculation with the ways out and the cases above, except disposal, bulk deletion and chains of merges. The result was correct, and the balance matched.

## 10. Milestones

| Milestone | Content |
| --- | --- |
| 1, revision | Version 3 of `V0062` and its tests |
| 2 | Time zone setting, job, calculation, missed dates, clean-up, measurement with 20,000 devices |
| 3 | Read-only API, recovery API, chart with recovered and transition dates |
