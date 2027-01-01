"""Daily asset snapshots on the real API and the real Worker, in processes of their own, over HTTPS. CI and developers only.

usage: check.py <api folder> <worker folder> <work folder> <report.md> [devices for the measurement]
env:   ZQ_PSQL  superuser psql
"""
import datetime, os, secrets, sys, time
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'real-agent'))
from server import Server

api, worker, work, report = sys.argv[1:5]
devices = int(sys.argv[5]) if len(sys.argv) > 5 else 0
os.makedirs(work, exist_ok=True)
srv = Server(work, api, worker)
sql = srv.sql
lines, problems = [], []


def expect(what, got, wanted):
    ok = got == wanted
    lines.append(f"| {len(lines) + 1} | {what} | {'passed' if ok else '**FAILED**'} | {str(got)[:160] if ok else f'{got}, expected {wanted}'} |".replace('\n', ' '))
    if not ok: problems.append(f'{what}: {got}, expected {wanted}')
    print(('ok     ' if ok else 'FAILED ') + what + ('' if ok else f': {got}, expected {wanted}'), flush=True)


def wait(question, seconds=150, answer='t'):
    end = time.time() + seconds
    while time.time() < end:
        if sql(question) == answer: return True
        time.sleep(1)
    return False


def zone_at(hour):
    """A time zone in which it is that hour now."""
    o = (hour - datetime.datetime.now(datetime.timezone.utc).hour + 36) % 24 - 12
    return 'UTC' if o == 0 else f"Etc/GMT{'-' if o > 0 else '+'}{abs(o)}"


def call(method, path, body=None): return srv.call(method, '/asset-snapshots' + path, body)
def past(text):
    sql(f'BEGIN; SET LOCAL session_replication_role = replica; {text}; COMMIT;')
def first_day(days): sql(f"UPDATE system_settings SET value = to_jsonb(((now() AT TIME ZONE reporting_time_zone())::date - {days})::text) WHERE key = 'snapshots.first_day'")


srv.create_database(); srv.configure(); srv.start('api', 'worker'); srv.initialize()

# ---- first start -----------------------------------------------------------------------------------------------------------
expect('The worker writes the time zone of the server', wait('SELECT reporting_time_zone() IS NOT NULL'), True)
code, s = call('GET', '/status')
expect('Status after the installation', (code, s['state'], s['schedule']['recorded'], s['schedule']['missed'], s['schedule']['retentionDays']), (200, 'up to date', 0, 0, 1100))
expect('It is in the audit log', sql("SELECT count(*) FROM audit_events WHERE action = 'settings.update' AND target = 'reporting.time_zone' AND actor_name = 'system:snapshots'"), '1')

# ---- settings --------------------------------------------------------------------------------------------------------------
expect('Short or unknown zones are refused', [call('PUT', '/settings', {'timeZone': z})[0] for z in ('IST', 'Asia/Nowhere', '')], [400, 400, 400])
expect('Retention outside 90 to 3,650', [call('PUT', '/settings', {'retentionDays': d})[0] for d in (89, 3651)], [400, 400])
expect('Nothing to change', call('PUT', '/settings', {})[0], 400)
zone = zone_at(3)
expect('New zone', (call('PUT', '/settings', {'timeZone': zone})[0], call('GET', '/status')[1]['schedule']['timeZone']), (200, zone))
expect('Retention', (call('PUT', '/settings', {'retentionDays': 1200})[0], sql('SELECT asset_snapshot_retention_days()')), (200, '1200'))
expect('Audit entries with the old and the new value', sql("SELECT string_agg(target || ' ' || (detail ->> 'to'), ', ' ORDER BY id) FROM audit_events WHERE action = 'settings.update' AND actor_name = 'ana@example.com'"), f'reporting.time_zone {zone}, snapshots.retention_days 1200')
expect('The general settings address does not reach them', srv.call('PUT', '/system/settings/reporting.time_zone', {'value': 'UTC'})[0], 404)

