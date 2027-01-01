-- V0064 (Phase 3.1, milestone 2): what the daily asset snapshots need to run. The tables of V0062 stay as they are.
--  * reporting.time_zone: one explicit time zone for reporting dates. Changing it never touches recorded dates.
--  * asset_snapshot_open_dates(): the only place that decides which dates have ended and are neither recorded nor missed.
--    The worker and the API both use it.
--  * Dates that are running or failed, and dates that a legal hold or an exception on all devices covers, are not deleted by the retention.

SET search_path = zentriq, public;

CREATE FUNCTION reporting_time_zone() RETURNS text LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT value #>> '{}' FROM system_settings WHERE key = 'reporting.time_zone'
$$;

-- The rule of asset_snapshot_run_guard: full IANA names only. PostgreSQL reads IST as the time of Israel.
CREATE FUNCTION is_reporting_time_zone(p_zone text) RETURNS boolean LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT COALESCE((p_zone = 'UTC' OR (p_zone LIKE '%/%' AND p_zone !~ '^(posix|right)/')) AND EXISTS (SELECT 1 FROM pg_timezone_names z WHERE z.name = p_zone), false)
$$;

-- Dates that have ended and still need something: from the first date of the feature to yesterday, without a completed or missed run.
-- late: past the 12 hours. recovery: an administrator asked for it less than 24 hours ago, so it may be recorded although it is late.
CREATE FUNCTION asset_snapshot_open_dates() RETURNS TABLE (day date, run_status text, ended_at timestamptz, deadline_at timestamptz, late boolean, recovery boolean)
LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    WITH z AS (SELECT reporting_time_zone() AS zone, (SELECT (value #>> '{}')::date FROM system_settings WHERE key = 'snapshots.first_day') AS first_day),
    d AS (
        SELECT g::date AS day, r.status, COALESCE(r.period_end, (g::date + 1)::timestamp AT TIME ZONE z.zone) AS ended, r.recovery_requested_at
          FROM z CROSS JOIN LATERAL generate_series(GREATEST(z.first_day, (now() AT TIME ZONE z.zone)::date - asset_snapshot_retention_days())::timestamp, (now() AT TIME ZONE z.zone)::date - 1, '1 day') g
          LEFT JOIN asset_snapshot_runs r ON r.day = g::date
         WHERE r.day IS NULL OR r.status IN ('running','failed'))
    SELECT d.day, d.status, d.ended, d.ended + interval '12 hours', now() > d.ended + interval '12 hours', COALESCE(now() <= d.recovery_requested_at + interval '24 hours', false)
      FROM d WHERE d.ended <= now() ORDER BY d.day
$$;

-- Sets the reporting time zone. The first time (installation, first start of the worker) the current date becomes the first date.
CREATE FUNCTION set_reporting_time_zone(p_zone text, p_user uuid) RETURNS text LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE
    old text; open_day date; last record; start_ timestamptz; midnight timestamptz;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtext('zentriq.asset_snapshots'));
    IF NOT is_reporting_time_zone(p_zone) THEN
        RAISE EXCEPTION 'The time zone "%" is not known. Use a name such as Asia/Kolkata or UTC.', p_zone USING ERRCODE = '22023';
    END IF;
    old := reporting_time_zone();
    IF old = p_zone THEN RETURN old; END IF;
    SELECT o.day INTO open_day FROM asset_snapshot_open_dates() o LIMIT 1;
    IF open_day IS NOT NULL THEN
        RAISE EXCEPTION 'The snapshot of % is not finished yet. Change the time zone after it is recorded or missed.', open_day USING ERRCODE = 'ZQ001';
    END IF;
    SELECT day, period_end INTO last FROM asset_snapshot_runs ORDER BY day DESC LIMIT 1;
    IF last.day IS NULL THEN
        INSERT INTO system_settings (key, value, updated_by) VALUES ('snapshots.first_day', to_jsonb((now() AT TIME ZONE p_zone)::date::text), p_user)
        ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = now(), updated_by = EXCLUDED.updated_by;
    ELSE
        -- The running date starts where the one before ended and ends in the new zone. The guard would refuse an impossible one later.
        start_ := last.period_end; midnight := (last.day + 1)::timestamp AT TIME ZONE p_zone;
        IF (last.day + 2)::timestamp AT TIME ZONE p_zone <= start_ OR start_ <= midnight - interval '24 hours' THEN
            RAISE EXCEPTION 'The time zones % and % are 24 hours or more apart. One date would be empty or double.', old, p_zone USING ERRCODE = 'ZQ001';
        END IF;
    END IF;
    INSERT INTO system_settings (key, value, updated_by) VALUES ('reporting.time_zone', to_jsonb(p_zone), p_user)
    ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = now(), updated_by = EXCLUDED.updated_by;
    RETURN old;
END $$;

-- Starts (or starts again) the recording of a date. False: it is already recorded. The guard checks the limits and counts the attempt.
CREATE FUNCTION start_asset_snapshot(p_day date) RETURNS boolean LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE st text;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtext('zentriq.asset_snapshots'));
    SELECT status INTO st FROM asset_snapshot_runs WHERE day = p_day FOR UPDATE;
    IF st = 'completed' THEN RETURN false; END IF;
    IF st IS NULL THEN
        IF NOT EXISTS (SELECT 1 FROM asset_snapshot_open_dates() o WHERE o.day = p_day) THEN
            RAISE EXCEPTION 'The date % has not ended yet, or is from before the snapshots were introduced.', p_day USING ERRCODE = 'ZQ001';
        END IF;
        INSERT INTO asset_snapshot_runs (day, status, time_zone, period_start, period_end, deadline_at) VALUES (p_day, 'running', reporting_time_zone(), now(), now(), now());
    ELSE
        UPDATE asset_snapshot_runs SET status = 'running' WHERE day = p_day;
    END IF;
    RETURN true;
END $$;

-- Marks the dates whose 12 hours are over, oldest first. Returns those that were not known as missed before.
CREATE FUNCTION mark_missed_asset_snapshots() RETURNS TABLE (missed_day date, last_error text) LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE o record; r asset_snapshot_runs%ROWTYPE;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtext('zentriq.asset_snapshots'));
    FOR o IN SELECT * FROM asset_snapshot_open_dates() d WHERE d.late AND NOT d.recovery ORDER BY d.day LOOP
        IF o.run_status IS NULL THEN
            INSERT INTO asset_snapshot_runs (day, status, time_zone, period_start, period_end, deadline_at) VALUES (o.day, 'missed', reporting_time_zone(), now(), now(), now());
            missed_day := o.day; last_error := NULL; RETURN NEXT;
        ELSE
            SELECT * INTO r FROM asset_snapshot_runs WHERE day = o.day;
            UPDATE asset_snapshot_runs SET status = 'missed' WHERE day = o.day;
            IF r.missed_at IS NULL THEN missed_day := o.day; last_error := r.last_error; RETURN NEXT; END IF;
        END IF;
    END LOOP;
