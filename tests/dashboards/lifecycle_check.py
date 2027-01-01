"""Checks retiring, bringing back, holds and the retention through the real API, the way the console and integrations use it. CI and developers only.

usage: lifecycle_check.py <work folder of server.py> <report.md>     exit code 1 when a check fails
Runs last: it changes the data of the test server.
"""
import http.cookiejar, json, subprocess, sys, urllib.error, urllib.parse, urllib.request
from concurrent.futures import ThreadPoolExecutor

work, out = sys.argv[1:3]
st = json.load(open(f'{work}/state.json'))
BASE = st['base'] + '/api/v1'
lines, problems = ['# Retire, reactivate, holds and retention: checks on a real server', '', '| Check | Answer | Result |', '|---|---|---|'], []


def sql(q):
    r = subprocess.run(st['psql'] + ['-X', '-d', 'zentriq', '-Atc', f'SET search_path = zentriq, public; {q}'], capture_output=True, text=True)
    if r.returncode: sys.exit(r.stderr)
    return [x for x in r.stdout.strip().split('\n') if not x.startswith('INSERT')][-1]


class User:
    def __init__(self, name):
        self.o = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        code, j = self.call('POST', '/auth/login', st['users'][name])
        if code != 200: sys.exit(f'Sign-in {name}: {code} {j}')

    def call(self, method, path, body=None):
        req = urllib.request.Request(BASE + path, method=method, data=None if body is None else json.dumps(body).encode(), headers={'X-Zentriq-Request': '1', 'Content-Type': 'application/json'})
        try: r = self.o.open(req); return r.status, json.loads(r.read() or b'null')
        except urllib.error.HTTPError as e:
            t = e.read().decode()
            try: return e.code, json.loads(t)
            except ValueError: return e.code, t[:200]

    def get(self, path):
        code, j = self.call('GET', path)
        if code != 200: sys.exit(f'{path}: {code} {j}')
        return j


def expect(text, got, want):
    ok = got == want
    if not ok: problems.append(f'{text}: {got} instead of {want}')
    lines.append(f"| {text} | {str(got).replace('|', '/')} | {'PASS' if ok else '**FAIL**'} |")


admin, limited, viewer = User('admin'), User('limited'), User('inventory')
me = sql(f"SELECT id FROM users WHERE email = '{st['users']['admin']['email']}'")
# Not through the API: the trial licence of the test server allows fewer devices than seed.sql adds.
new = lambda name: sql(f"INSERT INTO assets (hostname, category, device_type, os_family, source) VALUES ('{name}', 'endpoint', 'laptop', 'windows', 'manual') RETURNING id")
events = lambda id: sql(f"SELECT COALESCE(string_agg(event_type, ' ' ORDER BY id), '') FROM asset_inventory_events WHERE device_id = '{id}'")
active = lambda: admin.get('/dashboard/overview')['kpi']['assets']
listed = lambda status, name: admin.get(f'/assets?status={status}&q={name}')['total']
ready = lambda: admin.get('/lifecycle/summary')['stages']


def everywhere(text, id, name, status, stage):
    """Device list, device page, lifecycle page and database must agree."""
    lc = admin.get(f'/lifecycle/assets/{id}')
    got = (admin.get(f'/assets/{id}')['status'], lc['asset']['stage'], listed('active', name), listed('retired', name), sql(f"SELECT a.status || '/' || l.stage FROM assets a JOIN asset_lifecycle l ON l.asset_id = a.id WHERE a.id = '{id}'"))
    expect(text + ': device page, lifecycle page, in the active list, in the retired list, database', got, (status, stage, int(status == 'active'), int(status == 'retired'), f'{status}/{stage}'))
    return lc


# ---- 1. The retire address (TD-2) ----
a = new('TD2-ONE')
count, stages = active(), ready()
everywhere('New device', a, 'TD2-ONE', 'active', 'in_use')
expect('Retire without the permission', viewer.call('POST', f'/assets/{a}/retire')[0], 403)
expect('Retire by a user limited to other devices', limited.call('POST', f'/assets/{a}/retire')[0] in (403, 404), True)
expect('Nothing was recorded for the refused ones', events(a), 'created')
with ThreadPoolExecutor(4) as pool: codes = list(pool.map(lambda _: admin.call('POST', f'/assets/{a}/retire')[0], range(4)))
expect('Retire, four times at once', codes, [200] * 4)
lc = everywhere('After Retire', a, 'TD2-ONE', 'retired', 'retired')
expect('Lifecycle history: one retirement', [(e['fromStage'], e['toStage']) for e in lc['events'] if e.get('toStage') == 'retired'], [('in_use', 'retired')])
expect('Inventory events', events(a), 'created retired')
expect('Audit entries', sql(f"SELECT count(*) FROM audit_events WHERE action = 'asset.retire' AND detail::text LIKE '%{a}%'"), '1')
expect('Dashboard: active devices', active() - count, -1)
s2 = ready()
expect('Lifecycle summary: in use, retired', (s2['in_use'] - stages['in_use'], s2['retired'] - stages.get('retired', 0)), (-1, 1))
expect('The event names the user by ID only', sql(f"SELECT (actor_id = '{me}')::text || ' ' || (e::text LIKE '%@%')::text FROM asset_inventory_events e WHERE device_id = '{a}' AND event_type = 'retired'"), 'true false')

