// CI and developers: checks the built console (dist/) in a real browser, with the API answered here (example data) and the
// Content Security Policy of the product (read from backend/Zentriq.Api/Infrastructure/Security.cs). Opens every address
// of the route table, checks the shell at four widths in both themes (axe-core, overflow, screenshots), the theme before
// the first paint, and the download size of the start page.
// Usage: node scripts/shell-check.mjs <dist> <output dir>     Exit code 1 when a check fails.
import { chromium } from 'playwright';
import { createServer } from 'node:http';
import { mkdir, readFile, writeFile, readdir, stat } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';

const [dist, out] = process.argv.slice(2);
if (!dist || !out) { console.error('usage: node scripts/shell-check.mjs <dist> <out>'); process.exit(2); }
const here = dirname(fileURLToPath(import.meta.url));
await mkdir(join(out, 'shots'), { recursive: true });
const axe = await readFile(createRequire(import.meta.url).resolve('axe-core/axe.min.js'), 'utf8');
const security = await readFile(join(here, '../../backend/Zentriq.Api/Infrastructure/Security.cs'), 'utf8');
const csp = [...security.slice(security.indexOf('h["Content-Security-Policy"]')).split(';\n')[0].matchAll(/"((?:[^"\\]|\\.)*)"/g)].map((m) => m[1]).slice(1).join('');
if (!csp.includes("script-src 'self'")) throw new Error('Could not read the Content Security Policy from Security.cs');

const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.woff': 'font/woff', '.ico': 'image/x-icon', '.txt': 'text/plain' };
const server = createServer(async (req, res) => {
  const path = new URL(req.url, 'http://x').pathname;
  let file = join(dist, path), body;
  try { body = await readFile(file); } catch { if (extname(path)) { res.writeHead(404); res.end(); return; } file = join(dist, 'index.html'); body = await readFile(file); }
  res.writeHead(200, { 'content-type': types[extname(file)] ?? 'application/octet-stream', 'content-security-policy': csp, 'x-content-type-options': 'nosniff' });
  res.end(body);
}).listen(4177);

// ---- Example answers of the API ----
const MODULES = { overview: ['dashboards'], discover: ['inventory', 'discovery'], remote: ['remote'], infrastructure: ['cloud', 'lifecycle'], secure: ['patch', 'vulnerability', 'configuration', 'deployment', 'licenses', 'webapps'], securitypack: ['securitypack'], insight: ['reports', 'integrations'] };
const TITLES = { overview: 'Overview', discover: 'Discovery & Inventory', remote: 'Remote Support', infrastructure: 'Infrastructure', secure: 'Secure & Remediate', securitypack: 'Security Pack', insight: 'Insight & Admin' };
const STANDARD = ['overview', 'discover', 'securitypack', 'insight'];
const licence = (mode, sections) => ({ mode, summary: '', expiresAt: null, daysRemaining: 21, featuresEnabled: true, edition: null, modules: sections.length === 7 ? ['*'] : sections.flatMap((s) => MODULES[s]),
  sections: Object.keys(MODULES).map((id) => ({ id, title: TITLES[id], installed: true, enabled: sections.includes(id), standard: STANDARD.includes(id), offer: id === 'remote' ? 'addon' : STANDARD.includes(id) ? 'standard' : 'advanced' })) });
const permissions = ['dashboard.view', 'assets.view', 'nonit.view', 'accessories.view', 'activity.view', 'remote.start', 'cloud.view', 'lifecycle.view', 'patch.view', 'scripts.view', 'vuln.view', 'security.view', 'deploy.view', 'licenses.view', 'webapps.view',
  'privilege.view', 'bitlocker.view', 'devicecontrol.view', 'reports.view', 'integrations.manage', 'licensing.manage', 'audit.view', 'users.manage', 'backup.run', 'settings.manage'];
