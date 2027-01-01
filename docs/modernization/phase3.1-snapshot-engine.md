# Daily asset snapshots: the engine

## Way back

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
