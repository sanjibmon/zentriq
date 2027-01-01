import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Me } from '../api/types';
import themeInit from '../../public/theme-init.js?raw';
import { a11yViolations } from '../test/a11y';
import { LICENCES, user } from '../test/fixtures/licences';
import { App } from './App';
import { initTheme, setTheme, THEME_KEY } from './theme';

let me: Me | null;
let answers: Record<string, unknown>;
let calls: string[];
let width = 1440;
let osDark = false;
const media = new Set<() => void>();
const resize = (w: number) => act(() => { width = w; media.forEach((f) => f()); });

beforeEach(() => {
  me = user(LICENCES['Trial']!); answers = { '/system/notifications': [] }; calls = []; width = 1440; osDark = false; media.clear();
  localStorage.clear(); sessionStorage.clear();
  window.scrollTo = vi.fn();
  window.matchMedia = ((q: string) => ({
    get matches() { const m = /max-width: (\d+)px/.exec(q); return m ? width <= Number(m[1]) : q.includes('dark') && osDark; },
    addEventListener: (_: string, f: () => void) => media.add(f), removeEventListener: (_: string, f: () => void) => media.delete(f),
  })) as never;
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    const u = new URL(url, 'http://localhost'); const path = u.pathname.replace('/api/v1', '');
    calls.push(`${init?.method ?? 'GET'} ${path}${u.search}`);
    const json = (status: number, body: unknown) => new Response(status === 204 ? null : JSON.stringify(body), { status });
    if (path === '/auth/me') return me ? json(200, me) : json(401, { title: 'Sign in' });
    if (path === '/auth/logout') { me = null; return json(204, null); }
    if (path in answers) { const a = answers[path]; return a instanceof Error ? json(500, { title: a.message }) : json(200, a); }
    return json(404, { title: 'Not set up in this test' });   // pages show their own error box; the heading is enough here
  }));
});
afterEach(() => vi.unstubAllGlobals());

async function open(path: string) {
  window.history.replaceState(null, '', path);
  const view = render(<App />);
  await screen.findByRole('navigation', { name: 'Breadcrumb' }, { timeout: 8000 });
  return view;
}
const heading = (name: string | RegExp) => screen.findByRole('heading', { level: 1, name }, { timeout: 8000 });
const crumbs = () => within(screen.getByRole('navigation', { name: 'Breadcrumb' })).getAllByRole('listitem').map((x) => x.textContent);
const primary = () => within(screen.getByRole('navigation', { name: 'Primary' }));

describe('routing', () => {
  it('opens a page by its address, marks it in the menu and names it in the tab', async () => {
    await open('/reconciliation');
    await heading('Asset Reconciliation');
    expect(crumbs()).toEqual(['Asset Management', 'Asset Reconciliation']);
    expect(primary().getByRole('link', { name: 'Asset Reconciliation' })).toHaveAttribute('aria-current', 'page');
    expect(primary().getByRole('button', { name: 'Asset Management' })).toHaveAttribute('aria-expanded', 'true');
    expect(document.title).toBe('Asset Reconciliation · Zentriq');
  });

  it('opens aliases as the same page, with the same breadcrumbs and menu entry', async () => {
    await open('/webapps');
    await heading('SaaS & Application Inventory');
    expect(crumbs()).toEqual(['Asset Management', 'SaaS & Application Inventory']);
    expect(primary().getByRole('link', { name: 'SaaS & Application Inventory' })).toHaveClass('active');
  });

  it('follows links, and the browser back and forward buttons', async () => {
    await open('/reconciliation');
    await heading('Asset Reconciliation');
    await userEvent.click(primary().getByRole('button', { name: 'Administration' }));
    await userEvent.click(primary().getByRole('link', { name: 'Audit Logs' }));
    await heading('Audit Logs');
    expect(window.location.pathname).toBe('/audit');
    act(() => window.history.back());
    await heading('Asset Reconciliation');
    act(() => window.history.forward());
    await heading('Audit Logs');
  });

  it('opens nested addresses directly (reload)', async () => {
    await open('/reports/new');
    await waitFor(() => expect(crumbs()).toEqual(['Insights & Automation', 'Reports & Analytics', 'New report']));
  });

  it('says so when the page does not exist', async () => {
    await open('/nope');
    await heading('Not found');
    expect(screen.getByText('This page does not exist')).toBeInTheDocument();
  });

  it('refuses pages outside the role, also through an alias, without asking the page’s API', async () => {
    me = user(LICENCES['Trial']!, ['assets.view']);
    await open('/patch');
    expect(await screen.findByRole('heading', { name: 'No access' })).toBeInTheDocument();
    expect(primary().queryByText('Security & Compliance')).toBeNull();
    expect(calls.some((c) => c.includes('/patches'))).toBe(false);
  });

  it('starts users without the dashboard on their first page', async () => {
    me = user(LICENCES['Trial']!, ['audit.view', 'backup.run']);
    await open('/');
    await heading('Audit Logs');
  });

  it('asks signed-out users to sign in, whatever the address', async () => {
    me = null;
    window.history.replaceState(null, '', '/assets');
    render(<App />);
    expect(await screen.findByRole('button', { name: /sign in/i }, { timeout: 8000 })).toBeInTheDocument();
    expect(screen.queryByRole('navigation', { name: 'Primary' })).toBeNull();
  });
});

