import type { CSSProperties, MouseEvent as ReactMouseEvent, ReactNode } from 'react';
import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { ApiError } from '../api/client';
import { refreshPage } from '../app/useApi';
import { NAV, type NavItem } from '../app/nav';
import { Link, useRouter } from '../app/router';
import { Icon } from './Icon';
import type { IconName } from './icons';

/** The navigation entry (and its group) a path belongs to: the longest matching path prefix. */
function navFor(path: string): { group: string; item: NavItem } | null {
  let best: { group: string; item: NavItem } | null = null;
  for (const [group, items] of NAV)
    for (const item of items)
      if ((item.path === '/' ? path === '/' : path === item.path || path.startsWith(item.path + '/')) && (!best || item.path.length > best.item.path.length)) best = { group, item };
  return best;
}

/** Short words that stay lowercase inside a title ("Add a Cloud or Virtualization Connection"). */
const MINOR = new Set(['a', 'an', 'and', 'or', 'nor', 'but', 'the', 'of', 'to', 'in', 'on', 'for', 'with', 'by', 'at', 'as', 'from', 'per', 'vs', 'via']);

/** Title Case for labels in tiles, tabs, panel headers, dialog titles and column headers: words start with a capital
 *  ("Found on devices" → "Found on Devices"), short words (a, and, or, of, to…) stay lowercase except at the start or
 *  after a colon or dash; acronyms (WDAC, IPv4), units (24 h), file names and e-mail addresses stay as they are. */
