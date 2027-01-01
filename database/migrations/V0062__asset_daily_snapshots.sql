-- V0062 (Phase 3.1, milestone 1): daily asset snapshots, the database part. Nothing calculates snapshots yet.
--  * asset_inventory_events: one row each time a device enters or leaves the active inventory (created, retired, replaced,
--    reactivated, merged, excluded, deleted), written by two triggers on assets in the same transaction. Kept 400 days by
--    default, unless a legal hold or an exception (inventory_event_holds) says longer.
--  * asset_snapshot_runs: one row per reporting date with its state (running, completed, failed, missed), attempts, the
--    last error and, for a recovered date, who asked for it and why.
--  * asset_daily_snapshots: the figures of a completed date for each combination of department, location, category and
--    system family. Department and location names are kept as they were on that date.
-- Rules the database enforces itself, whoever writes:
--  * The limits of a date follow from the date and the reporting time zone. A date can be recorded from its end until 12
--    hours later; after that it can only be marked as missed.
--  * A completed date is final. Rows exist only for completed dates, and their sums must match the run and the events.
--  * A missed date of the last 7 days is recorded later only after a recovery request with a user and a reason. Every row
--    of it says RECOVERED; the database sets this, not the caller.
--  * A figure that was not measured is null, never 0.
-- The table assets gets two triggers and two indexes, asset_identifiers one index. Devices that were retired without their
-- lifecycle stage get the stage. kpi_snapshots stays as it is.

SET search_path = zentriq, public;

-- ---- Inventory events -----------------------------------------------------------------------------------------------------
CREATE TABLE asset_inventory_events (
    id              bigserial   PRIMARY KEY,
    occurred_at     timestamptz NOT NULL DEFAULT clock_timestamp(),
    event_type      text        NOT NULL CHECK (event_type IN ('created','retired','replaced','reactivated','merged','excluded','deleted')),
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
    -- Who did it. Never a name or an address: only the ID of the user, which means nothing outside this database.
    actor_kind      text        NOT NULL CHECK (actor_kind IN ('user','system','unknown')),
    actor_id        uuid,                       -- users.id. No foreign key: a deleted user leaves an ID without a person
    application     text,                       -- application_name of the connection
    CHECK ((actor_kind = 'user') = (actor_id IS NOT NULL)),
    CHECK ((event_type = 'created') = (from_status IS NULL)),
    CHECK ((event_type = 'deleted') = (to_status IS NULL)),
    -- A device that had already been retired can still be linked to its replacement; nothing else repeats a status.
    CHECK (event_type = 'replaced' OR from_status IS DISTINCT FROM to_status)
);
COMMENT ON TABLE asset_inventory_events IS 'Devices entering and leaving the active inventory. Written only by the triggers on assets; never changed, deleted only by the retention.';
CREATE INDEX ix_asset_inventory_events_time ON asset_inventory_events (occurred_at);
CREATE INDEX ix_asset_inventory_events_device ON asset_inventory_events (device_id, id);

-- Runs with the rights of the schema owner, so that every way of changing a device is recorded, also by users limited to
-- part of the devices, while no program can write events itself. An error here undoes the change of the device as well.
CREATE FUNCTION asset_inventory_event() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = zentriq, pg_temp AS $$
DECLARE
    a    assets%ROWTYPE;
    kind text;
    rel  uuid;
    act  text := NULLIF(btrim(current_setting('zentriq.actor', true)), '');   -- a sign-in name, or "system:..." (InventoryActor)
    usr  uuid;
BEGIN
    -- Otherwise anybody could forge events by putting this function on a temporary table of their own.
    IF TG_RELID <> 'zentriq.assets'::regclass THEN
        RAISE EXCEPTION 'asset_inventory_event() belongs to zentriq.assets only.' USING ERRCODE = '42501';
    END IF;
    IF TG_OP = 'INSERT' THEN
        a := NEW; kind := 'created';
    ELSIF TG_OP = 'DELETE' THEN
        a := OLD; kind := 'deleted';
    ELSE
        a := NEW;
        IF NEW.replaced_by IS DISTINCT FROM OLD.replaced_by THEN rel := NEW.replaced_by; END IF;
        kind := CASE WHEN NEW.status IS DISTINCT FROM OLD.status AND NEW.status <> 'retired'
                     THEN CASE NEW.status WHEN 'active' THEN 'reactivated' WHEN 'duplicate' THEN 'merged' ELSE 'excluded' END
                     WHEN rel IS NOT NULL THEN 'replaced' ELSE 'retired' END;
        IF kind = 'merged' THEN rel := NEW.merged_into; END IF;
    END IF;
    -- A deleted device under a legal hold stays: what belongs to it in the database would be deleted with it.
    IF TG_OP = 'DELETE' AND EXISTS (SELECT 1 FROM inventory_event_holds h WHERE h.kind = 'legal_hold' AND h.released_at IS NULL AND (h.device_id IS NULL OR h.device_id = OLD.id)) THEN
        RAISE EXCEPTION 'The device is under a legal hold and cannot be deleted.' USING ERRCODE = 'ZQ002';
    END IF;
    IF act NOT LIKE 'system%' THEN SELECT id INTO usr FROM users WHERE lower(email) = lower(act); END IF;
    IF act IS NULL THEN usr := scope_user(); END IF;   -- a limited user
    INSERT INTO asset_inventory_events (event_type, device_id, from_status, to_status, related_id, department_id, department_name, location_id, location_name,
                                        category, os_family, asset_source, actor_kind, actor_id, application)
    VALUES (kind, a.id, CASE WHEN TG_OP <> 'INSERT' THEN OLD.status END, CASE WHEN TG_OP <> 'DELETE' THEN NEW.status END, rel,
            a.department_id, (SELECT name FROM departments WHERE id = a.department_id), a.location_id, (SELECT name FROM locations WHERE id = a.location_id),
            a.category, COALESCE(a.os_family, 'unknown'), a.source,
            CASE WHEN usr IS NOT NULL THEN 'user' WHEN act LIKE 'system%' THEN 'system' ELSE 'unknown' END, usr, NULLIF(current_setting('application_name', true), ''));
    RETURN NULL;
