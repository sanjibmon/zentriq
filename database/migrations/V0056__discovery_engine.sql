-- Build 173: Universal IP discovery engine (Phase 1).
--  * Port profiles: the TCP ports and UDP probes a scan uses, editable by administrators (built-in ones are read-only).
--  * Network ranges: named address ranges with location, VLAN and segment, chosen when a scan starts.
--  * Per-address reachability evidence (online, partial, filtered, unresponsive, offline, error) with first and last seen.
--  * asset_addresses: every IPv4 address known for a device (from inventory and from scans), so scans match devices by
--    an index instead of reading every inventory document. An address is evidence, never the identity of a device.
--  * Scheduled discovery profiles (the schedule and next_run_at columns existed but were not used).

CREATE TABLE discovery_port_profiles (
    id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name        text NOT NULL UNIQUE CHECK (length(name) BETWEEN 1 AND 120),
    description text NOT NULL DEFAULT '' CHECK (length(description) <= 500),
    tcp_ports   integer[] NOT NULL DEFAULT '{}' CHECK (cardinality(tcp_ports) <= 1024 AND 0 < ALL (tcp_ports) AND 65536 > ALL (tcp_ports)),
    udp_probes  text[] NOT NULL DEFAULT '{}' CHECK (udp_probes <@ ARRAY['snmp','netbios','mdns','ssdp','dns','ntp']::text[]),
    icmp        boolean NOT NULL DEFAULT true,
    builtin     boolean NOT NULL DEFAULT false,
    is_default  boolean NOT NULL DEFAULT false,
    created_by  uuid REFERENCES users(id) ON DELETE SET NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    updated_at  timestamptz NOT NULL DEFAULT now(),
    CHECK (cardinality(tcp_ports) > 0 OR cardinality(udp_probes) > 0 OR icmp)
);
CREATE UNIQUE INDEX discovery_port_profiles_one_default ON discovery_port_profiles (is_default) WHERE is_default;

INSERT INTO discovery_port_profiles (name, description, tcp_ports, udp_probes, icmp, builtin, is_default) VALUES
 ('Standard', 'Recommended. Remote administration, file sharing, directory, web, database, printing, virtualization, storage, network management and remote access: 44 TCP ports, plus SNMP, NetBIOS, mDNS and SSDP.',
  '{21,22,23,25,53,80,88,110,135,139,143,389,443,445,515,548,554,631,636,902,1433,1521,2049,3260,3306,3389,4443,5000,5060,5432,5900,5985,5986,8006,8080,8291,8443,9100,9101,9102,10443,1723,3268,5001}',
  '{snmp,netbios,mdns,ssdp}', true, true, true),
 ('Quick', 'Fewest probes: Windows, Linux, web and printers. For a first look at a large network.',
  '{22,80,135,443,445,3389,5985,9100}', '{netbios,mdns,ssdp}', true, true, false),
 ('Infrastructure', 'Network, storage and virtualization equipment: switches, routers, firewalls, hypervisors, NAS and SAN.',
  '{22,23,80,111,179,443,445,548,830,902,2049,3260,4443,5000,5001,5480,8006,8080,8291,8443,8728,9443,10443}',
  '{snmp,dns,ntp,ssdp,mdns}', true, true, false),
 ('Servers', 'Windows and Linux servers: directory, database, file and remote administration services.',
  '{22,53,80,88,111,135,139,389,443,445,636,1433,1521,2049,3268,3306,3389,5432,5985,5986,27017}',
  '{netbios,dns,ntp}', true, true, false);

CREATE TABLE discovery_networks (
    id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name        text NOT NULL UNIQUE CHECK (length(name) BETWEEN 1 AND 120),
    targets     text NOT NULL CHECK (length(targets) BETWEEN 1 AND 20000),
    exclusions  text NOT NULL DEFAULT '' CHECK (length(exclusions) <= 20000),
    location_id uuid REFERENCES locations(id) ON DELETE SET NULL,
    vlan        integer CHECK (vlan IS NULL OR vlan BETWEEN 1 AND 4094),
    segment     text CHECK (segment IS NULL OR length(segment) <= 120),
    description text NOT NULL DEFAULT '' CHECK (length(description) <= 500),
    created_by  uuid REFERENCES users(id) ON DELETE SET NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    updated_at  timestamptz NOT NULL DEFAULT now()
);

-- Scheduling of saved profiles.
ALTER TABLE discovery_profiles ADD COLUMN last_run_at timestamptz;
ALTER TABLE discovery_profiles ADD COLUMN last_scan_id uuid REFERENCES discovery_scans(id) ON DELETE SET NULL;
CREATE INDEX discovery_profiles_due ON discovery_profiles (next_run_at) WHERE enabled AND schedule IS NOT NULL;

-- What the scan is doing now (shown with the live progress).
ALTER TABLE discovery_scans ADD COLUMN phase text;

-- Per-target evidence. reachability is NULL for results of scans before build 173.
ALTER TABLE scan_results ADD COLUMN reachability text
    CHECK (reachability IS NULL OR reachability IN ('online','partial','filtered','unresponsive','offline','error'));