END $$;

-- ---- Retention ------------------------------------------------------------------------------------------------------------
-- A hold or an exception on all devices covers the daily figures of its period as well. One on a single device does not: the figures
-- name no device.
CREATE FUNCTION asset_snapshot_held(p_from timestamptz, p_to timestamptz) RETURNS boolean LANGUAGE sql STABLE SET search_path = zentriq, pg_temp AS $$
    SELECT EXISTS (SELECT 1 FROM inventory_event_holds h
                    WHERE h.device_id IS NULL AND h.released_at IS NULL AND (h.keep_until IS NULL OR h.keep_until >= now()::date)
                      AND (h.event_from IS NULL OR h.event_from < p_to) AND (h.event_to IS NULL OR h.event_to > p_from))
$$;

CREATE FUNCTION asset_snapshot_run_keep() RETURNS trigger LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
BEGIN
    IF OLD.status IN ('running','failed') THEN
        RAISE EXCEPTION 'The snapshot of % is not finished and cannot be deleted.', OLD.day USING ERRCODE = 'ZQ001';
    END IF;
    IF asset_snapshot_held(OLD.period_start, OLD.period_end) THEN
        RAISE EXCEPTION 'The snapshot of % is under a hold and cannot be deleted.', OLD.day USING ERRCODE = 'ZQ002';
    END IF;
    RETURN OLD;
END $$;
CREATE TRIGGER tr_asset_snapshot_runs_keep BEFORE DELETE ON asset_snapshot_runs FOR EACH ROW EXECUTE FUNCTION asset_snapshot_run_keep();

CREATE OR REPLACE FUNCTION purge_asset_snapshots() RETURNS integer LANGUAGE plpgsql SET search_path = zentriq, pg_temp AS $$
DECLARE n integer;
BEGIN
    LOCK TABLE inventory_event_holds IN SHARE MODE;   -- a hold that is being saved right now counts
    DELETE FROM asset_snapshot_runs
     WHERE day < (now() AT TIME ZONE time_zone)::date - asset_snapshot_retention_days() AND status IN ('completed','missed') AND NOT asset_snapshot_held(period_start, period_end);
    GET DIAGNOSTICS n = ROW_COUNT;
    RETURN n;
END $$;
