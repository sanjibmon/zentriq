-- V0060 (build 177): agent health and inventory synchronisation.
--  * health / health_reported_at: the report the agent sends with each check-in (last inventory run and upload, offline
--    buffer, memory, free space, log warnings and errors, device clock).
--  * last_inventory_result / _error / _result_at / _bytes: what the server did with the last inventory upload.
--  * health_status / health_changed_at: the last evaluated status (healthy, warning, unhealthy), for the audit trail.

SET search_path = zentriq, public;

ALTER TABLE agent_registrations
    ADD COLUMN IF NOT EXISTS health jsonb,
    ADD COLUMN IF NOT EXISTS health_reported_at timestamptz,
    ADD COLUMN IF NOT EXISTS last_inventory_result text CHECK (last_inventory_result IN ('ok','rejected','invalid')),
    ADD COLUMN IF NOT EXISTS last_inventory_error text,
    ADD COLUMN IF NOT EXISTS last_inventory_result_at timestamptz,
    ADD COLUMN IF NOT EXISTS last_inventory_bytes integer,
    ADD COLUMN IF NOT EXISTS health_status text,
    ADD COLUMN IF NOT EXISTS health_changed_at timestamptz;
