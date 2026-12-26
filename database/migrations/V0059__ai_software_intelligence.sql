-- V0059 (build 176): software intelligence and AI tool discovery.
--  * software_inventory: category (desktop, server, development, database, security, backup, virtualization,
--    container, ai, system, other), uninstall key and per-user SID.
--  * software_packages: Python, Node.js, Store (AppX) and editor-extension packages of each device.
--  * ai_signatures: custom signatures and switched-off built-in ones (the built-in catalogue ships with the server).
--  * ai_detections: one row per device and AI product (and per source: the device's inventory, or a network probe),
--    with every status flag, version, confidence, models and endpoints; ai_detection_evidence: why; ai_detection_history:
--    when a product appeared, changed or disappeared.
--  * Port profile "AI services" for discovery scans.

SET search_path = zentriq, public;

ALTER TABLE software_inventory ADD COLUMN IF NOT EXISTS category text;
ALTER TABLE software_inventory ADD COLUMN IF NOT EXISTS registry_key text;
ALTER TABLE software_inventory ADD COLUMN IF NOT EXISTS user_sid text;
CREATE INDEX IF NOT EXISTS ix_software_inventory_category ON software_inventory (category);

CREATE TABLE IF NOT EXISTS software_packages (
    id           bigserial PRIMARY KEY,
    asset_id     uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    ecosystem    text NOT NULL CHECK (ecosystem IN ('pypi','npm','appx','vscode')),
    name         text NOT NULL,
    version      text,
    location     text,
    user_name    text,
    collected_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_software_packages_asset ON software_packages (asset_id);
CREATE INDEX IF NOT EXISTS ix_software_packages_name ON software_packages (ecosystem, lower(name));

CREATE TABLE IF NOT EXISTS ai_signatures (
    key          text PRIMARY KEY CHECK (key ~ '^[a-z0-9][a-z0-9-]{1,63}$'),
    builtin      boolean NOT NULL DEFAULT false,      -- true: a built-in signature's switch (definition is null)
    enabled      boolean NOT NULL DEFAULT true,
    definition   jsonb,                                -- custom signature (same format as the built-in catalogue)
    created_by   uuid REFERENCES users(id) ON DELETE SET NULL,
    created_at   timestamptz NOT NULL DEFAULT now(),
    updated_at   timestamptz NOT NULL DEFAULT now(),
    CHECK (builtin OR definition IS NOT NULL)
);

CREATE TABLE IF NOT EXISTS ai_detections (
    id                  bigserial PRIMARY KEY,
    asset_id            uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    signature_key       text NOT NULL,
    source              text NOT NULL DEFAULT 'inventory' CHECK (source IN ('inventory','network')),
    name                text NOT NULL,
    vendor              text,
    category            text NOT NULL,
    version             text,
    installed           boolean NOT NULL DEFAULT false,
    running             boolean NOT NULL DEFAULT false,
    service_registered  boolean NOT NULL DEFAULT false,
    network_reachable   boolean NOT NULL DEFAULT false,
    execution_observed  boolean NOT NULL DEFAULT false,
    status              text NOT NULL CHECK (status IN ('unknown','installed','service_registered','network_reachable','running','execution_observed')),
    agent_instance      boolean NOT NULL DEFAULT false,
    confidence          integer NOT NULL CHECK (confidence BETWEEN 0 AND 100),
    models              text[] NOT NULL DEFAULT '{}',
    endpoints           text[] NOT NULL DEFAULT '{}',
    signature_version   text,
    first_seen          timestamptz NOT NULL DEFAULT now(),
    last_seen           timestamptz NOT NULL DEFAULT now(),
    last_changed        timestamptz NOT NULL DEFAULT now(),
    UNIQUE (asset_id, signature_key, source)
);
CREATE INDEX IF NOT EXISTS ix_ai_detections_key ON ai_detections (signature_key);
CREATE INDEX IF NOT EXISTS ix_ai_detections_category ON ai_detections (category, status);
CREATE INDEX IF NOT EXISTS ix_ai_detections_first ON ai_detections (first_seen);

CREATE TABLE IF NOT EXISTS ai_detection_evidence (
    id            bigserial PRIMARY KEY,
    detection_id  bigint NOT NULL REFERENCES ai_detections(id) ON DELETE CASCADE,
    asset_id      uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    type          text NOT NULL,
    status        text NOT NULL,
    detail        text NOT NULL,
    confidence    integer NOT NULL CHECK (confidence BETWEEN 0 AND 100),
    observed_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_ai_evidence_detection ON ai_detection_evidence (detection_id);

CREATE TABLE IF NOT EXISTS ai_detection_history (
    id             bigserial PRIMARY KEY,
    asset_id       uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    signature_key  text NOT NULL,
    source         text NOT NULL,
    name           text NOT NULL,
    event          text NOT NULL CHECK (event IN ('detected','changed','removed')),
    status         text,
    version        text,
    confidence     integer,
    detail         text,
    at             timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_ai_history_asset ON ai_detection_history (asset_id, at DESC);
CREATE INDEX IF NOT EXISTS ix_ai_history_at ON ai_detection_history (at DESC);

INSERT INTO discovery_port_profiles (name, description, tcp_ports, udp_probes, icmp, builtin, is_default)
SELECT 'AI services', 'Windows and Linux management plus the default ports of local AI runtimes and AI workflow platforms (Ollama, LM Studio, vLLM, LocalAI, llama.cpp, n8n, Flowise, Langflow, Open WebUI). Ports are probed; a service is reported only when its answer identifies it.',
       '{22,80,135,443,445,3389,5985,5986,1234,3000,5678,7860,8000,8080,11434}', '{netbios,mdns}', true, true, false
WHERE NOT EXISTS (SELECT 1 FROM discovery_port_profiles WHERE name = 'AI services');