describe('licence-aware navigation', () => {
  it('keeps locked pages visible with a lock and the reason, and explains the upgrade without loading data', async () => {
    me = user(LICENCES['Standard']!);
    await open('/assets');
    await userEvent.click(primary().getByRole('button', { name: /Endpoint Management/ }));
    expect(primary().getByRole('link', { name: 'Endpoint Agents' })).not.toHaveClass('locked');
    const locked = primary().getByRole('link', { name: /Patch Management \(locked\. Not included in your license: requires the Advanced edition\)/ });
    expect(locked).toHaveClass('locked');
    expect(locked).toHaveAttribute('title', expect.stringContaining('Advanced edition'));
    await userEvent.click(locked);
    expect(await screen.findByRole('heading', { name: 'Patch Management needs the Advanced edition' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Licensing' })).toHaveAttribute('href', '/licensing');
    expect(calls.some((c) => c.includes('/patches'))).toBe(false);
  });

  it.each(['/patch', '/modules/vuln', '/lifecycle/labels', '/remote'])('%s stays closed on a Standard licence when opened by address', async (path) => {
    me = user(LICENCES['Standard']!);
    await open(path);
    expect(await screen.findByRole('heading', { name: /needs the Advanced edition|is an add-on/ })).toBeInTheDocument();
  });

  it('shows all nine groups and 38 pages (34 and the four dashboards) to an administrator', async () => {
    await open('/reconciliation');
    const nav = primary();
    expect(nav.getAllByRole('button')).toHaveLength(9);
    await userEvent.click(screen.getByRole('button', { name: 'Collapse navigation' }));
    expect(primary().getAllByRole('link')).toHaveLength(38);
    for (const l of primary().getAllByRole('link')) expect(l).toHaveAccessibleName();
  });
});

describe('shell', () => {
  it('has no detectable accessibility violations, with menus open and on a phone', async () => {
    me = user(LICENCES['Standard']!);
    answers['/system/notifications'] = [{ id: 1, kind: 'warn', title: 'Licence ends soon', body: '14 days left', link: '/licensing', createdAt: new Date().toISOString(), read: false }];
    const { container } = await open('/nope');
    expect(await a11yViolations(container)).toEqual([]);
    for (const name of [/^Theme/, /^Notifications/, /^Account/]) {
      await userEvent.click(screen.getByRole('button', { name }));
      expect(await a11yViolations(container)).toEqual([]);
      await userEvent.keyboard('{Escape}');
    }
    resize(390);
    await userEvent.click(screen.getByRole('button', { name: 'Open navigation' }));
    expect(await a11yViolations(container)).toEqual([]);
  }, 20000);

  it('opens one group at a time and closes it again', async () => {
    await open('/nope');
    const head = primary().getByRole('button', { name: 'Overview' });
    await userEvent.click(head);
    expect(primary().getByRole('link', { name: 'Executive Summary' })).toBeInTheDocument();
    await userEvent.click(primary().getByRole('button', { name: 'Remote Support' }));
    expect(primary().queryByRole('link', { name: 'Executive Summary' })).toBeNull();
    await userEvent.click(primary().getByRole('button', { name: 'Remote Support' }));
    expect(primary().queryAllByRole('link')).toHaveLength(0);
  });

  it('becomes a drawer on phones that holds the focus and closes with Escape, the overlay and navigation', async () => {
    width = 390;
    const { container } = await open('/reconciliation');
    await heading('Asset Reconciliation');
    expect(screen.queryByRole('navigation', { name: 'Primary' })).toBeNull();
    const toggle = screen.getByRole('button', { name: 'Open navigation' });
    await userEvent.click(toggle);
    const drawer = screen.getByRole('dialog', { name: 'Navigation' });
    expect(drawer).toContainElement(document.activeElement as HTMLElement);
    expect(primary().getAllByRole('button')).toHaveLength(9);
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('dialog', { name: 'Navigation' })).toBeNull();
    expect(toggle).toHaveFocus();
    await userEvent.click(toggle);
    fireEvent.mouseDown(container.querySelector('.zq-drawer')!);
    expect(screen.queryByRole('dialog', { name: 'Navigation' })).toBeNull();
    await userEvent.click(toggle);
    await userEvent.click(primary().getByRole('link', { name: 'Asset Reconciliation' }));
    expect(screen.queryByRole('dialog', { name: 'Navigation' })).toBeNull();
  });

  it('starts as an icon bar on tablets and can be opened', async () => {
    width = 820;
    await open('/nope');
    await userEvent.click(screen.getByRole('button', { name: 'Expand navigation' }));
    expect(primary().getAllByRole('button')).toHaveLength(9);
  });

  it('lets keyboard users skip the navigation', async () => {
    await open('/nope');
    await userEvent.click(screen.getByText('Skip to content'));
    expect(screen.getByRole('main')).toHaveFocus();
  });
});

describe('account menu and notifications', () => {
  it('shows the signed-in user and signs out through the existing logout', async () => {
    answers['/organization'] = { profile: { name: 'Example Ltd' } };
    await open('/nope');
    await userEvent.click(screen.getByRole('button', { name: 'Account: Ana Example' }));
    const menu = screen.getByRole('menu', { name: 'Account: Ana Example' });
    expect(within(menu).getByText('ana@example.com')).toBeInTheDocument();
    expect(await within(menu).findByText('Administrator · Example Ltd')).toBeInTheDocument();
    await userEvent.keyboard('{ArrowUp}');
    expect(within(menu).getByRole('menuitem', { name: 'Sign out' })).toHaveFocus();
    await userEvent.keyboard('{Enter}');
    expect(await screen.findByRole('button', { name: /sign in/i }, { timeout: 8000 })).toBeInTheDocument();
    expect(calls).toContain('POST /auth/logout');
  });

  it('shows only the server’s notifications, counts the unread ones and marks them as read', async () => {
    answers['/system/notifications'] = [
      { id: 2, kind: 'crit', title: 'Backup failed', body: 'Disk full', link: '/backup', createdAt: new Date().toISOString(), read: false },
      { id: 1, kind: 'info', title: '<b>Old</b>', body: '', link: null, createdAt: new Date().toISOString(), read: true }];
    answers['/system/notifications/read'] = {};
    await open('/nope');
    await userEvent.click(await screen.findByRole('button', { name: 'Notifications (1 unread)' }));
    expect(screen.getByText('<b>Old</b>')).toBeInTheDocument();   // shown as text, never as HTML
    await userEvent.click(screen.getByRole('button', { name: 'Mark all as read' }));
    expect(calls).toContain('POST /system/notifications/read');
    expect(await screen.findByRole('button', { name: 'Notifications' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Backup failed/ }));
    await heading('Backup & Restore');
  });

  it('says when there are none, and when they cannot be loaded', async () => {
    const first = await open('/nope');
    await userEvent.click(screen.getByRole('button', { name: 'Notifications' }));
    expect(await screen.findByText('You have no notifications.')).toBeInTheDocument();
    first.unmount();
    answers['/system/notifications'] = new Error('Npgsql: broken');
    await open('/nope');
    await userEvent.click(screen.getByRole('button', { name: 'Notifications' }));
    expect(await screen.findByText(/could not be loaded/)).toBeInTheDocument();
    expect(screen.queryByText(/Npgsql/)).toBeNull();
  });
});

describe('theme', () => {
  const theme = () => document.documentElement.dataset.theme;
  const firstPaint = () => { document.documentElement.removeAttribute('data-theme'); new Function(themeInit)(); return theme(); };

  it('follows the system until the user chooses, keeps the choice, and returns to the system', async () => {
    osDark = true;
    const stop = initTheme();
    expect(theme()).toBe('dark');
    await open('/nope');
    await userEvent.click(screen.getByRole('button', { name: 'Theme: System' }));
    await userEvent.click(screen.getByRole('menuitemradio', { name: 'Light' }));
    expect([theme(), localStorage.getItem(THEME_KEY)]).toEqual(['light', 'light']);
    await userEvent.click(screen.getByRole('button', { name: 'Theme: Light' }));
    expect(screen.getByRole('menuitemradio', { name: 'Light' })).toHaveAttribute('aria-checked', 'true');
    await userEvent.click(screen.getByRole('menuitemradio', { name: 'System' }));
    expect([theme(), localStorage.getItem(THEME_KEY)]).toEqual(['dark', null]);
    act(() => { osDark = false; media.forEach((f) => f()); });
    expect(theme()).toBe('light');
    stop();
  });

  it('applies the same theme before the first paint as the running console (no flash)', () => {
    for (const dark of [false, true]) for (const c of ['light', 'dark', 'system'] as const) {
      osDark = dark; setTheme(c);
      const running = theme();
      expect([dark, c, firstPaint()]).toEqual([dark, c, running]);
    }
    localStorage.setItem(THEME_KEY, 'nonsense'); osDark = true;
    expect(firstPaint()).toBe('dark');
  });

  it('follows a change in another tab, and prints light', () => {
    const stop = initTheme();
    localStorage.setItem(THEME_KEY, 'dark');
    window.dispatchEvent(new StorageEvent('storage', { key: THEME_KEY }));
    expect(theme()).toBe('dark');
    window.dispatchEvent(new Event('beforeprint')); expect(theme()).toBe('light');
    window.dispatchEvent(new Event('afterprint')); expect(theme()).toBe('dark');
    stop();
  });
});

describe('search', () => {
  const box = () => screen.findByRole('combobox', { name: 'Search' });

  it('opens with Ctrl+K, finds pages by name and former name, and opens one with Enter', async () => {
    await open('/nope');
    await userEvent.keyboard('{Control>}k{/Control}');
    await userEvent.type(await box(), 'activity log');
    expect(screen.getByRole('option', { name: /Activity & Events/ })).toHaveAttribute('aria-selected', 'true');
    await userEvent.keyboard('{Enter}');
    await heading('Activity & Events');
    expect(screen.queryByRole('dialog', { name: 'Search Zentriq' })).toBeNull();
  });

  it('shows real devices and software, links to the full list, and reports areas that failed', async () => {
    answers['/assets'] = { items: [{ id: 'a1', hostname: 'FIN-LT-014', ip: '10.0.0.4', osName: 'Windows 11', department: 'Finance' }], total: 12, page: 1, pageSize: 5 };
    answers['/inventory/software'] = { items: [], total: 0, page: 1, pageSize: 5 };
    answers['/webapps'] = []; answers['/reports'] = [{ id: 'r1', name: 'Fin devices' }, { id: 'r2', name: 'Other' }];
    answers['/cloud/resources'] = new Error('Npgsql: broken');
    await open('/nope');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    await userEvent.type(await box(), 'fin');
    expect(await screen.findByRole('option', { name: /FIN\s*-LT-014/ })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Show all 12 in IT Asset Inventory' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: /Fin\s+devices/ })).toBeInTheDocument();
    expect(screen.queryByText('Other')).toBeNull();
    expect(await screen.findByText(/Cloud and virtual resources could not be searched/)).toBeInTheDocument();
    expect(screen.queryByText(/Npgsql/)).toBeNull();
  });

  it('says when nothing matches, and clears', async () => {
    for (const p of ['/assets', '/inventory/software', '/cloud/resources']) answers[p] = { items: [], total: 0, page: 1, pageSize: 5 };
    answers['/webapps'] = []; answers['/reports'] = [];
    await open('/nope');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    await userEvent.type(await box(), 'zzqq');
    expect(await screen.findByText(/Nothing matches “zzqq”/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Clear search' }));
    expect(await box()).toHaveValue('');
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('dialog', { name: 'Search Zentriq' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Search' })).toHaveFocus();
  });

  it('asks only areas the role allows and the licence includes', async () => {
    me = user(LICENCES['Standard']!, ['assets.view', 'webapps.view', 'cloud.view']);
    answers['/assets'] = { items: [], total: 0 }; answers['/inventory/software'] = { items: [], total: 0 };
    await open('/nope');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    await userEvent.type(await box(), 'abc');
    await screen.findByText(/Nothing matches/);
    expect(calls.filter((c) => c.includes('q=abc')).map((c) => c.split('?')[0])).toEqual(['GET /assets', 'GET /inventory/software']);
    expect(calls.some((c) => /webapps|cloud|reports/.test(c))).toBe(false);
  });
});
