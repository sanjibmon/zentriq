// CI and developers: checks the four dashboards on a REAL Zentriq server with the test data of tests/dashboards/seed.sql
// (started by tests/dashboards/server.py). Every figure is compared with an independent count: the list of the module behind
// it, or plain SQL. Also: roles, device scope, requests, failures, drill-down, widths, themes, accessibility, times.
// Usage: node scripts/dashboard-check.mjs <work folder of server.py> <output folder>     Exit code 1 when a check fails.
import { chromium } from 'playwright';
import { execFileSync } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { join } from 'node:path';

const [work, out] = process.argv.slice(2);
const st = JSON.parse(await readFile(join(work, 'state.json'), 'utf8'));
await mkdir(join(out, 'shots'), { recursive: true });
const axe = await readFile(createRequire(import.meta.url).resolve('axe-core/axe.min.js'), 'utf8');
const sql = (q) => execFileSync(st.psql[0], [...st.psql.slice(1), '-X', '-d', 'zentriq', '-Atc', `SET search_path = zentriq, public; ${q}`], { encoding: 'utf8' }).trim().split('\n').pop();
const browser = await chromium.launch({ ...(process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : {}), args: ['--no-sandbox', '--no-proxy-server'] });
const PAGES = ['executive', 'operations', 'security', 'assets'];
const problems = [], lines = ['# Dashboards: checks on a real server', '', `Generated ${new Date().toISOString()}. Test data: tests/dashboards/seed.sql (invented organisation, 420 devices).`, ''];
const check = (ok, text) => { if (!ok) problems.push(text); return ok ? 'PASS' : '**FAIL**'; };
const fmt = (n) => Number(n).toLocaleString('en-US');
const pct = (a, b) => `${(Math.round((a / b) * 1000) / 10).toLocaleString('en-US')}%`;

const cookies = {};   // one sign-in for each user: the server limits sign-in attempts
async function session(who, { width = 1440, height = 900, theme = 'light' } = {}) {
  const ctx = await browser.newContext({ storageState: cookies[who], viewport: { width, height }, reducedMotion: 'reduce', locale: 'en-US', hasTouch: width < 640 });
  await ctx.addInitScript((t) => localStorage.setItem('zq.theme', t), theme);
  if (!cookies[who]) {
    const signIn = () => ctx.request.post(`${st.base}/api/v1/auth/login`, { data: st.users[who], headers: { 'X-Zentriq-Request': '1' } });
    let login = await signIn();
    // api_check.py signs in just before: wait for the limit of the server instead of working around it.
    for (let i = 0; i < 8 && login.status() === 429; i++) { await new Promise((r) => setTimeout(r, 15000)); login = await signIn(); }
    if (!login.ok()) throw new Error(`sign-in of ${who}: ${login.status()}`);
    cookies[who] = await ctx.storageState();
  }
  const page = await ctx.newPage();
  page.calls = []; page.errors = [];
  page.on('pageerror', (e) => page.errors.push(e.message));
  page.on('console', (m) => { if (/Content Security Policy/i.test(m.text())) page.errors.push(m.text()); });
  page.on('response', (r) => { const u = new URL(r.url()); if (u.pathname.startsWith('/api/')) page.calls.push({ method: r.request().method(), path: u.pathname.slice(7) + u.search, status: r.status(), req: r.request() }); });
  page.ready = async () => { await page.waitForTimeout(100); await page.locator('#zq-main [aria-busy=true]').first().waitFor({ state: 'detached' }); await page.waitForLoadState('networkidle'); };
  page.get = async (path) => { const r = await ctx.request.get(`${st.base}/api/v1${path}`); if (!r.ok()) throw new Error(`${path}: ${r.status()}`); return r.json(); };
  page.open = async (p) => { page.calls.length = 0; await page.goto(`${st.base}${p.startsWith('/') ? p : `/dashboards/${p}`}`); await page.locator('#zq-main :is(h1, h2)').first().waitFor(); await page.waitForLoadState('networkidle'); };
  return page;
}
/** What the page shows: key figures, rows of cards, and bars, by their names. */
const read = (page) => page.evaluate(() => {
  const r = {}; const t = (e) => e?.textContent?.trim() ?? '';
  document.querySelectorAll('.zqd-kpi').forEach((k) => { r[t(k.querySelector('h3'))] = t(k.querySelector('.zqd-v, .zqd-none')); });
  document.querySelectorAll('.zqd-card').forEach((c) => {
    const h = t(c.querySelector('h3'));
    c.querySelectorAll('.zqd-facts > div').forEach((d) => { const dt = d.querySelector('dt').cloneNode(true); dt.querySelector('small')?.remove(); r[`${h} › ${t(dt)}`] = t(d.querySelector('dd')); });
    c.querySelectorAll('.hbars button, .vcol').forEach((b) => { r[`${h} › ${t(b.querySelector('.lbl'))}`] = t(b.querySelector('.n')); });
    c.querySelectorAll('.pw-legend button').forEach((b) => { r[`${h} › ${t(b.querySelectorAll('span')[1])}`] = t(b.querySelector('.v')).split(' · ')[0]; });
    c.querySelectorAll('tbody tr').forEach((row) => { const td = [...row.querySelectorAll('td')].map(t); r[`${h} › ${td[0]}`] = td.slice(1).join('|'); });
  });
  return r;
});

