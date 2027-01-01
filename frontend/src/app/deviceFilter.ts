// The device filter of the dashboards (phase 3.1): department, location, category and operating system. It is part of the
// address, so a filtered page can be shared and reloaded, and lists opened from a dashboard show the same devices.
// The server does the filtering (DeviceFilter.cs), inside the limits of the user's data scope.

export const FILTER_KEYS = ['deviceDepartment', 'deviceLocation', 'deviceCategory', 'deviceOs'] as const;
export type FilterKey = (typeof FILTER_KEYS)[number];
export type DeviceFilter = Partial<Record<FilterKey, string>>;

export function readDeviceFilter(search: string | URLSearchParams): DeviceFilter {
  const q = typeof search === 'string' ? new URLSearchParams(search) : search;
  const f: DeviceFilter = {};
  for (const k of FILTER_KEYS) { const v = q.get(k); if (v) f[k] = v; }
  return f;
}
export const filterActive = (f: DeviceFilter) => FILTER_KEYS.some((k) => !!f[k]);

/** An address with this filter in place of the one it had. */
export function setDeviceFilter(to: string, f: DeviceFilter): string {
  const u = new URL(to, window.location.origin);
  for (const k of FILTER_KEYS) { u.searchParams.delete(k); if (f[k]) u.searchParams.set(k, f[k]!); }
  return u.pathname + u.search + u.hash;
}

/** Pages whose lists take the filter, with the tabs that do ('' = opened without a tab). Every other page shows all its records. */
const PAGES: Record<string, string[] | null> = {
  '/assets': null, '/software': null, '/hardware': null, '/reconciliation': null, '/experience': null, '/agents': null, '/activity': null,
  '/ai-tools': null, '/vulnerabilities': ['', 'overview', 'findings'], '/modules/patch': ['devices'], '/security': ['', 'overview', 'devices', 'checks'],
  '/security-pack/bitlocker': ['', 'devices'], '/security-pack/privilege': ['admins', 'requests', 'grants', 'activity'], '/security-pack/usb': ['', 'devices', 'activity'], '/lifecycle': ['', 'overview', 'assets', 'refresh'],
};
export function takesDeviceFilter(to: string): boolean {
  const u = new URL(to, window.location.origin);
  if (!(u.pathname in PAGES)) return false;
  const tabs = PAGES[u.pathname];
  return !tabs || tabs.includes(u.searchParams.get('tab') ?? '');
}
/** A link from a dashboard: with the filter where the page takes it, unchanged elsewhere. */
export const drillDown = (to: string, f: DeviceFilter) => (filterActive(f) && takesDeviceFilter(to) ? setDeviceFilter(to, f) : to);

/** Another tab or view of the page that is open keeps its filter. The page's plain address (the menu) opens it without. */
export function keepDeviceFilter(to: string): string {
  const u = new URL(to, window.location.origin), f = readDeviceFilter(window.location.search);
  return filterActive(f) && u.pathname === window.location.pathname && u.search !== '' && !filterActive(readDeviceFilter(u.search)) ? setDeviceFilter(to, f) : to;
}

/** The list APIs that accept the filter (DeviceQuery on the server). */
const APIS = new RegExp('^/(assets|agents|agents/summary|activity|ai/(summary|detections|applications|packages|history)|experience/(summary|devices)|inventory/(software|hardware|changes|changes/summary|software/categories|software/installs)'
  + '|lifecycle/(assets|summary|refresh|warranty/expiry)|patches/(devices|summary)|reconciliation/(summary|reviews|lists/[a-z_]+)|security/(overview|devices|rules|rules/[^/]+)'
  + '|security-pack/(bitlocker|bitlocker/volumes|privilege|privilege/(admins|requests|grants|events)|usb|usb/(devices|events))|vulnerabilities/(overview|findings))$');

/** Pages whose export does not take the filter: it contains all devices. */
export const exportsAll = (path: string) => path === '/activity' || path === '/vulnerabilities';

/** What a list page adds to its requests: the filter of its own address. Dashboards pass theirs themselves. */
export function listFilter(path: string): DeviceFilter {
  if (typeof window === 'undefined' || !window.location.search.includes('device') || window.location.pathname.startsWith('/dashboards')) return {};
  return APIS.test(path) && takesDeviceFilter(window.location.pathname + window.location.search) ? readDeviceFilter(window.location.search) : {};
}

// The last filter of the dashboards, until the page is reloaded: the menu entries keep it, like the tabs of the dashboards do.
let last: { user: string; filter: DeviceFilter } = { user: '', filter: {} };
export const rememberFilter = (user: string, filter: DeviceFilter) => { last = { user, filter }; };
export const rememberedFilter = (user: string): DeviceFilter => (last.user === user ? last.filter : {});
