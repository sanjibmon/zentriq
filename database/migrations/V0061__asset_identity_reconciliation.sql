-- V0061 (build 181, Phase 7): asset identity, deduplication and reconciliation.
--  * asset_identity_reviews: what an administrator should decide (ambiguous matches, possible duplicates, devices with
--    the same name but other hardware, reused agent identities, possible clones) and what was decided. "Not the same
--    device" and "replacement" decisions keep two records from being merged again.
--  * asset_address_history: every address and adapter a device had, with first and last seen (asset_addresses keeps
--    only the current ones).
--  * asset_identifiers.last_seen_at / source: when each identity (MAC, UUID, serial, agent) was last reported.
--  * assets.identity: the last identity decision (outcome, confidence, reasons); assets.replaced_by: the device that
--    replaced this one.
--  * asset_changes takes network, operating system, agent, status, identity and AI changes as well.

SET search_path = zentriq, public;

CREATE TABLE IF NOT EXISTS asset_identity_reviews (
    id              bigserial PRIMARY KEY,
    kind            text NOT NULL CHECK (kind IN ('ambiguous_match','possible_match','duplicate','duplicate_candidate',
                                                  'same_name_different_hardware','possible_clone','agent_identity_reused',
                                                  'hardware_identity_changed')),
    -- The record the observation was stored on (new or updated). Named asset_id for row-level security.
    asset_id        uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    -- The other record it may be the same device as (null for reviews about one record).
    other_asset_id  uuid REFERENCES assets(id) ON DELETE CASCADE,
    reason          text NOT NULL,
    evidence        jsonb,
    source          text,
    status          text NOT NULL DEFAULT 'open' CHECK (status IN ('open','merged','distinct','replacement','dismissed','resolved')),
    occurrences     integer NOT NULL DEFAULT 1,
    created_at      timestamptz NOT NULL DEFAULT now(),
    last_seen_at    timestamptz NOT NULL DEFAULT now(),
    decided_at      timestamptz,
    decided_by      uuid,
    decided_by_name text,
    note            text
);
-- One open review per pair and kind (either order).
CREATE UNIQUE INDEX IF NOT EXISTS ux_identity_reviews_open ON asset_identity_reviews
    (kind, LEAST(asset_id, COALESCE(other_asset_id, asset_id)), GREATEST(asset_id, COALESCE(other_asset_id, asset_id))) WHERE status = 'open';
CREATE INDEX IF NOT EXISTS ix_identity_reviews_status ON asset_identity_reviews (status, last_seen_at DESC);
CREATE INDEX IF NOT EXISTS ix_identity_reviews_other ON asset_identity_reviews (other_asset_id);

CREATE TABLE IF NOT EXISTS asset_address_history (
    asset_id    uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    ip          inet NOT NULL,
    -- 00:00:00:00:00:00 when the adapter was not known.
    mac_address macaddr NOT NULL DEFAULT '00:00:00:00:00:00',
    interface   text,
    source      text NOT NULL,
    first_seen  timestamptz NOT NULL DEFAULT now(),
    last_seen   timestamptz NOT NULL DEFAULT now(),
    sightings   integer NOT NULL DEFAULT 1,
    PRIMARY KEY (asset_id, ip, mac_address)
);
CREATE INDEX IF NOT EXISTS ix_address_history_ip ON asset_address_history (ip, last_seen DESC);
CREATE INDEX IF NOT EXISTS ix_address_history_mac ON asset_address_history (mac_address) WHERE mac_address <> '00:00:00:00:00:00';

INSERT INTO asset_address_history (asset_id, ip, mac_address, interface, source, first_seen, last_seen)
SELECT asset_id, ip, COALESCE(mac_address, '00:00:00:00:00:00'), max(interface), min(source), min(first_seen_at), max(last_seen_at)
  FROM asset_addresses GROUP BY asset_id, ip, COALESCE(mac_address, '00:00:00:00:00:00')
ON CONFLICT DO NOTHING;
INSERT INTO asset_address_history (asset_id, ip, mac_address, source, first_seen, last_seen)
SELECT id, primary_ip, COALESCE(mac_address, '00:00:00:00:00:00'), source, first_seen_at, last_seen_at
  FROM assets WHERE primary_ip IS NOT NULL
ON CONFLICT DO NOTHING;

ALTER TABLE asset_identifiers
    ADD COLUMN IF NOT EXISTS last_seen_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN IF NOT EXISTS source text;
UPDATE asset_identifiers SET last_seen_at = created_at WHERE last_seen_at > created_at;

ALTER TABLE assets
    ADD COLUMN IF NOT EXISTS identity jsonb,
    ADD COLUMN IF NOT EXISTS replaced_by uuid REFERENCES assets(id) ON DELETE SET NULL;

ALTER TABLE asset_changes DROP CONSTRAINT IF EXISTS asset_changes_kind_check;
ALTER TABLE asset_changes ADD CONSTRAINT asset_changes_kind_check
    CHECK (kind IN ('hardware','software','network','os','agent','status','identity','ai'));
ALTER TABLE asset_changes DROP CONSTRAINT IF EXISTS asset_changes_change_check;
ALTER TABLE asset_changes ADD CONSTRAINT asset_changes_change_check
    CHECK (change IN ('added','removed','changed','installed','uninstalled','updated','merged','moved','detected','reviewed','replaced','reinstalled'));
