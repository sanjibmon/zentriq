-- V0062 (Phase 3.1, milestone 1): daily asset snapshots, the database part. Nothing writes to these tables yet.
--  * asset_snapshot_runs: one row per reporting date with its state (running, completed, failed, missed), attempts, the
--    last error and, for a recovered date, who asked for it and why.
--  * asset_daily_snapshots: the figures of a completed date for each combination of department, location, category and
--    system family. Department and location names are kept as they were on that date.
-- Rules the database enforces itself, whoever writes:
--  * The limits of a date follow from the date and the reporting time zone. A date can be recorded from its end until 12
--    hours later; after that it can only be marked as missed.
--  * A completed date is final. Rows exist only for completed dates, and their sums must match the run.
--  * A missed date is recorded later only after a recovery request with a name and a reason, and stays marked as recovered.
--  * A figure that was not measured is null, never 0.
-- No existing table is changed. kpi_snapshots stays as it is.

SET search_path = zentriq, public;

CREATE TABLE asset_snapshot_runs (
    day                     date PRIMARY KEY,
    status                  text        NOT NULL CHECK (status IN ('running','completed','failed','missed')),
    capture_kind            text        NOT NULL DEFAULT 'scheduled' CHECK (capture_kind IN ('scheduled','recovery')),
    -- Version of the rules by which the figures are calculated.
    definition              smallint    NOT NULL DEFAULT 1 CHECK (definition > 0),
    -- IANA name. The four times below are calculated by the guard from day and time_zone; values sent by a client are replaced.
    time_zone               text        NOT NULL,
    period_start            timestamptz NOT NULL,
    period_end              timestamptz NOT NULL,
    deadline_at             timestamptz NOT NULL,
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
    recovery_requested_by   uuid,                                   -- no foreign key: the name stays when the user is deleted
    recovery_requested_name text        CHECK (length(recovery_requested_name) BETWEEN 1 AND 200),
    recovery_reason         text        CHECK (length(btrim(recovery_reason)) BETWEEN 5 AND 500),
    created_at              timestamptz NOT NULL DEFAULT now(),
    updated_at              timestamptz NOT NULL DEFAULT now(),
    CHECK (period_end > period_start AND deadline_at - period_end = interval '12 hours'),
    CHECK (status <> 'completed' OR (taken_at IS NOT NULL AND finished_at IS NOT NULL AND devices IS NOT NULL AND row_count IS NOT NULL)),
    CHECK (status = 'completed' OR (taken_at IS NULL AND devices IS NULL AND row_count IS NULL)),
    CHECK (status <> 'failed' OR last_error IS NOT NULL),
    CHECK (status <> 'missed' OR missed_at IS NOT NULL),
    CHECK ((capture_kind = 'recovery') = (recovery_requested_at IS NOT NULL AND recovery_requested_name IS NOT NULL AND recovery_reason IS NOT NULL))
);
COMMENT ON TABLE asset_snapshot_runs IS 'Daily asset snapshots: state of each reporting date. Completed dates are final.';
CREATE INDEX ix_asset_snapshot_runs_open ON asset_snapshot_runs (status, day) WHERE status <> 'completed';

