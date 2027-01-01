"""Checks the dashboard APIs of phase 3.1 on the server that server.py started. CI and developers only.

usage: api_check.py <work folder of server.py> <report.md>     exit code 1 when a check fails

The main check: an administrator who filters by a location must get the same answers as a user whose role is limited to that
location. The first is the device filter, the second is the row-level security of PostgreSQL.
"""
import http.cookiejar, itertools, json, subprocess, sys, urllib.error, urllib.parse, urllib.request

work, out = sys.argv[1:3]
st = json.load(open(f'{work}/state.json'))
BASE = st['base'] + '/api/v1'
lines, problems = ['# Dashboard APIs, phase 3.1: checks on a real server', ''], []


def check(ok, text):
    if not ok: problems.append(text)
    return 'PASS' if ok else '**FAIL**'


def sql(q):
    r = subprocess.run(st['psql'] + ['-X', '-d', 'zentriq', '-Atc', f'SET search_path = zentriq, public; {q}'], capture_output=True, text=True)
    if r.returncode: sys.exit(r.stderr)
    return r.stdout.strip().split('\n')[-1]


class User:
    def __init__(self, name):
        self.o = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        self.call('/auth/login', body=st['users'][name])

    def call(self, path, q=None, body=None):
        url = BASE + path + (('&' if '?' in path else '?') + urllib.parse.urlencode(q) if q else '')
        req = urllib.request.Request(url, data=None if body is None else json.dumps(body).encode(), headers={'X-Zentriq-Request': '1', 'Content-Type': 'application/json'})
        try: return 200, json.loads(self.o.open(req).read() or b'null')
        except urllib.error.HTTPError as e: return e.code, e.read().decode()[:300]

    def get(self, path, q=None):
        code, j = self.call(path, q)
        if code != 200: sys.exit(f'{path} {q}: {code} {j}')
        return j

    def total(self, q): return self.get('/assets', {**q, 'pageSize': 1})['total']


admin = User('admin')
f = admin.get('/dashboard/filters')
north = next(x['value'] for x in f['locations'] if x['label'] == 'Example North')

# ---- 1. Filter against row-level security ----
APIS = ['/dashboard/overview', '/executive', '/agents/summary', '/agents', '/reconciliation/summary?days=30', '/reconciliation/lists/new?days=30&limit=1000', '/reconciliation/lists/stale?limit=1000', '/reconciliation/lists/unknown?limit=1000',
        '/inventory/changes/summary?days=90', '/inventory/changes?days=90&pageSize=200', '/inventory/software?pageSize=200', '/inventory/software/categories', '/inventory/hardware?pageSize=200', '/experience/summary', '/experience/devices',
        '/ai/summary', '/ai/history', '/ai/packages', '/security/rules', '/ai/detections?pageSize=200', '/vulnerabilities/overview', '/vulnerabilities/findings?pageSize=200', '/vulnerabilities/findings?status=accepted&pageSize=200', '/security/overview', '/security/devices?pageSize=200',
        '/patches/summary', '/patches/devices', '/scripts/summary', '/deployment/summary', '/security-pack/privilege', '/security-pack/privilege/admins', '/security-pack/privilege/requests', '/security-pack/bitlocker', '/security-pack/bitlocker/volumes',
        '/security-pack/usb', '/security-pack/usb/devices', '/security-pack/usb/events?days=90', '/lifecycle/summary', '/lifecycle/assets?pageSize=200', '/lifecycle/refresh', '/lifecycle/warranty/expiry', '/assets?pageSize=200',
        '/activity?pageSize=200', '/dashboard/security-problems']
# Different on purpose: times, the scope mark, figures that belong to no device (scans, rules for all), and the organisation's own history.
IGNORE = {'asOf', 'generatedAt', 'scoped', 'scans30', 'scanResults', 'settings', 'layout', 'customized', 'trend', 'hidden', 'leftOut', 'hoursSince'}