const user = (license) => ({ id: 'u1', email: 'ana@example.com', displayName: 'Ana Example', mfaEnabled: false, idleSignoutMinutes: 0, roles: [{ id: 'admin', name: 'Administrator' }], permissions, license });
const FULL = user(licence('Trial', Object.keys(MODULES))), STD = user(licence('Licensed', STANDARD));
const now = Date.now(), ago = (m) => new Date(now - m * 60000).toISOString();
const device = (i) => ({ id: `00000000-0000-0000-0000-0000000000${10 + i}`, hostname: `EXAMPLE-LT-${String(i + 1).padStart(2, '0')}`, fqdn: null, ip: `192.0.2.${20 + i}`, serialNumber: `EX${1000 + i}`, category: 'laptop', workload: 'client', osFamily: 'windows', osName: 'Windows 11 Pro', status: 'active', manufacturer: 'Example', model: 'Notebook 14', department: ['Finance', 'Sales', 'IT'][i % 3], location: 'Head office', lastSeenAt: ago(i * 7), firstSeenAt: ago(90000), createdAt: ago(90000) });
const devices = Array.from({ length: 9 }, (_, i) => device(i));
const answers = {
  '/system/notifications': [
    { id: 3, kind: 'crit', title: 'Example: backup failed', body: 'The destination could not be reached.', link: '/backup', createdAt: ago(42), read: false },
    { id: 2, kind: 'warn', title: 'Example: 3 licences end this month', body: 'Open Software License Management to renew them.', link: '/modules/licenses', createdAt: ago(600), read: false },
    { id: 1, kind: 'ok', title: 'Example: agents updated', body: '', link: '/agents', createdAt: ago(3000), read: true }],
  '/organization': { profile: { name: 'Example Ltd' }, licensee: null, logoUpdatedAt: null },
  '/assets': { items: devices, total: 9, page: 1, pageSize: 50 }, '/assets/duplicates': { auto: true, devices: 0, groups: [] },
  '/inventory/software': { items: [{ name: 'Example Notebook Tools', publisher: 'Example', installs: 9, versions: 2, latestVersions: ['2.1'], category: 'utility' }], total: 1, page: 1, pageSize: 5 },
  '/webapps': [], '/reports': [{ id: 'r1', name: 'Example notebooks by department' }], '/cloud/resources': { items: [], total: 0 },
};

