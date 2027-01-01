-- V0063 (Phase 3.1, milestone 1): the return of retired devices, and the protection of lifecycle history and disposal evidence.
--  * A retired device that never stopped reporting stays retired. It may come back by itself only after it was really away
--    for the waiting time (at least 24 hours). Time in which Zentriq itself was not running does not count as absence.
--  * asset_lifecycle_events can only be added to, by whoever writes. It outlives the device. A merge assigns the entries to
--    the kept record and notes where they came from. Nothing deletes entries: a retention needs its own approval.
--  * A disposed device cannot be deleted, and disposal details that are changed later stay in the history.
--  * Users limited to part of the devices see only their own entries of the audit log.

SET search_path = zentriq, public;

-- ---- Was the device away? -------------------------------------------------------------------------------------------------
-- Times in which the worker did not run, noted when it starts again (Housekeeping).
CREATE TABLE service_outages (
    started_at  timestamptz PRIMARY KEY,
    ended_at    timestamptz NOT NULL,
    CHECK (ended_at > started_at)
);
COMMENT ON TABLE service_outages IS 'Times in which Zentriq was not running. A device that could not report in them was not away.';

-- One row per retired device that had contact since its retirement. Rows from an earlier retirement are older than
-- assets.retired_at and do not count.
CREATE TABLE retired_device_contacts (
    device_id        uuid PRIMARY KEY REFERENCES assets(id) ON DELETE CASCADE,
    last_contact_at  timestamptz NOT NULL,
    returned_at      timestamptz                -- first contact after the latest absence of at least the waiting time
);
COMMENT ON TABLE retired_device_contacts IS 'Contact with retired devices: tells a device that was never switched off from one that was away and came back.';

