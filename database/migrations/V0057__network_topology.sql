-- V0057 (build 174): enterprise network infrastructure and topology.
--  * SNMP v1 credentials (besides v2c and v3).
--  * VLAN membership of every port (Q-BRIDGE egress ports, Cisco trunk VLANs).
--  * sysObjectID, the vendor profile used and the vendor's own values per network device.
--  * Access points a wireless controller manages, as neighbours with protocol 'wlc'.
--  * network_links: one row per physical link between two devices (or a device and an endpoint), with the evidence for
--    it (LLDP / CDP from one or both sides, a controller's AP table, the MAC address table), a confidence and the VLANs
--    the link carries. Rebuilt after each full network refresh; a link is created only when evidence supports it.
--  * Custom SNMP vendor profiles.
--  * New device types: VPN appliance (vpn_gateway), SAN / storage array (san).
SET search_path = zentriq, public;

ALTER TABLE credentials DROP CONSTRAINT IF EXISTS credentials_kind_check;
ALTER TABLE credentials ADD CONSTRAINT credentials_kind_check
    CHECK (kind IN ('windows_domain','windows_local','ssh_password','ssh_key','snmp_v1','snmp_v2c','snmp_v3','ldap_bind'));

ALTER TABLE network_interfaces ADD COLUMN IF NOT EXISTS vlans integer[] NOT NULL DEFAULT '{}';

ALTER TABLE network_devices
    ADD COLUMN IF NOT EXISTS sys_object_id text,
    ADD COLUMN IF NOT EXISTS vendor_profile text,
    ADD COLUMN IF NOT EXISTS vendor_profile_name text,
    ADD COLUMN IF NOT EXISTS vendor_facts jsonb NOT NULL DEFAULT '[]',
    ADD COLUMN IF NOT EXISTS managed_aps integer NOT NULL DEFAULT 0;

ALTER TABLE network_neighbors DROP CONSTRAINT IF EXISTS network_neighbors_protocol_check;
ALTER TABLE network_neighbors ADD CONSTRAINT network_neighbors_protocol_check CHECK (protocol IN ('lldp','cdp','wlc'));

CREATE TABLE IF NOT EXISTS network_links (
    id              bigserial PRIMARY KEY,
    -- Side A: the device that reported the link (or, for a link both sides report, either of them). Named asset_id so
    -- row-level security limits scoped users to links of their own devices.
    asset_id        uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    if_index        integer NOT NULL DEFAULT 0,          -- 0 = port not known (an access point in a controller's table)
    port            text,
    -- Side B: an inventoried device, or a neighbour that is not in the inventory (peer_key 'n:<chassis or name>').
    peer_asset_id   uuid REFERENCES assets(id) ON DELETE CASCADE,
    peer_key        text NOT NULL,
    peer_name       text,
    peer_if_index   integer,
    peer_port       text,
    -- switch-switch, router-switch, firewall-switch, switch-access_point, wireless_controller-access_point, switch-endpoint …
    kind            text NOT NULL,
    -- lldp:a, lldp:b, cdp:a, cdp:b, wlc:a, mac:a, unmanaged, vlan_mismatch
    evidence        text[] NOT NULL DEFAULT '{}',
    -- confirmed: both sides report it · reported: one side reports it (LLDP / CDP / controller) · learned: MAC address table
    confidence      text NOT NULL CHECK (confidence IN ('confirmed','reported','learned')),
    vlans           integer[] NOT NULL DEFAULT '{}',
    native_vlan     integer,
    first_seen      timestamptz NOT NULL DEFAULT now(),
    last_seen       timestamptz NOT NULL DEFAULT now(),
    UNIQUE (asset_id, if_index, peer_key)
);
CREATE INDEX IF NOT EXISTS ix_network_links_peer ON network_links (peer_asset_id);
CREATE INDEX IF NOT EXISTS ix_network_links_kind ON network_links (kind);
CREATE INDEX IF NOT EXISTS ix_network_links_vlans ON network_links USING gin (vlans);

CREATE TABLE IF NOT EXISTS snmp_vendor_profiles (
    id                uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name              text NOT NULL UNIQUE CHECK (length(name) BETWEEN 1 AND 100),
    vendor            text,
    sys_object_prefix text NOT NULL CHECK (sys_object_prefix ~ '^1\.3\.6\.1\.4\.1\.[0-9]+(\.[0-9]+)*$'),
    device_type       text,
    model_oid         text,
    serial_oid        text,
    firmware_oid      text,
    firmware_regex    text,
    enabled           boolean NOT NULL DEFAULT true,
    created_at        timestamptz NOT NULL DEFAULT now(),
    updated_at        timestamptz NOT NULL DEFAULT now(),
    created_by        uuid REFERENCES users(id) ON DELETE SET NULL
);

-- Asset lifecycle class of the new device types.
CREATE OR REPLACE FUNCTION lifecycle_class(t text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE lower(coalesce(t, ''))
        WHEN 'laptop' THEN 'laptop' WHEN 'notebook' THEN 'laptop' WHEN 'tablet' THEN 'laptop'
        WHEN 'desktop' THEN 'desktop' WHEN 'endpoint' THEN 'desktop' WHEN 'workstation' THEN 'desktop' WHEN 'all-in-one' THEN 'desktop'
        WHEN 'mobile' THEN 'mobile'
        WHEN 'server' THEN 'server' WHEN 'hypervisor' THEN 'server' WHEN 'storage' THEN 'server' WHEN 'san' THEN 'server' WHEN 'virtual_host' THEN 'server'
        WHEN 'virtual' THEN 'virtual'
        WHEN 'switch' THEN 'network' WHEN 'router' THEN 'network' WHEN 'firewall' THEN 'network' WHEN 'access_point' THEN 'network'
        WHEN 'wireless_controller' THEN 'network' WHEN 'load_balancer' THEN 'network' WHEN 'vpn_gateway' THEN 'network'
        WHEN 'network' THEN 'network' WHEN 'network_device' THEN 'network'
        WHEN 'printer' THEN 'printer' WHEN 'mfp' THEN 'printer' WHEN 'scanner' THEN 'printer'
        ELSE 'other' END
$$;

