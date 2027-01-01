# Phase 3.1, milestone 2: the daily snapshot engine

2027-01-02. Branch `feature/phase-3.1-daily-asset-snapshot`. Not merged, not deployed. No console page, as ordered.

How it works, time zone, schedule, recovery, every figure with its source, retention, API, security, installation and troubleshooting: [Daily asset snapshots](../asset-snapshots.md).
Database design and reasons: [Database design](phase3.1-snapshot-database-design.md). Milestone 1: [Closure report](phase3.1-milestone1-closure.md).

## 1. What was built

| Part | Result | Where |
| --- | --- | --- |
| A Time zone | One explicit setting, taken from the server once, changed only by an administrator | `V0064`, `AssetSnapshotStore` |
| B Schedule | Existing job queue and Worker. Checked every minute. One job and one record per date | `Housekeeping`, `AssetSnapshotHandler` |
| C Tables | The approved tables of `V0062`, unchanged. 1,100 days | `V0062`, `V0064` |
| D Figures | 26 figures. Unknown is null | `AssetSnapshotStore` |
| E Recovery | 7 days, administrator, reason, marked `RECOVERED` | `V0062`, `AssetSnapshotStore` |
| F API | 7 addresses for administrators | `AssetSnapshotEndpoints` |
| G Tests | Section 4 | `AssetSnapshotEngineTests`, `tests/snapshots` |

**How one date is recorded once:** the job key contains the date, the recording takes a lock for the date, the date is the primary key, and a completed date refuses every change.
**How a crash leaves nothing:** figures and completion are one transaction. Without it, the date stays open and the next attempt does it again.

## 2. Database

| Migration | Content |
| --- | --- |
| `V0062` | `asset_inventory_events`, `inventory_event_holds`, `asset_snapshot_runs`, `asset_daily_snapshots`, guards, access rules |
| `V0063` | Milestone 1: absence, protected history and disposal evidence, scoped audit log |
| `V0064` | Milestone 2: functions for the time zone, open and missed dates, holds, retention. **No new table** |

- `asset_snapshot_runs`: one row per date with state, time zone, start and end, 12-hour limit, attempts, classification and recovery.
- `asset_daily_snapshots`: one row per date, department, location, category and system. The sums are calculated when they are read.
- Settings: `reporting.time_zone`, `snapshots.first_day`, `snapshots.retention_days`.
- **Not changed:** `kpi_snapshots`, the backup restoration, authentication, licence and permission identifiers.
- The migrations run automatically at the update. Existing devices are not changed, and no past date is invented.

## 3. Security and row level security

| Check | Result |
| --- | --- |
| Without sign-in: 401 on all 7 addresses | Passed |
| Without the permission *System settings*: 403 on all 7 | Passed |
| Limited users with this permission: 403 in the API, no rows and no writing in the database | Passed |
| Application role cannot change or delete completed dates | Passed |
| Recovery cannot be saved as `ORIGINAL`, without a person or without a reason | Passed |
| Protected functions cannot be redirected to tables of one's own | Passed |

## 4. Tests