-- At least 24 hours, whatever is saved.
CREATE OR REPLACE FUNCTION reactivate_after_hours() RETURNS integer LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT COALESCE((SELECT CASE WHEN jsonb_typeof(value) = 'number' THEN GREATEST(24, LEAST((value #>> '{}')::numeric, 8760))::integer END
                       FROM system_settings WHERE key = 'lifecycle.reactivate_after_hours'), 24)
$$;

-- Time between two contacts in which Zentriq was running and could have heard the device.
CREATE FUNCTION device_absence(p_from timestamptz, p_to timestamptz) RETURNS interval LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT (p_to - p_from)
         - COALESCE((SELECT sum(LEAST(o.ended_at, p_to) - GREATEST(o.started_at, p_from)) FROM service_outages o WHERE o.started_at < p_to AND o.ended_at > p_from), interval '0')
         -- The worker has not reported back yet: an outage that is not noted so far.
         - COALESCE((SELECT p_to - GREATEST(max(h.last_beat_at), p_from) FROM worker_heartbeats h HAVING max(h.last_beat_at) < p_to - interval '10 minutes'), interval '0')
$$;

-- Every contact with a retired device. p_previous: last contact the caller knows of.
CREATE FUNCTION note_retired_contact(p_asset uuid, p_previous timestamptz) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = zentriq, pg_temp AS $$
DECLARE retired timestamptz; seen timestamptz; c retired_device_contacts%ROWTYPE; previous timestamptz;
BEGIN
    SELECT retired_at, last_seen_at INTO retired, seen FROM assets WHERE id = p_asset AND status = 'retired';
    IF NOT FOUND THEN RETURN; END IF;
    INSERT INTO retired_device_contacts (device_id, last_contact_at) VALUES (p_asset, '-infinity') ON CONFLICT (device_id) DO NOTHING;
    SELECT * INTO c FROM retired_device_contacts WHERE device_id = p_asset FOR UPDATE;
    previous := GREATEST(retired, seen, p_previous, NULLIF(c.last_contact_at, '-infinity'));
    UPDATE retired_device_contacts
       SET last_contact_at = now(),
           returned_at = CASE WHEN device_absence(previous, now()) >= make_interval(hours => reactivate_after_hours()) THEN now()
                              WHEN c.returned_at >= COALESCE(retired, '-infinity') THEN c.returned_at END
     WHERE device_id = p_asset;
END $$;
REVOKE ALL ON FUNCTION note_retired_contact(uuid, timestamptz) FROM PUBLIC;   -- the application role gets it below

-- Agents check in far more often than they send an inventory, so the check-in decides whether the device was away.
CREATE FUNCTION agent_contact() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = zentriq, pg_temp AS $$
BEGIN
    IF TG_RELID <> 'zentriq.agent_registrations'::regclass THEN RAISE EXCEPTION 'agent_contact() belongs to zentriq.agent_registrations only.' USING ERRCODE = '42501'; END IF;
    PERFORM note_retired_contact(NEW.asset_id, OLD.last_checkin_at);
    RETURN NULL;
END $$;
CREATE TRIGGER tr_agent_registrations_contact AFTER UPDATE OF last_checkin_at ON agent_registrations
    FOR EACH ROW WHEN (NEW.asset_id IS NOT NULL AND NEW.status = 'active' AND NEW.last_checkin_at IS DISTINCT FROM OLD.last_checkin_at)
    EXECUTE FUNCTION agent_contact();

-- ---- Lifecycle history ----------------------------------------------------------------------------------------------------
-- No foreign key any more: the history outlives the device, like asset_inventory_events.
ALTER TABLE asset_lifecycle_events DROP CONSTRAINT asset_lifecycle_events_asset_id_fkey;
ALTER TABLE asset_lifecycle_events ADD COLUMN origin_asset_id uuid;
COMMENT ON COLUMN asset_lifecycle_events.origin_asset_id IS 'The record the entry was written for, when that record was merged into asset_id. Null: asset_id itself.';
COMMENT ON TABLE asset_lifecycle_events IS 'Lifecycle history. Entries are added, never changed or deleted; merging devices only assigns them to the kept record.';

CREATE FUNCTION asset_lifecycle_event_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
BEGIN
    -- Only from the merge trigger below: another device, with the origin noted, and nothing else.
    IF TG_OP = 'UPDATE' AND pg_trigger_depth() > 1 AND NEW.asset_id <> OLD.asset_id
       AND NEW.origin_asset_id = COALESCE(OLD.origin_asset_id, OLD.asset_id)
       AND EXISTS (SELECT 1 FROM assets a WHERE a.id = OLD.asset_id AND a.status = 'duplicate' AND a.merged_into = NEW.asset_id)
       AND (to_jsonb(NEW) - 'asset_id' - 'origin_asset_id') = (to_jsonb(OLD) - 'asset_id' - 'origin_asset_id') THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'zentriq: % on % is not permitted', TG_OP, TG_TABLE_NAME USING ERRCODE = 'insufficient_privilege';
END $$;
CREATE TRIGGER tr_asset_lifecycle_events_guard BEFORE UPDATE OR DELETE ON asset_lifecycle_events FOR EACH ROW EXECUTE FUNCTION asset_lifecycle_event_guard();
CREATE TRIGGER tr_asset_lifecycle_events_no_truncate BEFORE TRUNCATE ON asset_lifecycle_events FOR EACH STATEMENT EXECUTE FUNCTION forbid_change();

CREATE FUNCTION asset_lifecycle_merge() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = zentriq, pg_temp AS $$
BEGIN
    IF TG_RELID <> 'zentriq.assets'::regclass THEN RAISE EXCEPTION 'asset_lifecycle_merge() belongs to zentriq.assets only.' USING ERRCODE = '42501'; END IF;
    UPDATE asset_lifecycle_events SET asset_id = NEW.merged_into, origin_asset_id = COALESCE(origin_asset_id, asset_id) WHERE asset_id = NEW.id;
    RETURN NULL;
END $$;
CREATE TRIGGER tr_assets_lifecycle_merge AFTER UPDATE OF status ON assets
    FOR EACH ROW WHEN (NEW.status = 'duplicate' AND OLD.status <> 'duplicate' AND NEW.merged_into IS NOT NULL)
    EXECUTE FUNCTION asset_lifecycle_merge();

-- ---- Disposal evidence ----------------------------------------------------------------------------------------------------
-- The details of a disposal as they were, whenever they are changed: corrected, or overwritten by a second disposal.
CREATE FUNCTION disposal_evidence() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
BEGIN
    INSERT INTO zentriq.asset_lifecycle_events (asset_id, actor, kind, from_stage, to_stage, from_status, to_status, reason, detail)
    VALUES (OLD.asset_id, COALESCE(NEW.updated_by, 'system'), 'updated', OLD.stage, NEW.stage, OLD.status, NEW.status, 'Disposal details changed; the earlier ones are kept here',
            jsonb_build_object('previousDisposal', jsonb_strip_nulls(jsonb_build_object('disposedOn', OLD.disposed_on, 'method', OLD.disposal_method, 'vendor', OLD.disposal_vendor, 'value', OLD.disposal_value,
                'sanitization', OLD.sanitization_method, 'sanitizedBy', OLD.sanitized_by, 'sanitizedOn', OLD.sanitized_on, 'certificate', OLD.certificate_ref))));
    RETURN NULL;
END $$;
CREATE TRIGGER tr_asset_lifecycle_disposal AFTER UPDATE ON asset_lifecycle FOR EACH ROW
    WHEN (num_nonnulls(OLD.disposed_on, OLD.disposal_vendor, OLD.sanitization_method, OLD.sanitized_by, OLD.sanitized_on, OLD.certificate_ref) > 0
          AND (OLD.disposed_on, OLD.disposal_method, OLD.disposal_vendor, OLD.disposal_value, OLD.sanitization_method, OLD.sanitized_by, OLD.sanitized_on, OLD.certificate_ref)
              IS DISTINCT FROM (NEW.disposed_on, NEW.disposal_method, NEW.disposal_vendor, NEW.disposal_value, NEW.sanitization_method, NEW.sanitized_by, NEW.sanitized_on, NEW.certificate_ref))
    EXECUTE FUNCTION disposal_evidence();

CREATE FUNCTION asset_disposed_guard() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = zentriq, pg_temp AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM asset_lifecycle WHERE asset_id = OLD.id AND stage = 'disposed') THEN
        RAISE EXCEPTION 'The device is disposed. Its record is the evidence of the disposal and cannot be deleted.' USING ERRCODE = 'ZQ003';
    END IF;
    RETURN OLD;
END $$;
CREATE TRIGGER tr_assets_disposed_guard BEFORE DELETE ON assets FOR EACH ROW EXECUTE FUNCTION asset_disposed_guard();

-- ---- Access ---------------------------------------------------------------------------------------------------------------
-- audit_chain and purge_audit_events run as the owner and still see everything.
ALTER TABLE audit_events ENABLE ROW LEVEL SECURITY;

-- Called by the migrator after apply_snapshot_policies.
CREATE FUNCTION apply_evidence_policies(app_role text) RETURNS void LANGUAGE plpgsql AS $fn$
DECLARE
    scoped text := app_role || '_scoped';
    has_scoped boolean := EXISTS (SELECT 1 FROM pg_roles WHERE rolname = app_role || '_scoped');
    r text;
BEGIN
    EXECUTE 'ALTER TABLE zentriq.audit_events ENABLE ROW LEVEL SECURITY';
    EXECUTE 'DROP POLICY IF EXISTS app_all ON zentriq.audit_events';
    EXECUTE format('CREATE POLICY app_all ON zentriq.audit_events TO %I USING (true) WITH CHECK (true)', app_role);
    EXECUTE 'DROP POLICY IF EXISTS scope_own ON zentriq.audit_events';
    EXECUTE 'DROP POLICY IF EXISTS scope_add ON zentriq.audit_events';
    IF has_scoped THEN
        EXECUTE format('CREATE POLICY scope_own ON zentriq.audit_events FOR SELECT TO %I USING (actor_id = zentriq.scope_user())', scoped);
        EXECUTE format('CREATE POLICY scope_add ON zentriq.audit_events FOR INSERT TO %I WITH CHECK (true)', scoped);
    END IF;
    FOREACH r IN ARRAY CASE WHEN has_scoped THEN ARRAY[app_role, scoped] ELSE ARRAY[app_role] END LOOP
        EXECUTE format('REVOKE UPDATE, DELETE, TRUNCATE ON zentriq.asset_lifecycle_events FROM %I', r);
        EXECUTE format('REVOKE DELETE, TRUNCATE ON zentriq.asset_lifecycle FROM %I', r);          -- goes only with its device
        EXECUTE format('REVOKE INSERT, UPDATE, DELETE ON zentriq.retired_device_contacts FROM %I', r);
        EXECUTE format('REVOKE UPDATE, DELETE ON zentriq.service_outages FROM %I', r);
        EXECUTE format('GRANT EXECUTE ON FUNCTION zentriq.note_retired_contact(uuid, timestamptz) TO %I', r);
    END LOOP;
    IF has_scoped THEN EXECUTE format('REVOKE ALL ON zentriq.service_outages, zentriq.retired_device_contacts, zentriq.log_archives FROM %I', scoped); END IF;
END $fn$;
