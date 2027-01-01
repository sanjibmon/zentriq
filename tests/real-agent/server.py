"""An isolated Zentriq server for the real-agent tests: the real API and Worker with HTTPS and mutual TLS, a fresh database, a
certificate authority of its own and invented data. CI and developers only. Nothing here talks to an existing installation.

Secrets are made for the run, kept in the work folder and protected as the server expects it: Windows data protection, elsewhere the development key.
"""
import atexit, base64, datetime, glob, hashlib, http.cookiejar, ipaddress, json, os, re, secrets, shlex, shutil, ssl, subprocess, sys, time, urllib.error, urllib.request
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec, rsa
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.serialization import pkcs12
from cryptography.x509.oid import ExtendedKeyUsageOID, NameOID

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(f'{HERE}/../..')


def machine_protect(data, entropy):
    """Windows data protection for this machine, as the server uses it."""
    import ctypes
    from ctypes import wintypes

    class Blob(ctypes.Structure): _fields_ = [('size', wintypes.DWORD), ('data', ctypes.POINTER(ctypes.c_char))]
    blob = lambda b: Blob(len(b), ctypes.cast(ctypes.create_string_buffer(b, len(b)), ctypes.POINTER(ctypes.c_char)))
    source, extra, out = blob(data), blob(entropy), Blob()
    if not ctypes.windll.crypt32.CryptProtectData(ctypes.byref(source), None, ctypes.byref(extra), None, None, 0x4, ctypes.byref(out)): raise ctypes.WinError()
    return ctypes.string_at(out.data, out.size)


