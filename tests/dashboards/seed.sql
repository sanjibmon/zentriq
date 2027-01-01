-- Test data for the dashboard checks (tests/dashboards/server.py): an invented organisation with 420 devices (tests/dashboards/scale.sql copies them for larger data). Never part of
-- the product. The awkward cases are on purpose: unknown values, devices without an agent, offline and never connected
-- agents, retired devices, findings on retired devices, scans that failed, licences that are missing, ended or not measured.
SET search_path = zentriq, public;
SELECT setseed(0.42);

INSERT INTO departments (name) SELECT 'Department ' || to_char(i, 'FM00') FROM generate_series(1, 15) i;
INSERT INTO locations (name) SELECT unnest(ARRAY['Example HQ', 'Example North', 'Example South', 'Example Warehouse']);

CREATE TEMP TABLE t AS
SELECT i, gen_random_uuid() AS id,
       CASE WHEN i <= 300 THEN 'endpoint' WHEN i <= 350 THEN 'server' WHEN i <= 380 THEN 'network_device' WHEN i <= 395 THEN 'printer' ELSE 'iot' END AS cat,
       CASE WHEN i <= 300 THEN CASE WHEN i % 10 = 0 THEN 'linux' WHEN i % 17 = 0 THEN 'macos' ELSE 'windows' END WHEN i <= 350 THEN CASE WHEN i % 3 = 0 THEN 'linux' ELSE 'windows' END WHEN i <= 380 THEN 'network' ELSE 'other' END AS os,
       CASE WHEN i % 40 = 7 THEN 'retired' ELSE 'active' END AS st,
       (i <= 350 AND i % 9 <> 0) AS agent
  FROM generate_series(1, 420) i;

INSERT INTO assets (id, hostname, primary_ip, category, os_family, os_name, status, department_id, location_id, criticality, source, inventory_status, inventory_source, first_seen_at, last_seen_at, last_inventory_at, retired_at, device_type, manufacturer, serial_number)
SELECT t.id, 'EXAMPLE-' || to_char(i, 'FM000'), ('10.20.' || i / 250 || '.' || (i % 250 + 1))::inet, cat, os,
       CASE os WHEN 'windows' THEN CASE WHEN cat = 'server' THEN 'Windows Server 2022' WHEN i % 4 = 0 THEN 'Windows 10 Pro' ELSE 'Windows 11 Pro' END WHEN 'linux' THEN 'Ubuntu 24.04 LTS' WHEN 'macos' THEN 'macOS 15' END,
       st, CASE WHEN i % 11 = 0 THEN NULL ELSE (SELECT id FROM departments ORDER BY name OFFSET i % 15 LIMIT 1) END, CASE WHEN i % 13 = 0 THEN NULL ELSE (SELECT id FROM locations ORDER BY name OFFSET i % 4 LIMIT 1) END,
       'Medium', CASE WHEN agent THEN 'agent' ELSE 'scan' END,
       CASE WHEN agent AND i % 23 <> 0 THEN 'success' WHEN NOT agent AND i <= 380 AND i % 2 = 0 THEN 'success' WHEN i % 23 = 0 THEN 'failed' ELSE 'not_collected' END, CASE WHEN agent THEN 'agent' WHEN i <= 380 AND i % 2 = 0 THEN 'winrm' END,
       now() - make_interval(days => CASE WHEN i % 20 = 0 THEN i % 7 ELSE 20 + (i * 7) % 400 END, hours => 1),
       now() - make_interval(days => CASE WHEN i % 14 = 3 THEN 12 WHEN i % 31 = 5 THEN 70 WHEN i % 6 = 1 THEN 2 ELSE 0 END, hours => 2), now() - make_interval(days => CASE WHEN i % 14 = 3 THEN 12 ELSE 0 END, hours => 3),
       CASE WHEN st = 'retired' THEN now() - interval '5 days' END,
       CASE cat WHEN 'endpoint' THEN CASE WHEN i % 3 = 0 THEN 'desktop' ELSE 'laptop' END WHEN 'server' THEN CASE WHEN i % 2 = 0 THEN 'virtual' ELSE 'server' END WHEN 'network_device' THEN 'switch' WHEN 'printer' THEN 'printer' END,
       CASE WHEN i <= 350 THEN (ARRAY['Example One', 'Example Two', 'Example Three'])[1 + i % 3] END, 'EX' || (100000 + i)
  FROM t;