// ---- 1. Every figure against an independent count ----
const SRC = {};
async function expected(page, who) {
  const total = async (q) => (await page.get(`/assets?pageSize=1&${q}`)).total;
  const facet = (f, v) => total(`facet=${f}&value=${encodeURIComponent(v)}`);
  const all = async (path) => { const r = []; for (let p = 1; ; p++) { const x = await page.get(`${path}${path.includes('?') ? '&' : '?'}page=${p}&pageSize=200`); r.push(...x.items); if (r.length >= x.total) return r; } };
  const e = { executive: {}, operations: {}, security: {}, assets: {} };
  const put = (pages, name, value, source) => { for (const p of pages) e[p][name] = String(value); SRC[name] = source; };
  const assets = await total('');
  put(['executive', 'assets'], 'IT assets', fmt(assets), 'IT Asset Inventory, total');
  put(['executive'], 'Managed assets', pct(await total('agent=with'), assets), 'IT Asset Inventory, filter Agent: with');
  put(['executive'], 'Hardware inventory', pct(await total('inventory=success'), assets), 'IT Asset Inventory, filter Inventory');
  put(['operations'], 'Without hardware information', fmt(await total('inventory=missing')), 'IT Asset Inventory, filter Inventory: missing');
  put(['operations'], 'Low disk space', fmt(await facet('free', 'Critical (< 10% free)')), 'IT Asset Inventory, free disk below 10%');
  put(['executive', 'assets'], 'Software titles', fmt((await page.get('/inventory/software?pageSize=1')).total), 'Software Inventory, total');
  put(['executive'], 'Endpoints online', fmt(await facet('health', 'online')), 'IT Asset Inventory, agent health'); put(['executive'], 'Offline 7+ days', fmt(await facet('health', 'offline')), 'IT Asset Inventory, agent health');
  for (const [l, k] of [['Online', 'online'], ['Seen in 7 days', 'stale'], ['Offline 7+ days', 'offline'], ['Never connected', 'never']]) { const n = await facet('health', k); if (n) put(['executive'], `Endpoint status › ${l}`, fmt(n), 'IT Asset Inventory, agent health'); }
  const agents = (await page.get('/agents')).filter((a) => a.healthStatus !== 'revoked');
  const ag = (f) => fmt(agents.filter(f).length);
  put(['operations'], 'Registered agents', ag(() => true), 'Endpoint Agents, list'); put(['operations'], 'Online', ag((a) => a.online), 'Endpoint Agents, list');
  put(['operations'], 'Not online', ag((a) => a.healthStatus === 'offline'), 'Endpoint Agents, list'); put(['executive'], 'Unhealthy agents', ag((a) => a.healthStatus === 'unhealthy'), 'Endpoint Agents, list'); put(['operations'], 'Unhealthy', ag((a) => a.healthStatus === 'unhealthy'), 'Endpoint Agents, list');
  put(['operations'], 'Agent versions › 1.1.1.150', ag((a) => a.version === '1.1.1.150'), 'Endpoint Agents, list');
  for (const [l, c] of [['Endpoint', 'endpoint'], ['Server', 'server'], ['IoT', 'iot']]) { const n = await total(`category=${c}`); if (n) put(['executive'], `Assets by category › ${l}`, fmt(n), 'IT Asset Inventory, filter Category'); }
  put(['executive', 'operations'], 'Operating systems › Windows 11 Pro', fmt(await facet('os', 'Windows 11 Pro')), 'IT Asset Inventory, operating system');
  { const all = []; for (const d of [(await page.get('/departments'))].map((x) => x.items ?? x.departments ?? x).flat()) all.push([d.name, await total(`department=${d.id}`)]); all.sort((a, b) => b[1] - a[1]); put(['executive', 'assets'], `Assets by department › ${all[0][0]}`, fmt(all[0][1]), 'IT Asset Inventory, department (the largest)'); } put(['executive', 'assets'], 'Assets by location › Example North', fmt(await facet('location', 'Example North')), 'IT Asset Inventory, location');
  put(['operations', 'assets'], 'Device types › Laptop', fmt(await facet('type', 'laptop')), 'IT Asset Inventory, type'); put(['operations'], 'Memory › 16 GB', fmt(await facet('ram', '16 GB')), 'IT Asset Inventory, memory');
  const [yes, no, unknown] = [await facet('encryption', 'yes'), await facet('encryption', 'no'), await facet('encryption', 'unknown')];
  put(['executive'], 'Disk encryption', pct(yes, yes + no + unknown), 'IT Asset Inventory, encryption: yes ÷ (yes + no + unknown)');
  // Vulnerabilities
  const open = await all('/vulnerabilities/findings?status=active');
  const f = (x) => fmt(open.filter(x).length);
  put(['executive'], 'Critical vulnerabilities', f((x) => x.severity === 'critical'), 'Vulnerability Management, open findings'); put(['executive'], 'High vulnerabilities', f((x) => x.severity === 'high'), 'Vulnerability Management, open findings');
  put(['security'], 'Critical findings', f((x) => x.severity === 'critical'), 'Vulnerability Management, open findings'); put(['security'], 'High findings', f((x) => x.severity === 'high'), 'Vulnerability Management, open findings');
  for (const s of ['Critical', 'High', 'Medium', 'Low']) put(['executive', 'security'], `Open vulnerabilities by severity › ${s}`, f((x) => x.severity === s.toLowerCase()), 'Vulnerability Management, open findings');
  put(['security'], 'Open findings', f(() => true), 'Vulnerability Management, open findings'); put(['security'], 'Known exploited', fmt((await page.get('/vulnerabilities/findings?kev=true&pageSize=1')).total), 'Vulnerability Management, filter Known exploited'); put(['security'], 'Overdue findings', fmt((await page.get('/vulnerabilities/findings?overdue=true&pageSize=1')).total), 'Vulnerability Management, filter Overdue');
  const affected = fmt(new Set(open.map((x) => x.assetId)).size);
  put(['executive'], 'Devices with vulnerabilities', affected, 'Different devices in the open findings'); put(['security'], 'Affected devices', affected, 'Different devices in the open findings'); put(['security'], 'Remediation › In progress', f((x) => x.status === 'in_progress'), 'Vulnerability Management, status');
  // Security Pack, reconciliation, changes, lifecycle
  const vols = (await page.get('/security-pack/bitlocker/volumes')).filter((v) => v.kind === 'os');
  put(['security'], 'System drives protected', pct(vols.filter((v) => v.protection === 'on').length, vols.length), 'BitLocker & Encryption, system drives'); put(['security'], 'BitLocker › Encrypting', fmt(vols.filter((v) => v.status === 'encrypting').length), 'BitLocker & Encryption, system drives');
  put(['assets'], 'Records to review', fmt((await page.get('/reconciliation/reviews?status=open&limit=1000')).length), 'Asset Reconciliation, open reviews');
  put(['operations'], 'Found and changed › New devices', fmt((await page.get('/reconciliation/lists/new?days=30&limit=1000')).length), 'Asset Reconciliation, new devices, 30 days'); put(['assets'], 'Waiting for a decision › Stale records', fmt((await page.get('/reconciliation/lists/stale?limit=1000')).length), 'Asset Reconciliation, stale');
  put(['executive', 'assets'], 'Lifecycle stages › In use', fmt((await page.get('/lifecycle/assets?stage=in_use&pageSize=1')).total), 'Asset Lifecycle, stage');
  // Licences
  const prod = (await page.get('/sam/products')).filter((p) => p.needsLicense && p.status !== 'unused');
  const good = prod.filter((p) => ['compliant', 'over_licensed'].includes(p.status)).length, judged = good + prod.filter((p) => ['shortfall', 'unlicensed'].includes(p.status)).length;
  put(['executive', 'assets'], 'Products with enough licences', pct(good, judged), 'Software License Management, products'); put(['assets'], 'Licence position › Without a licence', fmt(prod.filter((p) => p.status === 'unlicensed').length), 'Software License Management, products');
  if (who === 'admin') {
    const q = (pages, name, query, source, as = fmt) => put(pages, name, as(sql(query)), `SQL: ${source}`);
    const HAS = "EXISTS (SELECT 1 FROM agent_registrations r WHERE r.asset_id = a.id AND r.status = 'active' AND 'patch-management' = ANY(r.capabilities))", URG = "EXISTS (SELECT 1 FROM asset_patches p JOIN patches x ON x.id = p.patch_id WHERE p.asset_id = a.id AND p.state IN ('missing','failed') AND (x.classification IN ('critical','security') OR x.severity IN ('critical','important')))";
    q(['executive', 'security'], 'Patch compliance', `SELECT round(100.0 * count(*) FILTER (WHERE NOT ${URG}) / count(*), 1) FROM assets a JOIN asset_patch_scans s ON s.asset_id = a.id AND s.ok WHERE a.status = 'active' AND ${HAS}`, 'scanned devices without a missing critical or security update', (v) => `${Number(v)}%`);
    q(['executive'], 'Devices needing urgent updates', `SELECT count(*) FROM assets a WHERE a.status = 'active' AND ${HAS} AND ${URG}`, 'devices that miss a critical or security update');
    q(['executive'], 'Security score', "SELECT round(avg(s.score)) FROM sec_scores s JOIN assets a ON a.id = s.asset_id WHERE a.status = 'active'", 'average score');
    q(['security'], 'Compliant devices', "SELECT count(*) FROM sec_scores s JOIN assets a ON a.id = s.asset_id WHERE a.status = 'active' AND s.score IS NOT NULL AND s.failed_high = 0", 'assessed, no high check failed'); q(['security'], 'Non-compliant devices', "SELECT count(*) FROM sec_scores s JOIN assets a ON a.id = s.asset_id WHERE a.status = 'active' AND s.score IS NOT NULL AND s.failed_high > 0", 'assessed, at least one high check failed');
    q(['executive'], 'Licences ending soon', "SELECT count(*) FROM sam_licenses WHERE status = 'active' AND end_date BETWEEN current_date AND current_date + 30", 'active licences that end in 30 days');
    for (const [l, c] of [['Installed', 'installed'], ['Removed', 'uninstalled'], ['Updated', 'updated']]) q(['operations'], `Software changes › ${l}`, `SELECT count(*) FROM asset_changes c JOIN assets a ON a.id = c.asset_id WHERE a.status = 'active' AND c.kind = 'software' AND c.change = '${c}' AND c.detected_at > now() - interval '30 days'`, 'software changes of active devices, 30 days');
    q(['operations'], 'Discovery runs › Runs', "SELECT count(*) FROM discovery_scans WHERE created_at > now() - interval '30 days'", 'scans of 30 days'); q(['operations'], 'Discovery runs › Failed', "SELECT count(*) FROM discovery_scans WHERE created_at > now() - interval '30 days' AND status = 'failed'", 'failed scans of 30 days');
    q(['assets'], 'SaaS applications', 'SELECT count(*) FROM webapps', 'SaaS inventory'); q(['operations'], 'Software deployments › Failed on devices in 7 days', "SELECT count(*) FROM asset_actions WHERE kind = 'deploy' AND status = 'failed' AND completed_at > now() - interval '7 days'", 'failed deployment actions, 7 days');
    q(['security'], 'Endpoint privilege › Administrators to remove', "SELECT count(*) FROM device_local_admins WHERE status = 'to_remove'", 'local administrators marked for removal'); q(['security'], 'USB activity › Blocked in 7 days', "SELECT count(*) FROM usb_events WHERE kind = 'blocked' AND at > now() - interval '7 days'", 'blocked USB events, 7 days');
  }
  return e;
}
const shown = {};
for (const who of ['admin', 'limited']) {
  const page = await session(who);
  const exp = await expected(page, who);
  lines.push(`## Figures, ${who === 'admin' ? 'administrator' : 'user limited to one location'}`, '', '| Dashboard | Figure | Shown | Counted | Counted from | Result |', '|---|---|---|---|---|---|');
  for (const p of PAGES) {
    await page.open(p);
    const got = await read(page);
    shown[`${who}/${p}`] = got;
    for (const [name, want] of Object.entries(exp[p])) {
      const zero = want === '0' && got[name] === undefined;   // charts leave out empty bars
      lines.push(`| ${p} | ${name} | ${got[name] ?? '–'} | ${want} | ${SRC[name]} | ${check(got[name] === want || zero, `${who}, ${p}, ${name}: shows ${got[name]}, counted ${want}`)} |`);
    }
    check(page.errors.length === 0, `${who}, ${p}: ${page.errors.join(' | ')}`);
  }
  lines.push('');
  await page.context().close();
}

