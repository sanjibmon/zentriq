-- Invented, representative data for the database of a published release (schema 61), to try the update to a new build.
-- 5,000 devices with everything around them. No real person, company or address. Run as superuser with psql -v n=5000.
SET search_path = zentriq, public;
BEGIN;
INSERT INTO departments (name) SELECT 'Department ' || i FROM generate_series(1, 25) i;
INSERT INTO locations (name) SELECT 'Location ' || i FROM generate_series(1, 20) i;
CREATE TEMP TABLE dep AS SELECT row_number() OVER (ORDER BY name) - 1 AS n, id FROM departments WHERE name LIKE 'Department %';
CREATE TEMP TABLE loc AS SELECT row_number() OVER (ORDER BY name) - 1 AS n, id FROM locations WHERE name LIKE 'Location %';
INSERT INTO assets (hostname, category, source, os_family, inventory_status, first_seen_at, last_seen_at, department_id, location_id)
SELECT 'PC-' || i, CASE WHEN i % 10 = 0 THEN 'server' WHEN i % 25 = 1 THEN 'printer' ELSE 'endpoint' END, CASE WHEN i % 9 = 0 THEN 'discovery' ELSE 'agent' END,
       CASE WHEN i % 10 = 0 THEN 'linux' WHEN i % 15 = 2 THEN 'macos' ELSE 'windows' END, 'success', now() - (i % 900) * interval '1 day', now() - (i % 20) * interval '12 hours', d.id, l.id
  FROM generate_series(1, :n) i JOIN dep d ON d.n = (i * 7) % 25 JOIN loc l ON l.n = (i * 3) % 20;
CREATE TEMP TABLE a AS SELECT id, row_number() OVER (ORDER BY length(hostname), hostname) AS n FROM assets WHERE hostname LIKE 'PC-%';
CREATE UNIQUE INDEX ON a (n);
INSERT INTO agent_registrations (id, asset_id, agent_version, cert_thumbprint, status, hostname, capabilities, enrolled_at, last_checkin_at) SELECT gen_random_uuid(), id, '1', md5(n::text), 'active', 'PC-' || n, ARRAY['presence', 'patch-management'], now() - interval '90 days', now() FROM a WHERE n % 9 > 0;
INSERT INTO asset_inventory_documents (asset_id, source, collected_at, document) SELECT id, 'agent', now(), jsonb_build_object('security', jsonb_build_object('diskEncryption', n % 3 > 0), 'filler', (SELECT string_agg(md5(n::text || g), '') FROM generate_series(1, 250) g)) FROM a;
INSERT INTO software_inventory (asset_id, name, version) SELECT id, 'Application ' || g, '1.' || (n % 5) FROM a, generate_series(1, 30) g;
INSERT INTO asset_changes (asset_id, detected_at, kind, change, component, item, old_value, new_value, source) SELECT id, now() - g * interval '9 days', 'software', 'updated', 'Application', 'Application ' || g, '1.0', '1.1', 'agent' FROM a, generate_series(1, 8) g;
INSERT INTO asset_patch_scans (asset_id, scanned_at, ok, missing) SELECT id, now(), n % 20 > 0, 3 FROM a;
INSERT INTO patches (id, platform, title, classification) SELECT 'p' || g, 'windows', 'Update ' || g, CASE WHEN g % 4 = 0 THEN 'security' ELSE 'updates' END FROM generate_series(1, 400) g;
INSERT INTO asset_patches (asset_id, patch_id, state) SELECT id, 'p' || ((n * 13 + g * 31) % 400 + 1), CASE WHEN g < 4 THEN 'missing' ELSE 'installed' END FROM a, generate_series(1, 12) g ON CONFLICT DO NOTHING;
INSERT INTO vuln_cves (cve_id, severity) SELECT 'CVE-1900-' || g, CASE WHEN g % 10 = 0 THEN 'critical' ELSE 'high' END FROM generate_series(1, 2000) g ON CONFLICT DO NOTHING;
INSERT INTO vuln_findings (asset_id, cve_id, software_name, vendor, product) SELECT id, 'CVE-1900-' || ((n * 17 + g * 97) % 2000 + 1), 'a', 'v', 'p' FROM a, generate_series(1, 10) g ON CONFLICT DO NOTHING;
INSERT INTO sec_scores (baseline_id, asset_id, score) SELECT (SELECT id FROM sec_baselines ORDER BY name LIMIT 1), id, n % 101 FROM a WHERE EXISTS (SELECT 1 FROM sec_baselines);
-- People and custody: 1,500 invented people, among them names outside ASCII
INSERT INTO lifecycle_people (name, email, employee_id, title, phone, department_id, status, source)
SELECT CASE g % 5 WHEN 0 THEN 'Testperson Müller ' WHEN 1 THEN 'परीक्षण व्यक्ति ' WHEN 2 THEN 'Test O''Neil ' ELSE 'Test Person ' END || g, 'person' || g || '@example.invalid', 'E' || g, 'Tester', '000', d.id, CASE WHEN g % 11 = 0 THEN 'left' ELSE 'active' END, 'import'
  FROM generate_series(1, 1500) g JOIN dep d ON d.n = g % 25;