INSERT INTO agent_registrations (asset_id, agent_version, status, enrolled_at, last_checkin_at, hostname, os_name, platform, last_inventory_at, online_until, cert_not_after, capabilities)
SELECT id, CASE WHEN i % 5 = 0 THEN '1.1.1.150' WHEN i % 7 = 0 THEN '1.1.1.170' ELSE '1.1.1.185' END, CASE WHEN i % 50 = 1 THEN 'revoked' ELSE 'active' END, now() - interval '30 days',
       CASE WHEN i % 47 = 2 THEN NULL WHEN i % 14 = 3 THEN now() - interval '12 days' WHEN i % 6 = 1 THEN now() - interval '2 days' ELSE now() - interval '5 minutes' END, 'EXAMPLE-' || to_char(i, 'FM000'), 'Example OS',
       CASE os WHEN 'windows' THEN 'windows-x64' WHEN 'linux' THEN 'linux-x64' ELSE 'macos-arm64' END, CASE WHEN i % 47 = 2 THEN NULL WHEN i % 29 = 4 THEN now() - interval '3 days' ELSE now() - interval '1 hour' END,
       CASE WHEN i % 47 = 2 OR i % 14 = 3 OR i % 6 = 1 THEN now() - interval '1 day' ELSE now() + interval '1 day' END, now() + interval '200 days',
       CASE WHEN os = 'macos' THEN ARRAY['presence'] ELSE ARRAY['presence', 'patch-management', 'security-pack', 'scripts'] END
  FROM t WHERE agent;

INSERT INTO hardware_inventory (asset_id, vendor, model, cpu, cpu_cores, ram_gb, disks, serial_number, chassis, source)
SELECT t.id, (ARRAY['Example One', 'Example Two', 'Example Three'])[1 + i % 3], 'Model ' || i % 5, 'Example CPU ' || i % 4, (ARRAY[4, 8, 12, 16])[1 + i % 4], (ARRAY[8, 16, 32, 64])[1 + i % 4], '[]', 'EX' || (100000 + i), 'laptop', 'agent'
  FROM t JOIN assets a ON a.id = t.id WHERE a.inventory_status = 'success' AND i <= 350;
INSERT INTO asset_inventory_documents (asset_id, source, collected_at, document)
SELECT t.id, 'agent', now() - interval '1 hour', jsonb_build_object('os', jsonb_build_object('family', os),
         'hardware', jsonb_build_object('isVirtual', cat = 'server' AND i % 2 = 0, 'tpmPresent', i % 8 <> 0,
           'disks', jsonb_build_array(jsonb_build_object('sizeBytes', (ARRAY[256, 512, 1024, 2048])[1 + i % 4]::bigint * 1000000000)),
           'volumes', jsonb_build_array(jsonb_build_object('sizeBytes', 500000000000, 'freeBytes', CASE WHEN i % 12 = 0 THEN 20000000000 WHEN i % 5 = 0 THEN 90000000000 ELSE 300000000000 END))),
         'security', CASE WHEN i % 15 = 0 THEN '{}'::jsonb ELSE jsonb_build_object('diskEncryption', i % 3 <> 0, 'firewallEnabled', i % 20 <> 0, 'secureBoot', i % 6 <> 0, 'antivirus', jsonb_build_array(jsonb_build_object('name', 'Example AV', 'enabled', i % 25 <> 0))) END)
  FROM t JOIN assets a ON a.id = t.id WHERE a.inventory_status = 'success' AND i <= 350;
INSERT INTO software_inventory (asset_id, name, publisher, version, installed_on, source, category)
SELECT t.id, 'Example App ' || to_char(s, 'FM00'), CASE WHEN s % 9 = 0 THEN NULL ELSE 'Example Publisher ' || s % 7 END, '1.' || (t.i + s) % 4, current_date - (t.i % 60), 'agent', (ARRAY['desktop', 'database', 'development', 'backup', 'security'])[1 + s % 5]
  FROM t JOIN assets a ON a.id = t.id AND a.inventory_status = 'success' AND t.i <= 350 CROSS JOIN generate_series(1, 40) s WHERE (t.i * s) % (2 + s % 9) = 0;

