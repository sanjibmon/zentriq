"""How long the daily asset snapshot takes: a large invented inventory, recorded by the real Worker.

usage: measure.py <api folder> <worker folder> <work folder> <devices> [<devices> ...]
env:   ZQ_PSQL  superuser psql
"""
import datetime, os, re, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'real-agent'))
from server import Server

api, worker, work, *sizes = sys.argv[1:]
os.makedirs(work, exist_ok=True)
hour = (3 - datetime.datetime.now(datetime.timezone.utc).hour + 36) % 24 - 12
ZONE = 'UTC' if hour == 0 else f"Etc/GMT{'-' if hour > 0 else '+'}{abs(hour)}"
FILL = """
INSERT INTO departments (name) SELECT 'Department ' || i FROM generate_series(1, 25) i;
INSERT INTO locations (name) SELECT 'Location ' || i FROM generate_series(1, 20) i;
CREATE TEMP TABLE dep AS SELECT row_number() OVER () - 1 AS n, id FROM departments; CREATE TEMP TABLE loc AS SELECT row_number() OVER () - 1 AS n, id FROM locations;
INSERT INTO assets (hostname, category, source, os_family, inventory_status, last_seen_at, department_id, location_id)
SELECT 'PC-' || i, CASE WHEN i % 10 = 0 THEN 'server' WHEN i % 25 = 1 THEN 'printer' ELSE 'endpoint' END, 'agent', CASE WHEN i % 10 = 0 THEN 'linux' WHEN i % 15 = 2 THEN 'macos' ELSE 'windows' END, 'success', now() - (i % 20) * interval '12 hours', d.id, l.id
  FROM generate_series(1, {n}) i JOIN dep d ON d.n = (i * 7) % 25 JOIN loc l ON l.n = (i * 3) % 20;
CREATE TEMP TABLE a AS SELECT id, row_number() OVER () AS n FROM assets;
INSERT INTO agent_registrations (id, asset_id, agent_version, cert_thumbprint, status, hostname, capabilities, enrolled_at, last_checkin_at) SELECT gen_random_uuid(), id, '1', md5(n::text), 'active', 'x', ARRAY['presence', 'patch-management'], now(), now() FROM a WHERE n % 10 < 9;
INSERT INTO asset_inventory_documents (asset_id, source, collected_at, document) SELECT id, 'agent', now(), jsonb_build_object('security', jsonb_build_object('diskEncryption', n % 3 > 0), 'filler', (SELECT string_agg(md5(n::text || g), '') FROM generate_series(1, 250) g)) FROM a;
INSERT INTO software_inventory (asset_id, name, version) SELECT id, 'Application ' || g, '1.0' FROM a, generate_series(1, 30) g;
INSERT INTO asset_patch_scans (asset_id, scanned_at, ok, missing) SELECT id, now(), n % 20 > 0, 3 FROM a;
INSERT INTO patches (id, platform, title, classification) SELECT 'p' || g, 'windows', 'Update ' || g, CASE WHEN g % 4 = 0 THEN 'security' ELSE 'updates' END FROM generate_series(1, 400) g;
INSERT INTO asset_patches (asset_id, patch_id, state) SELECT id, 'p' || ((n * 13 + g * 31) % 400 + 1), CASE WHEN g < 4 THEN 'missing' ELSE 'installed' END FROM a, generate_series(1, 12) g ON CONFLICT DO NOTHING;
INSERT INTO vuln_cves (cve_id, severity) SELECT 'CVE-' || g, CASE WHEN g % 10 = 0 THEN 'critical' ELSE 'high' END FROM generate_series(1, 2000) g;
INSERT INTO vuln_findings (asset_id, cve_id, software_name, vendor, product) SELECT id, 'CVE-' || ((n * 17 + g * 97) % 2000 + 1), 'a', 'v', 'p' FROM a, generate_series(1, 10) g ON CONFLICT DO NOTHING;
UPDATE vuln_feed_status SET last_ok_at = now() WHERE source = 'evaluate';
INSERT INTO sec_scores (baseline_id, asset_id, score) SELECT (SELECT id FROM sec_baselines ORDER BY built_in DESC, enabled DESC, name LIMIT 1), id, n % 101 FROM a;
"""
HISTORY = """BEGIN; SET LOCAL session_replication_role = replica;
INSERT INTO asset_snapshot_runs (day, status, classification, time_zone, period_start, period_end, deadline_at, taken_at, finished_at, devices, row_count)
SELECT d, 'completed', 'ORIGINAL', '{z}', d::timestamp AT TIME ZONE '{z}', (d + 1)::timestamp AT TIME ZONE '{z}', (d + 1)::timestamp AT TIME ZONE '{z}' + interval '12 hours', now(), now(), 0, 0
  FROM (SELECT (now() AT TIME ZONE '{z}')::date - g AS d FROM generate_series(3, 1100) g) x;
INSERT INTO asset_daily_snapshots SELECT r.day, s.classification, s.department_id, s.department_name, s.location_id, s.location_name, s.category, s.os_family, s.devices, s.not_deployed, s.missing, s.with_agent, s.inventoried, s.seen_7d, s.patch_capable, s.patch_scanned,
       s.patch_compliant, s.vuln_assessable, s.vuln_open_findings, s.vuln_critical_devices, s.score_devices, s.score_sum, s.encryption_on, s.encryption_off, s.encryption_unknown, s.retired_population, s.added, s.reactivated, s.newly_retired, s.removed_merged, s.removed_deleted, s.removed_other
  FROM asset_daily_snapshots s, asset_snapshot_runs r WHERE s.day = (SELECT max(day) FROM asset_daily_snapshots) AND r.day < s.day; COMMIT;"""


