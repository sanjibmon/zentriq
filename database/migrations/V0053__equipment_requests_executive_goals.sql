-- V0053 (build 164): equipment requests from stock and the executive summary with goals.
--  * request_catalog: what people may ask for — an IT asset of a device class (optionally only some models) or an IT
--    accessory — and whether IT approves each request first.
--  * equipment_requests: each request (REQ-000123), from the tray of a Windows device (asset_id = that device) or entered
--    by IT in the console, and where it stands: submitted (waiting for approval), waiting for stock, reserved (an IT
--    asset in stock set to Reserved, or a quantity of an accessory held at a location), fulfilled (assigned / issued),
--    denied or cancelled.
--  * exec_goals: the target of a key figure of the executive summary (with due date and owner).
--  * kpi_snapshots: the value of each key figure per day (the trend of the executive summary).

-- A model pattern of the catalogue as an ILIKE pattern: '*' is any text; without '*' the text may appear anywhere.
-- (Same rule as EquipmentRequests.ModelLike.)
CREATE FUNCTION request_model_like(p text) RETURNS text LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE
        WHEN p IS NULL OR btrim(p) = '' THEN NULL
        WHEN position('*' IN p) > 0 THEN replace(replace(replace(replace(btrim(p), '\', '\\'), '%', '\%'), '_', '\_'), '*', '%')
        ELSE '%' || replace(replace(replace(btrim(p), '\', '\\'), '%', '\%'), '_', '\_') || '%'
    END
$$;

CREATE TABLE request_catalog (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name          text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 120),
    description   text CHECK (description IS NULL OR length(description) <= 1000),
    category      text CHECK (category IS NULL OR length(category) <= 60),
    kind          text NOT NULL CHECK (kind IN ('asset','accessory')),
    asset_class   text CHECK (asset_class IS NULL OR asset_class IN ('laptop','desktop','mobile','server','virtual','network','printer','other')),
    model_pattern text CHECK (model_pattern IS NULL OR length(model_pattern) <= 120),
    accessory_id  uuid REFERENCES accessory_items(id) ON DELETE CASCADE,
    approval      boolean NOT NULL DEFAULT true,
    max_quantity  integer NOT NULL DEFAULT 1 CHECK (max_quantity BETWEEN 1 AND 50),
    active        boolean NOT NULL DEFAULT true,
    sort          integer NOT NULL DEFAULT 0,
    created_at    timestamptz NOT NULL DEFAULT now(),
    updated_at    timestamptz NOT NULL DEFAULT now(),
    updated_by    text,
    CHECK ((kind = 'asset' AND asset_class IS NOT NULL AND accessory_id IS NULL) OR (kind = 'accessory' AND accessory_id IS NOT NULL AND asset_class IS NULL))
);
CREATE UNIQUE INDEX ux_request_catalog_name ON request_catalog (lower(btrim(name)));

CREATE SEQUENCE equipment_request_number START 1;

CREATE TABLE equipment_requests (
    id                   uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    number               bigint NOT NULL UNIQUE DEFAULT nextval('equipment_request_number'),
    catalog_id           uuid REFERENCES request_catalog(id) ON DELETE SET NULL,
    item_name            text NOT NULL,
    kind                 text NOT NULL CHECK (kind IN ('asset','accessory')),
    quantity             integer NOT NULL DEFAULT 1 CHECK (quantity BETWEEN 1 AND 50),
    accessory_id         uuid REFERENCES accessory_items(id) ON DELETE SET NULL,
    asset_class          text,
    model_pattern        text,
    state              text NOT NULL DEFAULT 'submitted'
                         CHECK (state IN ('submitted','waiting_stock','reserved','fulfilled','denied','cancelled')),
    source               text NOT NULL CHECK (source IN ('tray','console')),
    -- The device the request was sent from (tray); data scope applies to it.
    asset_id             uuid REFERENCES assets(id) ON DELETE SET NULL,
    requester_user       text,
    person               text NOT NULL CHECK (length(btrim(person)) BETWEEN 1 AND 200),
    email                text CHECK (email IS NULL OR length(email) <= 254),
    department_id        uuid REFERENCES departments(id) ON DELETE SET NULL,
    location_id          uuid REFERENCES locations(id) ON DELETE SET NULL,
    reason               text CHECK (reason IS NULL OR length(reason) <= 1000),
    needed_by            date,
    reserved_asset_id    uuid REFERENCES assets(id) ON DELETE SET NULL,
    reserved_from_status text,
    reserved_location_id uuid REFERENCES locations(id) ON DELETE SET NULL,
    fulfilled_asset_id   uuid REFERENCES assets(id) ON DELETE SET NULL,
    waited_for_stock     boolean NOT NULL DEFAULT false,
    note                 text CHECK (note IS NULL OR length(note) <= 1000),
    notice               text,
    decided_by           text,
    approved_at          timestamptz,
    reserved_at          timestamptz,
    fulfilled_at         timestamptz,
    closed_at            timestamptz,
    fulfilled_by         text,
    created_by           text,
    created_at           timestamptz NOT NULL DEFAULT now(),
    updated_at           timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_equipment_requests_state ON equipment_requests (state, created_at);
CREATE INDEX ix_equipment_requests_accessory ON equipment_requests (accessory_id, reserved_location_id) WHERE state = 'reserved';
CREATE INDEX ix_equipment_requests_user ON equipment_requests (asset_id, lower(requester_user));
-- An IT asset can be reserved for one request at a time.
CREATE UNIQUE INDEX ux_equipment_requests_reserved ON equipment_requests (reserved_asset_id) WHERE state = 'reserved' AND reserved_asset_id IS NOT NULL;

CREATE TABLE exec_goals (
    kpi        text PRIMARY KEY CHECK (kpi ~ '^[a-z][a-z0-9_]{1,40}$'),
    target     numeric NOT NULL,
    due_date   date,
    owner      text CHECK (owner IS NULL OR length(owner) <= 120),
    note       text CHECK (note IS NULL OR length(note) <= 500),
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by text
);

CREATE TABLE kpi_snapshots (
    kpi   text NOT NULL,
    day   date NOT NULL,
    value numeric,
    at    timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (kpi, day)
);
