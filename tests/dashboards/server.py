"""Starts the real Zentriq API on a fresh test database with the data of seed.sql, for frontend/scripts/dashboard-check.mjs. CI and developers only.

usage: server.py <folder of Zentriq.Api.dll> <console dist> <work folder>
env:   ZQ_PSQL  command for a superuser psql (default: psql -h localhost -U postgres)
Keys, database accounts and users are created for this run and written to <work folder>/state.json only.
Uses the server's development mode (ZENTRIQ_HTTP_ONLY, ZENTRIQ_DEV_SECRETS_KEY), which production installations do not have.
"""
import base64, glob, hashlib, http.cookiejar, json, os, re, secrets, shlex, shutil, subprocess, sys, time, urllib.request
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

api, dist, work = (os.path.abspath(p) for p in sys.argv[1:4])
here = os.path.dirname(os.path.abspath(__file__))
psql = shlex.split(os.environ.get('ZQ_PSQL', 'psql -h localhost -U postgres'))
PORT, BASE = 5080, 'http://localhost:5080'
app_pw, own_pw, dev = secrets.token_hex(16), secrets.token_hex(16), 'test-' + secrets.token_hex(8)


def sql(text, db='zentriq', quiet=True):
    r = subprocess.run(psql + ['-X', '-v', 'ON_ERROR_STOP=1', '-q', '-d', db, '-f', '-'], input=text, text=True, capture_output=True)
    if r.returncode: sys.exit('SQL failed: ' + r.stderr[-1500:])
    return r.stdout


def start_database():
    sql('DROP DATABASE IF EXISTS zentriq WITH (FORCE);', 'postgres')
    for role in ('zentriq_owner', 'zentriq_app', 'zentriq_app_scoped'):   # other tests on this server may have created them
        sql(f"DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{role}') THEN CREATE ROLE {role}; END IF; END $$;", 'postgres')
    sql(f"""ALTER ROLE zentriq_owner LOGIN PASSWORD '{own_pw}'; ALTER ROLE zentriq_app LOGIN PASSWORD '{app_pw}'; GRANT zentriq_app_scoped TO zentriq_app;
ALTER ROLE zentriq_app SET search_path = zentriq, public; ALTER ROLE zentriq_owner SET search_path = zentriq, public;""", 'postgres')
    sql('CREATE DATABASE zentriq OWNER zentriq_owner;', 'postgres')
    sql('CREATE EXTENSION IF NOT EXISTS pgcrypto WITH SCHEMA public; GRANT ALL ON SCHEMA public TO zentriq_owner;')
    # The migrations as the owner role, recorded the way SqlMigrator records them.
    sql('SET ROLE zentriq_owner;\n' + open(f'{here}/../../database/bootstrap.sql', encoding='utf-8-sig').read())
    for f in sorted(glob.glob(f'{here}/../../database/migrations/V*.sql')):
        body, name = open(f, encoding='utf-8-sig').read(), os.path.basename(f)
        chk = hashlib.sha256(body.replace('\r\n', '\n').encode()).hexdigest()
        sql(f"SET ROLE zentriq_owner;\nBEGIN;\nSET LOCAL search_path = zentriq, public;\n{body}\n;INSERT INTO zentriq.schema_migrations (version, name, checksum, duration_ms, product_version) VALUES ({int(re.match(r'V(\d+)', name).group(1))}, '{name}', '{chk}', 1, 'test');\nCOMMIT;")
    token = secrets.token_hex(16)
    sql(f"""SET ROLE zentriq_owner; SET search_path = zentriq, public;
INSERT INTO install_state (id, product_version) VALUES (1, 'test') ON CONFLICT (id) DO NOTHING;
UPDATE install_state SET setup_token_hash = decode('{hashlib.sha256(token.encode()).hexdigest()}', 'hex'), setup_token_expires_at = now() + interval '1 day';
SELECT apply_app_grants('zentriq_app'); SELECT apply_scope_policies('zentriq_app'); SELECT apply_snapshot_policies('zentriq_app'); SELECT apply_evidence_policies('zentriq_app');""")
    return token


