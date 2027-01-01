// One store for each open dashboard: every API is asked once, however many cards use it, and a card that fails does not stop
// the others. Loaded when a card needs it, on Refresh, and every five minutes while the browser tab is visible.
import { createContext, useContext, useEffect, useMemo, useRef, useSyncExternalStore, type ReactNode } from 'react';
import { useAuth } from '../../app/auth';
import { filterActive } from '../../app/deviceFilter';
import { usePageRefresh } from '../../app/useApi';
import { useDeviceFilter } from './DeviceFilterBar';
import { access, SOURCES, type Access, type Params, type SourceId, type SourceMap } from './sources';

/** The figures change with agent check-ins and inventories (minutes to hours), and the overview runs about 50 queries. */
export const REFRESH_MS = 5 * 60_000;

export interface Entry<T = unknown> { data: T | null; error: Error | null; loading: boolean; /** Last successful answer. */ at: number | null }
const EMPTY: Entry = { data: null, error: null, loading: true, at: null };

export class DashboardStore {
  private entries = new Map<string, Entry>();
  private loaders = new Map<string, { load: () => Promise<unknown>; users: number; run: number }>();
  private listeners = new Set<() => void>();
  private version = 0;

  subscribe = (f: () => void) => { this.listeners.add(f); return () => { this.listeners.delete(f); }; };
  snapshot = () => this.version;
  get = (key: string): Entry => this.entries.get(key) ?? EMPTY;
  private set(key: string, e: Entry) { this.entries.set(key, e); this.version++; this.listeners.forEach((f) => f()); }

  /** A card starts to use an API; the first one loads it. Returns the function that ends the use. */
  use(key: string, load: () => Promise<unknown>) {
    const l = this.loaders.get(key);
    if (l) l.users++;
    else { this.loaders.set(key, { load, users: 1, run: 0 }); if (!this.entries.has(key)) void this.load(key); }
    return () => { const x = this.loaders.get(key); if (x && --x.users === 0) this.loaders.delete(key); };
  }

  async load(key: string) {
    const l = this.loaders.get(key);
    if (!l) return;
    const run = ++l.run;
    const before = this.get(key);
    this.set(key, { ...before, loading: true });
    try {
      const data = await l.load();
      if (l.run === run) this.set(key, { data, error: null, loading: false, at: Date.now() });
    } catch (e) {
      // The last good figures stay, marked as not updated.
      if (l.run === run) this.set(key, { ...this.get(key), error: e instanceof Error ? e : new Error(String(e)), loading: false });
    }
  }

  refresh = () => { for (const k of this.loaders.keys()) if (!this.entries.get(k)?.loading) void this.load(k); };
  active = () => [...this.loaders.keys()].map(this.get);
}

const Store = createContext<DashboardStore | null>(null);

export function DashboardProvider({ children, every = REFRESH_MS }: { children: ReactNode; every?: number }) {
  const store = useMemo(() => new DashboardStore(), []);
  usePageRefresh(store.refresh);
  useEffect(() => {
    let last = Date.now();
    const tick = () => { if (!document.hidden && Date.now() - last >= every) { last = Date.now(); store.refresh(); } };
    const t = setInterval(tick, Math.min(every, 30_000));
    document.addEventListener('visibilitychange', tick);
    return () => { clearInterval(t); document.removeEventListener('visibilitychange', tick); };
  }, [store, every]);
  return <Store.Provider value={store}>{children}</Store.Provider>;
}

export function useDashboardStore() {
  const store = useContext(Store);
  if (!store) throw new Error('Dashboard parts need a DashboardProvider.');
  useSyncExternalStore(store.subscribe, store.snapshot);
  return store;
}

export interface Used<K extends SourceId> extends Entry<SourceMap[K]> { access: Access; retry: () => void; /** A filter is set and this API cannot follow it. */ unfiltered: boolean }

/** The answer of one API for this user, or why it is not asked. */
export function useSource<K extends SourceId>(id: K, params: Params = {}): Used<K> {
  const store = useDashboardStore();
  const { me, can } = useAuth();
  const a = access(id, me!.license, can);
  const device = useDeviceFilter(), on = filterActive(device);
  const all: Params = on && SOURCES[id].device ? { ...params, device } : params;
  const key = `${id}?${JSON.stringify(all)}`;
  const latest = useRef(all);
  latest.current = all;
  useEffect(() => (a === 'ok' ? store.use(key, () => SOURCES[id].load(latest.current)) : undefined), [store, key, id, a]);
  return { ...(store.get(key) as Entry<SourceMap[K]>), access: a, retry: () => void store.load(key), unfiltered: on && !SOURCES[id].device };
}