# ---- the worker records a date by itself -------------------------------------------------------------------------------------
sql("INSERT INTO assets (hostname, category, source, os_family) SELECT 'PC-' || i, 'endpoint', 'manual', 'windows' FROM generate_series(1, 40) i")
first_day(1)
yesterday = sql("SELECT (now() AT TIME ZONE reporting_time_zone())::date - 1")
expect('Recorded by the schedule', wait(f"SELECT count(*) = 1 FROM asset_snapshot_runs WHERE day = '{yesterday}' AND status = 'completed'"), True)
code, r = call('GET', f'/runs/{yesterday}')
expect('Result', (code, r['run']['classification'], r['run']['attempts'], r['figures']['activeAssets'], r['figures']['newAssets'], r['figures']['openFindings'], r['notice']), (200, 'ORIGINAL', 1, 40, None, None, None))
expect('One job', sql("SELECT count(*) || ' ' || min(status) FROM jobs WHERE job_type = 'assets.snapshot'"), '1 succeeded')
expect('Start by hand with nothing waiting', (call('POST', '/run')[0], call('POST', '/run')[1]['items']), (202, []))
expect('Recovery of a recorded date', call('POST', f'/runs/{yesterday}/recover', {'reason': 'Other figures please'})[0], 409)
expect('Unknown date', call('GET', '/runs/2020-01-01')[0], 404)

# ---- the worker is killed while it records -----------------------------------------------------------------------------------
past('DELETE FROM asset_daily_snapshots; DELETE FROM asset_snapshot_runs; DELETE FROM jobs')
sql("CREATE FUNCTION slow() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN PERFORM pg_sleep(40); RETURN NULL; END'; CREATE TRIGGER z_slow AFTER INSERT ON asset_daily_snapshots FOR EACH STATEMENT EXECUTE FUNCTION slow(); GRANT EXECUTE ON FUNCTION slow() TO zentriq_app")
call('POST', '/run')
expect('The worker is writing', wait("SELECT count(*) > 0 FROM pg_stat_activity WHERE wait_event = 'PgSleep'", 60), True)
p = srv.processes.pop('worker'); p.kill(); p.wait()
sql("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE wait_event = 'PgSleep'")
expect('Killed: the attempt is visible, no figures', sql("SELECT (SELECT string_agg(status || ' ' || attempts, ',') FROM asset_snapshot_runs) || ' ' || (SELECT count(*) FROM asset_daily_snapshots)"), 'running 1 0')
expect('Status', call('GET', '/status')[1]['state'], 'running')
sql('DROP TRIGGER z_slow ON asset_daily_snapshots; DROP FUNCTION slow()')
srv.start('worker')
expect('The next worker takes the job over', wait("SELECT count(*) = 1 FROM asset_snapshot_runs WHERE status = 'completed'", 200), True)
expect('Complete, once', sql("SELECT r.status || ' ' || r.attempts || ' ' || r.classification || ' ' || (SELECT count(*) || ' ' || sum(devices) FROM asset_daily_snapshots) FROM asset_snapshot_runs r"), 'completed 2 ORIGINAL 1 40')

# ---- missed dates and recovery -------------------------------------------------------------------------------------------------
past('DELETE FROM asset_daily_snapshots; DELETE FROM asset_snapshot_runs; DELETE FROM jobs')
sql(f"UPDATE system_settings SET value = to_jsonb('{zone_at(18)}'::text) WHERE key = 'reporting.time_zone'")
first_day(9)
expect('Nine dates are marked as missed', wait("SELECT count(*) = 9 FROM asset_snapshot_runs WHERE status = 'missed'"), True)
code, m = call('GET', '/missing')
expect('Missing dates, and which can be recovered', (code, len(m['items']), [i['recoverable'] for i in m['items']]), (200, 9, [True] * 7 + [False] * 2))
last, old = m['items'][0]['day'], m['items'][8]['day']
expect('Notification', sql("SELECT count(*) FROM notifications WHERE title LIKE '9 daily asset snapshots missed%'"), '1')
expect('Recovery: no reason, short reason, too old, current date', [call('POST', f'/runs/{d}/recover', b)[0] for d, b in ((last, {}), (last, {'reason': 'x'}), (old, {'reason': 'Server was off'}), (sql('SELECT (now() AT TIME ZONE reporting_time_zone())::date'), {'reason': 'Server was off'}))], [409] * 4)
code, j = call('POST', f'/runs/{last}/recover', {'reason': 'Server was off'})
expect('Recovery is accepted and explained', (code, 'not necessarily the state on this date' in j['notice']), (202, True))
expect('The worker recovers the date', wait(f"SELECT status = 'completed' FROM asset_snapshot_runs WHERE day = '{last}'"), True)
r = call('GET', f'/runs/{last}')[1]
expect('Marked, with administrator, reason and time', (r['run']['classification'], r['run']['recovery']['requestedBy'], r['run']['recovery']['reason'], r['run']['takenAt'] > r['run']['deadlineAt'], r['notice'] is not None), ('RECOVERED', 'Ana Example', 'Server was off', True, True))
expect('A second recovery', call('POST', f'/runs/{last}/recover', {'reason': 'Server was off'})[0], 409)
code, h = call('GET', '/runs?pageSize=5&page=2')
expect('History, page 2', (code, h['total'], len(h['items'])), (200, 9, 4))
expect('History, filter', (call('GET', '/runs?status=completed')[1]['total'], call('GET', f'/runs?from={last}&to={last}')[1]['total'], call('GET', '/runs?status=nonsense')[0]), (1, 1, 400))
expect('Audit entries', sql("SELECT string_agg(action || ' ' || n, ', ' ORDER BY action) FROM (SELECT action, count(*) n FROM audit_events WHERE action LIKE 'snapshot.%' GROUP BY action) x"),
       'snapshot.missed 9, snapshot.recovered 1, snapshot.recovery_denied 6, snapshot.recovery_request 1, snapshot.run_request 3')