END $$;
-- Two triggers that never fire for the same operation, so one change gives one event.
CREATE TRIGGER tr_assets_inventory_event AFTER INSERT OR DELETE ON assets
    FOR EACH ROW EXECUTE FUNCTION asset_inventory_event();
CREATE TRIGGER tr_assets_inventory_event_status AFTER UPDATE OF status, replaced_by ON assets
    FOR EACH ROW WHEN (OLD.status IS DISTINCT FROM NEW.status OR (NEW.replaced_by IS NOT NULL AND NEW.replaced_by IS DISTINCT FROM OLD.replaced_by))
    EXECUTE FUNCTION asset_inventory_event();

-- ---- Retention of the events: 400 days, longer under a legal hold or a documented exception -------------------------------
-- Setting logs.settings / inventoryRetentionDays (Audit Logs > Retention & export). At least 366 days: rule 8(3) of India's
-- Digital Personal Data Protection Rules, 2025 asks for logs of the processing of personal data to be kept for one year.
CREATE FUNCTION inventory_event_retention_days() RETURNS integer LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT GREATEST(366, COALESCE((SELECT CASE WHEN jsonb_typeof(value -> 'inventoryRetentionDays') = 'number' THEN LEAST((value ->> 'inventoryRetentionDays')::numeric, 3650)::integer END
                                     FROM system_settings WHERE key = 'logs.settings'), 400))
$$;

CREATE TABLE inventory_event_holds (
    id              uuid        PRIMARY KEY DEFAULT gen_random_uuid(),
    -- legal_hold: until it is released; devices it covers cannot be deleted either. exception: until keep_until.
    kind            text        NOT NULL CHECK (kind IN ('legal_hold','exception')),
    reason          text        NOT NULL CHECK (length(btrim(reason)) BETWEEN 5 AND 1000),
    reference       text        CHECK (length(reference) <= 200),     -- case or document number
    device_id       uuid,                                             -- null: all devices. No foreign key
    event_from      timestamptz,                                      -- null: no limit
    event_to        timestamptz,
    keep_until      date,
    created_at      timestamptz NOT NULL DEFAULT now(),
    created_by      uuid        NOT NULL,
    released_at     timestamptz,
    released_by     uuid,
    release_reason  text        CHECK (length(btrim(release_reason)) BETWEEN 5 AND 1000),
    CHECK ((kind = 'exception') = (keep_until IS NOT NULL)),
    CHECK (event_to > event_from),
    CHECK (num_nonnulls(released_at, released_by, release_reason) IN (0, 3))
);
COMMENT ON TABLE inventory_event_holds IS 'Legal holds and documented exceptions from the retention of asset_inventory_events. Never deleted; released once.';
CREATE INDEX ix_inventory_event_holds_active ON inventory_event_holds (device_id) WHERE released_at IS NULL;

CREATE FUNCTION inventory_event_hold_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.released_at IS NOT NULL OR NEW.keep_until <= now()::date THEN
            RAISE EXCEPTION 'A hold starts unreleased and ends in the future.' USING ERRCODE = 'ZQ001';
        END IF;
        NEW.created_at := now();
        RETURN NEW;
    END IF;
    IF TG_OP = 'UPDATE' AND OLD.released_at IS NULL AND NEW.released_at IS NOT NULL
       AND (NEW.id, NEW.kind, NEW.reason, NEW.reference, NEW.device_id, NEW.event_from, NEW.event_to, NEW.keep_until, NEW.created_at, NEW.created_by)
           IS NOT DISTINCT FROM (OLD.id, OLD.kind, OLD.reason, OLD.reference, OLD.device_id, OLD.event_from, OLD.event_to, OLD.keep_until, OLD.created_at, OLD.created_by) THEN
        NEW.released_at := now();
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'A hold can only be released, once. It cannot be changed or deleted.' USING ERRCODE = 'ZQ001';
END $$;
CREATE TRIGGER tr_inventory_event_holds_guard BEFORE INSERT OR UPDATE OR DELETE ON inventory_event_holds FOR EACH ROW EXECUTE FUNCTION inventory_event_hold_guard();
CREATE TRIGGER tr_inventory_event_holds_no_truncate BEFORE TRUNCATE ON inventory_event_holds FOR EACH STATEMENT EXECUTE FUNCTION forbid_change();

