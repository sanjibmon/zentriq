"""RA-01 to RA-20: real agents with devices that are retired, disposed, reinstalled, replaced, cut off and deleted.

usage: run.py <api folder> <worker folder> <agent command> <work folder> <report.md> [<old api folder> [<old version>]]
env:   ZQ_PSQL  superuser psql

The unmodified agent and the real server talk over HTTPS with mutual TLS. Linux (as root): every device is a network namespace with its
own adapter, address, host name and hardware identity (files over /sys/class/dmi/id), so several real agents run side by side.
Windows: the machine itself is the one device, so scenarios that need a second device or other hardware are reported as not available.
Hours are simulated by dating the contact back in this test database; the server cannot tell the difference.
"""
import json, os, shlex, shutil, subprocess, sys, threading, time
from concurrent.futures import ThreadPoolExecutor
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from server import Server

api, worker, agent_command, work, report = sys.argv[1:6]
old_api = sys.argv[6] if len(sys.argv) > 6 else None
old_version = sys.argv[7] if len(sys.argv) > 7 else 'an earlier release'
WINDOWS = os.name == 'nt'
GATEWAY = '127.0.0.1' if WINDOWS else '10.77.0.1'
os.makedirs(work, exist_ok=True)
work = os.path.abspath(work)
AGENT = shlex.split(agent_command, posix=not WINDOWS)


def run(*cmd, check=True, **kw):
    r = subprocess.run(list(cmd), capture_output=True, text=True, errors='replace', **kw)
    if check and r.returncode: raise RuntimeError(f"{' '.join(cmd)[:200]}: {r.returncode} {r.stdout[-600:]} {r.stderr[-600:]}")
    return r