CREATE TABLE asset_daily_snapshots (
    day                   date    NOT NULL REFERENCES asset_snapshot_runs(day) ON DELETE CASCADE,
    -- No foreign keys: deleting a department or location must not change the past. Null: not assigned.
    department_id         uuid,
    department_name       text,
    location_id           uuid,
    location_name         text,
    category              text    NOT NULL CHECK (category IN ('endpoint','server','network_device','printer','iot','virtual_host','other')),
    os_family             text    NOT NULL CHECK (os_family IN ('windows','linux','macos','network','other','unknown')),
    -- Active devices. Sums only: a percentage or an average is calculated from its two parts when it is shown.
    devices               integer NOT NULL CHECK (devices >= 0),
    not_deployed          integer NOT NULL CHECK (not_deployed >= 0),          -- planned, on order or in stock
    missing               integer NOT NULL CHECK (missing >= 0),
    with_agent            integer NOT NULL CHECK (with_agent BETWEEN 0 AND devices),
    inventoried           integer NOT NULL CHECK (inventoried BETWEEN 0 AND devices),
    seen_7d               integer NOT NULL CHECK (seen_7d BETWEEN 0 AND devices),
    -- Within the date. Retired devices are no longer active, so these two can be larger than devices.
    first_seen            integer NOT NULL CHECK (first_seen >= 0),
    retired               integer NOT NULL CHECK (retired >= 0),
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

-- Removes the dates past the retention with their rows; returns how many dates.
CREATE FUNCTION purge_asset_snapshots() RETURNS integer LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE n integer;
BEGIN
    DELETE FROM asset_snapshot_runs WHERE day < current_date - asset_snapshot_retention_days();
    GET DIAGNOSTICS n = ROW_COUNT;
    RETURN n;
END $$;

-- ---- Recovery -------------------------------------------------------------------------------------------------------------
-- An administrator asks for a missed date. It only records the request; the date stays missed until it is recorded.
-- Dates that were never due (before the feature existed) cannot be requested: there is nothing true to record for them.
CREATE FUNCTION request_asset_snapshot_recovery(p_day date, p_user uuid, p_name text, p_reason text) RETURNS void
LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
BEGIN
    UPDATE asset_snapshot_runs
       SET capture_kind = 'recovery', recovery_requested_at = now(), recovery_requested_by = p_user, recovery_requested_name = btrim(p_name), recovery_reason = btrim(p_reason)
     WHERE day = p_day AND status = 'missed';
    IF NOT FOUND THEN
        RAISE EXCEPTION 'The snapshot of % is not marked as missed, so it cannot be recovered.', p_day USING ERRCODE = 'ZQ001';
    END IF;
END $$;

-- ---- Guards ---------------------------------------------------------------------------------------------------------------
CREATE FUNCTION asset_snapshot_run_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE s record;
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.day >= current_date - asset_snapshot_retention_days() THEN
            RAISE EXCEPTION 'The snapshot of % is within the retention and cannot be deleted.', OLD.day USING ERRCODE = 'ZQ001';
        END IF;
        RETURN OLD;
    END IF;

    IF TG_OP = 'INSERT' THEN
        IF NEW.status NOT IN ('running','missed') OR NEW.capture_kind <> 'scheduled' THEN
            RAISE EXCEPTION 'A new snapshot date starts as running or missed.' USING ERRCODE = 'ZQ001';
        END IF;
        -- An unknown time zone raises an error here.
        NEW.period_start := NEW.day::timestamp AT TIME ZONE NEW.time_zone;
        NEW.period_end   := (NEW.day + 1)::timestamp AT TIME ZONE NEW.time_zone;
        NEW.deadline_at  := NEW.period_end + interval '12 hours';
        NEW.attempts     := 0;
        NEW.created_at   := now();
        NEW.started_at   := NULL;
        NEW.finished_at  := NULL;
    ELSE
        IF OLD.status = 'completed' THEN
            RAISE EXCEPTION 'The snapshot of % is complete and cannot be changed.', OLD.day USING ERRCODE = 'ZQ001';
        END IF;
        IF (NEW.day, NEW.time_zone, NEW.period_start, NEW.period_end, NEW.deadline_at, NEW.created_at)
           IS DISTINCT FROM (OLD.day, OLD.time_zone, OLD.period_start, OLD.period_end, OLD.deadline_at, OLD.created_at) THEN
            RAISE EXCEPTION 'The date, time zone and limits of a snapshot cannot be changed.' USING ERRCODE = 'ZQ001';
        END IF;
        IF (NEW.capture_kind, NEW.recovery_requested_at, NEW.recovery_requested_by, NEW.recovery_requested_name, NEW.recovery_reason)
           IS DISTINCT FROM (OLD.capture_kind, OLD.recovery_requested_at, OLD.recovery_requested_by, OLD.recovery_requested_name, OLD.recovery_reason)
           AND NOT (OLD.status = 'missed' AND NEW.status = 'missed' AND NEW.capture_kind = 'recovery') THEN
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
    IF NEW.status IN ('running','completed') AND NEW.capture_kind = 'scheduled' AND now() > NEW.deadline_at THEN
        RAISE EXCEPTION 'The snapshot of % is more than 12 hours late. Mark it as missed.', NEW.day USING ERRCODE = 'ZQ001';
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
        SELECT count(*) AS n, COALESCE(sum(d.devices), 0) AS devices,
               count(*) FILTER (WHERE (d.vuln_open_findings IS NULL) <> (NEW.vuln_checked_at IS NULL)) AS vuln,
               count(*) FILTER (WHERE (d.score_devices IS NULL) <> (NEW.score_checked_at IS NULL)) AS score
          INTO s FROM asset_daily_snapshots d WHERE d.day = NEW.day;
        IF s.n IS DISTINCT FROM NEW.row_count::bigint OR s.devices IS DISTINCT FROM NEW.devices::bigint THEN
            RAISE EXCEPTION 'The snapshot of % does not add up: % rows with % devices, expected % with %.', NEW.day, s.n, s.devices, NEW.row_count, NEW.devices USING ERRCODE = 'ZQ001';
        END IF;
        IF s.vuln > 0 OR s.score > 0 THEN
            RAISE EXCEPTION 'Figures that were not measured must be null, and measured ones must not.' USING ERRCODE = 'ZQ001';
        END IF;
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
DECLARE st text;
BEGIN
    SELECT status INTO st FROM asset_snapshot_runs WHERE day = CASE WHEN TG_OP = 'INSERT' THEN NEW.day ELSE OLD.day END;
    IF TG_OP = 'INSERT' AND st = 'running' THEN RETURN NEW; END IF;
    IF TG_OP = 'DELETE' AND st IS NULL THEN RETURN OLD; END IF;
    RAISE EXCEPTION 'Snapshot rows are written once, together with their date.' USING ERRCODE = 'ZQ001';
END $$;
CREATE TRIGGER tr_asset_daily_snapshots_guard BEFORE INSERT OR UPDATE OR DELETE ON asset_daily_snapshots
    FOR EACH ROW EXECUTE FUNCTION asset_daily_snapshot_guard();

-- At commit: rows without a completed date are refused, so a half-written snapshot can never be seen.
CREATE FUNCTION asset_daily_snapshot_complete() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM asset_snapshot_runs WHERE day = NEW.day AND status = 'completed') THEN
        RAISE EXCEPTION 'The rows and the completion of a snapshot must be saved together.' USING ERRCODE = 'ZQ001';
    END IF;
    RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER tr_asset_daily_snapshots_complete AFTER INSERT ON asset_daily_snapshots
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION asset_daily_snapshot_complete();