export function titleCase(text: string): string {
  return text.replace(/[A-Za-z][A-Za-z'’]*/g, (w, at: number) => {
    if (/[A-Z]/.test(w.slice(1))) return w;                       // WDAC, IPv4, macOS
    if (w.length === 1 && w !== 'a') return w;                       // units: 24 h, 7 d
    const prev = text.slice(0, at);
    if (/[-.@/]$/.test(prev) || /\d$/.test(prev)) return w;           // up-to-date, e.g., file.exe, 10x
    const startOfPhrase = prev.trim() === '' || /[:—–(·|]\s*$/.test(prev);
    if (!startOfPhrase && MINOR.has(w.toLowerCase())) return w.toLowerCase();
    return w[0].toUpperCase() + w.slice(1);
  });
}
export const tc = (x: ReactNode) => (typeof x === 'string' ? titleCase(x) : x);

/** Reloads every list and figure on the page; spins briefly so the click is visible. */
export function RefreshButton() {
  const [spin, setSpin] = useState(false);
  const [at, setAt] = useState<Date | null>(null);
  return (
    <button type="button" className={`btn refresh-btn${spin ? ' spin' : ''}`} title={at ? `Refreshed at ${at.toLocaleTimeString()}` : 'Reload this page\'s data'}
      onClick={() => { refreshPage(); setAt(new Date()); setSpin(true); window.setTimeout(() => setSpin(false), 700); }}>
      <Icon name="retry" size={13} /> Refresh
    </button>
  );
}

export function PageHead({ title, desc, actions, crumbs = true, icon, refresh = true }: { title: string; desc?: ReactNode; actions?: ReactNode; crumbs?: boolean; icon?: IconName; refresh?: boolean }) {
  const { path } = useRouter();
  const nav = navFor(path);
  const glyph = icon ?? nav?.item.icon;
  const section = nav && nav.item.label !== title ? nav.item : null;
  return (
    <>
      {crumbs && (
        <div className="crumbs">
          <Link to="/">Zentriq</Link>
          {nav && nav.group !== 'Overview' && <><span>›</span><span>{nav.group}</span></>}
          {section && <><span>›</span><Link to={section.path}>{section.label}</Link></>}
          <span>›</span>
          <span aria-current="page">{title}</span>
        </div>
      )}
      <div className="page-head">
        {glyph && <span className="page-icon" aria-hidden><Icon name={glyph} size={22} /></span>}
        <div className="page-title">
          <h1>{title}</h1>
          {desc && <p>{desc}</p>}
        </div>
        <div className="actions">{refresh && <RefreshButton />}{actions}</div>
      </div>
    </>
  );
}

/** Status tones. The first five are the original ones; pending, disabled and unknown were added with the design system. */
export type Tone = 'ok' | 'warn' | 'crit' | 'info' | 'pending' | 'disabled' | 'unknown' | '';
export function Pill({ children, tone = '' }: { children: ReactNode; tone?: Tone }) {
  return (
    <span className={`pill ${tone}`}>
      <i aria-hidden="true" />
      {children}
    </span>
  );
}

export function statusTone(s: string | null | undefined): Tone {
  switch ((s ?? '').toLowerCase()) {
    case 'succeeded': case 'success': case 'completed': case 'active': case 'trial': case 'licensed': case 'healthy': case 'ok': case 'free':
      return 'ok';
    case 'running': case 'queued': case 'cancelling': case 'partial': case 'licensedgrace':
      return 'info';
    case 'failed': case 'dead': case 'denied': case 'failure': case 'trialexpired': case 'licenseexpired': case 'clockrollback': case 'disabled': case 'freeoverlimit': case 'leaseexpired': case 'supportexpired':
      return 'crit';
    case 'cancelled': case 'retired': case 'stale':
      return 'warn';
    default:
      return '';
  }
}

export function Panel({ title, sub, right, children, flush }: { title?: ReactNode; sub?: ReactNode; right?: ReactNode; children: ReactNode; flush?: boolean }) {
  return (
    <section className="panel">
      {title && (
        <div className="panel-h">
          <h3>{tc(title)}</h3>
          {sub && <span className="sub">{sub}</span>}
          {right && <div className="right">{right}</div>}
        </div>
      )}
      <div className={flush ? '' : 'panel-b'}>{children}</div>
    </section>
  );
}

export function Kpis({ items }: { items: { label: string; value: ReactNode; sub?: ReactNode; to?: string }[] }) {
  // Balanced rows: up to 6 tiles in one row, more split evenly (7-8 → 4 a row), never one tile alone on a row.
  const n = items.length;
  const cols = n <= 6 ? n : Math.ceil(n / Math.ceil(n / 6));
  return (
    <div className="kpis" style={{ '--kpi-cols': cols } as CSSProperties}>
      {items.map((k) => {
        const body = (
          <>
            <div className="l">{titleCase(k.label)}</div>
            <div className="v">{k.value}</div>
            {k.sub && <div className="s">{k.sub}</div>}
          </>
        );
        return k.to ? (
          <Link key={k.label} to={k.to} className="kpi">
            {body}
          </Link>
        ) : (
          <div key={k.label} className="kpi">
            {body}
          </div>
        );
      })}
    </div>
  );
}

export function Callout({ tone = 'info', icon = 'info', children }: { tone?: 'info' | 'warn' | 'crit' | 'ok'; icon?: IconName; children: ReactNode }) {
  return (
    <div className={`callout ${tone}`} role={tone === 'crit' ? 'alert' : undefined}>
      <Icon name={icon} />
      <div>{children}</div>
    </div>
  );
}

export function ErrorBox({ error }: { error: Error | null }) {
  if (!error) return null;
  const lic = error instanceof ApiError && error.status === 403;
  // A failed fetch() (server unreachable) is a TypeError with a browser-specific message: say what it means instead.
  const offline = !(error instanceof ApiError) && error instanceof TypeError;
  return (
    <Callout tone={lic ? 'warn' : 'crit'} icon={lic ? 'lock' : offline ? 'network' : 'alert'}>
      {lic ? 'You do not have access to this page, or the feature is not covered by the current license. ' : ''}
      {offline ? 'Cannot reach the Zentriq server. Check the network connection, then refresh the page.' : error.message}
    </Callout>
  );
}

export function Loading({ what = 'Loading' }: { what?: string }) {
  return (
    <div className="empty zq-loading" aria-busy="true" role="status">
      <span className="zq-spinner" aria-hidden="true" />
      {what}…
    </div>
  );
}

export interface Column<T> {
  key: string;
  label: ReactNode;
  render: (row: T) => ReactNode;
  className?: string;
  /** Column chooser: not shown until the viewer adds it. */
  optional?: boolean;
  /** Column chooser: always shown (selection boxes, actions). */
  fixed?: boolean;
  /** Name in the column chooser when the label is not plain text. */
  title?: string;
  /** Column filter (build 170): false hides the filter button of this column. */
  filter?: boolean;
  /** Cell alignment (design system): numbers read best right-aligned. Default left. */
  align?: 'left' | 'right' | 'center';
  /** Sorting (design system): the header becomes a sort button when the table has `onSort`. */
  sortable?: boolean;
}

/** A click on the row itself (not on a link, button or box inside it). */
const rowClick = <T,>(onRow: ((row: T) => void) | undefined, row: T) => onRow && ((e: ReactMouseEvent) => {
  if ((e.target as HTMLElement).closest('a, button, input, select, textarea, label')) return;
  onRow(row);
});

const EMPTY_VALUE = '(Empty)';
const cellValue = (s: string | undefined) => (s && s.trim() ? s : EMPTY_VALUE);
const sameTexts = (a: Record<string, string[]>, b: Record<string, string[]>) => {
  const ka = Object.keys(a), kb = Object.keys(b);
  return ka.length === kb.length && ka.every((k) => { const x = a[k], y = b[k]; return !!y && x!.length === y.length && x!.every((v, i) => v === y[i]); });
};

/** Popover of one column's values: tick the values to show; search narrows the list. */
function ColumnFilter({ label, values, selected, at, onChange, onClose }: {
  label: string; values: [string, number][]; selected: Set<string> | undefined; at: DOMRect; onChange: (next: Set<string> | undefined) => void; onClose: () => void;
}) {
  const [q, setQ] = useState('');
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const down = (e: MouseEvent) => { if (ref.current && !ref.current.contains(e.target as Node) && !(e.target as HTMLElement).closest('.th-filter')) onClose(); };
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopPropagation(); onClose(); } };
    const away = () => onClose();
    document.addEventListener('mousedown', down);
    document.addEventListener('keydown', key, true);
    window.addEventListener('resize', away);
    return () => { document.removeEventListener('mousedown', down); document.removeEventListener('keydown', key, true); window.removeEventListener('resize', away); };
  }, [onClose]);
  const all = values.map(([v]) => v);
  const isOn = (v: string) => !selected || selected.has(v);
  const set = (next: Set<string>) => onChange(next.size === all.length && all.every((v) => next.has(v)) ? undefined : next);
  const toggle = (v: string) => { const n = new Set(selected ?? all); if (n.has(v)) n.delete(v); else n.add(v); set(n); };
  const needle = q.trim().toLowerCase();
  const shown = needle ? values.filter(([v]) => v.toLowerCase().includes(needle)) : values;
  const left = Math.max(8, Math.min(at.left, window.innerWidth - 296));
  const top = Math.min(at.bottom + 4, window.innerHeight - 120);
  return (
    <div className="col-filter" ref={ref} role="dialog" aria-label={`Filter ${label}`} style={{ position: 'fixed', left, top, maxHeight: Math.max(160, window.innerHeight - top - 12) }}>
      <div className="col-filter-head">
        <b>{label}</b>
        <input className="in sm" autoFocus placeholder="Search values…" value={q} onChange={(e) => setQ(e.target.value)} aria-label={`Search ${label} values`} />
        <div className="col-filter-acts">
          <button type="button" className="link-btn" onClick={() => onChange(undefined)}>All</button>
          <button type="button" className="link-btn" onClick={() => onChange(new Set())}>None</button>
          {needle && shown.length > 0 && <button type="button" className="link-btn" onClick={() => set(new Set(shown.map(([v]) => v)))}>Only matching ({shown.length})</button>}
        </div>
      </div>
      <ul className="col-filter-list">
        {shown.slice(0, 200).map(([v, n]) => (
          <li key={v}>
            <label className="row-check">
              <input type="checkbox" checked={isOn(v)} onChange={() => toggle(v)} />
              <span className={v === EMPTY_VALUE ? 'faint' : undefined} title={v}>{v}</span>
              <small className="faint">{n}</small>
            </label>
            <button type="button" className="link-btn only" onClick={() => set(new Set([v]))} title={`Show only ${v}`}>Only</button>
          </li>
        ))}
        {shown.length === 0 && <li className="faint">No values match.</li>}
        {shown.length > 200 && <li className="faint">{shown.length - 200} more: search to narrow the list.</li>}
      </ul>
    </div>
  );
}

