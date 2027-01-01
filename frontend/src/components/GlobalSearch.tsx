// Search in the top bar (Ctrl+K). Zentriq has no single search API, so it asks the list APIs that the pages use and that
// accept a search text. Only real answers are shown, and only areas the user may open and the licence includes are asked:
// the server records a request for an unlicensed module as a blocked attempt.
import { Fragment, useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { api } from '../api/client';
import type { Asset, LicenseSummary, Paged, SoftwareRow } from '../api/types';
import { navState, type Can } from '../app/access';
import { useAuth } from '../app/auth';
import { ALL_NAV, groupOf, navItem } from '../app/nav';
import { useRouter } from '../app/router';
import { Icon } from './Icon';
import type { IconName } from './icons';
import { useDialogFocus } from './Modal';
import { Skeleton } from './ds';

const PER_AREA = 5;
const MIN_CHARS = 2;

export interface Hit { key: string; title: string; sub?: string; to: string; icon: IconName; locked?: boolean }
interface Found { hits: Hit[]; total: number }
export interface Source { id: string; label: string; /** The navigation item whose permission and licence apply. */ nav: string; find: (q: string) => Promise<Found>; /** Address of the full list for this text. */ all?: (q: string) => string }

const join = (...parts: (string | null | undefined | false)[]) => parts.filter(Boolean).join(' · ');
const has = (text: string | null | undefined, q: string) => !!text && text.toLowerCase().includes(q.toLowerCase());

export const SOURCES: Source[] = [
  { id: 'devices', label: 'Devices', nav: 'assets', all: (q) => `/assets?q=${encodeURIComponent(q)}`,
    find: async (q) => {
      const r = await api.get<Paged<Asset>>('/assets', { q, pageSize: PER_AREA, sort: 'hostname', dir: 'asc' });
      return { total: r.total, hits: r.items.map((a) => ({ key: a.id, title: a.hostname ?? a.ip ?? a.serialNumber ?? 'Device', sub: join(a.ip, a.osName, a.department), to: `/assets/${a.id}`, icon: 'monitor' })) };
    } },
  { id: 'software', label: 'Software', nav: 'software', all: (q) => `/software?q=${encodeURIComponent(q)}`,
    find: async (q) => {
      const r = await api.get<Paged<SoftwareRow>>('/inventory/software', { q, pageSize: PER_AREA });
      return { total: r.total, hits: r.items.map((s) => ({ key: s.name, title: s.name, sub: join(s.publisher, `${s.installs.toLocaleString()} device${s.installs === 1 ? '' : 's'}`), to: `/software?q=${encodeURIComponent(s.name)}`, icon: 'apps' })) };
    } },
  { id: 'webapps', label: 'Web applications', nav: 'webapps',
    find: async (q) => {
      const r = await api.get<{ id: string; name: string; vendor?: string | null }[]>('/webapps', { q });
      return { total: r.length, hits: r.slice(0, PER_AREA).map((w) => ({ key: w.id, title: w.name, sub: join(w.vendor), to: `/modules/webapps/${w.id}`, icon: 'globe' })) };
    } },
  { id: 'cloud', label: 'Cloud and virtual resources', nav: 'cloud',
    find: async (q) => {
      const r = await api.get<{ items: { id: string; name: string | null; externalId: string; kind?: string; provider?: string }[]; total: number }>('/cloud/resources', { q, pageSize: PER_AREA });
      return { total: r.total, hits: r.items.map((c) => ({ key: c.id, title: c.name ?? c.externalId, sub: join(c.provider, c.kind), to: `/cloud/resources/${c.id}`, icon: 'cloud' })) };
    } },
  // The reports API returns every saved report; the names are compared here.
  { id: 'reports', label: 'Reports', nav: 'reports',
    find: async (q) => {
      const r = (await api.get<{ id: string; name: string; description?: string | null }[]>('/reports')).filter((x) => has(x.name, q) || has(x.description, q));
      return { total: r.length, hits: r.slice(0, PER_AREA).map((x) => ({ key: x.id, title: x.name, sub: join(x.description), to: `/reports/${x.id}`, icon: 'report' })) };
    } },
];

/** The areas that may be asked: allowed by the user's role and included in the (working) licence. */
export function searchableSources(lic: LicenseSummary, can: Can): Source[] {
  return lic.featuresEnabled ? SOURCES.filter((s) => { const i = navItem(s.nav); return !!i && navState(lic, i, can).state === 'open'; }) : [];
}

/** Pages whose name, group or former name contains every word. */
export function findPages(q: string, lic: LicenseSummary, can: Can): Hit[] {
  const words = q.toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) return [];
  return ALL_NAV.map((i) => ({ i, s: navState(lic, i, can), name: i.label.toLowerCase(), text: `${i.label} ${groupOf(i.id)} ${i.keywords ?? ''}`.toLowerCase() }))
    .filter((x) => x.s.state !== 'hidden' && words.every((w) => x.text.includes(w)))
    .sort((a, b) => Number(words.every((w) => b.name.includes(w))) - Number(words.every((w) => a.name.includes(w))))
    .slice(0, 6)
    .map(({ i, s }) => ({ key: i.id, title: i.label, sub: join(groupOf(i.id), s.why), to: i.path, icon: i.icon, locked: s.state === 'locked' }));
}

