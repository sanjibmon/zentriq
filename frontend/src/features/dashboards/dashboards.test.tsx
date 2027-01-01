import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Me } from '../../api/types';
import { App } from '../../app/App';
import { a11yViolations } from '../../test/a11y';
import { LICENCES, user } from '../../test/fixtures/licences';
import { access, SOURCES, type AgentsSummary, type SourceId } from './sources';
import { DashboardStore } from './store';
import { pct, pctText } from './parts';

const AGENTS: AgentsSummary = {
  registered: 20, online: 15, offline: 4, neverConnected: 1, healthy: 12, warning: 3, unhealthy: 0, outdated: 0, offlineOver7Days: 2, sync: { current: 15 }, platforms: { windows: 20 },
  versions: [{ version: '1.1.1.186', agents: 20, latest: true }], latest: { windows: '1.1.1.186' }, problems: [],
};
const NO_AGENTS: AgentsSummary = { ...AGENTS, registered: 0, online: 0, offline: 0, neverConnected: 0, healthy: 0, warning: 0, offlineOver7Days: 0, sync: {}, platforms: {}, versions: [] };

let me: Me; let answers: Record<string, unknown>; let calls: string[];
beforeEach(() => {
  me = user(LICENCES['Trial']!); answers = { '/system/notifications': [] }; calls = [];
  localStorage.clear(); sessionStorage.clear(); window.scrollTo = vi.fn();
  window.matchMedia = ((q: string) => ({ matches: /max-width/.test(q) ? false : false, addEventListener: () => {}, removeEventListener: () => {} })) as never;
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    const u = new URL(url, 'http://localhost'); const path = u.pathname.replace('/api/v1', '');
    calls.push(`${init?.method ?? 'GET'} ${path}${u.search}`);
    if (path === '/auth/me') return new Response(JSON.stringify(me));
    return path in answers ? new Response(JSON.stringify(answers[path])) : new Response(JSON.stringify({ title: 'Npgsql: inner details' }), { status: 500 });
  }));
});
afterEach(() => { vi.unstubAllGlobals(); vi.useRealTimers(); });

const open = async (path: string, h: string | RegExp) => {
  window.history.replaceState(null, '', path);
  const v = render(<App />);
  await screen.findAllByRole('heading', { name: h }, { timeout: 8000 });   // also in the print header, which only CSS hides
  return v;
};
const card = (name: string) => screen.getByRole('heading', { level: 3, name }).closest<HTMLElement>('.zqd-kpi, .zqd-card')!;
/** Requests of the page, without those of the shell. */
const asked = () => calls.filter((c) => !/\/(auth|system|organization|licensing|assistant)(\/|$)/.test(c)).sort();

describe('figures', () => {
  it('shows the API’s numbers, a real zero as 0 and an API that fails as not available', async () => {
    answers['/agents/summary'] = AGENTS;
    await open('/dashboards/operations', 'IT Operations Dashboard');
    await waitFor(() => expect(card('Registered agents')).toHaveTextContent('20'));
    expect(card('Unhealthy').querySelector('.zqd-v')).toHaveTextContent(/^0$/);
    await waitFor(() => expect(card('Without hardware information')).toHaveTextContent('Not available'));
    expect(card('Without hardware information').querySelector('.zqd-v')).toBeNull();
    expect(document.body).not.toHaveTextContent('Npgsql');
  });

  it('says "No data" when there is nothing to measure, never 0', async () => {
    answers['/agents/summary'] = NO_AGENTS;
    await open('/dashboards/operations', 'IT Operations Dashboard');
    await waitFor(() => expect(card('Online')).toHaveTextContent('No data'));
    expect(card('Online').querySelector('.zqd-v')).toBeNull();
    expect([pct(0, 0), pctText(pct(0, 0)), pctText(pct(0, 5))]).toEqual([null, null, '0%']);
  });

  it('loads an area again on request', async () => {
    await open('/dashboards/operations', 'IT Operations Dashboard');
    await waitFor(() => expect(card('Registered agents')).toHaveTextContent('Not available'));
    answers['/agents/summary'] = AGENTS;
    await userEvent.click(within(card('Registered agents')).getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(card('Registered agents')).toHaveTextContent('20'));
  });

  it('opens the list behind a figure, and explains its calculation', async () => {
    answers['/agents/summary'] = AGENTS;
    await open('/dashboards/operations', 'IT Operations Dashboard');
    await waitFor(() => expect(within(card('Online')).getByRole('link', { name: 'Online' })).toHaveAttribute('href', expect.stringMatching(/^\/agents/)));
    expect(within(card('Online')).getByRole('button', { name: 'How Online is calculated' })).toBeInTheDocument();
  });
});