def clean(x):
    if isinstance(x, dict): return {k: clean(v) for k, v in x.items() if k not in IGNORE}
    if isinstance(x, list): return sorted((clean(v) for v in x), key=lambda v: json.dumps(v, sort_keys=True))
    return round(x, 3) if isinstance(x, float) else x


def diff(a, b, at=''):
    if type(a) != type(b): return [f'{at}: {str(a)[:80]} / {str(b)[:80]}']
    if isinstance(a, dict): return [d for k in sorted(set(a) | set(b)) for d in diff(a.get(k), b.get(k), f'{at}.{k}')]
    if isinstance(a, list):
        if len(a) != len(b): return [f'{at}: {len(a)} / {len(b)} rows']
        return [d for i, (x, y) in enumerate(zip(a, b)) for d in diff(x, y, f'{at}[{i}]')]
    return [] if a == b else [f'{at}: {str(a)[:80]} / {str(b)[:80]}']


limited = User('limited')
lines += ['## Filter by location (administrator) against a role limited to that location (row-level security)', '', '| API | Result |', '|---|---|']
for a in APIS:
    x, y = clean(admin.get(a, {'deviceLocation': north})), clean(limited.get(a))
    if a == '/executive': x['kpis'] = [k for k in x['kpis'] if k['key'] != 'license_compliance']; y['kpis'] = [k for k in y['kpis'] if k['key'] != 'license_compliance']   # licences belong to no device
    d = diff(x, y)
    lines.append(f"| `{a.split('?')[0]}{'?' + a.split('?')[1] if '?' in a else ''}` | {check(not d, f'{a}: filter / limited user: {d[:4]}')} |")
lines.append('')

# ---- 2. Every combination against SQL, and filters with a limited user ----
deps = [x for x in f['departments']]
pick = {'deviceDepartment': [None, deps[2]['value'], 'none', next(x['value'] for x in deps if x['label'] == 'Other')], 'deviceLocation': [None, north, 'none'], 'deviceCategory': [None, 'endpoint', 'server'], 'deviceOs': [None, 'windows', 'linux', 'Windows 11 Pro']}
COND = {'deviceDepartment': lambda v: 'a.department_id IS NULL' if v == 'none' else f"a.department_id = '{v}'", 'deviceLocation': lambda v: 'a.location_id IS NULL' if v == 'none' else f"a.location_id = '{v}'",
        'deviceCategory': lambda v: f"a.category = '{v}'", 'deviceOs': lambda v: f"a.os_family = '{v}'" if v in ('windows', 'linux') else f"a.os_name = '{v}'"}
n = bad = 0
for combo in itertools.product(*pick.values()):
    q = {k: v for k, v in zip(pick, combo) if v is not None}
    where = ' AND '.join(['a.status = \'active\''] + [COND[k](v) for k, v in q.items()])
    want = [int(v) for v in sql(f"SELECT count(*), count(*) FILTER (WHERE EXISTS (SELECT 1 FROM vuln_findings x JOIN vuln_cves c USING (cve_id) WHERE x.asset_id = a.id AND x.status IN ('open','in_progress') AND c.severity = 'critical')) FROM assets a WHERE {where}").split('|')]
    o = admin.get('/dashboard/overview', q)
    got = [o['kpi']['assets'], next(r['devices'] for r in admin.get('/dashboard/security-problems', q)['reasons'] if r['key'] == 'vuln_critical')]
    sums = all(sum(s['count'] for s in o[c]) == want[0] for c in ('byCategory', 'byOs', 'byDepartment', 'byLocation', 'byType', 'coverage'))
    n += 1
    if got != want or admin.total(q) != want[0] or not sums: bad += 1; check(False, f'combination {q}: {got} instead of {want}, sums {sums}')
lines += [f'## Filters together', '', f'{n - bad} of {n} combinations of department, location, category and operating system give the number of devices that SQL counts: in the figure, in the device list and as the sum of each chart. {check(bad == 0, "combinations")}', '']
other = next(x['value'] for x in f['locations'] if x['label'] == 'Example HQ')
lines += [f"A user limited to Example North who filters by Example HQ sees {limited.total({'deviceLocation': other})} devices. {check(limited.total({'deviceLocation': other}) == 0, 'a filter widened the scope')}", '']

