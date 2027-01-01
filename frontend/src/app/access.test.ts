import { describe, expect, it } from 'vitest';
import permissionsCs from '../../../backend/Zentriq.Domain/Permissions.cs?raw';
import { LEGACY_ITEMS, legacyClosed, legacyLanding, legacyMenu } from '../test/fixtures/legacy';
import { LICENCES, PATCH_ONLY, PERMISSIONS, SECTION_MODULES, SECTION_TITLES, STANDARD } from '../test/fixtures/licences';
import { closedSection, navState } from './access';
import { ALL_NAV, LANDING_ORDER, NAV, navItem } from './nav';

const endpoints = import.meta.glob('../../../backend/Zentriq.Api/Endpoints/*.cs', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
const server = Object.values(endpoints).join('\n');
const all = () => true;
const only = (...p: string[]) => (x: string) => p.includes(x);
const moduleConst = (name: string) => new RegExp(`public const string ${name} = "([a-z]+)"`).exec(permissionsCs)![1]!;

/** The four dashboards of phase 3; every other page existed before the navigation was reordered. */
const DASH = ['dash-executive', 'dash-operations', 'dash-security', 'dash-assets'];

describe('the nine navigation groups', () => {
  it('has the approved groups and pages in the approved order', () => {
    expect(NAV.map(([g, items]) => [g, items.map((i) => i.id)])).toEqual([
      ['Overview', ['dashboard', 'executive', ...DASH]],
      ['Discovery & Intelligence', ['discovery', 'network']],
      ['Asset Management', ['assets', 'reconciliation', 'nonit', 'hardware', 'accessories', 'software', 'aitools', 'lifecycle', 'licenses', 'webapps']],
      ['Infrastructure Management', ['cloud']],
      ['Endpoint Management', ['experience', 'agents', 'patch', 'scripts', 'deploy']],
      ['Security & Compliance', ['vuln', 'config', 'privilege', 'bitlocker', 'usb']],
      ['Remote Support', ['remote']],
      ['Insights & Automation', ['activity', 'reports', 'integrations']],
      ['Administration', ['licensing', 'audit', 'users', 'backup', 'settings']],
    ]);
  });

  it('keeps the 34 earlier pages, next to the four dashboards, with their address, permission, licence section and admin flag', () => {
    const pick = (i: { id: string; path: string; permission?: string; admin?: boolean; section: string }) => ({ id: i.id, path: i.path, permission: i.permission, admin: i.admin, section: i.section });
    const byId = (a: { id: string }, b: { id: string }) => a.id.localeCompare(b.id);
    expect(ALL_NAV).toHaveLength(38);
    expect(ALL_NAV.filter((i) => !DASH.includes(i.id)).map(pick).sort(byId)).toEqual(LEGACY_ITEMS.map(pick).map((i) => (i.id === 'dashboard' ? { ...i, path: '/dashboard' } : i)).sort(byId));   // phase 3.1: `/` is the start page
  });
});

describe('licence access, before and after', () => {
  const cases = Object.entries({ ...LICENCES, 'Own module list (patch only)': PATCH_ONLY });

  it.each(cases)('%s: the same pages open and the same pages stay closed', (_name, lic) => {
    for (const old of LEGACY_ITEMS) expect([old.id, !!closedSection(lic, navItem(old.id)!)]).toEqual([old.id, legacyClosed(lic, old)]);
  });

  it.each(Object.entries(LICENCES))('%s: the menu shows, locks and hides the same pages', (_name, lic) => {
    for (const old of LEGACY_ITEMS) expect([old.id, navState(lic, navItem(old.id)!, all).state]).toEqual([old.id, legacyMenu(lic, old, all)]);
  });

  it.each([
    ['Standard', ['cloud', 'config', 'deploy', 'licenses', 'lifecycle', 'patch', 'remote', 'scripts', 'vuln', 'webapps']],
    ['Advanced', ['remote']],
    ['Free', ['bitlocker', 'config', 'deploy', 'licenses', 'patch', 'privilege', 'remote', 'scripts', 'usb', 'vuln', 'webapps']],
    ['Trial', []], ['All modules (*)', []], ['Expired', []],
  ])('%s: locked pages stay visible with the offer that includes them', (name, locked) => {
    const states = ALL_NAV.map((i) => ({ id: i.id, ...navState(LICENCES[name]!, i, all) }));
    expect(states.filter((s) => s.state === 'locked').map((s) => s.id).sort()).toEqual(locked);
    expect(states.filter((s) => s.state === 'hidden')).toEqual([]);
    for (const s of states.filter((x) => x.state === 'locked')) expect(s).toMatchObject({ offer: expect.any(String), why: expect.stringContaining('Not included in your license') });
  });

  it('names the right offer: add-on, Advanced, or Standard for the Free edition', () => {
    expect(navState(LICENCES['Standard']!, navItem('remote')!, all).offer).toBe('Add-on');
    expect(navState(LICENCES['Standard']!, navItem('patch')!, all).offer).toBe('Advanced');
    expect(navState(LICENCES['Free']!, navItem('usb')!, all).offer).toBe('Standard');
  });

  it('locks pages of one group independently of each other', () => {
    const state = (id: string) => navState(LICENCES['Standard']!, navItem(id)!, all).state;
    expect([state('assets'), state('lifecycle'), state('licenses')]).toEqual(['open', 'locked', 'locked']);
    expect([state('usb'), state('vuln')]).toEqual(['open', 'locked']);
  });

  it('marks modules that a licence with its own module list leaves out, without closing the page', () => {
    expect(navState(PATCH_ONLY, navItem('patch')!, all).state).toBe('open');
    expect(navState(PATCH_ONLY, navItem('vuln')!, all)).toMatchObject({ state: 'locked', offer: 'Upgrade' });
    expect(closedSection(PATCH_ONLY, navItem('vuln')!)).toBeNull();
  });
});

describe('permissions, before and after', () => {
  it('needs the same permission for every page', () => {
    for (const p of PERMISSIONS) for (const old of LEGACY_ITEMS)
      expect([p, old.id, navState(LICENCES['Trial']!, navItem(old.id)!, only(p)).state]).toEqual([p, old.id, legacyMenu(LICENCES['Trial']!, old, only(p))]);
  });

  it('shows a dashboard to roles that may see the dashboard and at least one of its areas', () => {
    const open = (...p: string[]) => DASH.filter((id) => navState(LICENCES['Trial']!, navItem(id)!, only(...p)).state === 'open');
    expect(open('dashboard.view')).toEqual([]);
    expect(open('assets.view', 'vuln.view')).toEqual([]);
    expect(open('dashboard.view', 'vuln.view')).toEqual(['dash-executive', 'dash-security']);
    expect(open('dashboard.view', 'assets.view')).toContain('dash-assets');
    for (const id of DASH) for (const p of navItem(id)!.anyPermission!) expect(PERMISSIONS).toContain(p);
  });

  it('starts users without the dashboard on the same page as before', () => {
    const landing = (can: (p: string) => boolean) => LANDING_ORDER.map((id) => navItem(id)!).find((i) => !i.permission || can(i.permission))?.path;
    expect(new Set(LANDING_ORDER).size).toBe(33);
    const rest = PERMISSIONS.filter((p) => p !== 'dashboard.view');
    for (const a of rest) for (const b of rest) expect([a, b, landing(only(a, b))]).toEqual([a, b, legacyLanding(only(a, b))]);
  });
});

describe('the mapping matches the server source', () => {
  it('uses the sections, titles and modules of ProductSections', () => {
    const sections = Object.fromEntries([...permissionsCs.matchAll(/\[(\w+)\] = \[((?:Modules\.\w+(?:, )?)+)\]/g)].map((m) => [moduleConstSection(m[1]!), m[2]!.split(', ').map((x) => moduleConst(x.replace('Modules.', '')))]));
    expect(sections).toEqual(SECTION_MODULES);
    for (const t of Object.values(SECTION_TITLES)) expect(permissionsCs).toContain(`"${t}"`);
    expect(permissionsCs).toContain('Standard = [Overview, Discover, SecurityPack, Insight]');
    expect(STANDARD).toEqual(['overview', 'discover', 'securitypack', 'insight']);
  });

  // API group (or single address) that feeds each page, as called by the page.
  const API: Record<string, string> = {
    executive: '/executive', discovery: '/discovery', network: '/network', assets: '/assets', reconciliation: '/reconciliation', nonit: '/nonit', accessories: '/accessories', aitools: '/ai',
    lifecycle: '/lifecycle', licenses: '/sam', webapps: '/webapps', cloud: '/cloud', experience: '/experience', patch: '/patches', scripts: '/scripts', deploy: '/deployment', vuln: '/vulnerabilities',
    config: '/security', privilege: '/security-pack', bitlocker: '/security-pack', usb: '/security-pack', remote: '/remote', reports: '/reports', integrations: '/integrations',
  };
  it.each(Object.entries(API))('%s: names the module that RequireModule checks on %s', (id, path) => {
    const line = new RegExp(`MapGroup\\("${path}"\\)[^\\n]*RequireModule\\(Modules\\.(\\w+)\\)`).exec(server);
    expect(line).not.toBeNull();
    expect(navItem(id)!.module).toBe(moduleConst(line![1]!));
    expect(SECTION_MODULES[navItem(id)!.section]).toContain(navItem(id)!.module);
  });

  it('names no module where the server checks only the permission', () => {
    for (const path of ['/agents', '/inventory', '/organization']) expect(new RegExp(`MapGroup\\("${path}"\\)[^\\n]*RequireModule`).test(server)).toBe(false);
    expect(ALL_NAV.filter((i) => !i.module).map((i) => i.id).sort()).toEqual(['agents', 'audit', 'backup', 'hardware', 'licensing', 'settings', 'software', 'users']);
  });
});

function moduleConstSection(name: string) { return new RegExp(`public const string ${name} = "([a-z]+)"`).exec(permissionsCs.slice(permissionsCs.indexOf('class ProductSections')))![1]!; }