class LinuxDevice:
    """One device: a network namespace on the test bridge, its own host name and its own hardware identity."""
    count = 0

    def __init__(self, name, hardware=None, mac=None):
        LinuxDevice.count += 1
        self.n = LinuxDevice.count
        self.name, self.ns, self.hardware, self.data = name, f'zqra{self.n}', hardware or self.n, f'{work}/agents/{self.n}'
        run('ip', 'netns', 'add', self.ns)
        run('ip', 'link', 'add', f'zqh{self.n}', 'type', 'veth', 'peer', 'name', 'eth0', 'netns', self.ns)
        run('ip', 'link', 'set', f'zqh{self.n}', 'master', 'zqra0', 'up')
        run('ip', '-n', self.ns, 'link', 'set', 'lo', 'up')
        self.network(mac or self.n, self.n)
        shutil.rmtree(self.data, ignore_errors=True)
        os.makedirs(self.data)

    def network(self, mac, ip):
        run('ip', '-n', self.ns, 'link', 'set', 'eth0', 'down')
        run('ip', '-n', self.ns, 'link', 'set', 'eth0', 'address', f'3c:52:82:77:{mac // 256:02x}:{mac % 256:02x}')
        run('ip', '-n', self.ns, 'addr', 'flush', 'dev', 'eth0')
        run('ip', '-n', self.ns, 'addr', 'add', f'10.77.0.{ip + 10}/24', 'dev', 'eth0')
        run('ip', '-n', self.ns, 'link', 'set', 'eth0', 'up')
        self.ip = f'10.77.0.{ip + 10}'
        self.ready()

    def ready(self):
        for _ in range(100):
            if run('ip', 'netns', 'exec', self.ns, 'ping', '-c1', '-W1', GATEWAY, check=False).returncode == 0: return
            time.sleep(0.1)

    def cable(self, on):
        run('ip', 'link', 'set', f'zqh{self.n}', 'up' if on else 'down')
        if on: self.ready()

    def second_agent(self):
        """Another agent on the same device, with files of its own."""
        other = object.__new__(LinuxDevice)
        other.__dict__.update(self.__dict__, data=self.data + '-second')
        os.makedirs(other.data)
        return other

    def command(self, *args):
        h = self.hardware
        facts = {'sys_vendor': 'Dell Inc.', 'product_name': 'OptiPlex 7010', 'product_serial': f'RA{h:04d}XYZ', 'product_uuid': f'4c4c4544-0{h:03d}-3510-8051-b4c04f4b{h:04d}',
                 'chassis_type': '3', 'bios_vendor': 'Dell Inc.', 'bios_version': '1.0', 'bios_date': '01/01/2026'}
        dmi = f'{self.data}.dmi'
        os.makedirs(dmi, exist_ok=True)
        for k, v in facts.items(): open(f'{dmi}/{k}', 'w').write(v + '\n')
        open(f'{dmi}.virt', 'w').write('#!/bin/sh\necho none\nexit 1\n'); os.chmod(f'{dmi}.virt', 0o755)
        # Inside: the host name, /sys/class with this device's dmi/id, and a physical machine even where the tests run in a container
        # (a container has no hardware identity of its own). Nothing outside the namespace changes.
        script = f'''hostname {self.name}
v=$(command -v systemd-detect-virt) && mount --bind {dmi}.virt "$(readlink -f "$v")"
if [ -d /sys/class/dmi/id ]; then mount --bind {dmi} /sys/class/dmi/id
else t=$(mktemp -d); mkdir $t/s $t/c; mount --rbind /sys $t/s; for x in $t/s/class/*; do ln -s $x $t/c/; done; mkdir -p $t/c/dmi; ln -s {dmi} $t/c/dmi/id; mount --bind $t/c /sys/class; fi
exec "$@"'''
        env = {**os.environ, 'ZENTRIQ_AGENT_DATA': self.data, 'ZENTRIQ_AGENT_LOGS': self.data + '/log', 'ZENTRIQ_AGENT_HOME': self.data + '/home'}
        for k in list(env):
            if 'proxy' in k.lower(): env.pop(k)
        return ['ip', 'netns', 'exec', self.ns, 'unshare', '--uts', '--mount', 'bash', '-c', script, 'agent', *AGENT, *args], env

    def agent(self, *args, check=True):
        cmd, env = self.command(*args)
        r = subprocess.run(cmd, env=env, capture_output=True, text=True, timeout=240)
        if check and r.returncode: raise RuntimeError(f'agent {args} on {self.name}: {r.returncode} {r.stdout[-500:]} {r.stderr[-500:]}')
        return r

    def service(self):
        """The agent as it runs as a service, with its live connection."""
        cmd, env = self.command('--run')
        return subprocess.Popen(cmd, env=env, stdout=open(f'{self.data}.service.log', 'a'), stderr=subprocess.STDOUT, start_new_session=True)

    def wipe(self): shutil.rmtree(self.data, ignore_errors=True); os.makedirs(self.data)
    def state(self): return json.load(open(f'{self.data}/state.json'))


class WindowsDevice:
    """This machine. Its agent keeps its state in the registry, its certificate in the machine store and its files in %ProgramData%\\Zentriq\\Agent."""
    KEY = r'SOFTWARE\Zentriq\Agent'

    def __init__(self, name=None): self.name = os.environ['COMPUTERNAME']; self.data = os.path.join(os.environ['ProgramData'], 'Zentriq', 'Agent')

    def agent(self, *args, check=True):
        r = subprocess.run([*AGENT, *args], capture_output=True, text=True, errors='replace', timeout=400)
        if check and r.returncode: raise RuntimeError(f'agent {args}: {r.returncode} {r.stdout[-700:]} {r.stderr[-500:]}')
        return r

    def service(self): return subprocess.Popen([*AGENT, '--run'], stdout=open(f'{work}/service.log', 'a'), stderr=subprocess.STDOUT)

    def wipe(self):
        run('reg', 'delete', 'HKLM\\' + self.KEY, '/f', '/reg:64', check=False)
        shutil.rmtree(self.data, ignore_errors=True)

    def state(self):
        import winreg
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, self.KEY, 0, winreg.KEY_READ | winreg.KEY_WOW64_64KEY) as k: return {'agentId': winreg.QueryValueEx(k, 'AgentId')[0]}


Device = WindowsDevice if WINDOWS else LinuxDevice
srv = Server(work, api, worker, GATEWAY)
sql = srv.sql
results, details = [], []
ONLY = os.environ.get('ZQ_ONLY', '').split()           # some scenarios only, while working on them