// ---- 2. Roles: what each user sees and which APIs are asked ----
lines.push('## Roles', '', '| User | Dashboards in the menu | APIs refused (403) | Other APIs asked than allowed | Result |', '|---|---|---|---|---|');
const ALLOWED = { vulns: /^\/(vulnerabilities|executive|dashboard\/security-problems)/, inventory: /^\/(dashboard\/(overview|filters|security-problems)|executive|agents|inventory|reconciliation|experience|ai|discovery|departments|locations|lifecycle)/, nothing: /^$/ };
const blockedBefore = Number(sql("SELECT count(*) FROM audit_events WHERE action = 'license.blocked'"));
const COMMON = /^\/(auth|organization|system\/notifications|licensing|assistant|branding)/;
for (const who of ['admin', 'limited', 'inventory', 'vulns', 'nothing']) {
  const page = await session(who);
  const refused = [], extra = new Set(), writes = [];
  await page.open('/account');
  const menu = await page.evaluate(() => [...document.querySelectorAll('.zq-nav-head')].find((b) => b.textContent.includes('Overview'))?.click()); void menu;
  await page.waitForTimeout(200);
  const items = await page.evaluate(() => [...document.querySelectorAll('.zq-side a[href^="/dashboards/"]')].map((a) => a.getAttribute('href').split('/').pop()));
  for (const p of PAGES) {
    await page.open(p);
    refused.push(...page.calls.filter((c) => c.status === 403).map((c) => c.path));
    writes.push(...page.calls.filter((c) => c.method !== 'GET' && c.path !== '/reports/run').map((c) => `${c.method} ${c.path}`));
    if (ALLOWED[who]) page.calls.filter((c) => !COMMON.test(c.path) && !ALLOWED[who].test(c.path)).forEach((c) => extra.add(c.path));
    if (who === 'nothing') check(await page.evaluate(() => document.body.innerText.includes('No access')), 'user without an area: "No access" is not shown');
  }
  const want = { admin: 4, limited: 4, inventory: 4, vulns: 2, nothing: 0 }[who];
  const ok = items.length === want && refused.length === 0 && extra.size === 0 && writes.length === 0;
  lines.push(`| ${who} | ${items.join(', ') || 'none'} | ${refused.length} | ${[...extra].join(', ') || 'none'} | ${check(ok, `role ${who}: menu ${items}, refused ${refused}, extra ${[...extra]}, writes ${writes}`)} |`);
  await page.context().close();
}
const blocked = Number(sql("SELECT count(*) FROM audit_events WHERE action = 'license.blocked'")) - blockedBefore;
lines.push('', `Blocked licence attempts in the audit log caused by the dashboards: ${blocked}. ${check(blocked === 0, `${blocked} blocked licence attempts`)}`, '');
{ // The limits come from the database: the limited user never gets a device of another location.
  const a = Number(shown['admin/executive']['IT assets'].replace(/,/g, '')), l = Number(shown['limited/executive']['IT assets'].replace(/,/g, '')), want = Number(sql("SELECT count(*) FROM assets a JOIN locations l ON l.id = a.location_id WHERE a.status = 'active' AND l.name = 'Example North'"));
  lines.push(`Row-level security: the administrator sees ${a} devices, the limited user ${l}; the location has ${want}. ${check(l === want && l < a, `scope: ${l} instead of ${want}`)}`, '');
}

