// Building blocks of the four dashboards. They only read: no part changes a device, a policy or a licence.
import { createContext, useContext, useEffect, useId, type ReactNode } from 'react';
import { useAuth } from '../../app/auth';
import { navState } from '../../app/access';
import { navItem } from '../../app/nav';
import { filterActive, readDeviceFilter, rememberedFilter, rememberFilter, setDeviceFilter, takesDeviceFilter } from '../../app/deviceFilter';
import { Link, useRouter } from '../../app/router';
import { EmptyState, ErrorState, Skeleton, Tooltip } from '../../components/ds';
import { Icon } from '../../components/Icon';
import { CategoryChart, type ChartKind, type Slice } from '../../components/charts';
import { PageHead } from '../../components/ui';
import { DeviceFilterBar, FilterInWords, useDeviceFilter, useDrillDown, useMayFilter } from './DeviceFilterBar';
import { access, SOURCES, type SourceId, type SourceMap } from './sources';
import { DashboardProvider, useDashboardStore, type Used } from './store';

export const num = (n: number) => n.toLocaleString();
export const pct = (part: number, whole: number): number | null => (whole > 0 ? (part / whole) * 100 : null);
export const pctText = (v: number | null) => (v == null ? null : `${(Math.round(v * 10) / 10).toLocaleString()}%`);
export const plural = (n: number, one: string, many = `${one}s`) => `${num(n)} ${n === 1 ? one : many}`;

// ---- The four dashboards -----------------------------------------------------------------------------------------------

export const DASHBOARDS: { nav: string; path: string; short: string }[] = [
  { nav: 'dash-executive', path: '/dashboards/executive', short: 'Executive' },
  { nav: 'dash-operations', path: '/dashboards/operations', short: 'IT Operations' },
  { nav: 'dash-security', path: '/dashboards/security', short: 'Security & Compliance' },
  { nav: 'dash-assets', path: '/dashboards/assets', short: 'Asset Intelligence' },
];

/** The dashboards this user may open, in the order of the menu. */
export function useMyDashboards() {
  const { me, can } = useAuth();
  return DASHBOARDS.filter((d) => navState(me!.license, navItem(d.nav)!, can).state === 'open');
}

// ---- Page ---------------------------------------------------------------------------------------------------------------