# ---- 3. Largest values and Other ----
lines += ['## Largest values and Other', '', '| Filter | Chart | Value | Chart | List | Result |', '|---|---|---|---|---|---|']
for q in ({}, {'deviceOs': 'windows'}, {'deviceLocation': north}):
    o = admin.get('/dashboard/overview', q)
    for chart, facet in (('byDepartment', 'department'), ('byLocation', 'location'), ('byOs', 'os'), ('byManufacturer', 'vendor')):
        for s in o[chart]:
            rest = s.get('rest', False)
            got = admin.total({**q, 'facet': facet, 'value': s['key'], 'rest': str(rest).lower()})
            r = check(got == s['count'], f'{facet} {s["key"]} rest={rest} {q}: chart {s["count"]}, list {got}')
            if s['key'] in ('Other', 'Unassigned') or got != s['count']: lines.append(f"| {', '.join(q.values())[:20] or 'none'} | {facet} | {s['key']}{' (sum of the smaller ones)' if rest else ''} | {s['count']} | {got} | {r} |")
names = {(s['key'], s.get('rest', False)) for s in admin.get('/dashboard/overview')['byLocation']}
check(('Other', False) in names, 'the location called Other is missing in the chart')
real = int(sql("SELECT count(*) FROM assets a JOIN departments d ON d.id = a.department_id WHERE a.status = 'active' AND d.name = 'Other'"))
lines += ['', f"The department that is called Other has {real} devices in the database; its list has {admin.total({'facet': 'department', 'value': 'Other', 'rest': 'false'})}. {check(admin.total({'facet': 'department', 'value': 'Other', 'rest': 'false'}) == real, 'department Other')}",
          f"Without a department: {sql(chr(83) + 'ELECT count(*) FROM assets WHERE status = ' + repr('active') + ' AND department_id IS NULL')} in the database, {admin.total({'department': 'none'})} in the list. {check(admin.total({'department': 'none'}) == int(sql('SELECT count(*) FROM assets WHERE status = ' + repr('active') + ' AND department_id IS NULL')), 'unassigned')}", '']

# ---- 4. Devices with a security problem ----
SQL = {
    'vuln_critical': "SELECT asset_id FROM vuln_findings f JOIN vuln_cves c USING (cve_id) WHERE f.status IN ('open','in_progress') AND severity = 'critical'",
    'vuln_high': "SELECT asset_id FROM vuln_findings f JOIN vuln_cves c USING (cve_id) WHERE f.status IN ('open','in_progress') AND severity = 'high'",
    'vuln_exploited': "SELECT asset_id FROM vuln_findings f JOIN vuln_cves c USING (cve_id) WHERE f.status IN ('open','in_progress') AND (kev OR ms_exploited)",
    'config': "SELECT DISTINCT asset_id FROM sec_results r JOIN sec_scores s USING (asset_id, baseline_id) WHERE r.status = 'fail' AND r.severity = 'high' AND s.score IS NOT NULL",
    'patch': "SELECT p.asset_id FROM asset_patches p JOIN patches x ON x.id = p.patch_id JOIN agent_registrations r ON r.asset_id = p.asset_id AND r.status = 'active' WHERE p.state IN ('missing','failed') AND (x.severity IN ('critical','important') OR x.classification IN ('critical','security'))",
    'encryption': "SELECT d.asset_id FROM asset_inventory_documents d JOIN assets a ON a.id = d.asset_id WHERE a.os_family = 'windows' AND (document -> 'security' ->> 'diskEncryption')::boolean = false",
    'firewall': "SELECT d.asset_id FROM asset_inventory_documents d JOIN assets a ON a.id = d.asset_id WHERE a.os_family = 'windows' AND (document -> 'security' ->> 'firewallEnabled')::boolean = false",
    'antivirus': "SELECT d.asset_id FROM asset_inventory_documents d JOIN assets a ON a.id = d.asset_id WHERE a.os_family = 'windows' AND (document #> '{security,antivirus,0}' ->> 'enabled')::boolean = false",
    'admins': "SELECT asset_id FROM device_local_admins WHERE status = 'to_remove'"}