CREATE FUNCTION inventory_event_held(p_device uuid, p_at timestamptz) RETURNS boolean LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT EXISTS (SELECT 1 FROM inventory_event_holds h
                    WHERE h.released_at IS NULL AND (h.keep_until IS NULL OR h.keep_until >= now()::date)
                      AND (h.device_id IS NULL OR h.device_id = p_device)
                      AND (h.event_from IS NULL OR p_at >= h.event_from) AND (h.event_to IS NULL OR p_at < h.event_to))
$$;

-- Whoever deletes, and however: only events past the retention and under no hold.
CREATE FUNCTION asset_inventory_event_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
BEGIN
    IF TG_OP = 'DELETE' AND OLD.occurred_at < now() - make_interval(days => inventory_event_retention_days()) AND NOT inventory_event_held(OLD.device_id, OLD.occurred_at) THEN
        RETURN OLD;
    END IF;
    RAISE EXCEPTION 'zentriq: % on % is not permitted', TG_OP, TG_TABLE_NAME USING ERRCODE = 'insufficient_privilege';
END $$;
CREATE TRIGGER tr_asset_inventory_events_immutable BEFORE UPDATE OR DELETE ON asset_inventory_events FOR EACH ROW EXECUTE FUNCTION asset_inventory_event_guard();
CREATE TRIGGER tr_asset_inventory_events_no_truncate BEFORE TRUNCATE ON asset_inventory_events FOR EACH STATEMENT EXECUTE FUNCTION forbid_change();

-- Called by the maintenance task as the schema owner, like purge_audit_events. Whole days, so at most once a day there is
-- something to do. The audit log keeps the proof: until when, how many, and how many a hold kept.
CREATE FUNCTION purge_inventory_events() RETURNS bigint LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE
    days integer := inventory_event_retention_days();
    cutoff timestamptz := (date_trunc('day', now() AT TIME ZONE 'UTC') - make_interval(days => days)) AT TIME ZONE 'UTC';
    n bigint; kept bigint;
BEGIN
    LOCK TABLE inventory_event_holds IN SHARE MODE;   -- a hold that is being saved right now counts
    DELETE FROM asset_inventory_events e WHERE e.occurred_at < cutoff AND NOT inventory_event_held(e.device_id, e.occurred_at);
    GET DIAGNOSTICS n = ROW_COUNT;
    IF n > 0 THEN
        SELECT count(*) INTO kept FROM asset_inventory_events WHERE occurred_at < cutoff;
        INSERT INTO audit_events (actor_name, action, target, outcome, detail)
        VALUES ('Zentriq maintenance', 'inventory_events.purged', 'inventory events', 'Success', jsonb_build_object('before', cutoff, 'rows', n, 'retentionDays', days, 'keptByHold', kept));
    END IF;
    RETURN n;
END $$;
REVOKE ALL ON FUNCTION purge_inventory_events() FROM PUBLIC;

-- Since when events are complete. Movements before it are unknown and are never estimated.
CREATE FUNCTION asset_inventory_events_since() RETURNS timestamptz LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT applied_at FROM schema_migrations WHERE version = 62
$$;

-- Movements in a period (from included, to excluded). Every device counts at most once: its state before the first event is
-- compared with the state after the last one. Left for good: the last departure decides how. So a device that was retired
-- and then deleted is retired, one that came back on the same date is nothing, and deleting a retired record changes nothing.
CREATE FUNCTION asset_inventory_movements(p_from timestamptz, p_to timestamptz)
RETURNS TABLE (department_id uuid, department_name text, location_id uuid, location_name text, category text, os_family text,
               added integer, reactivated integer, newly_retired integer, removed_merged integer, removed_deleted integer, removed_other integer)
LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    WITH device AS (
        SELECT e.device_id,
               (array_agg(e.from_status ORDER BY e.id))[1]    AS before,
               (array_agg(e.to_status ORDER BY e.id DESC))[1] AS after,
               max(e.id) FILTER (WHERE e.from_status IS DISTINCT FROM 'active' AND e.to_status = 'active') AS entered,
               max(e.id) FILTER (WHERE e.from_status = 'active' AND e.to_status IS DISTINCT FROM 'active') AS departed
          FROM asset_inventory_events e WHERE e.occurred_at >= p_from AND e.occurred_at < p_to GROUP BY e.device_id),
    moved AS (
        SELECT before, CASE WHEN after = 'active' THEN entered ELSE departed END AS id, after IS NOT DISTINCT FROM 'active' AS came
          FROM device WHERE (before IS NOT DISTINCT FROM 'active') <> (after IS NOT DISTINCT FROM 'active'))
    SELECT e.department_id, e.department_name, e.location_id, e.location_name, e.category, e.os_family,
           (count(*) FILTER (WHERE m.came AND m.before IS NULL))::integer,
           (count(*) FILTER (WHERE m.came AND m.before IS NOT NULL))::integer,
           (count(*) FILTER (WHERE NOT m.came AND e.to_status = 'retired'))::integer,
           (count(*) FILTER (WHERE NOT m.came AND e.to_status = 'duplicate'))::integer,
           (count(*) FILTER (WHERE NOT m.came AND e.to_status IS NULL))::integer,
           (count(*) FILTER (WHERE NOT m.came AND e.to_status = 'excluded'))::integer
      FROM moved m JOIN asset_inventory_events e ON e.id = m.id
     GROUP BY 1, 2, 3, 4, 5, 6