// ---- 3. Filters, drill-down, failures ----
lines.push('## Filters, drill-down and failures', '');
{
  const page = await session('admin');
  await page.open('assets');
  const card = page.locator('.zqd-card', { hasText: 'Installed software' });
  await card.getByLabel('Platform').selectOption('linux'); await page.ready();
  const got = await card.locator('.zqd-note').innerText(), want = (await page.get('/inventory/software?os=linux&pageSize=1')).total;
  lines.push(`- Software list, platform Linux: "${got}", Software Inventory counts ${want}. ${check(got.startsWith(`${want} `), `filter: ${got} instead of ${want}`)}`);
  await page.open('operations');
  await page.getByLabel('Changes and new devices of').selectOption('7'); await page.ready();
  const n = (await read(page))['Found and changed › New devices'], w = (await page.get('/reconciliation/lists/new?days=7&limit=1000')).length;
  lines.push(`- Period 7 days: ${n} new devices, Asset Reconciliation counts ${w}. ${check(n === fmt(w), `period: ${n} instead of ${w}`)}`);
  // Every link of every dashboard opens a page without an error.
  const links = new Set();
  for (const p of PAGES) { await page.open(p); (await page.evaluate(() => [...document.querySelectorAll('.zqd a[href]')].map((a) => a.getAttribute('href')))).filter((h) => !/^\/(assets|modules\/licenses\/products|modules\/webapps)\/[0-9a-f-]{36}/.test(h)).forEach((h) => links.add(h.replace(/(\/software\?q=|\/activity\?assetId=).*/, (m, a) => (links.has(`${a}x`) ? h : h)))); }
  const bad = []; let seen = 0; const once = new Set();
  for (const h of links) {
    const kind = h.replace(/=([^&]*)/g, (m, v) => (/^\/(software|activity|assets)/.test(h) ? '=' : m)); if (once.has(kind)) continue; once.add(kind); seen++;
    await page.open(h);
    const r = await page.evaluate(() => ({ h1: document.querySelector('#zq-main h1')?.textContent, bad: /could not be opened|does not exist|No access/.test(document.querySelector('#zq-main').innerText) }));
    if (!r.h1 || r.bad || page.errors.length || page.calls.some((c) => c.status >= 400 && !c.path.startsWith('/organization/logo'))) bad.push(`${h} ${page.errors.join('|')} ${page.calls.filter((c) => c.status >= 400 && !c.path.startsWith('/organization/logo')).map((c) => `${c.path}:${c.status}`)}`);
    page.errors.length = 0;
  }
  lines.push(`- Drill-down: ${seen - bad.length} of ${seen} different links open their page without an error. ${check(bad.length === 0, `links: ${bad.join('; ')}`)}`);
  // The list behind a figure has as many rows as the figure says.
  await page.open('executive');
  const fig = await read(page);
  for (const name of ['IT assets', 'Endpoints online', 'Offline 7+ days', 'Critical vulnerabilities', 'High vulnerabilities']) {
    await page.open('executive');
    const [answer] = await Promise.all([page.waitForResponse((r) => /\/api\/v1\/(assets\?|vulnerabilities\/findings)/.test(r.url())), page.locator('.zqd-kpi h3 a', { hasText: new RegExp(`^${name.replace(/[+]/g, '\\+')}$`) }).click()]);
    const total = (await answer.json()).total;
    lines.push(`- ${name}: the card shows ${fig[name]}, the list it opens has ${fmt(total)}. ${check(fig[name] === fmt(total), `${name}: list ${total}, card ${fig[name]}`)}`);
  }
  // A percentage opens the devices it counts; their number is in the line under it.
  for (const name of ['Managed assets', 'Hardware inventory']) {
    await page.open('executive');
    const k = page.locator('.zqd-kpi', { has: page.locator('h3 a', { hasText: new RegExp(`^${name}$`) }) });
    const line = (await k.locator('.zqd-s').innerText()).match(/^[\d,]+/)[0];
    const [answer] = await Promise.all([page.waitForResponse((r) => /\/api\/v1\/assets\?/.test(r.url())), k.locator('h3 a').click()]);
    const total = fmt((await answer.json()).total);
    lines.push(`- ${name}: ${line} devices on the card, the list it opens has ${total}. ${check(line === total, `${name}: list ${total}, card ${line}`)}`);
  }
  // One API fails: only its cards say so, nothing becomes 0.
  await page.route('**/api/v1/vulnerabilities/overview', (r) => r.fulfill({ status: 500, contentType: 'application/json', body: '{"title":"Internal error with details"}' }));
  await page.open('security');
  const broken = await read(page), text = await page.evaluate(() => document.querySelector('#zq-main').innerText);
  lines.push(`- Vulnerability API fails: its figures say "${broken['Critical findings']}", others work (patch compliance ${broken['Patch compliance']}), server details hidden. ${check(broken['Critical findings'] === 'Not available' && broken['Patch compliance'].endsWith('%') && !text.includes('with details'), `failure: ${broken['Critical findings']}`)}`);
  await page.screenshot({ path: join(out, 'shots', 'one-api-fails.png'), fullPage: true });
  await page.unroute('**/api/v1/vulnerabilities/overview');
  await page.getByRole('button', { name: 'Try again' }).first().click(); await page.ready();
  lines.push(`- Try again loads them: ${(await read(page))['Critical findings']}. ${check((await read(page))['Critical findings'] === fig['Critical vulnerabilities'], 'retry')}`, '');
  await page.context().close();
}