def collect(d): d.agent('--collect-now'); return asset(d)
def enroll(d):
    code, t = srv.call('POST', '/agents/enrollment-tokens', {'name': 'Test', 'checkinMinutes': 30, 'inventoryMinutes': 180})
    if code >= 300: raise RuntimeError(f'enrollment code: {code} {t}')
    key = next(v for k, v in t.items() if k.lower() in ('code', 'token', 'enrollmentcode') and isinstance(v, str))
    d.agent('--enroll', key, '--server', f'https://{GATEWAY}:{srv.agent_port}')
    return collect(d)
def asset(d): return sql(f"SELECT asset_id FROM agent_registrations WHERE id = '{d.state()['agentId']}'")
def state(id): return sql(f"SELECT a.status || ' ' || l.stage FROM assets a JOIN asset_lifecycle l ON l.asset_id = a.id WHERE a.id = '{id}'") or 'deleted'
def events(id): return sql(f"SELECT string_agg(event_type, ' ' ORDER BY id) FROM asset_inventory_events WHERE device_id = '{id}'")
def notes(id): return int(sql(f"SELECT count(*) FROM asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'seen_again'"))
def regs(id): return sql(f"SELECT string_agg(status, ' ' ORDER BY enrolled_at) FROM agent_registrations WHERE asset_id = '{id}'")
def total(): return int(sql('SELECT count(*) FROM assets'))
def reviews(id): return int(sql(f"SELECT count(*) FROM asset_identity_reviews WHERE asset_id = '{id}' OR other_asset_id = '{id}'"))
def stage(id, **body): return srv.call('POST', f'/lifecycle/assets/{id}/stage', body)
def retire(id):
    code, r = stage(id, stage='retired', reason='Test of the retirement')
    if code != 200: raise RuntimeError(f'retire: {code} {r}')
def dispose(id):
    code, r = stage(id, stage='disposed', status='recycled', disposedOn='2026-12-30', sanitizationMethod='purge', sanitizedBy='IT', sanitizedOn='2026-12-29', certificateRef='COD-RA')
    if code != 200: raise RuntimeError(f'dispose: {code} {r}')


def hours_pass(h, server_running=True):
    """Everything known about the past becomes h hours older."""
    i = f"- interval '{h} hours'"
    new = sql("SELECT to_regclass('zentriq.retired_device_contacts') IS NOT NULL") == 't'
    sql(f"""BEGIN; SET LOCAL session_replication_role = replica;
UPDATE assets SET first_seen_at = first_seen_at {i}, last_seen_at = last_seen_at {i}, retired_at = retired_at {i}, last_inventory_at = last_inventory_at {i};
UPDATE agent_registrations SET last_checkin_at = last_checkin_at {i}, last_inventory_at = last_inventory_at {i}, enrolled_at = enrolled_at {i}, online_until = online_until {i};
UPDATE asset_lifecycle_events SET at = at {i};
{f"UPDATE retired_device_contacts SET last_contact_at = last_contact_at {i}, returned_at = returned_at {i}; UPDATE service_outages SET started_at = started_at {i}, ended_at = ended_at {i};" if new else ''}
{'' if server_running else f"UPDATE worker_heartbeats SET last_beat_at = last_beat_at {i}, started_at = started_at {i};"} COMMIT;""")


class Unavailable(Exception): pass
def expect(what, got, wanted):
    ok = got == wanted
    details.append(f"  - {'ok' if ok else '**WRONG**'}: {what}: {got}" + ('' if ok else f' (expected {wanted})'))
    if not ok: raise AssertionError(f'{what}: {got}, expected {wanted}')


def scenario(no, title, windows=True):
    def wrap(f):
        details.append(f'\n**{no} {title}**\n')
        t = time.time()
        if ONLY and no not in ONLY: return f
        try:
            if WINDOWS and not windows: raise Unavailable('needs a second device or other hardware; run on Linux')
            f(); res, note = 'passed', ''
        except Unavailable as e: res, note = 'not available', str(e)
        except AssertionError as e: res, note = 'FAILED', str(e)
        except Exception as e: res, note = 'FAILED', f'{type(e).__name__}: {e}'
        if res != 'passed': details.append(f'  - {res}: {note}')
        results.append((no, title, res, note.replace('\n', ' ').replace('|', '/')[:300]))
        print(f'{no} {res:13} {title} ({time.time() - t:.0f} s) {note[:900]}', flush=True)
        return f
    return wrap