const browser = await chromium.launch(process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH, args: ['--no-sandbox'] } : {});
const problems = [];
const lines = ['# Console shell: browser checks', '', `Generated ${new Date().toISOString()} from \`${dist}\` with the product's Content Security Policy.`, ''];
const fail = (t) => { problems.push(t); return `**FAIL** ${t}`; };
async function open({ width = 1440, height = 900, me = FULL, colorScheme = 'light', stored } = {}) {
  const ctx = await browser.newContext({ viewport: { width, height }, colorScheme, reducedMotion: 'reduce', hasTouch: width < 640 });
  if (stored) await ctx.addInitScript((t) => localStorage.setItem('zq.theme', t), stored);
  await ctx.route('**/api/**', (r) => {
    const path = new URL(r.request().url()).pathname.replace('/api/v1', '');
    const body = path === '/auth/me' ? me : answers[path];
    return r.fulfill({ status: body === undefined ? 404 : 200, contentType: 'application/json', body: JSON.stringify(body ?? { title: 'No example data' }) });
  });
  const page = await ctx.newPage();
  page.errors = [];
  page.on('pageerror', (e) => page.errors.push(e.message));
  page.on('console', (m) => { if (/Content Security Policy/i.test(m.text())) page.errors.push(m.text()); });
  return page;
}
const go = async (page, path) => { await page.goto(`http://localhost:4177${path}`); await page.locator('#zq-main').waitFor(); await page.locator('h1').first().waitFor({ timeout: 10000 }).catch(() => undefined); };
async function a11y(page) {
  await page.evaluate(axe);
  return page.evaluate(async () => (await window.axe.run(document, { runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'] } })).violations.map((v) => `${v.id}: ${v.nodes.slice(0, 3).map((n) => `${n.target.join(' ')}${n.any[0]?.message ? ` (${n.any[0].message})` : ''}`).join('; ')}`));
}

// ---- 1. Every address ----
const routes = await readFile(join(here, '../src/app/routes.tsx'), 'utf8');
const table = routes.slice(routes.indexOf('export const ROUTES'), routes.indexOf('const GUID'));
const paths = [...new Set([...table.matchAll(/\{ path: '([^']+)'(?:, aliases: \[([^\]]*)\])?/g)].flatMap((m) => [m[1], ...(m[2] ?? '').split(',').map((a) => a.trim().replace(/'/g, '')).filter(Boolean)]).map((p) => p.replace(':id', '0f8fad5b-d9cb-469f-a165-70867728950e')))];
{
  const page = await open();
  let ok = 0;
  const bad = [];
  for (const p of paths) {
    page.errors.length = 0;
    await go(page, p);
    const r = await page.evaluate(() => ({ h1: document.querySelector('h1')?.textContent ?? '', crumbs: [...document.querySelectorAll('nav[aria-label=Breadcrumb] li')].map((x) => x.textContent).join(' › '), failed: document.body.innerText.includes('This page could not be opened'), missing: document.body.innerText.includes('This page does not exist'), refused: !!document.querySelector('#zq-main .callout') }));
    // Print pages have no title row, and a record without example data shows the API's message instead of its name.
    const print = /^\/lifecycle\/(labels|handover)/.test(p) || (/[0-9a-f]{8}-/.test(p) && r.refused);
    if (r.failed || r.missing || page.errors.length || !r.crumbs || r.crumbs.includes('not found') || (!r.h1 && !print)) bad.push(`${p}: ${r.failed ? 'page failed' : r.missing ? 'not found' : !r.h1 ? 'no heading' : ''} ${page.errors.join(' | ')}`.trim());
    else ok++;
  }
  lines.push('## Every address', '', `${ok} of ${paths.length} addresses (aliases included) open their page directly, with breadcrumbs, no script error and no CSP violation.`, '');
  for (const b of bad) lines.push(`- ${fail(b)}`);
  await page.context().close();
}

// ---- 2. The shell at four widths, both themes ----
lines.push('', '## Widths and themes', '', '| Width | Theme | Overflow | Accessibility (axe-core, WCAG 2.2 AA) | Result |', '|---|---|---|---|---|');
for (const theme of ['light', 'dark']) for (const width of [1440, 1024, 820, 390]) {
  const page = await open({ width, height: width === 390 ? 844 : 900, me: STD, stored: theme });
  await go(page, '/assets');
  await page.waitForTimeout(300);
  const over = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  const found = await a11y(page);
  await page.screenshot({ path: join(out, 'shots', `assets-${width}-${theme}.png`) });
  const wrong = [over > 0 ? `${width}px ${theme}: page is ${over}px too wide` : '', ...found.map((f) => `${width}px ${theme}: ${f}`)].filter(Boolean);
  lines.push(`| ${width} | ${theme} | ${over}px | ${found.length ? `${found.length} rule(s)` : 'none'} | ${wrong.length ? wrong.map(fail).join('<br>') : 'PASS'} |`);
  await page.context().close();
}

// ---- 3. Menus, search, drawer, locked pages ----
lines.push('', '## Menus, search, drawer and locked pages', '');
const scene = async (name, opt, path, act) => {
  const page = await open(opt);
  await go(page, path);
  await act(page);
  await page.waitForTimeout(250);
  const found = await a11y(page);
  const over = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  await page.screenshot({ path: join(out, 'shots', `${name}.png`) });
  const wrong = [...found, ...page.errors, ...(over > 0 ? [`${over}px too wide`] : [])];
  lines.push(`- ${name}: ${wrong.length ? wrong.map((w) => fail(`${name}: ${w}`)).join('; ') : 'PASS'}`);
  await page.context().close();
};
const btn = (p, name) => p.getByRole('button', { name }).first();
const type = async (p) => { await p.keyboard.press('Control+k'); await p.keyboard.type('note'); await p.waitForTimeout(700); };
for (const theme of ['light', 'dark']) {
  const o = { me: STD, stored: theme };
  await scene(`sidebar-collapsed-${theme}`, o, '/assets', (p) => btn(p, 'Collapse navigation').click());
  await scene(`search-${theme}`, o, '/assets', type);
  await scene(`notifications-${theme}`, o, '/assets', (p) => btn(p, /^Notifications/).click());
  await scene(`profile-${theme}`, o, '/assets', (p) => btn(p, /^Account/).click());
  await scene(`theme-menu-${theme}`, o, '/assets', (p) => btn(p, /^Theme/).click());
  await scene(`locked-page-${theme}`, o, '/modules/patch', async () => undefined);
  await scene(`mobile-drawer-${theme}`, { ...o, width: 390, height: 844 }, '/assets', (p) => btn(p, 'Open navigation').click());
  await scene(`mobile-search-${theme}`, { ...o, width: 390, height: 844 }, '/assets', async (p) => { await btn(p, 'Search').click(); await p.keyboard.type('note'); await p.waitForTimeout(700); });
}

// ---- 4. Theme before the first paint, and after a reload ----
lines.push('', '## Theme', '');
for (const [stored, os, want] of [[undefined, 'light', 'light'], [undefined, 'dark', 'dark'], ['light', 'dark', 'light'], ['dark', 'light', 'dark']]) {
  const page = await open({ colorScheme: os, stored });
  // The theme at the moment the body starts to exist, before the console's own script runs.
  await page.addInitScript(() => { new MutationObserver((_, o) => { if (document.body) { window.__first = document.documentElement.dataset.theme; o.disconnect(); } }).observe(document, { childList: true, subtree: true }); });
  await go(page, '/licensing');
  await page.reload(); await page.locator('#zq-main').waitFor();
  const r = await page.evaluate(() => [window.__first, document.documentElement.dataset.theme]);
  const t = `choice ${stored ?? 'system'}, system ${os}: first paint ${r[0]}, running ${r[1]}`;
  lines.push(`- ${r[0] === want && r[1] === want ? `PASS ${t}` : fail(t)}`);
  await page.context().close();
}

// ---- 5. Download size ----
const files = await Promise.all((await readdir(join(dist, 'assets'))).filter((f) => /\.(js|css)$/.test(f)).map(async (f) => ({ f, size: (await stat(join(dist, 'assets', f))).size, gz: gzipSync(await readFile(join(dist, 'assets', f))).length })));
const index = await readFile(join(dist, 'index.html'), 'utf8');
const first = files.filter((x) => index.includes(x.f));
const kb = (n) => `${(n / 1000).toFixed(1)} kB`;
const js = files.filter((x) => x.f.endsWith('.js') && !first.includes(x)).sort((a, b) => b.size - a.size);
lines.push('', '## Size', '', '| File | Size | Gzip |', '|---|---|---|', ...first.map((x) => `| ${x.f} (loaded first) | ${kb(x.size)} | ${kb(x.gz)} |`), ...js.slice(0, 10).map((x) => `| ${x.f} | ${kb(x.size)} | ${kb(x.gz)} |`), '',
  `${js.length} more script files, ${kb(js.reduce((a, x) => a + x.size, 0))} together, loaded when their page is opened.`);
// The start script was 1,673 kB before pages were split; a page imported directly again would show up here.
const start = first.find((x) => x.f.endsWith('.js'));
if (start.size > 400_000) lines.push('', fail(`the first script is ${kb(start.size)} (limit 400 kB): a page is part of it again`));

await browser.close(); server.close();
lines.splice(3, 0, '', problems.length ? `**${problems.length} problem(s).**` : 'All checks passed.');
await writeFile(join(out, 'shell-checks.md'), lines.join('\n') + '\n');
console.log(lines.join('\n'));
process.exit(problems.length ? 1 : 0);