def start_api():
    shutil.rmtree(f'{work}/data', ignore_errors=True)
    for d in ('Config', 'Secrets/dpkeys'): os.makedirs(f'{work}/data/{d}')
    json.dump({'Zentriq': {'Database': {'Host': 'localhost', 'Port': 5432, 'SslMode': 'Disable'}, 'Https': {'AgentPort': 0}}}, open(f'{work}/data/Config/zentriq.json', 'w'))
    key = lambda: base64.b64encode(secrets.token_bytes(32)).decode()
    plain, nonce = json.dumps({'dbAppPassword': app_pw, 'installSecret': key(), 'credentialKey': key()}).encode(), secrets.token_bytes(12)
    sealed = AESGCM(hashlib.sha256(dev.encode()).digest()).encrypt(nonce, plain, None)
    open(f'{work}/data/Secrets/app.secrets', 'w').write('ZENTRIQ-SECRETS-V1\n' + base64.b64encode(nonce + sealed[-16:] + sealed[:-16]).decode() + '\n')
    shutil.rmtree(f'{api}/wwwroot', ignore_errors=True)
    shutil.copytree(dist, f'{api}/wwwroot')
    env = {**os.environ, 'ZENTRIQ_DEV_SECRETS_KEY': dev, 'ZENTRIQ_DATA_DIR': f'{work}/data', 'ZENTRIQ_HTTP_ONLY': '1', 'ZENTRIQ_HTTP_PORT': str(PORT), 'DOTNET_gcServer': '0',
           'Logging__LogLevel__Default': 'Warning'}
    p = subprocess.Popen(['dotnet', 'Zentriq.Api.dll'], cwd=api, env=env, stdout=open(f'{work}/api.log', 'w'), stderr=subprocess.STDOUT, start_new_session=True)
    for _ in range(60):
        try: urllib.request.build_opener(urllib.request.ProxyHandler({})).open(f'{BASE}/health/ready', timeout=5); return p.pid
        except Exception: time.sleep(1)
    sys.exit('The API did not start: ' + open(f'{work}/api.log').read()[-1500:])


opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
def call(method, path, body=None):
    req = urllib.request.Request(f'{BASE}/api/v1{path}', method=method, data=None if body is None else json.dumps(body).encode(), headers={'Content-Type': 'application/json', 'X-Zentriq-Request': '1'})
    try: return json.loads(opener.open(req).read() or b'null')
    except urllib.error.HTTPError as e: sys.exit(f'{method} {path}: {e.code} {e.read()[:400]}')


os.makedirs(work, exist_ok=True)
token = start_database()
pid = start_api()
users = {}
def new_user(name): users[name] = {'email': f'{name}@example.com', 'password': 'Test-' + secrets.token_urlsafe(15) + '7a!'}; return users[name]
a = new_user('admin')
call('POST', '/setup/initialize', {'setupToken': token, 'organizationName': 'Example Ltd', 'adminEmail': a['email'], 'adminDisplayName': 'Ana Example', 'adminPassword': a['password']})
sql(open(f'{here}/seed.sql', encoding='utf-8').read())
call('POST', '/auth/login', a)
north = next(x['id'] for x in call('GET', '/locations')['items'] if x['name'] == 'Example North')
views = ['dashboard.view', 'assets.view', 'activity.view', 'lifecycle.view', 'patch.view', 'scripts.view', 'vuln.view', 'security.view', 'deploy.view', 'licenses.view', 'webapps.view', 'privilege.view', 'bitlocker.view', 'devicecontrol.view', 'reports.view']
for name, perms, scope in [('limited', views, {'locations': [north]}), ('inventory', ['dashboard.view', 'assets.view'], None), ('vulns', ['dashboard.view', 'vuln.view'], None), ('nothing', ['dashboard.view', 'nonit.view'], None)]:
    role = call('POST', '/roles', {'name': f'Test {name}', 'permissions': perms, 'scope': scope})
    call('POST', '/users', {**new_user(name), 'displayName': f'Test {name}', 'roles': [role['id']]})
json.dump({'pid': pid, 'base': BASE, 'users': users, 'psql': psql}, open(f'{work}/state.json', 'w'))
print('Ready:', BASE, 'users:', ', '.join(users))