class Server:
    def __init__(self, work, api, worker, address='127.0.0.1', port=18443, agent_port=18444):
        self.work, self.api, self.worker, self.address, self.port, self.agent_port = os.path.abspath(work), api, worker, address, port, agent_port
        self.psql = shlex.split(os.environ.get('ZQ_PSQL', 'psql -h localhost -U postgres'))
        self.app_key, self.own_key, self.dev = secrets.token_hex(16), secrets.token_hex(16), 'test-' + secrets.token_hex(8)
        self.processes = {}
        atexit.register(self.stop)
        self.opener = None
        self.admin = {'email': 'ana@example.com', 'password': 'Test-' + secrets.token_urlsafe(15) + '7a!'}

    # ---- database -------------------------------------------------------------------------------------------------------
    def sql(self, text, db='zentriq'):
        r = subprocess.run(self.psql + ['-X', '-At', '-v', 'ON_ERROR_STOP=1', '-q', '-d', db, '-f', '-'], input=f'SET search_path = zentriq, public;\n{text}', text=True, capture_output=True, cwd='/' if os.name != 'nt' else None)
        if r.returncode: raise RuntimeError('SQL failed: ' + r.stderr[-1500:] + '\n' + text[:400])
        return r.stdout.strip()

    def migrate(self, upto=9999):
        """The migrations as the owner, recorded the way SqlMigrator records them."""
        have = {int(x) for x in self.sql('SELECT version FROM schema_migrations').split()}
        for f in sorted(glob.glob(f'{REPO}/database/migrations/V*.sql')):
            body, name = open(f, encoding='utf-8-sig').read(), os.path.basename(f)
            version = int(re.match(r'V(\d+)', name).group(1))
            if version in have or version > upto: continue
            chk = hashlib.sha256(body.replace('\r\n', '\n').encode()).hexdigest()
            self.sql(f"SET ROLE zentriq_owner;\nBEGIN;\nSET LOCAL search_path = zentriq, public;\n{body}\n;INSERT INTO zentriq.schema_migrations (version, name, checksum, duration_ms, product_version) VALUES ({version}, '{name}', '{chk}', 1, 'test');\nCOMMIT;")
        self.sql("""SET ROLE zentriq_owner; SELECT apply_app_grants('zentriq_app'); SELECT apply_scope_policies('zentriq_app');
DO $$ DECLARE f text; BEGIN FOREACH f IN ARRAY ARRAY['apply_snapshot_policies', 'apply_evidence_policies'] LOOP
  IF to_regprocedure('zentriq.' || f || '(text)') IS NOT NULL THEN EXECUTE format('SELECT zentriq.%I(%L)', f, 'zentriq_app'); END IF; END LOOP; END $$;""")

    def create_database(self, upto=9999):
        self.sql('DROP DATABASE IF EXISTS zentriq WITH (FORCE);', 'postgres')
        for role in ('zentriq_owner', 'zentriq_app', 'zentriq_app_scoped'):
            self.sql(f"DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{role}') THEN CREATE ROLE {role}; END IF; END $$;", 'postgres')
        self.sql(f"""ALTER ROLE zentriq_owner LOGIN PASSWORD '{self.own_key}'; ALTER ROLE zentriq_app LOGIN PASSWORD '{self.app_key}'; GRANT zentriq_app_scoped TO zentriq_app;
ALTER ROLE zentriq_app SET search_path = zentriq, public; ALTER ROLE zentriq_owner SET search_path = zentriq, public;""", 'postgres')
        self.sql('CREATE DATABASE zentriq OWNER zentriq_owner;', 'postgres')
        self.sql('CREATE EXTENSION IF NOT EXISTS pgcrypto WITH SCHEMA public; GRANT ALL ON SCHEMA public TO zentriq_owner;')
        self.sql('SET ROLE zentriq_owner;\n' + open(f'{REPO}/database/bootstrap.sql', encoding='utf-8-sig').read())
        self.migrate(upto)
        self.token = secrets.token_hex(16)
        self.sql(f"""INSERT INTO install_state (id, product_version) VALUES (1, 'test') ON CONFLICT (id) DO NOTHING;
UPDATE install_state SET setup_token_hash = decode('{hashlib.sha256(self.token.encode()).hexdigest()}', 'hex'), setup_token_expires_at = now() + interval '1 day';""")

    # ---- certificates and configuration -------------------------------------------------------------------------------------
    def configure(self):
        shutil.rmtree(f'{self.work}/data', ignore_errors=True)
        for d in ('Config', 'Secrets/dpkeys', 'Logs'): os.makedirs(f'{self.work}/data/{d}')
        now = datetime.datetime.now(datetime.timezone.utc)
        name = lambda cn: x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, cn), x509.NameAttribute(NameOID.ORGANIZATION_NAME, 'Zentriq')])

        def authority(cn, hash_):
            k = ec.generate_private_key(ec.SECP384R1())
            c = (x509.CertificateBuilder().subject_name(name(cn)).issuer_name(name(cn)).public_key(k.public_key()).serial_number(x509.random_serial_number())
                 .not_valid_before(now - datetime.timedelta(minutes=5)).not_valid_after(now + datetime.timedelta(days=5000))
                 .add_extension(x509.BasicConstraints(True, 0), True)
                 .add_extension(x509.KeyUsage(False, False, False, False, False, True, True, False, False), True)
                 .add_extension(x509.SubjectKeyIdentifier.from_public_key(k.public_key()), False).sign(k, hash_))
            return k, c

        def pfx(path, k, c, key):
            enc = serialization.BestAvailableEncryption(key.encode())
            open(path, 'wb').write(pkcs12.serialize_key_and_certificates(b'zentriq', k, c, None, enc))

        agent_key, https_key = secrets.token_hex(12), secrets.token_hex(12)
        k, c = authority('Zentriq Agent CA (Test)', hashes.SHA384())
        pfx(f'{self.work}/data/Secrets/agent-ca.pfx', k, c, agent_key)
        ck, cc = authority('Zentriq Test CA', hashes.SHA384())
        open(f'{self.work}/ca.pem', 'wb').write(cc.public_bytes(serialization.Encoding.PEM))
        sk = rsa.generate_private_key(65537, 2048)
        sans = [x509.DNSName('localhost'), x509.IPAddress(ipaddress.ip_address('127.0.0.1'))]
        if self.address != '127.0.0.1': sans.append(x509.IPAddress(ipaddress.ip_address(self.address)))
        sc = (x509.CertificateBuilder().subject_name(name('localhost')).issuer_name(cc.subject).public_key(sk.public_key()).serial_number(x509.random_serial_number())
              .not_valid_before(now - datetime.timedelta(minutes=5)).not_valid_after(now + datetime.timedelta(days=300))
              .add_extension(x509.SubjectAlternativeName(sans), False).add_extension(x509.ExtendedKeyUsage([ExtendedKeyUsageOID.SERVER_AUTH]), False)
              .add_extension(x509.AuthorityKeyIdentifier.from_issuer_public_key(ck.public_key()), False).sign(ck, hashes.SHA256()))
        pfx(f'{self.work}/data/Secrets/https.pfx', sk, sc, https_key)
        json.dump({'Zentriq': {'Database': {'Host': 'localhost', 'Port': 5432, 'SslMode': 'Disable'},
                               'Https': {'Port': self.port, 'AgentPort': self.agent_port, 'HostName': self.address, 'AgentPublicUrl': f'https://{self.address}:{self.agent_port}', 'LoopbackHealthPort': 0}}},
                  open(f'{self.work}/data/Config/zentriq.json', 'w'))
        rnd = lambda: base64.b64encode(secrets.token_bytes(32)).decode()
        plain = json.dumps({'dbAppPassword': self.app_key, 'installSecret': rnd(), 'credentialKey': rnd(), 'httpsPfxPassword': https_key, 'agentCaPfxPassword': agent_key}).encode()
        if os.name == 'nt': sealed = machine_protect(plain, b'Zentriq.Secrets.v1')
        else:
            nonce = secrets.token_bytes(12)
            sealed = AESGCM(hashlib.sha256(self.dev.encode()).digest()).encrypt(nonce, plain, None)
            sealed = nonce + sealed[-16:] + sealed[:-16]
        open(f'{self.work}/data/Secrets/app.secrets', 'w', newline='\n').write('ZENTRIQ-SECRETS-V1\n' + base64.b64encode(sealed).decode() + '\n')

    # ---- processes ----------------------------------------------------------------------------------------------------------
    def start(self, *names):
        env = {**os.environ, 'ZENTRIQ_DEV_SECRETS_KEY': self.dev, 'ZENTRIQ_DATA_DIR': f'{self.work}/data', 'DOTNET_gcServer': '0', 'Logging__LogLevel__Default': 'Information', 'Logging__LogLevel__Microsoft': 'Warning'}
        for n in names:
            folder, dll = (self.api, 'Zentriq.Api.dll') if n == 'api' else (self.worker, 'Zentriq.Worker.dll')
            self.processes[n] = subprocess.Popen(['dotnet', dll], cwd=folder, env=env, stdout=open(f'{self.work}/{n}.log', 'a'), stderr=subprocess.STDOUT)
        if 'api' in names:
            context = ssl.create_default_context(cafile=f'{self.work}/ca.pem')
            jar = http.cookiejar.CookieJar() if self.opener is None else self.jar
            self.jar = jar
            self.opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPSHandler(context=context), urllib.request.HTTPCookieProcessor(jar))
            for _ in range(90):
                try: self.opener.open(f'https://127.0.0.1:{self.port}/health/ready', timeout=5); return
                except Exception: time.sleep(1)
            sys.exit('The API did not start: ' + open(f'{self.work}/api.log').read()[-2500:])

    def stop(self, *names):
        for n in names or tuple(self.processes):
            p = self.processes.pop(n, None)
            if p:
                p.terminate()
                try: p.wait(40)
                except subprocess.TimeoutExpired: p.kill(); p.wait()

    def call(self, method, path, body=None):
        req = urllib.request.Request(f'https://127.0.0.1:{self.port}/api/v1{path}', method=method, data=None if body is None else json.dumps(body).encode(), headers={'Content-Type': 'application/json', 'X-Zentriq-Request': '1'})
        try:
            r = self.opener.open(req, timeout=60)
            return r.status, json.loads(r.read() or b'null')
        except urllib.error.HTTPError as e:
            text = e.read()
            try: return e.code, json.loads(text)
            except ValueError: return e.code, text.decode(errors='replace')[:400]

    def initialize(self):
        a = self.admin
        code, r = self.call('POST', '/setup/initialize', {'setupToken': self.token, 'organizationName': 'Example Ltd', 'adminEmail': a['email'], 'adminDisplayName': 'Ana Example', 'adminPassword': a['password']})
        if code >= 300: sys.exit(f'Setup: {code} {r}')
        self.login()

    def login(self):
        code, r = self.call('POST', '/auth/login', self.admin)
        if code >= 300: sys.exit(f'Sign-in: {code} {r}')