def fresh(name, **kw):
    """A device in use with an enrolled agent. On Windows the one device starts over: no records, no agent."""
    if WINDOWS:
        sql("BEGIN; SET LOCAL session_replication_role = replica; DELETE FROM asset_lifecycle_events; COMMIT; UPDATE asset_lifecycle SET stage = 'in_use', status = 'in_use'; DELETE FROM agent_registrations; DELETE FROM assets;")
        d = Device(); d.wipe()
    else: d = Device(name, **kw)
    return d, enroll(d)


def clean():
    for l in run('ip', 'netns', 'list').stdout.split():
        if l.startswith('zqra'): run('ip', 'netns', 'del', l, check=False)
    run('ip', 'link', 'del', 'zqra0', check=False)


# ---- start ---------------------------------------------------------------------------------------------------------------
if not WINDOWS:
    clean()
    run('ip', 'link', 'add', 'zqra0', 'type', 'bridge'); run('ip', 'addr', 'add', f'{GATEWAY}/24', 'dev', 'zqra0'); run('ip', 'link', 'set', 'zqra0', 'up')
shutil.rmtree(f'{work}/agents', ignore_errors=True)

if old_api:
    @scenario('RA-20', f'Update a server of {old_version} with agents to this version', windows=False)
    def _():
        srv.create_database(upto=61); srv.configure()
        new_api, srv.api = srv.api, old_api
        srv.start('api'); srv.initialize()
        used, gone, back = Device('RA20-USED'), Device('RA20-GONE'), Device('RA20-BACK')
        a, b, c = enroll(used), enroll(gone), enroll(back)
        for x in (b, c): retire(x)
        sql(f"UPDATE asset_lifecycle SET stage = 'in_use', status = 'in_use' WHERE asset_id = '{b}'")   # retired without its stage, as the old retire address left it
        before = total()
        srv.stop(); srv.api = new_api
        srv.migrate(); srv.start('api', 'worker'); srv.login()
        expect('Stage corrected by the update', state(b), 'retired retired')
        for d in (used, gone, back): collect(d)
        expect('The agents kept their devices', [asset(d) for d in (used, gone, back)], [a, b, c])
        expect('No new devices', total(), before)
        expect('States', [state(x) for x in (a, b, c)], ['active in_use', 'retired retired', 'retired retired'])
        expect('Registrations', [regs(x) for x in (a, b, c)], ['active'] * 3)
        hours_pass(30); collect(back)
        expect('Came back after an absence', state(c), 'active in_use')
    srv.stop(); srv.opener = None

srv.api = api
srv.create_database(); srv.configure(); srv.start('api', 'worker'); srv.initialize()


@scenario('RA-01', 'Retire a device, its agent continues')
def _():
    d, id = fresh('RA01')
    expect('In use', state(id), 'active in_use')
    n = total(); retire(id)
    for _ in range(3): collect(d)
    expect('State', state(id), 'retired retired')
    expect('Same record, no other', (asset(d), total()), (id, n))
    expect('Events', events(id), 'created retired')
    expect('One note', notes(id), 1)


@scenario('RA-02', 'Agent stopped and started again after the waiting time')
def _():
    d, id = fresh('RA02')
    retire(id); collect(d)
    hours_pass(25); collect(d)
    expect('State', state(id), 'active in_use')
    expect('Same record', asset(d), id)
    expect('Events', events(id), 'created retired reactivated')


@scenario('RA-03', 'Agent never stopped, a week after the retirement')
def _():
    d, id = fresh('RA03')
    retire(id)
    for h in range(0, 168, 12):
        hours_pass(12)
        if h % 48 == 0: collect(d)
        else: d.agent('--once')
    expect('State', state(id), 'retired retired')
    expect('Events', events(id), 'created retired')
    expect('One note', notes(id), 1)


