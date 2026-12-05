-- V0052 (build 162): licence reclamation and overlapping software.
--  * software_function_settings / software_function_decisions: which software functions (PDF, compression, remote
--    access …) are checked for overlaps, and per application the decision: the standard, also allowed, or retire.
--  * sam_reclaim_items.purpose: 'unused' (not used) or 'retire' (replaced by the standard, named in replacement).
--  * sam_reclaim_rules: which licences are taken back automatically — installed software not used for N days (software
--    metering) or Microsoft 365 licences of disabled or inactive users — in preview, approve-first or automatic mode.
--  * sam_reclaim_items: each licence found by a rule (or chosen in the console) and where it stands: waiting for
--    approval, user told (grace period: using the software again keeps it), being removed, reclaimed (with the value
--    saved), kept, excluded, failed or cancelled.
--  * asset_actions kind 'notice': a message the Windows agent shows to the signed-in user (tray).
--  * sam_cloud_connections.allow_license_removal: Zentriq may remove Microsoft 365 licences (needs the Graph
--    application permission LicenseAssignment.ReadWrite.All; off by default, the connection stays read only).

CREATE TABLE sam_reclaim_rules (
    id                  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name                text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 120),
    enabled             boolean NOT NULL DEFAULT true,
    mode                text NOT NULL DEFAULT 'preview' CHECK (mode IN ('preview','approve','automatic')),
    source              text NOT NULL CHECK (source IN ('installed','m365')),
    product_id          uuid NOT NULL REFERENCES sam_products(id) ON DELETE CASCADE,
    unused_days         integer NOT NULL DEFAULT 90 CHECK (unused_days BETWEEN 14 AND 730),
    m365_condition      text NOT NULL DEFAULT 'either' CHECK (m365_condition IN ('inactive','disabled','either')),
    notice_days         integer NOT NULL DEFAULT 7 CHECK (notice_days BETWEEN 0 AND 60),
    include_servers     boolean NOT NULL DEFAULT false,
    exclude_departments uuid[] NOT NULL DEFAULT '{}',
    exclude_assets      uuid[] NOT NULL DEFAULT '{}',
    exclude_users       text[] NOT NULL DEFAULT '{}',
    max_per_run         integer NOT NULL DEFAULT 50 CHECK (max_per_run BETWEEN 1 AND 1000),
    last_run_at         timestamptz,
    last_found          integer,
    created_by          text,
    created_at          timestamptz NOT NULL DEFAULT now(),
    updated_at          timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_sam_reclaim_rules_name ON sam_reclaim_rules (lower(btrim(name)));

CREATE TABLE sam_reclaim_items (
    id               bigserial PRIMARY KEY,
    rule_id          uuid REFERENCES sam_reclaim_rules(id) ON DELETE SET NULL,
    product_id       uuid NOT NULL REFERENCES sam_products(id) ON DELETE CASCADE,
    source           text NOT NULL CHECK (source IN ('installed','m365')),
    -- installed software
    asset_id         uuid REFERENCES assets(id) ON DELETE CASCADE,
    software         text,
    version          text,
    -- Microsoft 365
    connection_id    uuid REFERENCES sam_cloud_connections(id) ON DELETE CASCADE,
    cloud_user_id    text,
    sku_id           text,
    sku_part         text,
    user_name        text,                 -- signed-in user of the device, or the Microsoft 365 user (UPN)
    user_email       text,                 -- who is told (the custodian or the user's mail)
    last_used        date,                 -- last use (installed) or last sign-in (Microsoft 365)
    reason           text NOT NULL,
    purpose          text NOT NULL DEFAULT 'unused' CHECK (purpose IN ('unused','retire')),
    replacement      text,                 -- retire: the standard application to use instead
    state            text NOT NULL DEFAULT 'candidate'
                     CHECK (state IN ('preview','candidate','notified','reclaiming','reclaimed','kept','excluded','failed','cancelled')),
    due_at           timestamptz,          -- end of the grace period
    notified_at      timestamptz,
    notice           text,                 -- how the user was told
    action_id        uuid,                 -- the uninstall (asset_actions)
    unit_cost        numeric(14,2),
    currency         text,
    detail           text,
    decided_by       text,
    created_at       timestamptz NOT NULL DEFAULT now(),
    updated_at       timestamptz NOT NULL DEFAULT now(),
    reclaimed_at     timestamptz,
    CHECK ((source = 'installed' AND asset_id IS NOT NULL AND software IS NOT NULL) OR (source = 'm365' AND connection_id IS NOT NULL AND cloud_user_id IS NOT NULL AND sku_id IS NOT NULL))
);
-- One open item per installation or per user licence.
CREATE UNIQUE INDEX ux_sam_reclaim_items_open_installed ON sam_reclaim_items (product_id, asset_id)
    WHERE source = 'installed' AND state IN ('preview','candidate','notified','reclaiming');
CREATE UNIQUE INDEX ux_sam_reclaim_items_open_m365 ON sam_reclaim_items (connection_id, cloud_user_id, sku_id)
    WHERE source = 'm365' AND state IN ('preview','candidate','notified','reclaiming');
CREATE INDEX ix_sam_reclaim_items_state ON sam_reclaim_items (state, updated_at DESC);
CREATE INDEX ix_sam_reclaim_items_reclaimed ON sam_reclaim_items (reclaimed_at) WHERE state = 'reclaimed';

ALTER TABLE sam_cloud_connections ADD COLUMN allow_license_removal boolean NOT NULL DEFAULT false;

ALTER TABLE asset_actions DROP CONSTRAINT IF EXISTS asset_actions_kind_check;
ALTER TABLE asset_actions ADD CONSTRAINT asset_actions_kind_check
    CHECK (kind IN ('service','uninstall','agent-update','remote-support','agent-control','deploy','patch','script','notice'));
ALTER TABLE asset_actions DROP CONSTRAINT IF EXISTS asset_actions_operation_check;
ALTER TABLE asset_actions ADD CONSTRAINT asset_actions_operation_check
    CHECK (operation IN ('start','stop','restart','uninstall','update','install','pause','resume','disable','protect','unprotect','scan','run','health','show'));

-- Overlapping software: functions are built in (Resources/software-functions.json); these keep the choices.
CREATE TABLE software_function_settings (
    function_key text PRIMARY KEY CHECK (length(function_key) BETWEEN 1 AND 60),
    enabled      boolean NOT NULL,
    updated_by   text,
    updated_at   timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE software_function_decisions (
    function_key text NOT NULL CHECK (length(function_key) BETWEEN 1 AND 60),
    app_key      text NOT NULL CHECK (length(app_key) BETWEEN 1 AND 120),
    decision     text NOT NULL CHECK (decision IN ('standard','allowed','retire')),
    note         text CHECK (note IS NULL OR length(note) <= 1000),
    decided_by   text,
    decided_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (function_key, app_key)
);
-- One standard per function.
CREATE UNIQUE INDEX ux_software_function_standard ON software_function_decisions (function_key) WHERE decision = 'standard';