CREATE TEMP TABLE p AS SELECT row_number() OVER (ORDER BY employee_id) - 1 AS n, name, email FROM lifecycle_people WHERE employee_id LIKE 'E%';
INSERT INTO asset_lifecycle (asset_id) SELECT id FROM a ON CONFLICT DO NOTHING;
UPDATE asset_lifecycle l SET stage = CASE WHEN n % 40 = 0 THEN 'disposed' WHEN n % 17 = 0 THEN 'retired' WHEN n % 13 = 0 THEN 'in_stock' WHEN n % 61 = 0 THEN 'missing' ELSE 'in_use' END,
       status = CASE WHEN n % 40 = 0 THEN 'recycled' WHEN n % 17 = 0 THEN 'retired' WHEN n % 13 = 0 THEN 'available' WHEN n % 61 = 0 THEN 'lost' ELSE 'assigned' END,
       stage_changed_at = now() - (n % 400) * interval '1 day', stage_reason = 'Invented', asset_tag = 'ZT-' || n, purchase_date = current_date - (n % 1500)::int, purchase_cost = 500 + n % 900, currency = 'INR', vendor = 'Invented Supplier ' || n % 12, invoice_number = 'INV-' || n
  FROM a WHERE a.id = l.asset_id;
UPDATE asset_lifecycle l SET assigned_to = p.name, assigned_email = p.email, assigned_at = now() - (a.n % 300) * interval '1 day' FROM a JOIN p ON p.n = a.n % 1500 WHERE a.id = l.asset_id AND l.stage = 'in_use';
UPDATE assets s SET owner_name = l.assigned_to FROM asset_lifecycle l WHERE l.asset_id = s.id AND l.assigned_to IS NOT NULL;
UPDATE asset_lifecycle l SET disposed_on = current_date - (a.n % 300)::int, disposal_method = 'recycled', disposal_vendor = 'Invented Recycler', sanitization_method = 'purge', sanitized_by = 'Test Technician', sanitized_on = current_date - 301, certificate_ref = 'CERT-' || a.n FROM a WHERE a.id = l.asset_id AND l.stage = 'disposed';
UPDATE assets s SET status = 'retired', retired_at = l.stage_changed_at FROM asset_lifecycle l WHERE l.asset_id = s.id AND l.stage IN ('retired', 'disposed');
INSERT INTO asset_lifecycle_events (asset_id, at, actor, kind, from_stage, to_stage, from_status, to_status, person, reason, detail)
SELECT a.id, now() - (g * 70 + a.n % 60) * interval '1 day', 'admin@example.invalid', (ARRAY['returned','assigned','stage'])[g % 3 + 1], 'in_stock', 'in_use', 'available', 'assigned', p.name, 'Invented entry ' || g, jsonb_build_object('number', g)
  FROM a CROSS JOIN generate_series(1, 6) g JOIN p ON p.n = (a.n + g) % 1500;
-- Merged duplicates, and devices that were retired but go on reporting
UPDATE assets s SET status = 'duplicate', merged_into = k.id FROM a d JOIN a k ON k.n = d.n + 1 WHERE s.id = d.id AND d.n % 97 = 0 AND d.n < :n;
UPDATE assets s SET last_seen_at = now() FROM a WHERE a.id = s.id AND s.status = 'retired' AND a.n % 2 = 0;
INSERT INTO audit_events (occurred_at, actor_name, action, target, outcome, detail) SELECT now() - (20000 - g) * interval '20 minutes', 'admin@example.invalid', 'lifecycle.stage', 'PC-' || (g % :n + 1), 'Success', jsonb_build_object('AssignedTo', 'Test Person ' || g % 1500) FROM generate_series(1, 20000) g;
COMMIT;
ANALYZE;