INSERT INTO vuln_cves (cve_id, severity, cvss_score, kev, title) SELECT 'CVE-2026-' || (90000 + c), (ARRAY['critical', 'high', 'medium', 'low'])[1 + c % 4], (ARRAY[9.8, 8.1, 5.5, 3.1])[1 + c % 4], c % 12 = 0, 'Example vulnerability ' || c FROM generate_series(1, 60) c;
INSERT INTO vuln_findings (asset_id, cve_id, software_name, vendor, product, status, priority, risk_score, first_seen_at, last_seen_at, due_at, fixed_at, source)
SELECT t.id, 'CVE-2026-' || (90000 + c), 'Example App ' || to_char(c % 40 + 1, 'FM00'), 'example', 'app', s.st, 'P2', 40 + c, now() - make_interval(days => 1 + (t.i * c) % 200), now(), now() + make_interval(days => 20 - (t.i * c) % 60),
       CASE WHEN s.st = 'fixed' THEN now() - make_interval(hours => 1 + (t.i * c) % 20) END, 'software'
  FROM t CROSS JOIN generate_series(1, 60) c CROSS JOIN LATERAL (SELECT CASE (t.i + c) % 10 WHEN 0 THEN 'fixed' WHEN 1 THEN 'in_progress' WHEN 2 THEN 'accepted' WHEN 3 THEN 'false_positive' ELSE 'open' END AS st) s
 WHERE t.agent AND t.os = 'windows' AND (t.i * c) % 23 = 1;

INSERT INTO patches (id, platform, title, classification, severity, kind) SELECT 'kb' || p, 'windows', 'Example update ' || p, CASE WHEN p % 3 = 0 THEN 'security' ELSE 'updates' END, CASE WHEN p % 3 = 0 THEN 'critical' ELSE 'unspecified' END, 'os' FROM generate_series(1, 12) p;
INSERT INTO asset_patch_scans (asset_id, scanned_at, ok, reboot_pending) SELECT id, now() - interval '3 hours', i % 19 <> 0, i % 8 = 0 FROM t WHERE agent AND os <> 'macos' AND i % 21 <> 0;
INSERT INTO asset_patches (asset_id, patch_id, state, installed_at) SELECT t.id, 'kb' || p, CASE WHEN (t.i + p) % 17 = 0 THEN 'failed' WHEN (t.i * p) % 5 = 0 THEN 'missing' ELSE 'installed' END, now() - make_interval(days => p * 5)
  FROM t JOIN asset_patch_scans s ON s.asset_id = t.id AND s.ok CROSS JOIN generate_series(1, 12) p WHERE t.os = 'windows' AND t.i % 4 <> 1;

INSERT INTO sec_baselines (name, built_in, enabled) SELECT 'Example baseline', true, true WHERE NOT EXISTS (SELECT 1 FROM sec_baselines);
INSERT INTO sec_rules (id, title, category, severity, applies) SELECT 'EX-' || r, 'Example check ' || r, 'Example', (ARRAY['high', 'medium', 'low'])[1 + r % 3], 'all' FROM generate_series(1, 9) r ON CONFLICT DO NOTHING;
INSERT INTO sec_results (baseline_id, asset_id, rule_id, status, severity) SELECT b.id, t.id, 'EX-' || r, CASE WHEN (t.i * r) % 4 = 1 THEN 'fail' WHEN (t.i + r) % 30 = 0 THEN 'unknown' ELSE 'pass' END, (ARRAY['high', 'medium', 'low'])[1 + r % 3]
  FROM t CROSS JOIN generate_series(1, 9) r CROSS JOIN (SELECT id FROM sec_baselines ORDER BY built_in DESC, enabled DESC, name LIMIT 1) b WHERE t.agent AND t.os = 'windows';