$$;

-- ---- Snapshots ------------------------------------------------------------------------------------------------------------
CREATE TABLE asset_snapshot_runs (
    day                     date PRIMARY KEY,
    status                  text        NOT NULL CHECK (status IN ('running','completed','failed','missed')),
    -- Set by the guard when the date is completed. RECOVERED: the state of the devices is from the recovery, not from the date.
    classification          text        CHECK (classification IN ('ORIGINAL','RECOVERED')),
    -- Version of the rules by which the figures are calculated.
    definition              smallint    NOT NULL DEFAULT 1 CHECK (definition > 0),
    -- IANA name. What follows up to events_from is calculated by the guard; values sent by a client are replaced.
    time_zone               text        NOT NULL,
    period_start            timestamptz NOT NULL,
    period_end              timestamptz NOT NULL,
    deadline_at             timestamptz NOT NULL,
    -- The time zone was changed: the date starts where the one before ended and is longer or shorter than usual.
    is_transition           boolean     NOT NULL DEFAULT false,
    events_from             timestamptz,                            -- later than period_start: the movements of the date are unknown
    attempts                integer     NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    started_at              timestamptz,
    finished_at             timestamptz,
    last_error              text        CHECK (length(last_error) <= 4000),
    missed_at               timestamptz,
    -- When the state of the devices was read. Later than deadline_at for a recovered date.
    taken_at                timestamptz,
    devices                 integer     CHECK (devices >= 0),       -- control total: active devices
    row_count               integer     CHECK (row_count >= 0),
    duration_ms             integer     CHECK (duration_ms >= 0),
    baseline_id             uuid,                                   -- security baseline of the scores (no foreign key: history)
    vuln_checked_at         timestamptz,                            -- last evaluation of vulnerabilities; null: never
    score_checked_at        timestamptz,                            -- last evaluation of the security baseline; null: never
    recovery_requested_at   timestamptz,
    recovery_requested_by   uuid,                                   -- users.id, no foreign key
    recovery_reason         text        CHECK (length(btrim(recovery_reason)) BETWEEN 5 AND 500),
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now(),
    CHECK (period_end > period_start AND deadline_at - period_end = interval '12 hours'),
    CHECK (status <> 'completed' OR (taken_at IS NOT NULL AND finished_at IS NOT NULL AND devices IS NOT NULL AND row_count IS NOT NULL)),
    CHECK (status = 'completed' OR (taken_at IS NULL AND devices IS NULL AND row_count IS NULL)),
    CHECK (status <> 'failed' OR last_error IS NOT NULL),
    CHECK (status <> 'missed' OR missed_at IS NOT NULL),
    CHECK (num_nonnulls(recovery_requested_at, recovery_requested_by, recovery_reason) IN (0, 3)),
    CHECK ((status = 'completed') = (classification IS NOT NULL)),
    CHECK ((classification = 'RECOVERED') = (recovery_requested_at IS NOT NULL)),
    UNIQUE (day, classification)
);
COMMENT ON TABLE asset_snapshot_runs IS 'Daily asset snapshots: state of each reporting date. Completed dates are final.';
CREATE INDEX ix_asset_snapshot_runs_open ON asset_snapshot_runs (status, day) WHERE status <> 'completed';

