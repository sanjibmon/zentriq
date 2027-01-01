import type { ReactElement } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ID, LEGACY_ITEMS, LEGACY_ROUTES } from '../test/fixtures/legacy';
import { loadChunk } from './lazyPage';
import { ALL_NAV, groupOf } from './nav';
import { crumbsOf, documentTitle, itemOfPath, matchRoute, ROUTES } from './routes';

/** Loads the page a route opens and returns the component itself. */
async function pageOf(el: ReactElement) {
  const lazy = el.type as unknown as { _init: (p: unknown) => { name: string }; _payload: unknown };
  for (;;) { try { return lazy._init(lazy._payload); } catch (e) { await (e as Promise<unknown>); } }
}

describe('route table', () => {
  // Phase 3.1: `/` chooses the start page (StartPage.test.tsx). The Dashboard keeps its second address, /dashboard.
  it.each(LEGACY_ROUTES.filter(([p]) => p !== '/'))('%s still opens %s', async (path, page, props) => {
    const m = matchRoute(path);
    expect(m).not.toBeNull();
    const el = m!.route.render(m!.id, new URLSearchParams()) as ReactElement<{ section?: { label: string } }>;
    expect((await pageOf(el)).name).toBe(page);
    const expected = JSON.parse(JSON.stringify(props ?? {})) as { section?: { label: string } };
    if (expected.section?.label === 'AI Tools') expected.section.label = 'AI Asset Intelligence';   // the page's new display name
    expect(el.props).toEqual(expected);
  }, 30000);

  it('has the earlier addresses, the dashboards, and no address twice', () => {
    const now = ROUTES.flatMap((r) => [r.path, ...(r.aliases ?? [])]).map((p) => p.replace(':id', ID));
    expect([...now].sort()).toEqual([...LEGACY_ROUTES.map(([p]) => p), '/dashboards', '/dashboards/executive', '/dashboards/operations', '/dashboards/security', '/dashboards/assets'].sort());
    expect(new Set(now).size).toBe(now.length);
  });

  it('covers every navigation item with its own address', () => {
    for (const i of ALL_NAV) expect([i.id, matchRoute(i.path)?.item?.id]).toEqual([i.id, i.id]);
  });

  it('belongs to the same navigation item as before', () => {
    for (const [path] of LEGACY_ROUTES.filter(([p]) => p !== '/')) {
      const old = LEGACY_ITEMS.filter((i) => (i.path === '/' ? path === '/' : path === i.path || path.startsWith(i.path + '/'))).sort((a, b) => b.path.length - a.path.length)[0];
      if (old) expect([path, itemOfPath(path)?.id]).toEqual([path, old.id]);   // aliases had no item before; now they have the page's
    }
  });

  it.each(['/nope', '/assets/not-an-id', '/modules/unknown', '/assets/', '/dashboard/x', `/assets/${ID}/more`])('%s is not a page', (path) => expect(matchRoute(path)).toBeNull());

  it('accepts record ids in capitals', () => expect(matchRoute(`/assets/${ID.toUpperCase()}`)?.id).toBe(ID.toUpperCase()));
});

describe('breadcrumbs', () => {
  const text = (path: string, title?: string) => crumbsOf(path, title).map((c) => c.label).join(' > ');
  it('follow group and page', () => {
    expect(text('/dashboard')).toBe('Overview > Dashboard');
    expect(text('/software')).toBe('Asset Management > Software Inventory');
    expect(text('/vulnerabilities')).toBe('Security & Compliance > Vulnerability Management');
  });
  it('are the same for an alias and its page', () => {
    for (const r of ROUTES) for (const a of r.aliases ?? []) expect([a, crumbsOf(a)]).toEqual([a, crumbsOf(r.path)]);
  });
  it('show every page under its own group', () => {
    for (const i of ALL_NAV) expect(text(i.path)).toBe(`${groupOf(i.id)} > ${i.label}`);
  });
  it('name the record on detail pages and link back to the list', () => {
    expect(text(`/hardware/${ID}`, 'LT-0042')).toBe('Asset Management > Hardware Inventory > LT-0042');
    expect(crumbsOf(`/hardware/${ID}`)[1]).toEqual({ label: 'Hardware Inventory', to: '/hardware' });
    expect(text(`/reports/${ID}`)).toBe('Insights & Automation > Reports & Analytics > Report');
  });
  it('cover pages without a navigation item and unknown addresses', () => {
    expect(text('/account')).toBe('My account');
    expect(text('/nope')).toBe('Page not found');
    expect(text('/assets/nope')).toBe('Asset Management > IT Asset Inventory > Page not found');
    expect(documentTitle('/agents')).toBe('Endpoint Agents · Zentriq');
  });
});

describe('page files after an upgrade', () => {
  it('reloads the console once when a page file is gone, then reports the error', async () => {
    sessionStorage.clear();
    const reload = vi.fn();
    const gone = () => Promise.reject(new TypeError('Failed to fetch dynamically imported module'));
    void loadChunk(gone, reload);
    await vi.waitFor(() => expect(reload).toHaveBeenCalledTimes(1));
    await expect(loadChunk(gone, reload)).rejects.toThrow('Failed to fetch');
    expect(reload).toHaveBeenCalledTimes(1);
    await expect(loadChunk(() => Promise.resolve(7), reload)).resolves.toBe(7);
  });
});