type AreaState = { state: 'loading' } | { state: 'done'; found: Found } | { state: 'error' };

export function GlobalSearch() {
  const [open, setOpen] = useState(false);
  useEffect(() => {
    const key = (e: globalThis.KeyboardEvent) => {
      if (!(e.ctrlKey || e.metaKey) || e.altKey || e.shiftKey || e.key.toLowerCase() !== 'k') return;
      e.preventDefault();
      // Not over an open window: it may hold unsaved input.
      if (!document.querySelector('.modal-scrim')) setOpen(true);
    };
    document.addEventListener('keydown', key);
    return () => document.removeEventListener('keydown', key);
  }, []);
  return (
    <>
      <button type="button" className="zq-search-btn" onClick={() => setOpen(true)} aria-haspopup="dialog" aria-label="Search" aria-keyshortcuts="Control+K Meta+K" title="Search (Ctrl+K)">
        <Icon name="search" size={16} /><span>Search</span><kbd aria-hidden="true">Ctrl K</kbd>
      </button>
      {open && <SearchDialog onClose={() => setOpen(false)} />}
    </>
  );
}

function SearchDialog({ onClose }: { onClose: () => void }) {
  const { me, can } = useAuth();
  const { navigate } = useRouter();
  const box = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const [text, setText] = useState('');
  const [areas, setAreas] = useState<Record<string, AreaState>>({});
  const [at, setAt] = useState(0);
  const listId = useId();
  useDialogFocus(box);

  const lic = me!.license;
  // The licence and the roles do not change while the dialog is open.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const sources = useMemo(() => searchableSources(lic, can), []);
  const q = text.trim();
  const asking = q.length >= MIN_CHARS;
  const pages = findPages(q, lic, can);

  useEffect(() => {
    setAt(0);
    if (!asking) { setAreas({}); return; }
    let alive = true;
    setAreas(Object.fromEntries(sources.map((s) => [s.id, { state: 'loading' }])));
    const t = window.setTimeout(() => sources.forEach((s) => {
      const put = (a: AreaState) => { if (alive) setAreas((x) => ({ ...x, [s.id]: a })); };
      s.find(q).then((found) => put({ state: 'done', found }), () => put({ state: 'error' }));
    }), 250);
    return () => { alive = false; window.clearTimeout(t); };
  }, [q, asking, sources]);

  const groups: { id: string; label: string; hits: Hit[]; more?: string }[] = [{ id: 'pages', label: 'Pages', hits: pages }];
  for (const s of sources) {
    const a = areas[s.id];
    if (a?.state !== 'done') continue;
    const more = a.found.total - a.found.hits.length;
    const hits = [...a.found.hits];
    if (more > 0 && s.all) hits.push({ key: 'all', title: `Show all ${a.found.total.toLocaleString()} in ${navItem(s.nav)!.label}`, to: s.all(q), icon: 'list' });
    groups.push({ id: s.id, label: s.label, hits, more: more > 0 && !s.all ? `${more.toLocaleString()} more: type more of the name` : undefined });
  }
  const shown = groups.filter((g) => g.hits.length > 0);
  const flat = shown.flatMap((g) => g.hits.map((h) => ({ ...h, id: `${listId}-${g.id}-${h.key}` })));
  const loading = asking && sources.some((s) => (areas[s.id]?.state ?? 'loading') === 'loading');
  const failed = sources.filter((s) => areas[s.id]?.state === 'error');
  const active = flat[Math.min(at, flat.length - 1)];
  const settled = asking && !loading;

  useEffect(() => { if (active) document.getElementById(active.id)?.scrollIntoView?.({ block: 'nearest' }); }, [active]);

  const go = (to: string) => { onClose(); navigate(to); };
  function key(e: KeyboardEvent) {
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); onClose(); }
    else if (e.key === 'ArrowDown' && flat.length) { e.preventDefault(); setAt((i) => (Math.min(i, flat.length - 1) + 1) % flat.length); }
    else if (e.key === 'ArrowUp' && flat.length) { e.preventDefault(); setAt((i) => (Math.min(i, flat.length - 1) - 1 + flat.length) % flat.length); }
    else if (e.key === 'Enter' && e.target === input.current && active) { e.preventDefault(); go(active.to); }
  }

  return (
    <div className="zq-palette-scrim" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }} onKeyDown={key}>
      <div className="zq-palette" role="dialog" aria-modal="true" aria-label="Search Zentriq" ref={box} tabIndex={-1}>
        <div className="zq-palette-in">
          <Icon name="search" size={18} />
          <input ref={input} autoFocus type="text" value={text} onChange={(e) => setText(e.target.value)} placeholder={placeholder(sources)} spellCheck={false} autoComplete="off" maxLength={200}
            role="combobox" aria-label="Search" aria-expanded={flat.length > 0} aria-controls={listId} aria-autocomplete="list" aria-activedescendant={active?.id} />
          {text && <button type="button" className="icon-btn" aria-label="Clear search" title="Clear search" onClick={() => { setText(''); input.current?.focus(); }}><Icon name="x" size={16} /></button>}
          <button type="button" className="btn sm" onClick={onClose}>Close</button>
        </div>
        <div className="zq-palette-body" aria-busy={loading} tabIndex={0} role="region" aria-label="Results">
          <div id={listId} role="listbox" aria-label="Search results">
            {shown.map((g) => (
              <div key={g.id} role="group" aria-label={g.label}>
                <div className="zq-palette-h" aria-hidden="true">{g.label}</div>
                {g.hits.map((h) => {
                  const id = `${listId}-${g.id}-${h.key}`;
                  return (
                    <div key={h.key} id={id} role="option" aria-selected={id === active?.id} className={`zq-hit${id === active?.id ? ' on' : ''}`}
                      onMouseMove={() => { const i = flat.findIndex((f) => f.id === id); if (i !== at) setAt(i); }} onClick={() => go(h.to)}>
                      <Icon name={h.icon} size={16} />
                      <span className="zq-hit-t"><b><Mark text={h.title} q={q} /></b>{h.sub && <small>{h.sub}</small>}</span>
                      {h.locked && <Icon name="lock" size={13} />}
                    </div>
                  );
                })}
                {g.more && <div className="zq-palette-note" aria-hidden="true">{g.more}</div>}
              </div>
            ))}
          </div>
          {loading && <div className="zq-palette-wait"><Skeleton lines={3} /></div>}
          {!q && <p className="zq-palette-note">{sources.length ? `Type a name to find pages, ${areaList(sources)}.` : 'Type a name to find pages.'}</p>}
          {settled && flat.length === 0 && failed.length === 0 && <p className="zq-palette-note">Nothing matches “{q}”. Check the spelling or try fewer letters.</p>}
          {failed.length > 0 && <p className="zq-palette-note crit" role="alert">{failed.map((s) => s.label).join(', ')} could not be searched. Check the connection and try again.</p>}
        </div>
        <div className="sr-only" role="status">{settled ? `${flat.length} result${flat.length === 1 ? '' : 's'}` : loading ? 'Searching' : ''}</div>
        <div className="zq-palette-f" aria-hidden="true"><span><kbd>↑</kbd> <kbd>↓</kbd> choose</span><span><kbd>Enter</kbd> open</span><span><kbd>Esc</kbd> close</span></div>
      </div>
    </div>
  );
}

const areaList = (s: Source[]) => s.map((x) => x.label.toLowerCase()).join(', ').replace(/, ([^,]*)$/, ' and $1');
const placeholder = (s: Source[]) => (s.length ? `Search pages, ${s.slice(0, 2).map((x) => x.label.toLowerCase()).join(', ')}…` : 'Search pages…');

function Mark({ text, q }: { text: string; q: string }) {
  const i = q ? text.toLowerCase().indexOf(q.toLowerCase()) : -1;
  return i < 0 ? <>{text}</> : <Fragment>{text.slice(0, i)}<mark>{text.slice(i, i + q.length)}</mark>{text.slice(i + q.length)}</Fragment>;
}