CREATE TABLE asset_daily_snapshots (
    day                   date    NOT NULL,
    -- In every row, so that no query can take a recovered date for an original one. Set by the guard.
    classification        text    NOT NULL,
    -- No foreign keys: deleting a department or location must not change the past. Null: not assigned.
    department_id         uuid,
    department_name       text,
    location_id           uuid,
    location_name         text,
    category              text    NOT NULL CHECK (category IN ('endpoint','server','network_device','printer','iot','virtual_host','other')),
    os_family             text    NOT NULL CHECK (os_family IN ('windows','linux','macos','network','other','unknown')),
    -- State at taken_at: active devices. Sums only: a percentage or an average is calculated from its two parts when it is shown.
    devices               integer NOT NULL CHECK (devices >= 0),
    not_deployed          integer NOT NULL CHECK (not_deployed >= 0),          -- planned, on order or in stock
    missing               integer NOT NULL CHECK (missing >= 0),
    with_agent            integer NOT NULL CHECK (with_agent BETWEEN 0 AND devices),
    inventoried           integer NOT NULL CHECK (inventoried BETWEEN 0 AND devices),
    seen_7d               integer NOT NULL CHECK (seen_7d BETWEEN 0 AND devices),
    patch_capable         integer NOT NULL CHECK (patch_capable BETWEEN 0 AND devices),
    patch_scanned         integer NOT NULL CHECK (patch_scanned BETWEEN 0 AND patch_capable),
    patch_compliant       integer CHECK (patch_compliant BETWEEN 0 AND patch_scanned),          -- null: nothing scanned
    vuln_assessable       integer NOT NULL CHECK (vuln_assessable BETWEEN 0 AND devices),       -- with a software inventory
    vuln_open_findings    integer CHECK (vuln_open_findings >= 0),                              -- null: never evaluated
    vuln_critical_devices integer CHECK (vuln_critical_devices BETWEEN 0 AND devices),          -- null: never evaluated
    score_devices         integer CHECK (score_devices BETWEEN 0 AND devices),                  -- null: never evaluated
    score_sum             integer,                                                              -- null: no device with a score
    encryption_on         integer NOT NULL CHECK (encryption_on >= 0),                          -- Windows devices with an inventory
    encryption_off        integer NOT NULL CHECK (encryption_off >= 0),
    encryption_unknown    integer NOT NULL CHECK (encryption_unknown >= 0),
    -- State at taken_at: all records with the status retired. Not part of devices, and not a count of retirements.
    retired_population    integer NOT NULL CHECK (retired_population >= 0),
    -- Movements within the date, from asset_inventory_events (asset_inventory_movements). Null: not recorded for the whole date.
    added                 integer CHECK (added >= 0),
    reactivated           integer CHECK (reactivated >= 0),                                     -- retired before, in service again
    newly_retired         integer CHECK (newly_retired >= 0),                                   -- formally retired or replaced
    removed_merged        integer CHECK (removed_merged >= 0),                                  -- removed = the sum of these three
    removed_deleted       integer CHECK (removed_deleted >= 0),
    removed_other         integer CHECK (removed_other >= 0),
    -- Unfinished dates have no classification, so rows without their completed date cannot be committed.
    FOREIGN KEY (day, classification) REFERENCES asset_snapshot_runs (day, classification) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
    CHECK (num_nonnulls(added, reactivated, newly_retired, removed_merged, removed_deleted, removed_other) IN (0, 6)),
    CHECK (not_deployed + missing <= devices),
    CHECK (encryption_on + encryption_off + encryption_unknown <= devices),
    CHECK ((patch_compliant IS NULL) = (patch_scanned = 0)),
    CHECK ((vuln_open_findings IS NULL) = (vuln_critical_devices IS NULL)),
    CHECK ((score_sum IS NULL) = (COALESCE(score_devices, 0) = 0)),
    CHECK (score_sum IS NULL OR score_sum BETWEEN 0 AND 100 * score_devices),
    CHECK ((department_id IS NULL) = (department_name IS NULL) AND department_name IS DISTINCT FROM ''),
    CHECK ((location_id IS NULL) = (location_name IS NULL) AND location_name IS DISTINCT FROM '')
);
COMMENT ON TABLE asset_daily_snapshots IS 'Daily asset snapshots: sums per department, location, category and system family. Written once with their run.';
-- COALESCE, so that "not assigned" is unique as well. UNIQUE NULLS NOT DISTINCT needs PostgreSQL 15; Zentriq supports 14.
CREATE UNIQUE INDEX ux_asset_daily_snapshots ON asset_daily_snapshots (day,
    COALESCE(department_id, '00000000-0000-0000-0000-000000000000'::uuid), COALESCE(location_id, '00000000-0000-0000-0000-000000000000'::uuid), category, os_family);
CREATE INDEX ix_asset_daily_snapshots_department ON asset_daily_snapshots (department_id, day);
CREATE INDEX ix_asset_daily_snapshots_location ON asset_daily_snapshots (location_id, day);