INSERT INTO sec_scores (baseline_id, asset_id, score, passed, failed, failed_high, unknown)
SELECT r.baseline_id, r.asset_id, CASE WHEN t.i % 26 = 2 THEN NULL ELSE round(100.0 * count(*) FILTER (WHERE r.status = 'pass') / 9) END, count(*) FILTER (WHERE r.status = 'pass'), count(*) FILTER (WHERE r.status = 'fail'), count(*) FILTER (WHERE r.status = 'fail' AND r.severity = 'high'), count(*) FILTER (WHERE r.status = 'unknown')
  FROM sec_results r JOIN t ON t.id = r.asset_id GROUP BY r.baseline_id, r.asset_id, t.i;

INSERT INTO bitlocker_volumes (asset_id, volume, kind, protection, status, tpm) SELECT id, 'C:', 'os', CASE WHEN i % 4 = 0 THEN 'off' ELSE 'on' END, CASE WHEN i % 12 = 0 THEN 'encrypting' WHEN i % 4 = 0 THEN 'decrypted' ELSE 'encrypted' END, CASE WHEN i % 33 = 0 THEN 'absent' ELSE 'ready' END FROM t WHERE agent AND os = 'windows' AND cat = 'endpoint' AND i % 10 <> 1;
INSERT INTO device_local_admins (asset_id, member, status) SELECT id, 'EXAMPLE\user' || i, CASE WHEN i % 6 = 0 THEN 'to_remove' ELSE 'allowed' END FROM t WHERE agent AND os = 'windows';
INSERT INTO epm_requests (asset_id, user_name, kind, status) SELECT id, 'user' || i, 'elevate', CASE WHEN i < 40 THEN 'pending' ELSE 'approved' END FROM t WHERE agent AND i % 13 = 0;
INSERT INTO usb_devices (asset_id, device_id, name) SELECT id, 'USB-' || i % 30, 'Example stick' FROM t WHERE agent AND i % 7 = 0;
INSERT INTO usb_events (asset_id, at, kind) SELECT id, now() - interval '1 day', CASE WHEN i % 2 = 0 THEN 'blocked' ELSE 'file_written' END FROM t WHERE agent AND i % 7 = 0;
INSERT INTO secpack_policies (area, settings) VALUES ('usb', '{"mode": "audit"}'), ('bitlocker', '{"mode": "report"}') ON CONFLICT DO NOTHING;

INSERT INTO asset_changes (asset_id, detected_at, kind, change, component, item, old_value, new_value, source)
SELECT id, now() - make_interval(days => i % 75, hours => i % 20), CASE WHEN i % 5 = 0 THEN 'hardware' ELSE 'software' END, CASE WHEN i % 5 = 0 THEN 'changed' WHEN i % 5 = 1 THEN 'uninstalled' WHEN i % 5 = 2 THEN 'updated' ELSE 'installed' END,
       CASE WHEN i % 5 = 0 THEN 'Memory' ELSE 'Application' END, CASE WHEN i % 5 = 0 THEN 'Installed memory' ELSE 'Example App ' || to_char(1 + i % 40, 'FM00') END, CASE WHEN i % 5 IN (0, 2) THEN '1.0' END, CASE WHEN i % 5 = 1 THEN NULL ELSE '1.1' END, 'agent' FROM t WHERE agent;
INSERT INTO asset_actions (asset_id, channel, kind, target, operation, status, requested_at, completed_at)
SELECT id, 'agent', (ARRAY['patch', 'script', 'deploy', 'service'])[1 + i % 4], 'Example target ' || i % 9, (ARRAY['install', 'run', 'install', 'restart'])[1 + i % 4], (ARRAY['succeeded', 'failed', 'queued', 'succeeded', 'expired'])[1 + i % 5], now() - make_interval(hours => i), CASE WHEN i % 5 <> 2 THEN now() - make_interval(hours => i) END FROM t WHERE agent AND i <= 250;
INSERT INTO discovery_scans (name, scan_type, config, status, total_targets, processed, assets_created, assets_updated, created_at, started_at, finished_at)
SELECT 'Example scan ' || s, 'ip', '{}', CASE WHEN s % 9 = 0 THEN 'failed' WHEN s % 7 = 0 THEN 'completed_errors' WHEN s % 11 = 0 THEN 'cancelled' ELSE 'completed' END, 50, 50, s % 4, s % 20, now() - make_interval(days => s), now() - make_interval(days => s), now() - make_interval(days => s) + interval '10 minutes' FROM generate_series(1, 45) s;
INSERT INTO scan_results (scan_id, target, status) SELECT s.id, '10.20.0.' || n, (ARRAY['success', 'auth_failed', 'reachable_unauthenticated', 'unreachable', 'inventory_unavailable'])[1 + (n + s.number)::int % 5] FROM discovery_scans s CROSS JOIN generate_series(1, 20) n;