// ---- 3b. Phase 3.1: start page, device filter, security problems, USB coverage, "Other", SaaS owners ----
lines.push('## Phase 3.1', '');
{
  const row = (ok, text, why) => lines.push(`- ${text} ${check(ok, why ?? text)}`);
  const clean = (n) => (n === undefined ? 0 : Number(String(n).replace(/[^\d.-]/g, '')));
  for (const [who, want] of [['admin', '/dashboards/executive'], ['limited', '/dashboards/executive'], ['inventory', '/dashboards/executive'], ['vulns', '/dashboards/executive'], ['nothing', '/dashboard']]) {
    const page = await session(who); await page.open('/'); await page.waitForTimeout(300);
    const at = new URL(page.url()).pathname;
    row(at === want && !page.calls.some((c) => c.status === 403), `Start page of ${who}: ${at}.`, `start page of ${who}: ${at} instead of ${want}`);
    await page.context().close();
  }
  const page = await session('admin');
  const dep = JSON.parse(sql("SELECT json_build_object('id', d.id, 'name', d.name) FROM departments d JOIN assets a ON a.department_id = d.id AND a.status = 'active' WHERE d.name = 'Other' GROUP BY d.id, d.name"));
  const loc = JSON.parse(sql("SELECT json_build_object('id', l.id, 'name', l.name) FROM locations l JOIN assets a ON a.location_id = l.id AND a.status = 'active' GROUP BY l.id, l.name ORDER BY count(*) DESC, l.name LIMIT 1"));
  // Plain SQL for each filter, next to what the pages show.
  const CASES = [
    ['Department "Other"', { Department: dep.id }, `a.department_id = '${dep.id}'`],
    ['Location and Windows', { Location: loc.id, 'Operating system': 'windows' }, `a.location_id = '${loc.id}' AND a.os_family = 'windows'`],
    ['Category server', { Category: 'server' }, "a.category = 'server'"],
    ['No department, endpoints, Windows 11 Pro', { Department: 'none', Category: 'endpoint', 'Operating system': 'Windows 11 Pro' }, "a.department_id IS NULL AND a.category = 'endpoint' AND a.os_name = 'Windows 11 Pro'"],
  ];
  const n = (from, where = 'true') => Number(sql(`SELECT count(*) FROM ${from} WHERE a.status = 'active' AND ${where}`));
  for (const [name, choice, where] of CASES) {
    const F = 'vuln_findings f JOIN vuln_cves v ON v.cve_id = f.cve_id JOIN assets a ON a.id = f.asset_id', A = 'assets a', open = `f.status IN ('open','in_progress') AND ${where}`;
    const want = {
      executive: { 'IT assets': n(A, where), 'Critical vulnerabilities': n(F, `${open} AND v.severity = 'critical'`), 'Devices with vulnerabilities': Number(sql(`SELECT count(DISTINCT a.id) FROM ${F} WHERE a.status = 'active' AND ${open}`)) },
      operations: { 'Registered agents': Number(sql(`SELECT count(*) FROM agent_registrations r JOIN assets a ON a.id = r.asset_id WHERE r.status = 'active' AND ${where}`)) },
      security: { 'Open findings': n(F, open), 'BitLocker': undefined },
      assets: { 'IT assets': n(A, where), 'Software titles': Number(sql(`SELECT count(DISTINCT s.name) FROM software_inventory s JOIN assets a ON a.id = s.asset_id WHERE a.status = 'active' AND ${where}`)) },
    };
    await page.open('executive');
    for (const [label, v] of Object.entries(choice)) { await page.getByRole('group', { name: 'Filter devices' }).getByRole('combobox', { name: label }).selectOption(v); await page.ready(); }
    const said = [], bad = [];
    for (const p of PAGES) {   // the other dashboards through their tabs: the filter stays
      if (p !== 'executive') { await page.locator(`.zqd-tabs a[href^="/dashboards/${p}"]`).click(); await page.locator('.zqd-kpi').first().waitFor(); await page.ready(); }
      const got = await read(page);
      for (const [k, v] of Object.entries(want[p])) if (v !== undefined) { said.push(`${k} ${got[k]}`); if (clean(got[k]) !== v && !(v === 0 && got[k] === 'No data')) bad.push(`${p}, ${k}: shows ${got[k]}, SQL counts ${v}`); }
      if (!page.url().includes('device')) bad.push(`${p}: the filter was lost`);
    }
    row(bad.length === 0, `Filter ${name}: ${[...new Set(said)].join(', ')}; the same as SQL on all four dashboards.`, `filter ${name}: ${bad.join('; ')}`);
  }
  // Every counted card of the filtered Executive Dashboard opens a list of the same length, which names the filter.
  await page.goto(`${st.base}/dashboards/executive?deviceDepartment=${dep.id}`); await page.locator('.zqd-kpi').first().waitFor(); await page.ready();
  const url = page.url(), fig = await read(page), marks = await page.evaluate(() => [...document.querySelectorAll('.zqd-nofilter')].map((e) => e.closest('.zqd-kpi, .zqd-card').querySelector('h3').textContent));
  row(['Products with enough licences', 'Licences ending soon', 'Licence position', 'Administrative activity'].every((m) => marks.includes(m)) && !marks.includes('IT assets'), `Marked "Not filtered": ${marks.join(', ')}.`, `marks: ${marks}`);
  for (const name of ['IT assets', 'Endpoints online', 'Critical vulnerabilities', 'Devices with security problems']) {
    await page.goto(url); await page.locator('.zqd-kpi').first().waitFor(); await page.ready();
    const [answer] = await Promise.all([page.waitForResponse((r) => /\/api\/v1\/(assets\?|vulnerabilities\/findings)/.test(r.url())), page.locator('.zqd-kpi h3 a', { hasText: new RegExp(`^${name}$`) }).click()]);
    const total = (await answer.json()).total, notice = await page.locator('.zqd-notice').innerText();
    row(clean(fig[name]) === total && notice.includes('Department: Other'), `${name}, filtered: card ${fig[name]}, list ${total}, and the list names the filter.`, `${name}: card ${fig[name]}, list ${total}, notice ${notice}`);
  }
  await page.goto(`${st.base}/assets?deviceDepartment=${dep.id}`); await page.locator('.zqd-notice').waitFor(); await page.ready();
  { const [a] = await Promise.all([page.waitForResponse((r) => /\/api\/v1\/assets\?/.test(r.url())), page.getByRole('button', { name: 'Show all devices' }).click()]);
    const total = (await a.json()).total; row(total === n('assets a') && !page.url().includes('device'), `"Show all devices" removes the filter from the list: ${total} devices.`); }
  await page.goto(url); await page.locator('.zqd-kpi').first().waitFor(); await page.ready(); await page.getByRole('button', { name: 'Clear filters' }).click(); await page.ready();
  { const got = clean((await read(page))['IT assets']); row(got === n('assets a') && !page.url().includes('device'), `"Clear filters" shows all ${got} devices again.`); }

  // Other: the department of that name and the sum of the small ones are two bars with two lists.
  await page.open('assets'); const all = await read(page);
  const depName = Number(sql("SELECT count(*) FROM assets a JOIN departments d ON d.id = a.department_id WHERE a.status = 'active' AND d.name = 'Other'"));
  const depBars = Object.entries(all).filter(([k]) => k.startsWith('Assets by department ›')).reduce((t, [, v]) => t + clean(v), 0);
  row(clean(all['Assets by department › Other']) === depName && depBars === n('assets a'), `Department "Other": ${all['Assets by department › Other']} devices; all bars together ${depBars}, as many as there are devices.`);
  for (const label of ['Other', 'All others']) {
    await page.open('assets');
    const [a] = await Promise.all([page.waitForResponse((r) => /\/api\/v1\/assets\?/.test(r.url())), page.locator('.zqd-card', { has: page.getByRole('heading', { name: 'Assets by department' }) }).getByRole('button', { name: new RegExp(`^${label} *\\d`) }).click()]);
    const t = (await a.json()).total; row(t === clean(all[`Assets by department › ${label}`]), `The bar "${label}" opens ${t} devices.`, `bar ${label}: ${t} instead of ${all[`Assets by department › ${label}`]}`);
  }
  // SaaS owners
  const saas = Object.entries(all).filter(([k]) => k.startsWith('SaaS applications by owner ›')), sum = saas.reduce((t, [, v]) => t + clean(v), 0);
  row(sum === Number(sql('SELECT count(*) FROM webapps')) && clean(all['SaaS applications by owner › Without an owner']) === Number(sql("SELECT count(*) FROM webapps WHERE btrim(coalesce(owner, '')) = ''")), `SaaS owners: ${saas.map(([k, v]) => `${k.split('› ')[1]} ${v}`).join(', ')}; together ${sum}, as in the SaaS inventory.`);
  for (const label of [saas[0][0].split('› ')[1], 'Without an owner']) {
    await page.open('assets');
    const [a] = await Promise.all([page.waitForResponse((r) => /\/api\/v1\/webapps\?/.test(r.url())), page.locator('.zqd-card', { has: page.getByRole('heading', { name: 'SaaS applications by owner' }) }).getByRole('button', { name: new RegExp(label) }).click()]);
    const t = (await a.json()).length; row(t === clean(all[`SaaS applications by owner › ${label}`]), `The bar "${label}" opens ${t} applications.`);
  }
  // Security problems and USB: every row opens a list of the same length.
  await page.open('security'); const sec = await read(page);
  const links = await page.evaluate(() => [...document.querySelectorAll('.zqd a[href*="securityProblem="], .zqd a[href*="usbPolicy="]')].map((a) => ({ href: a.getAttribute('href'), n: Number(((a.closest('tr')?.querySelector('td.n') ?? a.closest('.zqd-facts > div')?.querySelector('dd') ?? a.closest('.zqd-kpi')?.querySelector('.zqd-v'))?.textContent ?? a.textContent).replace(/[^\d]/g, '') || -1) })).filter((x) => x.n >= 0));
  const wrong = []; for (const l of links) { const t = (await page.get(`${l.href}&pageSize=1`)).total; if (t !== l.n) wrong.push(`${l.href}: list ${t}, card ${l.n}`); }
  row(links.length > 12 && wrong.length === 0, `${links.length} figures about security problems and USB policies have a list of the same length.`, `lists: ${links.length} links, ${wrong.join('; ')}`);
  const usb = (k) => clean(sec[`USB policy coverage › ${k}`]);
  row(usb('Enabled') + usb('Switched off') + usb('Not configured') === clean((await page.get('/security-pack/usb')).coverage.devices) && usb('Proven') + usb('Failed') + usb('Received, not proven') + usb('Waiting for the policy') + usb('Report only') === usb('Enabled'), `USB: enabled ${usb('Enabled')} = proven ${usb('Proven')} + failed ${usb('Failed')} + not proven ${usb('Received, not proven')} + waiting ${usb('Waiting for the policy')} + report only ${usb('Report only')}.`);
  // The existing Dashboard: same two bars
  await page.open('/dashboard'); await page.waitForTimeout(500);
  row(await page.evaluate(() => !!document.querySelector('.hero-card')), 'The customizable Dashboard opens at /dashboard.');
  row(page.errors.length === 0, `No error in the console (${page.errors.length}).`, page.errors.join('; '));
  lines.push(''); await page.context().close();
}