function Updated() {
  const entries = useDashboardStore().active();
  const first = entries.some((e) => e.loading && e.at == null);
  const at = entries.reduce<number | null>((min, e) => (e.at == null ? min : min == null ? e.at : Math.min(min, e.at)), null);
  const failed = entries.filter((e) => e.error && !e.loading).length;
  if (entries.length === 0) return null;
  return (
    <span className="zqd-updated" role="status">
      {first ? 'Loading figures…' : at == null ? 'No figures could be loaded' : <>Updated <time dateTime={new Date(at).toISOString()}>{new Date(at).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' })}</time></>}
      {!first && failed > 0 && at != null && ` · ${plural(failed, 'area')} could not be updated`}
    </span>
  );
}

/**
 * One dashboard: title, other dashboards, last update, Refresh (in the page header), content, and what the licence or the role leaves out. `sources` are the
 * APIs of its cards; they decide whether there is anything to show.
 */
export function DashboardPageFrame({ title, desc, icon, path, sources, filters, children }: {
  title: string; desc: string; icon: Parameters<typeof Icon>[0]['name']; path: string; sources: SourceId[]; filters?: ReactNode; children: ReactNode;
}) {
  const { me, can } = useAuth();
  const mine = useMyDashboards();
  const lic = me!.license;
  const states = sources.map((s) => access(s, lic, can));
  const usable = states.includes('ok');
  const filter = useDeviceFilter(), may = useMayFilter();
  const { navigate, query } = useRouter();
  // Opened from the menu: the filter chosen on another dashboard stays.
  const keep = may && !filterActive(readDeviceFilter(query)) ? rememberedFilter(me!.id) : {};
  const resume = filterActive(keep);
  useEffect(() => { if (resume) navigate(setDeviceFilter(window.location.pathname + window.location.search, keep), true); });
  useEffect(() => { if (filterActive(filter)) rememberFilter(me!.id, filter); });   // also when a link brought it
  if (resume) return null;
  return (
    <DashboardProvider>
      <PageHead title={title} desc={desc} icon={icon} actions={<button type="button" className="btn no-print" onClick={() => window.print()}>Print / PDF</button>} />
      <div className="zqd-print-head"><h1>{title}</h1><div>{new Date().toLocaleString(undefined, { dateStyle: 'long', timeStyle: 'short' })}</div><FilterInWords /></div>
      <div className="zqd-bar">
        {mine.length > 1 && (
          <nav aria-label="Dashboards" className="zqd-tabs no-print">
            {mine.map((d) => <Link key={d.nav} to={setDeviceFilter(d.path, filter)} className={d.path === path ? 'on' : ''} aria-current={d.path === path ? 'page' : undefined}>{d.short}</Link>)}
          </nav>
        )}
        {usable && filters}
        {usable && <Updated />}
      </div>
      {usable && <DeviceFilterBar />}
      {usable ? <div className="zqd">{children}</div>
        : !lic.featuresEnabled ? <EmptyState icon="lock" title="Dashboards are not available under the current license" tone="warn">{lic.summary}</EmptyState>
          : states.includes('locked') ? <EmptyState icon="lock" title="Your license does not include the areas of this dashboard">{<LockedAreas sources={sources} />}</EmptyState>
            : <EmptyState icon="lock" title="No access">Your role does not include any area of this dashboard. Ask an administrator if you need it.</EmptyState>}
      {usable && <LeftOut sources={sources} />}
    </DashboardProvider>
  );
}

const lockedNavs = (sources: SourceId[], lic: Parameters<typeof navState>[0], can: Parameters<typeof navState>[2]) =>
  [...new Set(sources.flatMap((s) => SOURCES[s].nav))].map((n) => navItem(n)!).map((i) => ({ i, s: navState(lic, i, can) })).filter((x) => x.s.state === 'locked');

function LockedAreas({ sources }: { sources: SourceId[] }) {
  const { me, can } = useAuth();
  return <ul className="zqd-locked">{lockedNavs(sources, me!.license, can).map(({ i, s }) => (
    <li key={i.id}><Icon name="lock" size={13} /> <Link to={i.path}>{i.label}</Link> <span>{s.offer === 'Add-on' ? 'Add-on' : s.offer === 'Upgrade' ? 'Upgrade' : `${s.offer} edition`}</span></li>))}</ul>;
}

/** Areas without figures on this page: named when the licence leaves them out (as in the menu), only mentioned when the role does. */
function LeftOut({ sources }: { sources: SourceId[] }) {
  const { me, can } = useAuth();
  const locked = lockedNavs(sources, me!.license, can);
  const hidden = sources.some((s) => access(s, me!.license, can) === 'hidden');
  if (locked.length === 0 && !hidden) return null;
  return (
    <aside className="zqd-leftout no-print" aria-label="Not shown on this dashboard">
      {locked.length > 0 && <><b>Not included in your license</b><LockedAreas sources={sources} /></>}
      {hidden && <p>Some areas are not shown because your role does not include them, or because they are not installed on this server.</p>}
    </aside>
  );
}

// ---- Cards ---------------------------------------------------------------------------------------------------------------

function Info({ text, about }: { text: string; about: string }) {
  return <Tooltip content={text} placement="bottom"><button type="button" className="zqd-info no-print" aria-label={`How ${about} is calculated`}><Icon name="info" size={14} /></button></Tooltip>;
}

export type Tone = 'ok' | 'warn' | 'crit';
const TONE_TEXT: Record<Tone, string> = { ok: 'Good', warn: 'Needs attention', crit: 'Critical' };

/** Inside a card that does not follow the filter, links open their lists without it. */
const Unfiltered = createContext(false);

/** Lists of devices need the permission of the inventory, which a role with a dashboard may not have. */
function useMayOpen() { const { can } = useAuth(); return (to: string) => !to.startsWith('/assets') || can('assets.view'); }

/** Opens the list behind a figure, with the filter of the dashboard. Says so when that list cannot take the filter. */
export function DrillLink({ to, ...p }: { to: string; className?: string; 'aria-label'?: string; children: ReactNode }) {
  const drill = useDrillDown(), all = useContext(Unfiltered), on = filterActive(useDeviceFilter()), may = useMayOpen();
  if (!may(to)) return <>{p.children}</>;
  return <Link {...p} to={all ? to : drill(to)} title={on && !all && !to.startsWith('/assets/') && !takesDeviceFilter(to) ? 'This page shows all devices: it does not take the filter.' : undefined} />;
}

/** Beside a figure that cannot follow the device filter. */
const NotFiltered = () => <span className="zqd-nofilter" title="This figure is not about single devices, so the device filter does not apply to it.">Not filtered</span>;

export interface KpiProps {
  label: string; /** null: there is nothing to measure yet (never shown as 0). */ value: ReactNode | null; sub?: ReactNode; /** How it is calculated. */ info: string; to?: string; tone?: Tone; /** Words next to the colour; default: needs attention / critical. */ toneText?: string; none?: string;
  /** The figure does not follow the device filter, although its API does. */ unfiltered?: boolean;
}

/** Key figure. The whole card opens the list behind it. */
export function Kpi({ label, value, sub, info, to, tone, toneText, none = 'Nothing to measure yet', unfiltered }: KpiProps) {
  const on = filterActive(useDeviceFilter()), mark = on && !!unfiltered, link = useMayOpen()(to ?? '') && !!to;
  return (
    <Unfiltered.Provider value={mark}>
    <div className={`zqd-kpi${link ? ' link' : ''}${tone ? ` ${tone}` : ''}`}>
      <div className="zqd-kpi-h"><h3>{to ? <DrillLink to={to}>{label}</DrillLink> : label}</h3><Info text={info} about={label} /></div>
      {value == null ? <div className="zqd-none">No data</div> : <div className="zqd-v">{value}</div>}
      <div className="zqd-s">{value == null ? none : sub}</div>
      {(mark || (tone && value != null)) && <div className="zqd-f">{tone && value != null && <span className={`zqd-tone ${tone}`}><i aria-hidden="true" />{toneText ?? TONE_TEXT[tone]}</span>}{mark && <NotFiltered />}</div>}
    </div>
    </Unfiltered.Provider>
  );
}

const KpiState = ({ label, children, busy }: { label: string; children: ReactNode; busy?: boolean }) =>
  <div className="zqd-kpi" aria-busy={busy || undefined}><div className="zqd-kpi-h"><h3>{label}</h3></div>{children}</div>;

/** Key figures that come from one API: placeholders while it loads, and an error in place of the figures when it fails. */
export function KpisOf<K extends SourceId>({ from, labels, children }: { from: Used<K>; labels: string[]; children: (d: SourceMap[K]) => KpiProps[] }) {
  if (from.access !== 'ok') return null;
  if (from.data == null) {
    if (from.error && !from.loading) return <>{labels.map((l, i) => <KpiState key={l} label={l}><div className="zqd-none">Not available</div><div className="zqd-s">{i === 0 ? <>The server did not answer. <button type="button" className="link" onClick={from.retry}>Try again</button></> : 'The server did not answer.'}</div></KpiState>)}</>;
    return <>{labels.map((l) => <KpiState key={l} label={l} busy><Skeleton lines={2} /></KpiState>)}</>;
  }
  return <>{children(from.data).map((k) => <Kpi key={k.label} {...k} unfiltered={k.unfiltered || from.unfiltered} />)}</>;
}

export function KpiGrid({ children, label }: { children: ReactNode; label: string }) {
  return <section className="zqd-kpis" aria-label={label}><h2 className="sr-only">{label}</h2>{children}</section>;
}

/** A part of a dashboard with a heading. Empty parts (every card hidden) disappear through CSS. */
export function Part({ title, children, right }: { title: string; children: ReactNode; right?: ReactNode }) {
  const id = useId();
  return <section className="zqd-part" aria-labelledby={id}><div className="zqd-part-h"><h2 id={id}>{title}</h2>{right}</div><div className="zqd-grid">{children}</div></section>;
}

/** Chart or list card of one API: loading, error, not updated, and the content. */
export function Widget<K extends SourceId>({ title, from, info, sub, to, more = 'Open', wide, top, unfiltered, children }: {
  title: string; from: Used<K>; info?: string; sub?: ReactNode; to?: string; more?: string; /** Two columns; 'full': the whole row. */ wide?: boolean | 'full'; /** Above the content, also while it loads (filters). */ top?: ReactNode; /** The content does not follow the device filter, although its API does. */ unfiltered?: boolean; children: (d: SourceMap[K]) => ReactNode;
}) {
  const id = useId();
  const on = filterActive(useDeviceFilter()), mark = on && (!!unfiltered || from.unfiltered);
  if (from.access !== 'ok') return null;
  return (
    <Unfiltered.Provider value={mark}>
    <section className={`zqd-card${wide ? (wide === 'full' ? ' full' : ' wide') : ''}`} aria-labelledby={id} aria-busy={from.loading && from.data == null ? true : undefined}>
      <header><div><h3 id={id}>{title}</h3>{sub && <p>{sub}</p>}{mark && <p><NotFiltered /></p>}</div>{info && <Info text={info} about={title} />}{to && <DrillLink to={to} className="btn sm no-print" aria-label={`${more}: ${title}`}>{more}</DrillLink>}</header>
      <div className="zqd-body">
        {top}
        {from.data != null ? children(from.data) : from.error && !from.loading ? <ErrorState error={from.error} onRetry={from.retry} compact /> : <Skeleton lines={5} />}
      </div>
      {from.error && from.data != null && <footer>Not updated: the server did not answer. <button type="button" className="link" onClick={from.retry}>Try again</button></footer>}
    </section>
    </Unfiltered.Provider>
  );
}

export function Nothing({ children }: { children: ReactNode }) { return <p className="zqd-empty">{children}</p>; }

/** A chart whose bars open the list behind them. `link` returns null for a bar that has no exact list. */
export function LinkedChart({ kind, data, link, empty = 'No data yet.', unit, max }: { kind: ChartKind; data: Slice[]; link?: (s: Slice) => string | null; empty?: ReactNode; unit: string; max?: number }) {
  const { navigate } = useRouter();
  const drill = useDrillDown(), all = useContext(Unfiltered), may = useMayOpen();
  const rows = data.filter((d) => d.value > 0);
  if (rows.length === 0) return <Nothing>{empty}</Nothing>;
  return <CategoryChart kind={kind} data={rows} centerLabel={unit} max={max} onSelect={link && rows.some((r) => { const to = link(r); return to && may(to); }) ? ((s) => { const to = link(s); if (to) navigate(all ? to : drill(to)); }) : undefined} />;
}

export interface Fact { label: string; value: ReactNode; to?: string; tone?: Tone; hint?: string }
/** Figures as rows; each can open its list. */
export function Facts({ rows }: { rows: Fact[] }) {
  return <dl className="zqd-facts">{rows.map((r) => <div key={r.label}><dt>{r.to ? <DrillLink to={r.to}>{r.label}</DrillLink> : r.label}{r.hint && <small>{r.hint}</small>}</dt><dd className={r.tone ?? ''}>{r.value}</dd></div>)}</dl>;
}

export { facet, facetOf } from '../assets/facets';