/**
 * A table. Every column with values gets a filter in its header (build 170): click it, tick the values to show.
 * Filters work on what each cell displays, so they apply to any list without per-page code; on paged lists they
 * filter the rows of the current page.
 */
export function DataTable<T extends { id: string | number }>({ columns, rows, empty = 'No records.', onRow, rowTitle, filters: filterable = true, loading, error, onRetry, selected, sort, onSort }: {
  columns: Column<T>[]; rows: T[]; empty?: string;
  /** Makes rows clickable (e.g. to open the details). */
  onRow?: (row: T) => void; rowTitle?: string;
  /** Column filters in the headers (default on). */
  filters?: boolean;
  /** Design system (all optional; tables that do not pass them behave as before): skeleton rows while loading the first time. */
  loading?: boolean;
  /** An error in place of the rows, with a retry action when `onRetry` is given. */
  error?: Error | null; onRetry?: () => void;
  /** Rows shown as selected (highlighted, aria-selected). */
  selected?: (row: T) => boolean;
  /** Sorting is done by the caller (often on the server): the table shows the indicator and reports header clicks. */
  sort?: { key: string; dir: 'asc' | 'desc' } | null; onSort?: (key: string) => void;
}) {
  const body = useRef<HTMLTableSectionElement>(null);
  const [texts, setTexts] = useState<Record<string, string[]>>({});
  const [active, setActive] = useState<Record<string, Set<string>>>({});
  const [open, setOpen] = useState<{ key: string; at: DOMRect } | null>(null);
  // Read what each cell displays after rendering (hidden rows too), so filters match what people see.
  useLayoutEffect(() => {
    const tb = body.current;
    if (!tb || !filterable) return;
    const next: Record<string, string[]> = {};
    tb.querySelectorAll<HTMLTableRowElement>('tr[data-k]').forEach((tr) => {
      next[tr.dataset.k!] = Array.from(tr.cells).map((td) => (td.textContent ?? '').replace(/\s+/g, ' ').trim());
    });
    setTexts((prev) => (sameTexts(prev, next) ? prev : next));
  });
  const canFilter = (c: Column<T>) => filterable && c.filter !== false && !c.fixed && c.key !== 'sel' && c.key !== 'x' && c.label !== '' && rows.length > 1;
  const valuesOf = (i: number): [string, number][] => {
    const m = new Map<string, number>();
    rows.forEach((r) => { const v = cellValue(texts[String(r.id)]?.[i]); m.set(v, (m.get(v) ?? 0) + 1); });
    return [...m.entries()].sort((a, b) => (a[0] === EMPTY_VALUE ? 1 : b[0] === EMPTY_VALUE ? -1 : b[1] - a[1] || a[0].localeCompare(b[0], undefined, { numeric: true })));
  };
  const activeKeys = Object.keys(active).filter((k) => columns.some((c) => c.key === k));
  const visible = (r: T) => activeKeys.every((k) => {
    const i = columns.findIndex((c) => c.key === k);
    const tx = texts[String(r.id)];
    return !tx || active[k]!.has(cellValue(tx[i]));
  });
  const shown = activeKeys.length ? rows.filter(visible).length : rows.length;
  const setFilter = (key: string, next: Set<string> | undefined) => setActive((a) => { const n = { ...a }; if (next) n[key] = next; else delete n[key]; return n; });
  const nameOf = (c: Column<T>) => c.title ?? (typeof c.label === 'string' ? titleCase(c.label) : c.key);
  const openCol = open ? columns.findIndex((c) => c.key === open.key) : -1;
  const alignOf = (c: Column<T>) => (c.align && c.align !== 'left' ? c.align : '');
  const cellClass = (c: Column<T>) => [c.className, alignOf(c)].filter(Boolean).join(' ') || undefined;
  const ariaSort = (c: Column<T>) => (sort && sort.key === c.key ? (sort.dir === 'asc' ? 'ascending' : 'descending') : c.sortable && onSort ? 'none' : undefined);
  const headLabel = (c: Column<T>) => (c.sortable && onSort ? (
    <button type="button" className="zq-sort" onClick={() => onSort(c.key)} aria-label={`Sort by ${nameOf(c)}`}>
      {tc(c.label)}<span className="zq-sort-i" aria-hidden="true">{sort?.key === c.key ? (sort.dir === 'asc' ? '▲' : '▼') : '▲▼'}</span>
    </button>
  ) : tc(c.label));
  const showSkeleton = !!loading && rows.length === 0 && !error;
  return (
    <div className="tbl-wrap">
      {activeKeys.length > 0 && (
        <div className="tbl-filters" role="status">
          <Icon name="filter" size={13} />
          {activeKeys.map((k) => {
            const c = columns.find((x) => x.key === k)!;
            const s = active[k]!;
            return <span key={k} className="ex-chip on">{nameOf(c)}: {s.size === 1 ? [...s][0] : `${s.size} values`}
              <button type="button" aria-label={`Remove the ${nameOf(c)} filter`} onClick={() => setFilter(k, undefined)}><Icon name="x" size={11} /></button></span>;
          })}
          <span className="muted">Showing {shown.toLocaleString()} of {rows.length.toLocaleString()}</span>
          <button type="button" className="link-btn" onClick={() => setActive({})}>Clear filters</button>
        </div>
      )}
      <table className="t">
        <thead>
          <tr>
            {columns.map((c) => (
              <th key={c.key} className={alignOf(c) || undefined} aria-sort={ariaSort(c)} scope="col">
                {canFilter(c) ? (
                  <span className="th-f">
                    {headLabel(c)}
                    <button type="button" className={`th-filter${active[c.key] ? ' on' : ''}`} aria-label={`Filter by ${nameOf(c)}`} aria-expanded={open?.key === c.key}
                      title={active[c.key] ? `Filtered: ${active[c.key]!.size} value(s)` : `Filter by ${nameOf(c)}`}
                      onClick={(e) => { const at = e.currentTarget.getBoundingClientRect(); setOpen(open?.key === c.key ? null : { key: c.key, at }); }}>
                      <Icon name="filter" size={11} />
                    </button>
                  </span>
                ) : headLabel(c)}
              </th>
            ))}
          </tr>
        </thead>
        <tbody ref={body} aria-busy={loading || undefined}>
          {error ? (
            <tr>
              <td colSpan={columns.length} className="empty-cell" role="alert">
                {error instanceof ApiError && error.status === 403 ? 'You do not have access to this list.' : error instanceof TypeError && !(error instanceof ApiError) ? 'Cannot reach the Zentriq server.' : error.message}
                {onRetry && <> <button type="button" className="link-btn" onClick={onRetry}>Try again</button></>}
              </td>
            </tr>
          ) : showSkeleton ? (
            [0, 1, 2, 3, 4].map((i) => (
              <tr key={`sk${i}`} className="t-loading" aria-hidden="true">
                {columns.map((c) => <td key={c.key}><span className="zq-skel" style={{ width: `${[70, 55, 80, 45, 65][(i + c.key.length) % 5]}%` }} /></td>)}
              </tr>
            ))
          ) : rows.length === 0 ? (
            <tr>
              <td colSpan={columns.length} className="empty-cell">
                {empty}
              </td>
            </tr>
          ) : (
            rows.map((r) => (
              <tr key={r.id} data-k={String(r.id)} hidden={activeKeys.length > 0 && !visible(r)} className={[onRow ? 'clickable' : '', selected?.(r) ? 'selrow' : ''].filter(Boolean).join(' ') || undefined}
                aria-selected={selected ? selected(r) : undefined} title={onRow ? rowTitle : undefined} onClick={rowClick(onRow, r)}
                tabIndex={onRow ? 0 : undefined} onKeyDown={onRow ? (e) => { if (e.key === 'Enter' && e.target === e.currentTarget) onRow(r); } : undefined}>
                {columns.map((c) => (
                  <td key={c.key} className={cellClass(c)}>
                    {c.render(r)}
                  </td>
                ))}
              </tr>
            ))
          )}
          {!error && rows.length > 0 && shown === 0 && (
            <tr>
              <td colSpan={columns.length} className="empty-cell">
                No rows match the filters. <button type="button" className="link-btn" onClick={() => setActive({})}>Clear filters</button>
              </td>
            </tr>
          )}
        </tbody>
      </table>
      {open && openCol >= 0 && createPortal(
        <ColumnFilter label={nameOf(columns[openCol]!)} values={valuesOf(openCol)} selected={active[open.key]} at={open.at}
          onChange={(next) => setFilter(open.key, next)} onClose={() => setOpen(null)} />,
        document.body,
      )}
    </div>
  );
}