@scenario('RA-04', 'The agent continues after the reactivation')
def _():
    d, id = fresh('RA04')
    retire(id); hours_pass(25); collect(d)
    seen = sql(f"SELECT last_seen_at FROM assets WHERE id = '{id}'")
    for _ in range(3): collect(d)
    expect('No further events', events(id), 'created retired reactivated')
    expect('Last contact moves', sql(f"SELECT last_seen_at > '{seen}' FROM assets WHERE id = '{id}'"), 't')


@scenario('RA-05', 'Retired and back, twice')
def _():
    d, id = fresh('RA05')
    for _ in range(2): retire(id); hours_pass(25); collect(d)
    expect('Events', events(id), 'created retired reactivated retired reactivated')
    expect('State', state(id), 'active in_use')


@scenario('RA-06', 'Agent uninstalled and installed again on a device in use')
def _():
    d, id = fresh('RA06')
    n = total(); d.wipe(); enroll(d)
    expect('Same record, no other', (asset(d), total()), (id, n))
    expect('Registrations', regs(id), 'replaced active')
    expect('Events', events(id), 'created')


@scenario('RA-07', 'The same on a retired device, before and after the waiting time')
def _():
    d, id = fresh('RA07')
    retire(id); n = total(); d.wipe(); enroll(d)
    expect('Before: state, same record', (state(id), asset(d), total()), ('retired retired', id, n))
    hours_pass(25); d.wipe(); enroll(d)
    expect('After: state, same record', (state(id), asset(d), total()), ('active in_use', id, n))
    expect('Registrations', regs(id), 'replaced replaced active')


@scenario('RA-08', 'Operating system reinstalled, other name', windows=False)
def _():
    d, id = fresh('RA08')
    n = total(); d.wipe(); d.name = 'RA08-NEW'; enroll(d)
    expect('Same record, no other', (asset(d), total()), (id, n))
    expect('New name', sql(f"SELECT hostname FROM assets WHERE id = '{id}'"), 'RA08-NEW')


@scenario('RA-09', 'Other network card, then other address', windows=False)
def _():
    d, id = fresh('RA09')
    n = total()
    d.network(900, d.n); collect(d)
    d.network(900, 200); collect(d)
    expect('Same record, no other', (asset(d), total()), (id, n))
    expect('Events', events(id), 'created')
    expect('Address', sql(f"SELECT host(primary_ip) FROM assets WHERE id = '{id}'"), '10.77.0.210')


@scenario('RA-10', 'Other mainboard (UUID and serial number), same agent and name', windows=False)
def _():
    d, id = fresh('RA10')
    n = total(); d.hardware = 510; collect(d)
    expect('Same record, no other', (asset(d), total()), (id, n))
    expect('A review', reviews(id) > 0, True)


@scenario('RA-11', 'Device copied with its agent, both run', windows=False)
def _():
    d, id = fresh('RA11')
    n = total()
    copy = LinuxDevice('RA11-COPY', hardware=511)     # a copied virtual machine: other UUID, serial number, adapter and name, same agent files
    shutil.rmtree(copy.data); shutil.copytree(d.data, copy.data)
    copy.agent('--collect-now')
    collect_result = d.agent('--collect-now')
    expect('Two devices', total(), n + 1)
    other = sql(f"SELECT id FROM assets WHERE lower(hostname) = 'ra11-copy'")
    expect('Each with its own serial number', [sql(f"SELECT serial_number FROM hardware_inventory WHERE asset_id = '{x}'") for x in (id, other)], [f'RA{d.hardware:04d}XYZ', 'RA0511XYZ'])
    expect('A review', reviews(id) + reviews(other) > 0, True)


@scenario('RA-12', 'Network cut during an inventory', windows=False)
def _():
    d, id = fresh('RA12')
    n, at = total(), sql(f"SELECT last_inventory_at FROM assets WHERE id = '{id}'")
    t = threading.Timer(0.4, lambda: d.cable(False)); t.start()
    r = d.agent('--collect-now', check=False); t.join()
    if r.returncode == 0:                              # the cut came too late: cut it before
        r = d.agent('--collect-now', check=False)
    expect('The agent reports the failure', r.returncode != 0, True)
    d.cable(True); details.append('  - agent: ' + d.agent('--once').stdout.strip()[-400:])
    expect('Inventory arrived', sql(f"SELECT last_inventory_at > '{at}' FROM assets WHERE id = '{id}'"), 't')
    expect('Same record, no other, no event', (asset(d), total(), events(id)), (id, n, 'created'))


