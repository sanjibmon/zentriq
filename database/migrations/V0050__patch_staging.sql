-- V0050 (build 152): patch staging. A staging server (an enrolled Windows device with the Zentriq Agent) downloads each
-- Windows update once from Microsoft, verifies Microsoft's signature, scans it with the antivirus, stores it and serves
-- it to the devices; the update is installed on test machines first, watched for some days, and only then approved for
-- production, where devices install exactly the file that was tested (same SHA-256).

-- The staging server (one in this build; the table allows more for branch offices later).
CREATE TABLE patch_staging_servers (
    id               uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    asset_id         uuid NOT NULL UNIQUE REFERENCES assets(id) ON DELETE CASCADE,
    address          text CHECK (address IS NULL OR length(address) BETWEEN 1 AND 255),   -- name devices use; default: its host name
    port             integer NOT NULL DEFAULT 8445 CHECK (port BETWEEN 1 AND 65535),
    store_path       text CHECK (store_path IS NULL OR length(store_path) BETWEEN 3 AND 260),   -- default %ProgramData%\Zentriq\PatchStore
    retention_days   integer NOT NULL DEFAULT 90 CHECK (retention_days BETWEEN 7 AND 3650),
    av_mode          text NOT NULL DEFAULT 'defender' CHECK (av_mode IN ('defender','command','folder')),
    av_command       text CHECK (av_command IS NULL OR length(av_command) <= 260),          -- command: the scanner program
    av_arguments     text CHECK (av_arguments IS NULL OR length(av_arguments) <= 500),      -- {file} is the file to scan
    av_clean_codes   text NOT NULL DEFAULT '0' CHECK (length(av_clean_codes) <= 60),         -- exit codes that mean clean
    av_folder        text CHECK (av_folder IS NULL OR length(av_folder) <= 260),            -- folder: a folder the antivirus watches
    av_wait_seconds  integer NOT NULL DEFAULT 120 CHECK (av_wait_seconds BETWEEN 10 AND 3600),
    ticket_key       text,                                                                  -- download ticket key (protected)
    revision         bigint NOT NULL DEFAULT 1,
    -- reported by the staging server
    state            text NOT NULL DEFAULT 'pending' CHECK (state IN ('pending','ready','error')),
    message          text,
    pin              text,                                                                  -- key pin of its HTTPS certificate
    host_name        text,
    av_engine        text,
    free_bytes       bigint,
    used_bytes       bigint,
    files            integer,
    last_report_at   timestamptz,
    created_by       uuid REFERENCES users(id) ON DELETE SET NULL,
    created_at       timestamptz NOT NULL DEFAULT now(),
    updated_at       timestamptz NOT NULL DEFAULT now()
);

-- Download addresses a device's Windows Update Agent reported for an update (used when the catalog has none).
ALTER TABLE patches ADD COLUMN IF NOT EXISTS download_urls text[] NOT NULL DEFAULT '{}';

-- An update on its way through staging.
--   queued → downloading → scanning → ready (clean, stored) → testing → soaking → passed → approved
--   blocked (signature or antivirus), failed (download), test_failed, untested (no test machine needs it), rejected
CREATE TABLE patch_stage (
    patch_id        text PRIMARY KEY REFERENCES patches(id) ON DELETE CASCADE,
    state           text NOT NULL DEFAULT 'queued' CHECK (state IN ('queued','downloading','scanning','ready','blocked','failed','testing','test_failed','untested','soaking','passed','approved','rejected')),
    message         text,
    files           jsonb NOT NULL DEFAULT '[]'::jsonb,    -- [{name, sha256, size, signer, source}]
    av_result       text,
    fast_track      boolean NOT NULL DEFAULT false,
    attempts        integer NOT NULL DEFAULT 0,
    test_job_id     uuid REFERENCES patch_jobs(id) ON DELETE SET NULL,
    queued_by       uuid REFERENCES users(id) ON DELETE SET NULL,
    queued_at       timestamptz NOT NULL DEFAULT now(),
    stored_at       timestamptz,
    test_started_at timestamptz,
    soak_until      timestamptz,
    passed_at       timestamptz,
    decided_by      uuid REFERENCES users(id) ON DELETE SET NULL,
    decided_at      timestamptz,
    updated_at      timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_patch_stage_state ON patch_stage (state);

-- The result on each test machine.
CREATE TABLE patch_stage_tests (
    patch_id     text NOT NULL REFERENCES patch_stage(patch_id) ON DELETE CASCADE,
    asset_id     uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    state        text NOT NULL DEFAULT 'installing' CHECK (state IN ('installing','installed','failed','healthy','unhealthy')),
    message      text,
    installed_at timestamptz,
    checked_at   timestamptz,
    updated_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (patch_id, asset_id)
);

-- The last health check of each device (test machines after an installation, or on request).
CREATE TABLE patch_health (
    asset_id    uuid PRIMARY KEY REFERENCES assets(id) ON DELETE CASCADE,
    checked_at  timestamptz NOT NULL DEFAULT now(),
    ok          boolean NOT NULL,
    message     text,
    details     jsonb NOT NULL DEFAULT '{}'::jsonb
);

-- Health checks after an update are device actions too (patch/health).
ALTER TABLE asset_actions DROP CONSTRAINT IF EXISTS asset_actions_operation_check;
ALTER TABLE asset_actions ADD CONSTRAINT asset_actions_operation_check
    CHECK (operation IN ('start','stop','restart','uninstall','update','install','pause','resume','disable','protect','unprotect','scan','run','health'));

-- Where a deployment's Windows updates come from: the device's own source (Windows Update / WSUS) or the staging server.
ALTER TABLE patch_jobs ADD COLUMN IF NOT EXISTS source text NOT NULL DEFAULT 'direct' CHECK (source IN ('direct','staging'));
ALTER TABLE patch_jobs ADD COLUMN IF NOT EXISTS purpose text NOT NULL DEFAULT 'production' CHECK (purpose IN ('production','test'));
ALTER TABLE patch_policies ADD COLUMN IF NOT EXISTS source text NOT NULL DEFAULT 'direct' CHECK (source IN ('direct','staging'));

INSERT INTO system_settings (key, value) VALUES ('patch.staging',
 '{"autoStage":true,"classifications":["critical","security","updates","update-rollup","service-pack","feature-pack"],"testAssetIds":[],"testGroupIds":[],"soakDays":3,"autoPromote":false,"services":[],"maxCriticalEvents":0,"defaultSource":"direct"}')
ON CONFLICT (key) DO NOTHING;