-- ---- Access ---------------------------------------------------------------------------------------------------------------
-- The two tables hold sums over all devices and have no asset_id, so apply_scope_policies does not protect them.
-- Until apply_snapshot_policies has run, nobody but the owner can read them.
ALTER TABLE asset_snapshot_runs   ENABLE ROW LEVEL SECURITY;
ALTER TABLE asset_daily_snapshots ENABLE ROW LEVEL SECURITY;

-- Called by the migrator with the application role as the last step: apply_app_grants and apply_scope_policies grant all
-- tables to both roles again on every run.
--  * application role (worker, unrestricted users): reads; adds and updates runs as far as the guards allow; adds rows.
--  * "_scoped" role (users limited to part of the devices): no rights and no visible rows.
CREATE FUNCTION apply_snapshot_policies(app_role text) RETURNS void LANGUAGE plpgsql AS $fn$
DECLARE
    t text;
    scoped text := app_role || '_scoped';
    has_scoped boolean := EXISTS (SELECT 1 FROM pg_roles WHERE rolname = app_role || '_scoped');
BEGIN
    FOREACH t IN ARRAY ARRAY['asset_snapshot_runs','asset_daily_snapshots'] LOOP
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
        END IF;
    END LOOP;
    EXECUTE format('REVOKE UPDATE, DELETE ON zentriq.asset_daily_snapshots FROM %I', app_role);
END $fn$;