lines += ['## Devices with a security problem', '', '| Filter | Reason | Figure | List | SQL | Result |', '|---|---|---|---|---|---|']
for q, w in (({}, ''), ({'deviceOs': 'Windows 11 Pro', 'deviceLocation': north}, f" AND a.os_name = 'Windows 11 Pro' AND a.location_id = '{north}'")):
    s = admin.get('/dashboard/security-problems', q)
    union = ' UNION '.join(f'({v})' for v in SQL.values())
    for key, label, got in [(r['key'], r['label'], r['devices']) for r in s['reasons']] + [('any', 'Different devices in total', s['affected'])]:
        want = int(sql(f"SELECT count(*) FROM assets a WHERE a.status = 'active'{w} AND a.id IN ({union if key == 'any' else SQL[key]})"))
        lst = admin.total({**q, 'securityProblem': key})
        lines.append(f"| {'none' if not q else 'Windows 11 Pro, Example North'} | {label} | {got} | {lst} | {want} | {check(got == want == lst, f'security {key} {q}: figure {got}, list {lst}, SQL {want}')} |")
    check(sum(s['byReasons']) == s['affected'] and sum(r['devices'] for r in s['reasons']) == sum((i + 1) * c for i, c in enumerate(s['byReasons'])), f'security: the groups by number of reasons do not add up {q}')
    check(sum(r['onlyReason'] for r in s['reasons']) == (s['byReasons'] or [0])[0], 'security: only reason')
s = admin.get('/dashboard/security-problems')
lines += ['', f"The reasons add up to {sum(r['devices'] for r in s['reasons'])}, but only {s['affected']} different devices are affected, of {s['checked']}. {check(s['affected'] < sum(r['devices'] for r in s['reasons']), 'test data without overlap')}", '']

# ---- 5. USB policy coverage ----
c = admin.get('/security-pack/usb')['coverage']
capable = int(sql("SELECT count(DISTINCT a.id) FROM assets a JOIN agent_registrations r ON r.asset_id = a.id AND r.status = 'active' AND 'security-pack' = ANY(r.capabilities) WHERE a.status = 'active'"))
lines += ['## USB policy coverage', '', '| State | Figure | List | Result |', '|---|---|---|---|']
for k in c:
    if k == 'devices': continue
    got = admin.total({'usbPolicy': k.lower()})
    lines.append(f'| {k} | {c[k]} | {got} | {check(got == c[k], f"USB {k}: figure {c[k]}, list {got}")} |')
ok = c['devices'] == capable == c['enabled'] + c['disabled'] + c['notConfigured'] and c['enabled'] == c['audit'] + c['readonly'] + c['block'] == c['enforced'] + c['failed'] + c['unproven'] + c['monitoring'] + c['waiting']
lines += ['', f"The states add up: {c['devices']} devices = enabled + disabled + not configured; {c['enabled']} enabled = modes = reports. {check(ok, f'USB states do not add up: {c}, {capable} devices')}"]
off = int(sql("SELECT count(DISTINCT a.id) FROM assets a JOIN departments d ON d.id = a.department_id JOIN agent_registrations r ON r.asset_id = a.id AND r.status = 'active' AND 'security-pack' = ANY(r.capabilities) WHERE a.status = 'active' AND d.name = 'Department 05'"))
block = int(sql("SELECT count(DISTINCT a.id) FROM assets a JOIN departments d ON d.id = a.department_id JOIN agent_registrations r ON r.asset_id = a.id AND r.status = 'active' AND 'security-pack' = ANY(r.capabilities) WHERE a.status = 'active' AND d.name = 'Department 03'"))
ro = int(sql("SELECT count(DISTINCT a.id) FROM assets a JOIN departments d ON d.id = a.department_id JOIN agent_registrations r ON r.asset_id = a.id AND r.status = 'active' AND 'security-pack' = ANY(r.capabilities) WHERE a.status = 'active' AND d.name = 'Department 04'"))
lines += [f"Devices in two groups get the strictest policy: block {c['block']} (expected {block}), read-only {c['readonly']} ({ro}), off {c['disabled']} ({off}). {check((c['block'], c['readonly'], c['disabled']) == (block, ro, off), 'strictest policy')}", '']