/**
 * Page navigation. Lists show it above and below the table; the one above (<c>top</c>) appears only when there is more than
 * one page.
 */
export function Pager({ page, pageSize, total, onPage, top }: { page: number; pageSize: number; total: number; onPage: (p: number) => void; top?: boolean }) {
  const pages = Math.max(1, Math.ceil(total / pageSize));
  if (top && pages <= 1) return null;
  const from = total === 0 ? 0 : (page - 1) * pageSize + 1;
  const to = Math.min(total, page * pageSize);
  return (
    <div className={`pager${top ? ' pager-top' : ''}`} role="navigation" aria-label={top ? 'Pages (top)' : 'Pages'}>
      <span className="muted">
        {from.toLocaleString()}–{to.toLocaleString()} of {total.toLocaleString()}{pages > 1 && <> · page {page} of {pages.toLocaleString()}</>}
      </span>
      {pages > 2 && <button className="btn sm" disabled={page <= 1} onClick={() => onPage(1)} aria-label="First page">First</button>}
      <button className="btn sm" disabled={page <= 1} onClick={() => onPage(page - 1)}>
        Previous
      </button>
      <button className="btn sm" disabled={page >= pages} onClick={() => onPage(page + 1)}>
        Next
      </button>
      {pages > 2 && <button className="btn sm" disabled={page >= pages} onClick={() => onPage(pages)} aria-label="Last page">Last</button>}
    </div>
  );
}