INSERT INTO device_experience (asset_id, score, rating, computed_at) SELECT id, 40 + (i * 7) % 60, CASE WHEN 40 + (i * 7) % 60 >= 80 THEN 'good' WHEN 40 + (i * 7) % 60 >= 60 THEN 'fair' ELSE 'poor' END, now() FROM t WHERE agent AND os = 'windows' AND cat = 'endpoint';
INSERT INTO asset_identity_reviews (kind, asset_id, other_asset_id, reason) SELECT 'duplicate_candidate', a.id, b.id, 'Example: same serial number' FROM t a JOIN t b ON b.i = a.i + 1 WHERE a.i IN (10, 30, 60, 90, 120);
UPDATE asset_lifecycle l SET purchase_cost = 50000 + t.i * 10, currency = 'INR', purchase_date = current_date - (t.i * 9) % 2500, warranty_end = CASE WHEN t.i % 4 = 0 THEN NULL ELSE current_date + (t.i * 11) % 900 - 300 END, assigned_to = CASE WHEN t.i % 3 = 0 THEN 'Example Person ' || t.i END
  FROM t WHERE t.id = l.asset_id AND t.i % 2 = 0;

INSERT INTO sam_products (name, publisher, name_patterns, metric, needs_license) VALUES
  ('Example App 01', 'Example Publisher 1', '{"Example App 01"}', 'device', true), ('Example App 02', 'Example Publisher 2', '{"Example App 02"}', 'device', true), ('Example App 03', 'Example Publisher 3', '{"Example App 03"}', 'device', true),
  ('Example App 04', 'Example Publisher 4', '{"Example App 04"}', 'concurrent', true), ('Example App 05', 'Example Publisher 5', '{"Example App 05"}', 'core', true), ('Example App 06', 'Example Publisher 6', '{"Example App 06"}', 'device', true), ('Example App 07', 'Example Publisher 0', '{"Example App 07"}', 'device', false);
INSERT INTO sam_licenses (product_id, name, license_type, quantity, end_date, unit_cost, total_cost, currency)
SELECT p.id, p.name || ' licence', 'subscription', q.n, current_date + q.d, 100, 100 * q.n, 'INR' FROM sam_products p JOIN (VALUES ('Example App 01', 400, 200), ('Example App 02', 20, 20), ('Example App 04', 10, 100), ('Example App 05', 2000, 300), ('Example App 06', 100, -10)) q(name, n, d) ON q.name = p.name;
INSERT INTO webapps (name, category, status, first_seen_at) SELECT 'Example SaaS ' || w, 'Example', (ARRAY['sanctioned', 'review', 'unsanctioned'])[1 + w % 3], now() - make_interval(days => w * 6) FROM generate_series(1, 14) w;
INSERT INTO webapp_usage (app_id, asset_id, user_name, last_seen) SELECT w.id, t.id, 'user' || t.i, now() - make_interval(days => t.i % 40) FROM webapps w JOIN t ON t.agent AND t.i % 9 = length(w.name) % 9 AND t.i < 120;
INSERT INTO webapp_accounts (app_id, user_name, status, last_login) SELECT w.id, 'user' || n || '@example.com', CASE WHEN n % 9 = 0 THEN 'disabled' ELSE 'active' END, now() - make_interval(days => n * 12) FROM webapps w CROSS JOIN generate_series(1, 12) n;
INSERT INTO ai_detections (asset_id, signature_key, name, category, status, installed, running, confidence) SELECT id, 'example-' || i % 3, 'Example AI ' || i % 3, CASE WHEN i % 3 = 0 THEN 'local_llm_runtime' ELSE 'desktop_assistant' END, 'installed', true, i % 2 = 0, 90 FROM t WHERE agent AND i % 16 = 0;
INSERT INTO deployment_packages (name, version, platform, format, file_name, size, sha256) VALUES ('Example Package', '2.0', 'windows', 'msi', 'example.msi', 1000, repeat('a', 64));
INSERT INTO deployment_jobs (package_id, operation) SELECT id, 'install' FROM deployment_packages;
INSERT INTO kpi_snapshots (kpi, day, value) VALUES ('critical_vulns', current_date - 30, 131), ('security_score', current_date - 30, 79), ('patch_compliance', current_date - 30, 76.5) ON CONFLICT DO NOTHING;
INSERT INTO exec_goals (kpi, target) VALUES ('patch_compliance', 95) ON CONFLICT DO NOTHING;