def timed(srv, text, n=5):
    out = srv.sql('\\timing on\n' + ';\n'.join([text] * (n + 1)) + ';')
    t = sorted(float(m.replace(',', '.')) for m in re.findall(r'Time: ([\d.,]+) ms', out)[-n:])
    return t[len(t) // 2]


print('| Devices | Rows of a date | Recording, worker | Attempts | Everything for 1,100 dates | Check every minute | Totals of one date |\n| --- | --- | --- | --- | --- | --- | --- |')
for n in map(int, sizes):
    srv = Server(work, api, worker)
    srv.create_database(); srv.configure()
    srv.sql(f"SELECT set_reporting_time_zone('{ZONE}', NULL); UPDATE system_settings SET value = to_jsonb(((now() AT TIME ZONE '{ZONE}')::date - 1)::text) WHERE key = 'snapshots.first_day'; INSERT INTO system_settings (key, value) VALUES ('vuln.auto_sync', 'false'), ('security.auto_evaluate', 'false') ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value")
    srv.sql('BEGIN; SET LOCAL session_replication_role = replica;' + FILL.replace('{n}', str(n)) + 'INSERT INTO asset_lifecycle (asset_id) SELECT id FROM assets ON CONFLICT DO NOTHING; COMMIT;')
    # Three years of movements: 1 % of the devices every month.
    srv.sql(f"BEGIN; SET LOCAL session_replication_role = replica; UPDATE schema_migrations SET applied_at = now() - interval '400 days' WHERE version = 62; INSERT INTO asset_inventory_events (occurred_at, event_type, device_id, from_status, to_status, category, os_family, actor_kind) SELECT now() - random() * interval '400 days', 'retired', gen_random_uuid(), 'active', 'retired', 'endpoint', 'windows', 'unknown' FROM generate_series(1, {n * 13 // 100}); COMMIT;")
    srv.sql('ANALYZE;')
    times = []
    for _ in range(4):
        srv.sql('BEGIN; SET LOCAL session_replication_role = replica; DELETE FROM asset_daily_snapshots; DELETE FROM asset_snapshot_runs; DELETE FROM jobs; COMMIT;')
        srv.start('worker')
        for _ in range(300):
            if srv.sql("SELECT count(*) FROM asset_snapshot_runs WHERE status = 'completed'") == '1': break
            time.sleep(1)
        srv.stop('worker')
        times.append(int(srv.sql("SELECT round(extract(epoch FROM finished_at - started_at) * 1000) FROM asset_snapshot_runs")))
        finished = srv.sql("SELECT round(extract(epoch FROM (SELECT finished_at - started_at FROM jobs WHERE job_type = 'assets.snapshot')) * 1000)")
        times[-1] = int(finished)
    rows, tries = srv.sql("SELECT row_count || ' ' || attempts FROM asset_snapshot_runs").split()
    srv.sql(HISTORY.replace('{z}', ZONE)); srv.sql('ANALYZE asset_daily_snapshots; ANALYZE asset_snapshot_runs;')
    size = srv.sql("SELECT pg_size_pretty(pg_total_relation_size('asset_daily_snapshots') + pg_total_relation_size('asset_snapshot_runs'))")
    minute = timed(srv, 'SELECT count(*) FROM mark_missed_asset_snapshots(); SELECT count(*) FROM asset_snapshot_open_dates()')
    totals = timed(srv, 'SELECT sum(devices), sum(added), sum(vuln_open_findings) FROM asset_daily_snapshots WHERE day = (SELECT max(day) FROM asset_daily_snapshots)')
    print(f'| {n:,} | {rows} | {sorted(times)[len(times) // 2] / 1000:.1f} s ({min(times) / 1000:.1f} to {max(times) / 1000:.1f}) | {tries} | {size} | {minute:.1f} ms | {totals:.1f} ms |', flush=True)