@scenario('RA-13', 'Server not running for 60 hours, retired device on all the time')
def _():
    d, id = fresh('RA13')
    retire(id); collect(d)
    srv.stop()
    expect('The agent keeps its inventory', d.agent('--collect-now', check=False).returncode != 0, True)
    hours_pass(60, server_running=False)
    srv.start('api', 'worker')
    d.agent('--collect-now')
    time.sleep(3)
    expect('State', state(id), 'retired retired')
    expect('The outage is noted', sql("SELECT round(extract(epoch FROM ended_at - started_at) / 3600) FROM service_outages ORDER BY ended_at DESC LIMIT 1"), '60')
    collect(d)
    expect('Still retired afterwards', (state(id), events(id)), ('retired retired', 'created retired'))


@scenario('RA-14', 'Network of a retired device cut for longer than the waiting time', windows=False)
def _():
    d, id = fresh('RA14')
    retire(id); collect(d)
    d.cable(False); d.agent('--once', check=False); hours_pass(26); d.cable(True)
    d.agent('--once'); collect(d)
    expect('State and events', (state(id), events(id)), ('active in_use', 'created retired reactivated'))


@scenario('RA-15', 'Two agents enrol at the same time for the same hardware', windows=False)
def _():
    n = total()
    a = LinuxDevice('RA15')
    b = a.second_agent()
    def attempt(d):
        try: return enroll(d)
        except RuntimeError as e: return str(e)        # the older registration is told that a newer one took its place
    with ThreadPoolExecutor(2) as pool: list(pool.map(attempt, (a, b)))
    said = [d.agent('--collect-now', check=False) for d in (a, b)]
    id = sql("SELECT id FROM assets WHERE hostname = 'RA15'")
    expect('One device', (total(), id != '', '\n' in id), (n + 1, True, False))
    expect('One active registration, the other replaced', regs(id), 'replaced active')
    expect('One agent works, the other knows why not', sorted((r.returncode, 'newer registration' in r.stdout + r.stderr or 'revoked' in r.stdout + r.stderr) for r in said), [(0, False), (1, True)])


@scenario('RA-16', 'Agent and network scan see a returning device at the same time', windows=False)
def _():
    d, id = fresh('RA16')
    retire(id); hours_pass(26); n = total()
    def scan():
        code, r = srv.call('POST', '/discovery/scans', {'name': 'RA16', 'scanType': 'ip', 'targetsText': d.ip, 'icmp': True, 'ports': [22, 443]})
        if code >= 300: raise RuntimeError(f'scan: {code} {r}')
        for _ in range(120):
            s = sql(f"SELECT status FROM discovery_scans WHERE id = '{r['id']}'")
            if s not in ('queued', 'running'): return s
            time.sleep(1)
    with ThreadPoolExecutor(2) as pool:
        s = pool.submit(scan); time.sleep(0.5); a = pool.submit(lambda: collect(d)); a.result(); expect('Scan', s.result(), 'completed')
    expect('The scan saw it', sql(f"SELECT count(*) > 0 FROM scan_results WHERE asset_id = '{id}'"), 't')
    expect('One device, one reactivation', (total(), events(id)), (n, 'created retired reactivated'))
    retire(id); hours_pass(26); expect('Scan alone', scan(), 'completed')
    expect('A scan alone does not bring it back', (state(id), total()), ('retired retired', n))


@scenario('RA-17', 'Device deleted, its agent continues')
def _():
    d, id = fresh('RA17')
    expect('Delete', srv.call('DELETE', f'/assets/{id}')[0], 200)
    new = collect(d)
    expect('A new record', new != id and state(new) == 'active in_use', True)
    expect('Events, old and new', (events(id), events(new)), ('created deleted', 'created'))