-- Phase 3.1 ----------------------------------------------------------------------------------------------------------------
-- A department and a location that are really called "Other"; more departments than the chart shows.
INSERT INTO departments (name) VALUES ('Other'), ('Small team A'), ('Small team B');
INSERT INTO locations (name) VALUES ('Other');
UPDATE assets a SET department_id = (SELECT id FROM departments WHERE name = 'Other') FROM t WHERE t.id = a.id AND t.i % 12 = 5;
UPDATE assets a SET department_id = (SELECT id FROM departments WHERE name = 'Small team A') FROM t WHERE t.id = a.id AND t.i % 60 = 1;
UPDATE assets a SET department_id = (SELECT id FROM departments WHERE name = 'Small team B') FROM t WHERE t.id = a.id AND t.i % 90 = 2;
UPDATE assets a SET location_id = (SELECT id FROM locations WHERE name = 'Other') FROM t WHERE t.id = a.id AND t.i % 29 = 4;
-- USB: a policy for all devices (audit), and device groups with their own; some devices are in two groups (the strictest applies).
INSERT INTO device_groups (name, department_ids) SELECT 'Example blocked', ARRAY[id] FROM departments WHERE name = 'Department 03';
INSERT INTO device_groups (name, department_ids) SELECT 'Example read-only', array_agg(id) FROM departments WHERE name IN ('Department 03', 'Department 04');
INSERT INTO device_groups (name, department_ids) SELECT 'Example off', array_agg(id) FROM departments WHERE name IN ('Department 04', 'Department 05');
INSERT INTO secpack_policies (area, group_id, settings, updated_at) SELECT 'usb', id, CASE name WHEN 'Example blocked' THEN '{"mode": "block"}' WHEN 'Example read-only' THEN '{"mode": "readonly"}' ELSE '{"mode": "off"}' END::jsonb, now() - interval '3 days' FROM device_groups WHERE name LIKE 'Example %';
-- Most devices fetched the current policies; some have an older one or none.
UPDATE agent_registrations r SET secpack_revision = CASE WHEN t.i % 8 = 0 THEN 0 ELSE COALESCE((SELECT (value ->> 'revision')::bigint FROM system_settings WHERE key = 'securitypack.revision'), 1) END FROM t WHERE t.id = r.asset_id AND t.i % 10 <> 9;
-- What devices reported since the policy: acted, could not act, and acted only before the policy (no proof).
INSERT INTO usb_events (asset_id, at, kind) SELECT id, now() - CASE WHEN i % 5 = 1 THEN interval '9 days' ELSE interval '2 hours' END, CASE WHEN i % 5 = 2 THEN 'failed' WHEN i % 5 = 3 THEN 'readonly' ELSE 'blocked' END FROM t WHERE agent AND i % 5 BETWEEN 1 AND 3;
-- Owners are typed by hand.
UPDATE webapps SET owner = CASE right(name, 1) WHEN '1' THEN 'Ana Example' WHEN '2' THEN ' ana example ' WHEN '3' THEN 'Ben Example' WHEN '4' THEN 'ANA EXAMPLE' WHEN '5' THEN '   ' WHEN '6' THEN 'Cleo Example' END;