# ---- 6. SaaS owners ----
w, apps = admin.get('/webapps/summary'), admin.get('/webapps')
lines += ['## SaaS applications by owner', '', '| Owner | Figure | List | Result |', '|---|---|---|---|']
for o in w['byOwner']:
    got = len(admin.get('/webapps', {'owner': o['owner']}))
    lines.append(f"| {o['owner']} | {o['apps']} | {got} | {check(got == o['apps'], 'owner ' + o['owner'])} |")
got = len(admin.get('/webapps', {'filter': 'noowner'}))
lines.append(f"| Without an owner | {w['withoutOwner']} | {got} | {check(got == w['withoutOwner'] == sum(1 for a in apps if not (a['owner'] or '').strip()), 'without owner')} |")
lines += ['', f"Owners and applications without one add up to {sum(o['apps'] for o in w['byOwner']) + w['withoutOwner']}; the module lists {len(apps)}. {check(sum(o['apps'] for o in w['byOwner']) + w['withoutOwner'] == len(apps) == w['apps'] and len(w['byOwner']) == w['owners'] == len({a['owner'].strip().lower() for a in apps if (a['owner'] or '').strip()}), 'owners do not add up')}", '']

# ---- 7. Rights and wrong values ----
vulns, inventory, nothing = User('vulns'), User('inventory'), User('nothing')
lines += ['## Rights and wrong values', '', '| Case | Answer | Result |', '|---|---|---|']


def expect(text, got, want): lines.append(f'| {text} | {got} | {check(got == want, f"{text}: {got} instead of {want}")} |')


expect('Filter without assets.view', vulns.call('/vulnerabilities/overview', {'deviceOs': 'windows'})[0], 403)
expect('The same address without a filter', vulns.call('/vulnerabilities/overview')[0], 200)
expect('Filter values without assets.view', vulns.call('/dashboard/filters')[0], 403)
expect('Security problems, role with vulnerabilities only', sorted(r['key'] for r in vulns.get('/dashboard/security-problems')['reasons']), ['vuln_critical', 'vuln_exploited', 'vuln_high'])
expect('Security problems, role with the inventory only', sorted(r['key'] for r in inventory.get('/dashboard/security-problems')['reasons']), ['antivirus', 'encryption', 'firewall'])
expect('Security problems, role without any area', nothing.get('/dashboard/security-problems')['affected'], None)
expect('Device list of a reason outside the role', inventory.call('/assets', {'securityProblem': 'vuln_critical'})[0], 403)
expect('Device list by USB policy outside the role', inventory.call('/assets', {'usbPolicy': 'enabled'})[0], 403)
expect('Wrong department', admin.call('/dashboard/overview', {'deviceDepartment': 'x'})[0], 400)
expect('Wrong category', admin.call('/dashboard/overview', {'deviceCategory': 'x'})[0], 400)
expect('Wrong reason', admin.call('/assets', {'securityProblem': 'x'})[0], 400)
expect('Wrong USB state', admin.call('/assets', {'usbPolicy': 'x'})[0], 400)
expect('SQL in the operating system', admin.get('/dashboard/overview', {'deviceOs': "x' OR '1'='1"})['kpi']['assets'], 0)

lines.insert(2, 'All checks passed.' if not problems else f'**{len(problems)} problem(s).**\n\n' + '\n'.join(f'- {p}' for p in problems))
lines.insert(3, '')
open(out, 'w').write('\n'.join(lines) + '\n')
print('All checks passed.' if not problems else '\n'.join(problems))
sys.exit(1 if problems else 0)