// ---- 4. Widths, themes, accessibility, screenshots ----
lines.push('## Widths and themes', '', '| Dashboard | Width | Theme | Overflow | Accessibility (axe-core, WCAG 2.2 AA) | Result |', '|---|---|---|---|---|---|');
for (const theme of ['light', 'dark']) for (const width of [1440, 1024, 820, 390]) {
  const page = await session('admin', { width, height: width === 390 ? 844 : 900, theme });
  for (const p of PAGES) {
    await page.open(p);
    const over = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    await page.evaluate(axe);
    const found = await page.evaluate(async () => (await window.axe.run(document, { runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'] } })).violations.map((v) => `${v.id}: ${v.nodes.slice(0, 2).map((n) => n.target.join(' ')).join(' | ')}`));
    await page.addStyleTag({ content: '.zq-top { position: static !important; } .zq-side { position: static !important; height: auto !important; align-self: stretch; } .ai-fab { display: none !important; }' });
    await page.screenshot({ path: join(out, 'shots', `${p}-${width}-${theme}.png`), fullPage: true });
    lines.push(`| ${p} | ${width} | ${theme} | ${over}px | ${found.length || 'none'} | ${check(over <= 0 && found.length === 0, `${p} ${width} ${theme}: ${over}px, ${found.join('; ')}`)} |`);
  }
  await page.context().close();
}

// ---- 5. Requests and times ----
lines.push('', '## Requests and times', '', 'Median of 5 openings in Chrome on the machine that also runs the server and the database.', '', '| Page | API requests | Sent twice | First figures (ms) | All figures (ms) | Last answer drawn in (ms) | Slowest API |', '|---|---|---|---|---|---|---|');
const med = (a) => [...a].sort((x, y) => x - y)[Math.floor(a.length / 2)];
for (const p of ['/dashboard', ...PAGES]) {
  const page = await session('admin');
  const first = [], allDone = [], draw = []; let calls = [], slow = {};
  // The time of every new figure on the page.
  await page.addInitScript(() => { window.__figures = []; let n = 0; new MutationObserver(() => { const now = document.querySelectorAll('.zqd-v, .zqd-facts dd, .hbars .n, .pw-legend .v, .hero-card, .kpi').length; if (now > n) { window.__figures.push(performance.now()); } n = now; }).observe(document, { subtree: true, childList: true }); });
  await page.open('/account');
  for (let i = 0; i < 5; i++) {
    page.calls.length = 0;
    await page.goto(`${st.base}${p.startsWith('/') ? p : `/dashboards/${p}`}`);
    await page.locator('.zqd-v, .hero-card').first().waitFor(); await page.ready();
    // Times of the page itself (an observer in the page), not of the test tool.
    const t = await page.evaluate(() => { const shown = window.__figures ?? []; const ends = performance.getEntriesByType('resource').filter((e) => e.name.includes('/api/') && e.responseEnd <= (shown.at(-1) ?? 0)).map((e) => e.responseEnd); return { first: shown[0], last: shown.at(-1), draw: shown.at(-1) - Math.max(...ends) }; });
    first.push(Math.round(t.first)); allDone.push(Math.round(t.last)); draw.push(Math.round(t.draw));
    calls = page.calls.filter((c) => !COMMON.test(c.path));
    for (const c of calls) { const x = c.req.timing(); (slow[c.path.split('?')[0]] ??= []).push(x.responseStart - x.requestStart); }
  }
  const twice = calls.length - new Set(calls.map((c) => c.method + c.path)).size;
  const [name, ms] = Object.entries(slow).map(([k, v]) => [k, med(v)]).sort((a, b) => b[1] - a[1])[0];
  lines.push(`| ${p === '/dashboard' ? 'Dashboard (existing, for comparison)' : p} | ${calls.length} | ${twice}${p === '/dashboard' ? '' : check(twice === 0, `${p}: ${twice} requests sent twice`) === 'PASS' ? '' : ' **FAIL**'} | ${med(first)} | ${med(allDone)} | ${med(draw)} | ${name}, ${Math.round(ms)} ms |`);
  await page.context().close();
}

await browser.close();
lines.splice(3, 0, '', problems.length ? `**${problems.length} problem(s).**\n\n${problems.map((x) => `- ${x}`).join('\n')}` : 'All checks passed.');
await writeFile(join(out, 'dashboard-checks.md'), lines.join('\n') + '\n');
console.log(problems.length ? problems.join('\n') : 'All checks passed.');
process.exit(problems.length ? 1 : 0);