Final run: [CI 53203522566](https://github.com/sanjibmon/zentriq/actions/runs/53203522566), commit `e3bd6ef`: all jobs green. Numbers of all suites, and what was not available: [Closure report, section 5](phase3.1-milestone1-closure.md#5-tests).

| Required | Covered by |
| --- | --- |
| Time zone, summer time | Days of 23 and 25 hours, change at midnight, change of the zone to the east with the length of the date. To the west: accepted, or refused from 24 hours; the length of that date was not measured |
| Schedule, duplicates, at the same time | Eight recorders at once: one date. Queued once, however often the check runs |
| Crash and retry | Worker killed while it was writing: no figures left, next start records the date |
| Missed, 12 hours, 7 days | Both sides of each limit |
| Protection of originals | Second recording, recovery and direct changes refused |
| Figures | Each figure against its definition and against the Executive Summary |
| Lifecycle | New, reactivated, retired, removed, and several changes on one day |
| Retention and holds | Unfinished dates and dates under a hold stay |
| Access rules | Section 3 |
| On the running product | 40 checks with the real API and Worker |

## 5. Performance

Measured with the real Worker on test machines, median of 4, 121 rows per date. These are first measurements: there is nothing earlier to compare with.

| | 2,000 devices | 20,000 devices | 20,000 devices, CI |
| --- | --- | --- | --- |
| Recording one date | 0.3 s | 1.2 s (1.0 to 1.2) | 0.6 s (0.5 to 0.6) |
| Table size for 1,100 dates | 46 MB | 52 MB | 52 MB |
| Check every minute | 0.9 ms | 1.0 ms | 0.2 ms |
| Sums of one date | 0.4 ms | 0.4 ms | 0.1 ms |

Your server, with its own disks and other work, can be slower. More than 20,000 devices were not measured.

## 6. Way back

```sql
BEGIN;
SET LOCAL search_path = zentriq, public;
-- V0064
DROP TRIGGER tr_asset_snapshot_runs_keep ON asset_snapshot_runs;
DROP FUNCTION asset_snapshot_run_keep(), asset_snapshot_held(timestamptz, timestamptz), mark_missed_asset_snapshots(), start_asset_snapshot(date), set_reporting_time_zone(text, uuid),
    asset_snapshot_open_dates(), is_reporting_time_zone(text), reporting_time_zone();
DELETE FROM system_settings WHERE key IN ('reporting.time_zone', 'snapshots.first_day', 'snapshots.retention_days');
-- V0063. The lifecycle history stays complete, also of devices that were deleted.
DROP TRIGGER tr_assets_disposed_guard ON assets;
DROP TRIGGER tr_assets_lifecycle_merge ON assets;
DROP TRIGGER tr_agent_registrations_contact ON agent_registrations;
DROP TRIGGER tr_asset_lifecycle_disposal ON asset_lifecycle;
DROP TRIGGER tr_asset_lifecycle_events_guard ON asset_lifecycle_events;
DROP TRIGGER tr_asset_lifecycle_events_no_truncate ON asset_lifecycle_events;
DROP FUNCTION asset_disposed_guard(), asset_lifecycle_merge(), agent_contact(), disposal_evidence(), asset_lifecycle_event_guard(), note_retired_contact(uuid, timestamptz), device_absence(timestamptz, timestamptz),
    apply_evidence_policies(text);
DROP TABLE retired_device_contacts, service_outages;
ALTER TABLE asset_lifecycle_events DROP COLUMN origin_asset_id;
ALTER TABLE asset_lifecycle_events ADD CONSTRAINT asset_lifecycle_events_asset_id_fkey FOREIGN KEY (asset_id) REFERENCES assets(id) ON DELETE CASCADE NOT VALID;
DROP POLICY IF EXISTS app_all ON audit_events;
DROP POLICY IF EXISTS scope_own ON audit_events;
DROP POLICY IF EXISTS scope_add ON audit_events;
ALTER TABLE audit_events DISABLE ROW LEVEL SECURITY;
-- V0062
DROP TRIGGER tr_assets_inventory_event ON assets;
DROP TRIGGER tr_assets_inventory_event_status ON assets;
DROP TABLE asset_daily_snapshots, asset_snapshot_runs, asset_inventory_events, inventory_event_holds;
DROP INDEX ix_assets_merged_into, ix_assets_replaced_by, ix_asset_identifiers_asset;
DROP FUNCTION apply_snapshot_policies(text), asset_snapshot_run_guard(), asset_daily_snapshot_guard(), asset_inventory_event(), asset_inventory_movements(timestamptz, timestamptz), asset_inventory_events_since(),
    inventory_event_retention_days(), inventory_event_hold_guard(), inventory_event_held(uuid, timestamptz), asset_inventory_event_guard(), purge_inventory_events(), reactivate_after_hours(),
    request_asset_snapshot_recovery(date, uuid, text), purge_asset_snapshots(), asset_snapshot_retention_days();
DELETE FROM schema_migrations WHERE version IN (62, 63, 64);
COMMIT;
```

- Make a backup first. The block deletes the recorded dates, the inventory events and their holds, because it removes their tables.
- The history of deleted devices stays. The old program version has to be installed with it.
- A test runs this block on a complete database and then the update again.

## 7. File register

Milestone 1 (commits `ca0f795` to `910e898`) and milestone 2 (`571f35d` to `e3bd6ef`).

| Area | New | Changed |
| --- | --- | --- |
| Database | `V0063__lifecycle_evidence.sql`, `V0064__asset_snapshot_engine.sql` | |
| Infrastructure | `Snapshots/AssetSnapshotStore.cs` | `Database/SqlMigrator.cs`, `DependencyInjection.cs`, `Identity/AssetIdentityStore.cs`, `Inventory/DuplicateAssets.cs`, `Lifecycle/LifecycleStore.cs` |
| API | `Endpoints/AssetSnapshotEndpoints.cs` | `AssetEndpoints.cs`, `LifecycleEndpoints.cs`, `LogEndpoints.cs`, `RequestContext.cs`, `Program.cs` |
| Worker and domain | `Handlers/AssetSnapshotHandler.cs` | `Housekeeping.cs`, `Program.cs`, `Workloads.cs` |
| Agents | | `Zentriq.Agent/AgentWorker.cs`, `Zentriq.Agent.Linux/Worker.cs`: one line each |
| Console | | `LifecycleDialogs.tsx`, `LifecyclePage.tsx`, `LifecyclePanel.tsx`: texts and the button of milestone 1. Nothing for snapshots |
| Tests | `AssetSnapshotEngineTests.cs`, `LifecycleEvidenceTests.cs`, `tests/real-agent/`, `tests/snapshots/` | `AssetReturnTests.cs`, `AssetSnapshotDbTests.cs`, `LifecycleTests.cs`, `tests/dashboards/server.py`, `lifecycle_check.py` |
| Build | | `.github/workflows/ci-quick.yml`: job `real-agents`; `.gitignore` |
| Documents | `asset-snapshots.md`, this document, closure report | `asset-lifecycle.md`, `log-retention.md`, `phase3.1-snapshot-database-design.md`, `phase3.1-privacy-and-retention.md`, `technical-debt.md` |

## 8. Commits

| Commit | Content |
| --- | --- |
| `ca0f795` | Milestone 1: `V0063`, lifecycle rules, protected evidence, scoped audit log |
| `f138031` | One record when a new device reports several times at once; agents without a network route |
| `a7e30c9` | Tests with real agents |
| `910e898` | Checks: room in the licence; test servers always stop |
| `571f35d` | Milestone 2: the engine, `V0064` |
| `06787dd` | Milestone 2: the API |
| `5db5975` | Milestone 2: tests |
| `e3bd6ef` | Tests: Windows agent state, time zone test, findings without CVE data |

Earlier commits of the branch: `7a70e58`, `cd9283c`, `bb33e57`, `0e3f11f`, `002bded`. Base: `0de9c16`.

## 9. Known limitations

- **Recovered dates** show devices, updates, vulnerabilities and scores of the day of the recovery. Only the movements are of the date itself.
- **Changes at midnight:** a change saved between midnight and the recording, about two minutes later, is in the state figures of the old date and in the movements of the new one. The job log reports the difference.
- **If the recording is late** (up to 12 hours), the state figures are those of the later time, see `takenAt`. The date is still `ORIGINAL`, as approved.
- **First date:** its movements are null, because the events began in the middle of it.
- **No history before the update.** Trends need some weeks of dates.
- **Direct changes in the database** by its owner with the guards switched off cannot be prevented.
- **Restoring older backups** is still open: [TD-1](technical-debt.md).
- **Not tested:** more than 20,000 devices, and a Windows server with the Worker over several real nights.
