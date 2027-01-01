import { api } from '../../api/client';
import { useAuth } from '../../app/auth';
import { drillDown, exportsAll, FILTER_KEYS, filterActive, readDeviceFilter, rememberFilter, setDeviceFilter, takesDeviceFilter, type DeviceFilter, type FilterKey } from '../../app/deviceFilter';
import { useRouter } from '../../app/router';
import { refreshPage, useApi } from '../../app/useApi';
import { navState } from '../../app/access';
import { navItem } from '../../app/nav';
import { fmt } from '../../components/ui';
import { Icon } from '../../components/Icon';
import './deviceFilter.css';

interface Option { value: string; label: string; devices: number }
export interface FilterOptions { departments: Option[]; locations: Option[]; categories: Option[]; osFamilies: Option[]; os: Option[] }

const NAME: Record<FilterKey, string> = { deviceDepartment: 'Department', deviceLocation: 'Location', deviceCategory: 'Category', deviceOs: 'Operating system' };
const FAMILY: Record<string, string> = { windows: 'All Windows', linux: 'All Linux', macos: 'All macOS' };
const category = (c: string) => (c === 'iot' ? 'IoT' : fmt.label(c));

/** The filter shows attributes of devices: it needs the inventory permission, as on the server. */
export function useMayFilter() {
  const { me, can } = useAuth();
  return !!me && can('assets.view') && navState(me.license, navItem('dashboard')!, can).state === 'open' && me.license.featuresEnabled;
}

/** The filter of the dashboard that is open, or none when the user may not filter. */
export function useDeviceFilter(): DeviceFilter {
  const { query } = useRouter();
  return useMayFilter() ? readDeviceFilter(query) : {};
}
/** Links of the dashboard with its filter, where the page behind them takes it. */
export function useDrillDown() {
  const f = useDeviceFilter();
  return (to: string) => drillDown(to, f);
}

function useOptions(on: boolean) { return useApi(() => (on ? api.get<FilterOptions>('/dashboard/filters') : Promise.resolve(null)), [on]); }

function labelOf(o: FilterOptions | null, k: FilterKey, v: string): string {
  if (k === 'deviceCategory') return category(v);
  if (k === 'deviceOs') return FAMILY[v] ?? v;
  return (k === 'deviceDepartment' ? o?.departments : o?.locations)?.find((x) => x.value === v)?.label ?? (o ? 'Unknown' : '…');
}

/** Four selects above the dashboards. Every card that is about devices follows them; the others say that they do not. */
export function DeviceFilterBar() {
  const may = useMayFilter();
  const { me } = useAuth();
  const { path, navigate } = useRouter();
  const f = useDeviceFilter();
  const options = useOptions(may);
  if (!may) return null;
  const o = options.data;
  const apply = (next: DeviceFilter) => { rememberFilter(me!.id, next); navigate(setDeviceFilter(path + window.location.search, next), true); };
  const select = (k: FilterKey, rows: Option[] | undefined, label: (x: Option) => string, families?: Option[]) => {
    const v = f[k] ?? '', known = !v || [...(rows ?? []), ...(families ?? [])].some((x) => x.value === v);
    const opt = (x: Option, l: string) => <option key={x.value} value={x.value}>{l} ({x.devices.toLocaleString()})</option>;
    return (
      <label className={v ? 'on' : ''}>{NAME[k]}
        <select className="in sm" value={v} disabled={!o && !v} onChange={(e) => apply({ ...f, [k]: e.target.value || undefined })}>
          <option value="">All</option>
          {!known && <option value={v}>{labelOf(o, k, v)}</option>}
          {families && families.length > 0 && <optgroup label="Families">{families.map((x) => opt(x, FAMILY[x.value] ?? x.label))}</optgroup>}
          {families ? <optgroup label="Systems">{(rows ?? []).map((x) => opt(x, label(x)))}</optgroup> : (rows ?? []).map((x) => opt(x, label(x)))}
        </select>
      </label>
    );
  };
  return (
    <div className="zqd-devfilter" role="group" aria-label="Filter devices">
      <Icon name="filter" size={15} />
      {select('deviceDepartment', o?.departments, (x) => x.label)}
      {select('deviceLocation', o?.locations, (x) => x.label)}
      {select('deviceCategory', o?.categories, (x) => category(x.value))}
      {select('deviceOs', o?.os, (x) => x.label, o?.osFamilies)}
      {filterActive(f) && <button type="button" className="btn sm no-print" onClick={() => apply({})}>Clear filters</button>}
      {options.error && <span className="zqd-s" role="status">The filter values could not be loaded. <button type="button" className="link" onClick={options.reload}>Try again</button></span>}
    </div>
  );
}

const describe = (o: FilterOptions | null, f: DeviceFilter) => FILTER_KEYS.filter((k) => f[k]).map((k) => `${NAME[k]}: ${labelOf(o, k, f[k]!)}`).join(' · ');

/** For printing: the filter in words. */
export function FilterInWords() {
  const f = useDeviceFilter();
  const o = useOptions(filterActive(f));
  return filterActive(f) ? <div>{describe(o.data, f)}</div> : null;
}

/** On a list that was opened from a filtered dashboard: which devices it shows, and the way back to all of them. */
export function DeviceFilterNotice() {
  const { me } = useAuth();
  const { path, query, navigate } = useRouter();
  const may = useMayFilter();
  const f = readDeviceFilter(query);
  const on = may && filterActive(f) && !path.startsWith('/dashboards') && takesDeviceFilter(path + window.location.search);
  const o = useOptions(on);
  if (!on) return null;
  const clear = () => {
    const to = setDeviceFilter(path + window.location.search, {});
    window.history.replaceState(null, '', to);   // first, so that the router has no filter to keep
    rememberFilter(me!.id, {});
    navigate(to, true); refreshPage();
  };
  return (
    <div className="zqd-notice" role="status">
      <Icon name="filter" size={15} /><span>Only devices with <b>{describe(o.data, f)}</b>, as on the dashboard.{exportsAll(path) && ' Exports contain all devices.'}</span>
      <button type="button" className="btn sm" onClick={clear}>Show all devices</button>
    </div>
  );
}