ALTER TABLE scan_results ADD COLUMN methods text[] NOT NULL DEFAULT '{}';
ALTER TABLE scan_results ADD COLUMN response_ms integer;
ALTER TABLE scan_results ADD COLUMN mac_address macaddr;
ALTER TABLE scan_results ADD COLUMN udp_services text[] NOT NULL DEFAULT '{}';
ALTER TABLE scan_results ADD COLUMN services jsonb NOT NULL DEFAULT '[]';
CREATE INDEX scan_results_asset ON scan_results (asset_id) WHERE asset_id IS NOT NULL;
CREATE INDEX scan_results_ip ON scan_results (ip_address) WHERE ip_address IS NOT NULL;
CREATE INDEX scan_results_reach ON scan_results (scan_id, reachability);

-- The latest evidence for every address a scan has probed.
CREATE TABLE discovered_addresses (
    ip              inet PRIMARY KEY,
    asset_id        uuid REFERENCES assets(id) ON DELETE SET NULL,
    hostname        text,
    mac_address     macaddr,
    reachability    text NOT NULL CHECK (reachability IN ('online','partial','filtered','unresponsive','offline','error')),
    methods         text[] NOT NULL DEFAULT '{}',
    open_ports      integer[] NOT NULL DEFAULT '{}',
    udp_services    text[] NOT NULL DEFAULT '{}',
    services        jsonb NOT NULL DEFAULT '[]',
    response_ms     integer,
    first_seen_at   timestamptz,          -- first time anything answered at this address
    last_seen_at    timestamptz,          -- last time anything answered
    last_checked_at timestamptz NOT NULL DEFAULT now(),
    last_scan_id    uuid REFERENCES discovery_scans(id) ON DELETE SET NULL,
    times_seen      integer NOT NULL DEFAULT 0
);
CREATE INDEX discovered_addresses_asset ON discovered_addresses (asset_id) WHERE asset_id IS NOT NULL;
CREATE INDEX discovered_addresses_mac ON discovered_addresses (mac_address) WHERE mac_address IS NOT NULL;
CREATE INDEX discovered_addresses_reach ON discovered_addresses (reachability, last_checked_at DESC);

-- Addresses of each device. source: inventory (agent or credentialed collection) or discovery (a scan matched it).
CREATE TABLE asset_addresses (
    asset_id      uuid NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    ip            inet NOT NULL,
    mac_address   macaddr,
    interface     text,
    source        text NOT NULL CHECK (source IN ('inventory','discovery')),
    first_seen_at timestamptz NOT NULL DEFAULT now(),
    last_seen_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (asset_id, ip, source)
);
CREATE INDEX asset_addresses_ip ON asset_addresses (ip);
CREATE INDEX asset_addresses_mac ON asset_addresses (mac_address) WHERE mac_address IS NOT NULL;

-- Addresses already known from stored inventory documents (IPv4 adapters with a valid address).
INSERT INTO asset_addresses (asset_id, ip, mac_address, interface, source, first_seen_at, last_seen_at)
SELECT DISTINCT ON (d.asset_id, ip.v)
       d.asset_id, ip.v::inet,
       CASE WHEN (n ->> 'mac') ~* '^([0-9a-f]{2}[:-]){5}[0-9a-f]{2}$' THEN (n ->> 'mac')::macaddr END,
       left(n ->> 'name', 200), 'inventory', d.collected_at, d.collected_at
  FROM asset_inventory_documents d
  JOIN assets a ON a.id = d.asset_id AND a.status = 'active'
  CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(d.document -> 'network') = 'array' THEN d.document -> 'network' ELSE '[]' END) n
  CROSS JOIN LATERAL jsonb_array_elements_text(CASE WHEN jsonb_typeof(n -> 'ipv4') = 'array' THEN n -> 'ipv4' ELSE '[]' END) ip(v)
 WHERE ip.v ~ '^(25[0-5]|2[0-4][0-9]|1?[0-9]?[0-9])(\.(25[0-5]|2[0-4][0-9]|1?[0-9]?[0-9])){3}$'
   AND ip.v NOT LIKE '127.%' AND ip.v NOT LIKE '169.254.%' AND ip.v <> '0.0.0.0'
ON CONFLICT DO NOTHING;

-- Indexes recommended by the Phase 0 audit.
CREATE INDEX IF NOT EXISTS assets_fqdn_lower ON assets (lower(fqdn)) WHERE fqdn IS NOT NULL;
CREATE INDEX IF NOT EXISTS agent_registrations_asset ON agent_registrations (asset_id) WHERE asset_id IS NOT NULL;

-- Discovery settings: retries per probe, the most ports a custom profile may hold, and how long finished scans are kept
-- (0 = keep until deleted by hand).
INSERT INTO system_settings (key, value) VALUES
 ('discovery.retries', '1'),
 ('discovery.max_profile_ports', '1024'),
 ('discovery.scan_retention_days', '0')
ON CONFLICT (key) DO NOTHING;