-- ---- Retention ------------------------------------------------------------------------------------------------------------
-- Days a date is kept: setting snapshots.retention_days, 1100 without one, never less than 90.
CREATE FUNCTION asset_snapshot_retention_days() RETURNS integer LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT GREATEST(90, COALESCE((SELECT CASE WHEN jsonb_typeof(value) = 'number' THEN LEAST((value #>> '{}')::numeric, 36500)::integer END
                                    FROM system_settings WHERE key = 'snapshots.retention_days'), 1100))
$$;

-- Removes the dates past the retention with their rows; returns how many dates. Inventory events are kept.
CREATE FUNCTION purge_asset_snapshots() RETURNS integer LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE n integer;
BEGIN
    DELETE FROM asset_snapshot_runs WHERE day < (now() AT TIME ZONE time_zone)::date - asset_snapshot_retention_days();
    GET DIAGNOSTICS n = ROW_COUNT;
    RETURN n;
END $$;

-- ---- Recovery -------------------------------------------------------------------------------------------------------------
-- An administrator asks for a missed date of the last 7 days. It only records the request; the date stays missed until it
-- is recorded, which must happen within 24 hours. After that the request has to be made again.
-- Dates that were never due (before the feature existed) cannot be requested: there is nothing true to record for them.
CREATE FUNCTION request_asset_snapshot_recovery(p_day date, p_user uuid, p_reason text) RETURNS void
LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE r asset_snapshot_runs%ROWTYPE;
BEGIN
    SELECT * INTO r FROM asset_snapshot_runs WHERE day = p_day AND status = 'missed' FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'The snapshot of % is not marked as missed, so it cannot be recovered.', p_day USING ERRCODE = 'ZQ001';
    END IF;
    IF p_day < (now() AT TIME ZONE r.time_zone)::date - 7 THEN
        RAISE EXCEPTION 'The snapshot of % is more than 7 days old and cannot be recovered.', p_day USING ERRCODE = 'ZQ001';
    END IF;
    UPDATE asset_snapshot_runs
       SET recovery_requested_at = now(), recovery_requested_by = p_user, recovery_reason = btrim(p_reason)
     WHERE day = p_day;
END $$;

-- ---- Guards ---------------------------------------------------------------------------------------------------------------
CREATE FUNCTION asset_snapshot_run_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE
    s         record;
    m         record;
    midnight  timestamptz;
    neighbour timestamptz;
    known     boolean;
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.day >= (now() AT TIME ZONE OLD.time_zone)::date - asset_snapshot_retention_days() THEN
            RAISE EXCEPTION 'The snapshot of % is within the retention and cannot be deleted.', OLD.day USING ERRCODE = 'ZQ001';
        END IF;
        RETURN OLD;
    END IF;

    IF TG_OP = 'INSERT' THEN
        IF NEW.status NOT IN ('running','missed') OR NEW.classification IS NOT NULL OR NEW.recovery_requested_at IS NOT NULL THEN
            RAISE EXCEPTION 'A new snapshot date starts as running or missed.' USING ERRCODE = 'ZQ001';
        END IF;
        -- Full names only: PostgreSQL reads IST as the time of Israel, and "localtime" is whatever the server is set to.
        IF NOT (NEW.time_zone = 'UTC' OR (NEW.time_zone LIKE '%/%' AND NEW.time_zone !~ '^(posix|right)/'))
           OR NOT EXISTS (SELECT 1 FROM pg_timezone_names z WHERE z.name = NEW.time_zone) THEN
            RAISE EXCEPTION 'The time zone "%" is not known. Use a name such as Asia/Kolkata or UTC.', NEW.time_zone USING ERRCODE = '22023';
        END IF;
        midnight := NEW.day::timestamp AT TIME ZONE NEW.time_zone;
        -- No gap and no overlap with the day before, also when it was recorded in another time zone.
        SELECT period_end INTO neighbour FROM asset_snapshot_runs WHERE day = NEW.day - 1;
        NEW.period_start  := COALESCE(neighbour, midnight);
        NEW.period_end    := (NEW.day + 1)::timestamp AT TIME ZONE NEW.time_zone;
        NEW.deadline_at   := NEW.period_end + interval '12 hours';
        NEW.is_transition := NEW.period_start <> midnight;
        IF NEW.period_end <= NEW.period_start OR NEW.period_start <= midnight - interval '24 hours' THEN
            RAISE EXCEPTION 'The time zones of % and the day before are 24 hours or more apart.', NEW.day USING ERRCODE = 'ZQ001';
        END IF;
        SELECT period_start INTO neighbour FROM asset_snapshot_runs WHERE day = NEW.day + 1;
        IF neighbour <> NEW.period_end THEN
            RAISE EXCEPTION 'The day after % is already recorded in another time zone.', NEW.day USING ERRCODE = 'ZQ001';
        END IF;
        NEW.events_from  := asset_inventory_events_since();
        NEW.attempts     := 0;
        NEW.created_at   := now();
        NEW.started_at   := NULL;
        NEW.finished_at  := NULL;
    ELSE
        IF OLD.status = 'completed' THEN
            RAISE EXCEPTION 'The snapshot of % is complete and cannot be changed.', OLD.day USING ERRCODE = 'ZQ001';
        END IF;
        IF (NEW.day, NEW.time_zone, NEW.period_start, NEW.period_end, NEW.deadline_at, NEW.is_transition, NEW.events_from, NEW.created_at)
           IS DISTINCT FROM (OLD.day, OLD.time_zone, OLD.period_start, OLD.period_end, OLD.deadline_at, OLD.is_transition, OLD.events_from, OLD.created_at) THEN
            RAISE EXCEPTION 'The date, time zone and limits of a snapshot cannot be changed.' USING ERRCODE = 'ZQ001';
        END IF;
        IF (NEW.recovery_requested_at, NEW.recovery_requested_by, NEW.recovery_reason)
           IS DISTINCT FROM (OLD.recovery_requested_at, OLD.recovery_requested_by, OLD.recovery_reason)
           AND NOT (OLD.status = 'missed' AND NEW.status = 'missed' AND NEW.recovery_requested_at IS NOT NULL) THEN
            RAISE EXCEPTION 'Recovery can only be requested for a missed date.' USING ERRCODE = 'ZQ001';
        END IF;
        IF NOT ((OLD.status = 'running' AND NEW.status IN ('running','completed','failed','missed'))
             OR (OLD.status = 'failed'  AND NEW.status IN ('running','missed'))
             OR (OLD.status = 'missed'  AND NEW.status IN ('missed','running'))) THEN
            RAISE EXCEPTION 'A snapshot cannot change from % to %.', OLD.status, NEW.status USING ERRCODE = 'ZQ001';
        END IF;
        NEW.attempts := OLD.attempts;
    END IF;

    IF now() < NEW.period_end THEN
        RAISE EXCEPTION 'The reporting date % has not ended yet.', NEW.day USING ERRCODE = 'ZQ001';
    END IF;
    NEW.classification := NULL;
    IF NEW.status IN ('running','completed') THEN
        IF NEW.recovery_requested_at IS NULL AND now() > NEW.deadline_at THEN
            RAISE EXCEPTION 'The snapshot of % is more than 12 hours late. Mark it as missed.', NEW.day USING ERRCODE = 'ZQ001';
        ELSIF now() > NEW.recovery_requested_at + interval '24 hours' THEN
            RAISE EXCEPTION 'The recovery request for % is more than 24 hours old. Ask for it again.', NEW.day USING ERRCODE = 'ZQ001';
        END IF;
    END IF;

    IF NEW.status = 'running' THEN
        NEW.attempts := NEW.attempts + 1;
        NEW.started_at := now();
        NEW.finished_at := NULL;
    ELSIF NEW.status = 'failed' THEN
        NEW.finished_at := now();
    ELSIF NEW.status = 'missed' THEN
        IF now() <= NEW.deadline_at THEN
            RAISE EXCEPTION 'The snapshot of % can still be recorded until %.', NEW.day, NEW.deadline_at USING ERRCODE = 'ZQ001';
        END IF;
        NEW.missed_at := CASE WHEN TG_OP = 'UPDATE' THEN COALESCE(OLD.missed_at, now()) ELSE now() END;
    ELSE  -- completed
        known := COALESCE(NEW.events_from <= NEW.period_start, false);
        SELECT count(*) AS n, COALESCE(sum(d.devices), 0) AS devices,
               count(*) FILTER (WHERE (d.vuln_open_findings IS NULL) <> (NEW.vuln_checked_at IS NULL)) AS vuln,
               count(*) FILTER (WHERE (d.score_devices IS NULL) <> (NEW.score_checked_at IS NULL)) AS score,
               count(*) FILTER (WHERE (d.added IS NULL) = known) AS moves,
               ARRAY[sum(d.added), sum(d.reactivated), sum(d.newly_retired), sum(d.removed_merged), sum(d.removed_deleted), sum(d.removed_other)] AS flows
          INTO s FROM asset_daily_snapshots d WHERE d.day = NEW.day;
        IF s.n IS DISTINCT FROM NEW.row_count::bigint OR s.devices IS DISTINCT FROM NEW.devices::bigint THEN
            RAISE EXCEPTION 'The snapshot of % does not add up: % rows with % devices, expected % with %.', NEW.day, s.n, s.devices, NEW.row_count, NEW.devices USING ERRCODE = 'ZQ001';
        END IF;
        IF s.vuln > 0 OR s.score > 0 OR s.moves > 0 THEN
            RAISE EXCEPTION 'Figures that were not measured must be null, and measured ones must not.' USING ERRCODE = 'ZQ001';
        END IF;
        IF known THEN
            SELECT ARRAY[sum(x.added), sum(x.reactivated), sum(x.newly_retired), sum(x.removed_merged), sum(x.removed_deleted), sum(x.removed_other)] AS flows
              INTO m FROM asset_inventory_movements(NEW.period_start, NEW.period_end) x;
            IF array_replace(s.flows, NULL, 0) <> array_replace(m.flows, NULL, 0) THEN
                RAISE EXCEPTION 'The movements of % do not match the inventory events: % instead of %.', NEW.day, s.flows, m.flows USING ERRCODE = 'ZQ001';
            END IF;
        END IF;
        NEW.classification := CASE WHEN NEW.recovery_requested_at IS NULL THEN 'ORIGINAL' ELSE 'RECOVERED' END;
        NEW.taken_at := now();
        NEW.finished_at := now();
    END IF;
    NEW.updated_at := now();
    RETURN NEW;
END $$;
CREATE TRIGGER tr_asset_snapshot_runs_guard BEFORE INSERT OR UPDATE OR DELETE ON asset_snapshot_runs
    FOR EACH ROW EXECUTE FUNCTION asset_snapshot_run_guard();

-- Rows are added only while their date is running, and never changed. They go only with their date (retention).
CREATE FUNCTION asset_daily_snapshot_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE st text; recovery timestamptz;
BEGIN
    SELECT status, recovery_requested_at INTO st, recovery FROM asset_snapshot_runs WHERE day = CASE WHEN TG_OP = 'INSERT' THEN NEW.day ELSE OLD.day END;
    IF TG_OP = 'INSERT' AND st = 'running' THEN
        NEW.classification := CASE WHEN recovery IS NULL THEN 'ORIGINAL' ELSE 'RECOVERED' END;
        RETURN NEW;
    END IF;
    IF TG_OP = 'DELETE' AND st IS NULL THEN RETURN OLD; END IF;
    RAISE EXCEPTION 'Snapshot rows are written once, together with their date.' USING ERRCODE = 'ZQ001';
END $$;
CREATE TRIGGER tr_asset_daily_snapshots_guard BEFORE INSERT OR UPDATE OR DELETE ON asset_daily_snapshots
    FOR EACH ROW EXECUTE FUNCTION asset_daily_snapshot_guard();

-- ---- Access ---------------------------------------------------------------------------------------------------------------
-- The four tables are about all devices and have no asset_id, so apply_scope_policies does not protect them.
-- Until apply_snapshot_policies has run, nobody but the owner can read them.
ALTER TABLE asset_inventory_events ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_event_holds  ENABLE ROW LEVEL SECURITY;
ALTER TABLE asset_snapshot_runs    ENABLE ROW LEVEL SECURITY;
ALTER TABLE asset_daily_snapshots  ENABLE ROW LEVEL SECURITY;

-- Called by the migrator with the application role as the last step: apply_app_grants and apply_scope_policies grant all
-- tables to both roles again on every run.
--  * application role (worker, unrestricted users): reads; adds and updates runs as far as the guards allow; adds rows;
--    adds and releases holds; reads events without the column that says which user it was.
--  * "_scoped" role (users limited to part of the devices): no rights and no visible rows.
CREATE FUNCTION apply_snapshot_policies(app_role text) RETURNS void LANGUAGE plpgsql AS $fn$
DECLARE
    t text;
    scoped text := app_role || '_scoped';
    has_scoped boolean := EXISTS (SELECT 1 FROM pg_roles WHERE rolname = app_role || '_scoped');
BEGIN
    FOREACH t IN ARRAY ARRAY['asset_inventory_events','inventory_event_holds','asset_snapshot_runs','asset_daily_snapshots'] LOOP
        EXECUTE format('ALTER TABLE zentriq.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('REVOKE ALL ON zentriq.%I FROM PUBLIC', t);
        EXECUTE format('DROP POLICY IF EXISTS app_all ON zentriq.%I', t);
        EXECUTE format('CREATE POLICY app_all ON zentriq.%I TO %I USING (true) WITH CHECK (true)', t, app_role);
        EXECUTE format('DROP POLICY IF EXISTS scope_none ON zentriq.%I', t);
        IF has_scoped THEN
            -- Permissive on purpose: the application role is a member of the scoped role, so a restrictive policy would
            -- lock out the application as well. With "false" as its only policy the scoped role sees nothing.
            EXECUTE format('CREATE POLICY scope_none ON zentriq.%I TO %I USING (false) WITH CHECK (false)', t, scoped);
            EXECUTE format('REVOKE ALL ON zentriq.%I FROM %I', t, scoped);
            EXECUTE format('REVOKE ALL ON SEQUENCE zentriq.asset_inventory_events_id_seq FROM %I', scoped);
        END IF;
    END LOOP;
    EXECUTE format('REVOKE UPDATE, DELETE ON zentriq.asset_daily_snapshots FROM %I', app_role);
    EXECUTE format('REVOKE ALL ON zentriq.asset_inventory_events FROM %I', app_role);
    EXECUTE format('GRANT SELECT (id, occurred_at, event_type, device_id, from_status, to_status, related_id, department_id, department_name, location_id, location_name, '
                   'category, os_family, asset_source, actor_kind) ON zentriq.asset_inventory_events TO %I', app_role);
    EXECUTE format('REVOKE DELETE ON zentriq.inventory_event_holds FROM %I', app_role);
    EXECUTE format('REVOKE ALL ON SEQUENCE zentriq.asset_inventory_events_id_seq FROM %I', app_role);
END $fn$;

-- ---- Retired devices that are seen again ----------------------------------------------------------------------------------
-- Hours after the retirement in which a device that is still seen stays retired. Setting lifecycle.reactivate_after_hours.
CREATE FUNCTION reactivate_after_hours() RETURNS integer LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT COALESCE((SELECT CASE WHEN jsonb_typeof(value) = 'number' THEN GREATEST(0, LEAST((value #>> '{}')::numeric, 8760))::integer END
                       FROM system_settings WHERE key = 'lifecycle.reactivate_after_hours'), 24)
$$;

-- ---- Indexes for the foreign keys that refer to a device ------------------------------------------------------------------
-- Without them PostgreSQL reads the whole table for every deleted device (technical debt TD-4).
CREATE INDEX ix_assets_merged_into ON assets (merged_into) WHERE merged_into IS NOT NULL;
CREATE INDEX ix_assets_replaced_by ON assets (replaced_by) WHERE replaced_by IS NOT NULL;
CREATE INDEX ix_asset_identifiers_asset ON asset_identifiers (asset_id);

-- ---- Devices that were retired without their lifecycle stage (technical debt TD-2) ----------------------------------------
-- POST /assets/{id}/retire and "replacement" in Asset Reconciliation set only assets.status. The stage follows now. The time
-- of the change is today, and the event says that it is a correction; assets.retired_at keeps the real date.
WITH wrong AS (
    SELECT l.asset_id, l.stage, l.status, a.retired_at FROM asset_lifecycle l JOIN assets a ON a.id = l.asset_id
     WHERE a.status = 'retired' AND l.stage NOT IN ('retired','disposed')),
fixed AS (
    UPDATE asset_lifecycle l SET stage = 'retired', status = 'end_of_life', stage_reason = 'Corrected: the device had been retired', stage_changed_at = now(), auto_deploy = false,
           updated_at = now(), updated_by = 'system', row_version = row_version + 1
      FROM wrong w WHERE l.asset_id = w.asset_id RETURNING l.asset_id)
INSERT INTO asset_lifecycle_events (asset_id, actor, kind, from_stage, to_stage, from_status, to_status, reason, detail)
SELECT w.asset_id, 'system', 'updated', w.stage, 'retired', w.status, 'end_of_life', 'Stage corrected during an update: the device had been retired without it', jsonb_build_object('retiredAt', w.retired_at)
  FROM wrong w JOIN fixed f ON f.asset_id = w.asset_id;