# ---- 2. Retire in the console (Asset Lifecycle), back to stock, and again ----
b = new('TD2-TWO')
expect('Retire without a reason', admin.call('POST', f'/lifecycle/assets/{b}/stage', {'stage': 'retired'})[0], 400)
expect('Retire in Asset Lifecycle', admin.call('POST', f'/lifecycle/assets/{b}/stage', {'stage': 'retired', 'reason': 'Too old'})[0], 200)
everywhere('After it', b, 'TD2-TWO', 'retired', 'retired')
expect('The retire address afterwards changes nothing', (admin.call('POST', f'/assets/{b}/retire')[0], events(b)), (200, 'created retired'))
first = sql(f"SELECT first_seen_at FROM assets WHERE id = '{b}'")
code, j = admin.call('POST', f'/lifecycle/assets/{b}/stage', {'stage': 'in_stock', 'reason': 'Needed again'})
expect('Licence full (the test inventory is larger than the trial): refused, nothing changed, no audit entry', (code, 'Not brought back' in str(j), events(b), sql(f"SELECT count(*) FROM audit_events WHERE action = 'lifecycle.reactivate' AND target = '{b}'")), (400, True, 'created retired', '0'))
# Room for the next steps: the other devices leave the count for a while.
sql("BEGIN; SET LOCAL session_replication_role = replica; CREATE TABLE test_outside AS SELECT id FROM assets WHERE status = 'active' AND hostname NOT LIKE 'TD2%'; UPDATE assets SET status = 'excluded' WHERE id IN (SELECT id FROM test_outside); COMMIT")
expect('Back to stock', admin.call('POST', f'/lifecycle/assets/{b}/stage', {'stage': 'in_stock', 'reason': 'Needed again'})[0], 200)
everywhere('After it', b, 'TD2-TWO', 'active', 'in_stock')
expect('First discovery unchanged', sql(f"SELECT first_seen_at FROM assets WHERE id = '{b}'"), first)
r = admin.call('POST', '/lifecycle/stage', {'assetIds': [b, a], 'stage': 'retired', 'reason': 'Bulk'})[1]
expect('Bulk change: one retired, one already was', (r['changed'], len(r['errors'])), (1, 1))
expect('Inventory events', (events(a), events(b)), ('created retired', 'created retired reactivated retired'))

# Back in service: a reason, the audit entry, and disposed devices only by a person
expect('Back without a reason; by check-in without a reason', (admin.call('POST', f'/lifecycle/assets/{b}/stage', {'stage': 'in_use'})[0], admin.call('POST', f'/lifecycle/assets/{b}/return', {})[0]), (400, 400))
r = admin.call('POST', '/lifecycle/stage', {'assetIds': [b], 'stage': 'in_stock', 'reason': 'Bulk again'})[1]
expect('Not in bulk', (r['changed'], len(r['errors'])), (0, 1))
expect('Not without the permission', viewer.call('POST', f'/lifecycle/assets/{b}/stage', {'stage': 'in_use', 'reason': 'Needed again'})[0], 403)
expect('Dispose', admin.call('POST', f'/lifecycle/assets/{b}/stage', {'stage': 'disposed', 'status': 'recycled', 'disposedOn': '2026-12-30', 'sanitizationMethod': 'purge', 'sanitizedBy': 'IT', 'sanitizedOn': '2026-12-29', 'certificateRef': 'COD-7'})[0], 200)
code, j = admin.call('DELETE', f'/assets/{b}')
expect('A disposed device cannot be deleted', (code, 'disposed' in str(j), everywhere('After it', b, 'TD2-TWO', 'retired', 'disposed')['asset']['certificateRef']), (409, True, 'COD-7'))
expect('Back by a person', (admin.call('POST', f'/lifecycle/assets/{b}/stage', {'stage': 'in_use', 'reason': 'Returned by the recycler'})[0], events(b)), (200, 'created retired reactivated retired reactivated'))
everywhere('After it', b, 'TD2-TWO', 'active', 'in_use')
expect('Audit entries of both returns', sql(f"SELECT string_agg(actor_name || ':' || (detail ->> 'from') || ':' || (detail ->> 'to') || ':' || (detail ->> 'reason'), ' | ' ORDER BY id) FROM audit_events WHERE action = 'lifecycle.reactivate' AND target = '{b}'"),
       'admin@example.com:retired:in_stock:Needed again | admin@example.com:disposed:in_use:Returned by the recycler')