const LABELS: Record<string, string> = {
  winrm: 'WinRM', ssh: 'SSH', snmp: 'SNMP', agent: 'Agent', smbios_uuid: 'SMBIOS UUID', mac: 'MAC address', agent_id: 'Agent ID',
  ad_object_guid: 'AD object GUID', hostname_fqdn: 'FQDN', ad: 'Active Directory', serial: 'Serial number', auth_failed: 'Credentials rejected',
  virtual: 'Virtual machine', not_collected: 'Not collected', network_device: 'Network device', virtual_host: 'Virtualization host',
};

export const fmt = {
  date: (s: string | null | undefined) => (s ? new Date(s).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }) : '—'),
  day: (s: string | null | undefined) => (s ? new Date(s).toLocaleDateString(undefined, { dateStyle: 'medium' }) : '—'),
  ago(s: string | null | undefined): string {
    if (!s) return 'never';
    const sec = Math.round((Date.now() - new Date(s).getTime()) / 1000);
    if (sec < 60) return 'just now';
    if (sec < 3600) return `${Math.round(sec / 60)} min ago`;
    if (sec < 86400) return `${Math.round(sec / 3600)} h ago`;
    return `${Math.round(sec / 86400)} d ago`;
  },
  bytes(n: number): string {
    const u = ['B', 'KB', 'MB', 'GB', 'TB'];
    let i = 0;
    while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
    return `${n.toFixed(i ? 1 : 0)} ${u[i]}`;
  },
  label: (s: string | null | undefined) => (s ? LABELS[s.toLowerCase()] ?? s.replace(/[_.]/g, ' ').replace(/\b\w/g, (c) => c.toUpperCase()) : '—'),
};