expect('Who recovered, in the audit log', sql("SELECT actor_name || ' ' || target || ' ' || (detail ->> 'reason') FROM audit_events WHERE action = 'snapshot.recovery_request'"), f'ana@example.com {last} Server was off')

# ---- rights ----------------------------------------------------------------------------------------------------------------------
admin = (srv.opener, srv.jar, srv.admin)
location = sql("INSERT INTO locations (name) VALUES ('North') RETURNING id")
people = {}
for name, perms, scope in (('reader', ['dashboard.view', 'assets.view', 'jobs.view', 'audit.view'], None), ('limited', ['dashboard.view', 'assets.view', 'settings.manage', 'audit.view'], {'locations': [location]})):
    code, role = srv.call('POST', '/roles', {'name': f'Test {name}', 'permissions': perms, 'scope': scope})
    people[name] = {'email': f'{name}@example.com', 'password': 'Test-' + secrets.token_urlsafe(15) + '7a!'}
    code2, r = srv.call('POST', '/users', {**people[name], 'displayName': f'Test {name}', 'roles': [role.get('id')]})
    if max(code, code2) >= 300: sys.exit(f'{code} {role} {code2} {r}')
srv.opener = None; srv.stop('api'); srv.start('api')
addresses = [('GET', '/status', None), ('GET', '/runs', None), ('GET', f'/runs/{last}', None), ('GET', '/missing', None), ('POST', '/run', None), ('POST', f'/runs/{last}/recover', {'reason': 'Let me see it'}), ('PUT', '/settings', {'retentionDays': 100})]
expect('Not signed in', [call(*a)[0] for a in addresses], [401] * 7)
for name, why in (('reader', 'without System settings'), ('limited', 'with System settings, but only part of the devices')):
    srv.admin = people[name]; srv.login()
    expect(f'User {why}', [call(*a)[0] for a in addresses], [403] * 7)
    if name == 'limited':
        rows = srv.call('GET', '/audit?pageSize=100')[1]['items']
        expect('Limited user: audit log with own entries only', {x['actorName'] for x in rows} - {'limited@example.com'}, set())
        expect('Limited user: log archives and retention', (srv.call('GET', '/logs/archives')[0], srv.call('PUT', '/logs/settings', {'archiveBeforeDelete': True})[0]), (403, 403))
    srv.call('POST', '/auth/logout')
srv.admin = admin[2]; srv.login()
expect('Settings unchanged', sql('SELECT asset_snapshot_retention_days()'), '1200')
expect('kpi_snapshots: only the old key figures', sql("SELECT count(*) FROM kpi_snapshots WHERE kpi LIKE '%snapshot%'"), '0')

srv.stop()
text = 'All checks passed.' if not problems else f'**{len(problems)} problem(s).**'
open(report, 'w', encoding='utf-8').write(f'# Daily asset snapshots: real API and worker\n\n{text} {len(lines)} checks.\n\n| No. | Check | Result | Value |\n| --- | --- | --- | --- |\n' + '\n'.join(lines) + '\n')
print(text, len(lines), 'checks')
sys.exit(1 if problems else 0)