sql("BEGIN; SET LOCAL session_replication_role = replica; UPDATE assets SET status = 'active' WHERE id IN (SELECT id FROM test_outside); DROP TABLE test_outside; COMMIT")

# ---- 3. Merge and delete ----
c, d = new('TD2-KEEP'), new('TD2-DUP')
expect('Merge', admin.call('POST', f'/assets/{d}/merge-into/{c}')[0], 200)
expect('Merged is not retired', (events(d), sql(f"SELECT status FROM assets WHERE id = '{d}'")), ('created merged', 'duplicate'))
expect('A merged record cannot be retired', (admin.call('POST', f'/assets/{d}/retire')[0], events(d)), (400, 'created merged'))

# ---- 4. Holds and the retention ----
admin_get = admin.get('/logs')
expect('Retention of the inventory events', (admin_get['settings']['inventoryRetentionDays'], admin_get['inventoryRetention']), (400, {'min': 366, 'max': 3650}))
expect('Shorter than a year', admin.call('PUT', '/logs/settings', {'inventoryRetentionDays': 180})[0], 400)
expect('Other settings keep it', (admin.call('PUT', '/logs/settings', {'archiveBeforeDelete': True})[0], sql('SELECT inventory_event_retention_days()')), (200, '400'))
expect('800 days', (admin.call('PUT', '/logs/settings', {'inventoryRetentionDays': 800})[0], sql('SELECT inventory_event_retention_days()')), (200, '800'))
hold = {'kind': 'legal_hold', 'reason': 'Court case', 'reference': '12/2026', 'deviceId': c}
expect('Hold without the permission', (viewer.call('POST', '/logs/holds', hold)[0], viewer.call('GET', '/logs/holds')[0], limited.call('GET', '/logs/holds')[0]), (403, 403, 403))
expect('Hold without a reason; exception without an end', (admin.call('POST', '/logs/holds', {**hold, 'reason': ' '})[0], admin.call('POST', '/logs/holds', {**hold, 'kind': 'exception'})[0]), (400, 400))
expect('Hold for an unknown device', admin.call('POST', '/logs/holds', {**hold, 'deviceId': '00000000-0000-0000-0000-000000000001'})[0], 400)
code, h = admin.call('POST', '/logs/holds', hold)
expect('Hold', code, 201)
code, j = admin.call('DELETE', f'/assets/{c}')
expect('Delete a device under the hold', (code, 'legal hold' in str(j), sql(f"SELECT count(*) FROM assets WHERE id IN ('{c}', '{d}')")), (409, True, '2'))
x = next(i for i in admin.get('/logs/holds')['items'] if i['id'] == h['id'])
expect('In the list', (x['active'], x['deviceId'] == c, x['createdBy'], x['reference']), (True, True, 'Ana Example', '12/2026'))
expect('Release without a reason', admin.call('POST', f"/logs/holds/{h['id']}/release", {})[0], 400)
expect('Release, and a second time', [admin.call('POST', f"/logs/holds/{h['id']}/release", {'reason': 'Case closed'})[0] for _ in range(2)], [200, 404])
expect('Delete now', (admin.call('DELETE', f'/assets/{c}')[0], events(c), events(d)), (200, 'created deleted', 'created merged deleted'))
expect('Audit entries of the hold', sql("SELECT string_agg(action, ' ' ORDER BY id) FROM audit_events WHERE action LIKE 'inventory_events.%'"), 'inventory_events.hold inventory_events.hold_release')
expect('Audit entry of the refused deletion', sql(f"SELECT count(*) FROM audit_events WHERE action = 'asset.delete' AND outcome = 'Denied' AND detail::text LIKE '%{c}%'"), '1')
expect('Time before a retired device comes back', (admin.get('/lifecycle/meta')['reactivateAfterHours'], admin.call('PUT', '/lifecycle/settings', {'reactivateAfterHours': 23})[0], admin.call('PUT', '/lifecycle/settings', {'reactivateAfterHours': 48})[0], sql('SELECT reactivate_after_hours()')), (24, 400, 200, '48'))

lines.insert(2, 'All checks passed.\n' if not problems else f'**{len(problems)} problem(s).**\n')
open(out, 'w').write('\n'.join(lines) + '\n')
print('All checks passed.' if not problems else '\n'.join(problems))
sys.exit(1 if problems else 0)