def full(d, id):
    r = d.agent('--collect-now', check=False)
    expect('Refused with the reason', ('not reactivated' in r.stdout + r.stderr + str(sql(f"SELECT last_inventory_error FROM agent_registrations WHERE id = '{d.state()['agentId']}'"))), True)
    expect('Still retired', (state(id), events(id)), ('retired retired', 'created retired'))
    code, body = stage(id, stage='in_use', reason='Needed again')
    expect('A person is refused as well', (code, 'Not brought back' in json.dumps(body), state(id)), (400, True, 'retired retired'))


@scenario('RA-18', 'Licence full when a retired device comes back')
def _():
    d, id = fresh('RA18')
    retire(id); hours_pass(26)
    category = sql(f"SELECT category FROM assets WHERE id = '{id}'")
    sql(f"INSERT INTO assets (hostname, category, source) SELECT 'FILL-' || i, '{category}', 'manual' FROM generate_series(1, 1000) i")
    try: full(d, id)
    finally: sql("DELETE FROM assets WHERE hostname LIKE 'FILL-%'")
    collect(d)
    expect('Back after room was made', (state(id), events(id)), ('active in_use', 'created retired reactivated'))


@scenario('RA-19', 'Device disposed, its agent continues')
def _():
    d, id = fresh('RA19')
    retire(id); dispose(id); collect(d)
    hours_pass(200); collect(d); d.wipe(); enroll(d)
    expect('State', state(id), 'retired disposed')
    expect('Delete is refused', srv.call('DELETE', f'/assets/{id}')[0], 409)
    expect('Back without a reason', stage(id, stage='in_use')[0], 400)
    expect('Back by a person', stage(id, stage='in_use', reason='Recycler returned it')[0], 200)
    expect('State, events', (state(id), events(id)), ('active in_use', 'created retired reactivated'))
    expect('Audit entry with the reason', sql(f"SELECT actor_name || ' ' || (detail ->> 'from') || ' ' || (detail ->> 'reason') FROM audit_events WHERE action = 'lifecycle.reactivate' AND target = '{id}'"), 'ana@example.com disposed Recycler returned it')
    expect('Certificate still in the history', sql(f"SELECT detail ->> 'certificate' FROM asset_lifecycle_events WHERE asset_id = '{id}' AND kind = 'disposed'"), 'COD-RA')


@scenario('RA-21', 'Agent as a service with its live connection, retired while it is connected')
def _():
    d, id = fresh('RA21')
    p = d.service()
    try:
        for _ in range(60):
            if sql(f"SELECT online_until > now() FROM agent_registrations WHERE id = '{d.state()['agentId']}'") == 't': break
            time.sleep(1)
        expect('Connected', sql(f"SELECT online_until > now() FROM agent_registrations WHERE id = '{d.state()['agentId']}'"), 't')
        retire(id)
        for _ in range(4): hours_pass(8); time.sleep(12)       # 32 hours, always connected
        contact = sql(f"SELECT returned_at IS NULL FROM retired_device_contacts WHERE device_id = '{id}'")
    finally:
        p.terminate() if WINDOWS else os.killpg(p.pid, 15)
        p.wait(30)
    expect('Never counted as away', contact, 't')
    collect(d)
    expect('State', state(id), 'retired retired')


srv.stop()
if not WINDOWS:
    clean()
if not old_api: results.append(('RA-20', 'Update of an existing server with agents', 'not available', 'the earlier release is not part of this run'))
results.sort()
count = lambda s: sum(r[2] == s for r in results)
summary = f"{count('passed')} passed, {count('FAILED')} failed, {count('not available')} not available"
with open(report, 'w', encoding='utf-8') as f:
    f.write(f"# Real agent tests ({'Windows' if WINDOWS else 'Linux'})\n\n{summary}.\n\n| No. | Scenario | Result | Note |\n| --- | --- | --- | --- |\n")
    f.writelines(f'| {a} | {b} | {c} | {d} |\n' for a, b, c, d in results)
    f.write('\n## Checks\n' + '\n'.join(details) + '\n')
print(summary)
sys.exit(1 if count('FAILED') else 0)