describe('access', () => {
  const PAGES: [string, string][] = [['executive', 'Executive Dashboard'], ['operations', 'IT Operations Dashboard'], ['security', 'Security & Compliance Dashboard'], ['assets', 'Asset Intelligence Dashboard']];

  it.each(PAGES)('%s: asks every API once, and only reads', async (p, h) => {
    await open(`/dashboards/${p}`, h);
    await waitFor(() => expect(document.querySelector('[aria-busy=true]')).toBeNull());
    expect(new Set(asked()).size).toBe(asked().length);
    expect(asked().filter((c) => !c.startsWith('GET ') && c !== 'POST /reports/run')).toEqual([]);
  });

  it.each(['Standard', 'Free', 'Advanced'])('%s licence: no dashboard asks an API the licence does not include', async (name) => {
    me = user(LICENCES[name]!);
    for (const [p, h] of PAGES) {
      calls = [];
      const v = await open(`/dashboards/${p}`, h);
      await waitFor(() => expect(document.querySelector('[aria-busy=true]')).toBeNull());
      const closed = { Advanced: /zzz/, Standard: /\/(patches|vulnerabilities|security\/|scripts|deployment|sam|webapps|lifecycle)/, Free: /\/(patches|vulnerabilities|security\/|security-pack|scripts|deployment|sam|webapps)/ }[name]!;
      expect([p, asked().filter((c) => closed.test(c))]).toEqual([p, []]);
      v.unmount();
    }
  });

  it('names the areas the licence leaves out', async () => {
    me = user(LICENCES['Standard']!);
    await open('/dashboards/security', 'Security & Compliance Dashboard');
    const aside = screen.getByRole('complementary', { name: 'Not shown on this dashboard' });
    expect(within(aside).getByRole('link', { name: 'Vulnerability Management' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Critical findings' })).toBeNull();
  });

  it('asks nothing when the licence has ended', async () => {
    me = user(LICENCES['Expired']!);
    window.history.replaceState(null, '', '/dashboards/executive');
    render(<App />);
    await screen.findByRole('navigation', { name: 'Breadcrumb' }, { timeout: 8000 });
    await new Promise((r) => setTimeout(r, 300));
    expect(asked()).toEqual([]);
  });

  it('asks only the areas of the role', async () => {
    me = user(LICENCES['Trial']!, ['dashboard.view', 'vuln.view']);
    await open('/dashboards/security', 'Security & Compliance Dashboard');
    await waitFor(() => expect(asked()).toContain('GET /vulnerabilities/overview'));
    expect(asked().filter((c) => !/vulnerabilities|executive|security-problems/.test(c))).toEqual([]);
    expect(screen.queryByRole('heading', { name: 'BitLocker' })).toBeNull();
    expect(screen.getByText(/your role does not include them/)).toBeInTheDocument();
  });

  it('refuses a dashboard without any area of the role, also by address', async () => {
    me = user(LICENCES['Trial']!, ['dashboard.view', 'vuln.view']);
    await open('/dashboards/assets', 'No access');
    expect(asked()).toEqual([]);
  });

  it('opens the first dashboard the role allows', async () => {
    me = user(LICENCES['Trial']!, ['dashboard.view', 'vuln.view']);
    await open('/dashboards', 'Executive Dashboard');
    expect(window.location.pathname).toBe('/dashboards/executive');
  });

  it('uses for every API the page whose permission and module the server checks', () => {
    const can = () => true;
    for (const id of Object.keys(SOURCES) as SourceId[]) expect([id, access(id, LICENCES['Trial']!, can)]).toEqual([id, 'ok']);
    for (const id of Object.keys(SOURCES) as SourceId[]) expect([id, access(id, LICENCES['Trial']!, () => false)]).toEqual([id, 'hidden']);
    for (const id of Object.keys(SOURCES) as SourceId[]) expect([id, access(id, LICENCES['Expired']!, can)]).toEqual([id, 'locked']);
  });
});

describe('refresh', () => {
  it('asks once for many cards, keeps the last figures when a refresh fails, and ignores a late older answer', async () => {
    const store = new DashboardStore();
    const answer: ((x: unknown) => void)[] = []; const fail: ((e: Error) => void)[] = [];
    const load = vi.fn(() => new Promise((ok, no) => { answer.push(ok); fail.push(no); }));
    const end = store.use('a', load); store.use('a', load);
    expect(load).toHaveBeenCalledTimes(1);
    const second = store.load('a');
    answer[1]!('new'); await second;
    answer[0]!('old'); await Promise.resolve();
    expect(store.get('a')).toMatchObject({ data: 'new', error: null, loading: false });
    store.refresh(); fail[2]!(new Error('down'));
    await vi.waitFor(() => expect(store.get('a').loading).toBe(false));
    expect(store.get('a')).toMatchObject({ data: 'new', error: expect.any(Error) });
    end(); store.refresh();
    expect(load).toHaveBeenCalledTimes(4);   // one card still uses it
  });

  it('asks again after five minutes, but not while the browser tab is hidden', async () => {
    answers['/agents/summary'] = AGENTS;
    await open('/dashboards/operations', 'IT Operations Dashboard');
    await waitFor(() => expect(document.querySelector('[aria-busy=true]')).toBeNull());
    const agents = () => calls.filter((c) => c === 'GET /agents/summary').length;
    const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(true);
    const now = vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 6 * 60_000);
    act(() => { document.dispatchEvent(new Event('visibilitychange')); });
    expect(agents()).toBe(1);
    hidden.mockReturnValue(false);
    act(() => { document.dispatchEvent(new Event('visibilitychange')); });
    await waitFor(() => expect(agents()).toBe(2));
    hidden.mockRestore(); now.mockRestore();
  });
});

const OPTIONS = {
  departments: [{ value: 'd1', label: 'Finance', devices: 7 }, { value: 'none', label: 'Not assigned', devices: 2 }], locations: [{ value: 'l1', label: 'Pune', devices: 9 }],
  categories: [{ value: 'endpoint', label: 'endpoint', devices: 8 }], osFamilies: [{ value: 'windows', label: 'windows', devices: 6 }], os: [{ value: 'Windows 11 Pro', label: 'Windows 11 Pro', devices: 5 }],
};
const USB = { policies: [], kpis: { devices: 10, usbDevices: 1, blocked: 1, files: 0, allowed: 0 }, coverage: { devices: 10, enabled: 6, disabled: 1, notConfigured: 3, audit: 1, readonly: 2, block: 3, enforced: 2, failed: 1, unproven: 1, monitoring: 1, waiting: 1, unsupported: 4 } };
const PROBLEMS = { checked: 10, affected: 3, byReasons: [2, 1], leftOut: [{ key: 'patch', label: 'Urgent updates missing', why: 'license' }],
  reasons: [{ key: 'firewall', label: 'Firewall off', definition: 'The firewall is off.', devices: 2, onlyReason: 1 }, { key: 'encryption', label: 'Disk not encrypted', definition: 'Not encrypted.', devices: 2, onlyReason: 1 }] };

describe('device filter', () => {
  beforeEach(() => { answers['/dashboard/filters'] = OPTIONS; answers['/agents/summary'] = AGENTS; });
  const idle = () => waitFor(() => expect(document.querySelector('[aria-busy=true]')).toBeNull());

  it('goes to every API that can follow it, marks the others, and is cleared', async () => {
    await open('/dashboards/operations', 'IT Operations Dashboard'); await idle();
    calls = [];
    await userEvent.selectOptions(await screen.findByRole('combobox', { name: 'Department' }), 'd1'); await idle();
    expect(window.location.search).toBe('?deviceDepartment=d1');
    expect(calls).toContain('GET /agents/summary?deviceDepartment=d1');
    expect(calls).toContain('GET /reconciliation/summary?days=30&deviceDepartment=d1');
    expect(calls.filter((c) => /discovery/.test(c) && /device/.test(c))).toEqual([]);
    expect(card('Discovery runs')).toHaveTextContent('Not filtered');
    expect(card('Scan results')).toHaveTextContent('Not filtered');
    expect(card('Registered agents')).not.toHaveTextContent('Not filtered');
    expect(within(card('Registered agents')).getByRole('link', { name: 'Registered agents' })).toHaveAttribute('href', '/agents?deviceDepartment=d1');
    expect(screen.getByRole('link', { name: 'Executive' })).toHaveAttribute('href', '/dashboards/executive?deviceDepartment=d1');
    await userEvent.click(screen.getByRole('button', { name: 'Clear filters' })); await idle();
    expect(window.location.search).toBe('');
    expect(screen.queryByText('Not filtered')).toBeNull();
  });

  it('is read from the address, and a list says which devices it shows', async () => {
    answers['/agents'] = [];
    await open('/agents?deviceDepartment=d1&deviceOs=windows', 'Endpoint Agents');
    await screen.findByText('Department: Finance · Operating system: All Windows');
    expect(calls).toContain('GET /agents?deviceDepartment=d1&deviceOs=windows');
    await userEvent.click(screen.getByRole('button', { name: 'Show all devices' }));
    await waitFor(() => expect(calls).toContain('GET /agents'));
    expect(window.location.search).toBe('');
  });

  it('is not offered to roles without the inventory', async () => {
    me = user(LICENCES['Trial']!, ['dashboard.view', 'vuln.view']);
    await open('/dashboards/security?deviceDepartment=d1', 'Security & Compliance Dashboard'); await idle();
    expect(screen.queryByRole('group', { name: 'Filter devices' })).toBeNull();
    expect(calls.filter((c) => c.includes('device'))).toEqual([]);
  });
});

describe('new cards of phase 3.1', () => {
  it('counts a device with several problems once, and names what was not checked', async () => {
    answers['/dashboard/security-problems'] = PROBLEMS;
    await open('/dashboards/security', 'Security & Compliance Dashboard');
    await waitFor(() => expect(screen.getAllByRole('heading', { level: 3, name: 'Devices with security problems' })).toHaveLength(2));
    const [kpi, table] = screen.getAllByRole('heading', { level: 3, name: 'Devices with security problems' }).map((h) => h.closest<HTMLElement>('.zqd-kpi, .zqd-card')!);
    expect(kpi!.querySelector('.zqd-v')).toHaveTextContent(/^3$/);
    expect(table).toHaveTextContent('2 devices with 1 reason · 1 device with 2 reasons');
    expect(table).toHaveTextContent('Not checked, so the figure can be higher: Urgent updates missing (not in your license)');
    expect(within(table!).getByRole('link', { name: 'Firewall off' })).toHaveAttribute('href', '/assets?securityProblem=firewall');
  });

  it('shows USB policies and their proven enforcement as different figures', async () => {
    answers['/security-pack/usb'] = USB;
    await open('/dashboards/security', 'Security & Compliance Dashboard');
    await waitFor(() => expect(card('USB policy coverage')).toHaveTextContent('Not configured'));
    const rows = Object.fromEntries([...card('USB policy coverage').querySelectorAll('.zqd-facts > div')].map((d) => [d.querySelector('dt')!.firstChild!.textContent, d.querySelector('dd')!.textContent]));
    expect(rows).toEqual({ Proven: '2', Failed: '1', 'Received, not proven': '1', 'Waiting for the policy': '1', 'Report only': '1' });
    expect(card('USB policy coverage')).toHaveTextContent('3 block, 2 read-only, 1 report only');
  });

  it('adds up the SaaS owners to all applications', async () => {
    answers['/webapps/summary'] = { apps: 15, inUse30d: 0, discovery: false, byStatus: {}, unsanctionedInUse: 0, accounts: 0, orphaned: 0, inactive: 0, inactiveDays: 30, top: [], owners: 10, withoutOwner: 2,
      byOwner: [{ owner: 'Asha', apps: 4, inUse30d: 0 }, ...Array.from({ length: 9 }, (_, i) => ({ owner: `P${i}`, apps: 1, inUse30d: 0 }))] };
    await open('/dashboards/assets', 'Asset Intelligence Dashboard');
    await waitFor(() => expect(card('SaaS applications by owner')).toHaveTextContent('Asha'));
    const n = [...card('SaaS applications by owner').querySelectorAll('.hbars .n')].map((x) => Number(x.textContent));
    expect(n.reduce((a, b) => a + b, 0)).toBe(15);
    expect(card('SaaS applications by owner')).toHaveTextContent('2 other owners');
    await userEvent.click(within(card('SaaS applications by owner')).getByRole('button', { name: /Asha/ }));
    expect(window.location.pathname + window.location.search).toBe('/modules/webapps?tab=apps&owner=Asha');
  });
});

it('shows neither goals nor history on the Executive Dashboard: they are on the Executive Summary', async () => {
  answers['/executive'] = { scoped: false, kpis: [{ key: 'security_score', value: 71, monthAgo: 60, goal: { target: 80 }, unit: '', status: 'behind', higherIsBetter: true, detail: '40 devices' }] };
  await open('/dashboards/executive', 'Executive Dashboard');
  await waitFor(() => expect(card('Security score')).toHaveTextContent('71'));
  expect(card('Security score')).not.toHaveTextContent(/Goal|30 days/);
  expect(screen.queryByRole('heading', { name: 'Asset growth' })).toBeNull();
});

it('has no detectable accessibility violations, with figures, failures and locked areas', async () => {
  answers['/agents/summary'] = AGENTS;
  const { container } = await open('/dashboards/operations', 'IT Operations Dashboard');
  await waitFor(() => expect(card('Registered agents')).toHaveTextContent('20'));
  expect(await a11yViolations(container)).toEqual([]);
}, 20000);
