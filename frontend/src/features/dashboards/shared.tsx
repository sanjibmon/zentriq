// Cards and calculations that more than one dashboard uses, so that the same figure is always calculated the same way.
import type { KC, Overview } from '../../api/types';
import { PostureBars, type Slice } from '../../components/charts';
import { Link } from '../../app/router';
import { Icon } from '../../components/Icon';
import { fmt } from '../../components/ui';
import { deviceTypeLabel } from '../assets/deviceTypes';
import { STAGE_ORDER } from '../lifecycle/types';
import type { ExecutiveData } from './sources';
import { facet, LinkedChart, Nothing, num, pct, pctText, Widget, type Before, type KpiProps, type Tone } from './parts';
import { useSource, type Used } from './store';

export const count = (rows: KC[] | undefined, key: string) => rows?.find((r) => r.key === key)?.count ?? 0;
export const slices = (rows: KC[] | undefined, label: (k: string) => string = (k) => k, color?: (k: string) => string | undefined): Slice[] =>
  (rows ?? []).map((r) => ({ key: r.key, label: label(r.key), value: r.count, color: color?.(r.key) }));

const size = (k: string) => { const n = parseFloat(k); return Number.isNaN(n) ? Number.MAX_VALUE : /TB/i.test(k) ? n * 1024 : n; };
/** "8 GB", "1.9 TB", "12 cores" in ascending order. */
export const bySize = (rows: KC[] | undefined) => [...(rows ?? [])].sort((a, b) => size(a.key) - size(b.key));

const TYPES: Record<string, string> = { laptop: 'Laptop', desktop: 'Desktop', server: 'Physical server', virtual: 'Virtual machine', other: 'Other hardware', network_device: 'Network device', printer: 'Printer', iot: 'IoT', 'not inventoried': 'Not inventoried yet' };
/** Category of an asset (endpoint, server, network device …). */
export const categoryLabel = (c: string) => (c === 'iot' ? 'IoT' : fmt.label(c));
export const typeLabel = (t: string) => TYPES[t] ?? deviceTypeLabel(t) ?? fmt.label(t);

/** Agent health of the Dashboard and the device list: online now, seen within 7 days, offline 7 days or more, never. */
export const HEALTH: [key: string, label: string, color: string][] = [
  ['online', 'Online', 'var(--ok)'], ['stale', 'Seen in 7 days', 'var(--warn)'], ['offline', 'Offline 7+ days', 'var(--crit)'], ['never', 'Never connected', 'var(--line-strong)'],
];
export const healthSlices = (o: Overview): Slice[] => HEALTH.map(([key, label, color]) => ({ key, label, value: count(o.agentHealth, key), color }));

/** Encryption of Windows devices with inventory. Devices that do not report it count as unknown, not as unencrypted. */
export function encryption(o: Overview) {
  const r = o.posture.find((p) => p.key === 'Disk encryption');
  const total = r ? r.yes + r.no + r.unknown : 0;
  return { yes: r?.yes ?? 0, no: r?.no ?? 0, unknown: r?.unknown ?? 0, total, percent: pct(r?.yes ?? 0, total) };
}

const CONTROL_FACET: Record<string, string> = { 'Disk encryption': 'encryption', 'Firewall on': 'firewall', 'Secure Boot': 'secureboot', 'TPM present': 'tpm', 'Antivirus active': 'antivirus' };
const GOAL: Record<string, [Tone, string] | undefined> = { met: ['ok', 'Goal met'], close: ['warn', 'Close to the goal'], behind: ['crit', 'Behind the goal'] };

/** A figure of the Executive Summary: same value, goal and value of 30 days ago. Undefined when the server left it out. */
export function execKpi(d: ExecutiveData, key: string) {
  const k = d.kpis.find((x) => x.key === key);
  if (!k) return undefined;
  const unit = k.unit === '%' ? '%' as const : '' as const;
  const change: Before = { now: k.value, before: k.monthAgo, higherIsBetter: k.higherIsBetter, unit };
  return {
    value: k.value == null ? null : unit ? pctText(k.value) : num(Math.round(k.value)),
    detail: k.detail, change, tone: GOAL[k.status]?.[0], toneText: GOAL[k.status]?.[1],
    goal: k.goal ? `Goal\u00a0${k.higherIsBetter ? '≥' : '≤'}\u00a0${num(k.goal.target)}${unit}` : null,
  };
}
/** The same as a card. */
export function execCard(d: ExecutiveData, key: string, label: string, info: string, to: string): KpiProps[] {
  const k = execKpi(d, key);
  return k ? [{ label, value: k.value, sub: [k.detail, k.goal].filter(Boolean).join(' · '), none: k.detail ?? undefined, info, to, tone: k.tone, toneText: k.toneText, change: k.change }] : [];
}

/** Devices for each value of one property. The chart's "Other" opens no list: for departments and locations the server groups it differently there. */
export function FacetCard({ from, title, facetKey, rows, label, kind = 'bar', unit = 'devices', info, sub, empty, prefix }: {
  from: Used<'overview'>; title: string; facetKey: string; rows: (o: Overview) => KC[] | undefined; label?: (k: string) => string; kind?: 'bar' | 'column' | 'share'; unit?: string; info: string; sub?: string; empty?: string; prefix?: string;
}) {
  return (
    <Widget title={title} from={from} info={info} sub={sub}>
      {(o) => <LinkedChart kind={kind} unit={unit} empty={empty} data={slices(rows(o), label)} link={(s) => (s.key === 'Other' ? null : facet(facetKey, s.key, `${prefix ?? title}: ${s.label}`))} />}
    </Widget>
  );
}

const unassigned = (rows: KC[] | undefined) => !rows?.length || (rows.length === 1 && rows[0]!.key === 'Unassigned');
export const DepartmentCard = ({ from }: { from: Used<'overview'> }) =>
  <FacetCard from={from} title="Assets by department" prefix="Department" facetKey="department" rows={(o) => (unassigned(o.byDepartment) ? [] : o.byDepartment)} empty="No departments assigned yet." info="Active devices per department. Departments after the 12 largest are added up as Other." />;
export const LocationCard = ({ from }: { from: Used<'overview'> }) =>
  <FacetCard from={from} title="Assets by location" prefix="Location" facetKey="location" rows={(o) => (unassigned(o.byLocation) ? [] : o.byLocation)} empty="No locations assigned yet." info="Active devices per location. Locations after the 12 largest are added up as Other." />;
export const OsCard = ({ from }: { from: Used<'overview'> }) =>
  <FacetCard from={from} title="Operating systems" prefix="OS" facetKey="os" rows={(o) => o.byOs} info="Active devices per operating system. Systems after the 7 most used are added up as Other." />;

/** Windows security controls from the inventory: on, off, unknown. */
export function ControlsCard({ from, go }: { from: Used<'overview'>; go: (to: string) => void }) {
  return (
    <Widget title="Windows security controls" wide from={from} sub="Windows devices with an inventory" info="From the last inventory of each Windows device. Unknown means the device did not report the setting; it is not counted as off. The percentage is the share that is on, of all these devices.">
      {(o) => (o.posture.every((r) => r.yes + r.no + r.unknown === 0) ? <Nothing>No Windows inventory yet.</Nothing>
        : <PostureBars rows={o.posture} onSelect={(key, part) => go(facet(CONTROL_FACET[key]!, part, `${key}: ${part === 'yes' ? 'on' : part === 'no' ? 'off' : 'unknown'}`))} />)}
    </Widget>
  );
}

const SEVERITY: Record<string, string> = { critical: 'var(--crit)', high: '#e8590c', medium: 'var(--warn)', low: 'var(--info)', none: 'var(--line-strong)' };
export function SeverityCard({ from }: { from: Used<'vuln'> }) {
  return (
    <Widget title="Open vulnerabilities by severity" from={from} to="/vulnerabilities" sub="Findings: one vulnerability on one device" info="Findings that are open or in progress on active devices. A vulnerability found on ten devices counts ten times.">
      {(v) => <><LinkedChart kind="share" unit="open findings" empty="No open findings." data={v.bySeverity.map((r) => ({ key: r.key, label: r.key === 'none' ? 'Not rated' : fmt.label(r.key), value: r.count, color: SEVERITY[r.key] }))}
        link={(s) => `/vulnerabilities?tab=findings&severity=${encodeURIComponent(s.key)}`} />
        {v.kpi.open > 0 && <p className="zqd-note">{num(v.kpi.cves)} different vulnerabilities on {num(v.kpi.affectedAssets)} of {num(v.kpi.assets)} devices.</p>}</>}
    </Widget>
  );
}

/** Patch state of the devices that can be patched. Every device is in exactly one group. */
export const patchSlices = (p: { devices: number; scanned: number; upToDate: number; scanFailed: number; notScanned: number }): Slice[] => [
  { key: 'ok', label: 'No missing updates', value: p.upToDate, color: 'var(--ok)' },
  { key: 'missing', label: 'Updates missing', value: Math.max(0, p.scanned - p.upToDate), color: 'var(--warn)' },
  { key: 'failed', label: 'Scan failed', value: p.scanFailed, color: 'var(--crit)' },
  { key: 'none', label: 'Not scanned yet', value: p.notScanned, color: 'var(--line-strong)' },
];
export function PatchCard({ from }: { from: Used<'patch'> }) {
  return (
    <Widget title="Patch status" from={from} to="/modules/patch?tab=devices" sub="Devices with an agent that can install updates" info="Every device is in one group, from its last update scan. Updates missing includes optional updates; the patch compliance figure counts only critical and security updates.">
      {(p) => <><LinkedChart kind="share" unit="devices" empty="No device can be patched yet: it needs the Zentriq Agent." data={patchSlices(p)} link={() => '/modules/patch?tab=devices'} />
        {p.devices > 0 && <p className="zqd-note">{num(p.missingPatches)} different updates missing, {num(p.urgentPatches)} of them critical or security. {num(p.rebootPending)} devices wait for a restart.</p>}</>}
    </Widget>
  );
}

const STAGE_NAME: Record<string, string> = { planned: 'Planned', on_order: 'On order', in_stock: 'In stock', in_use: 'In use', in_maintenance: 'In maintenance', missing: 'Missing', retired: 'Retired', disposed: 'Disposed' };
export function StagesCard({ from }: { from: Used<'lifecycle'> }) {
  return (
    <Widget title="Lifecycle stages" from={from} to="/lifecycle" info="IT assets per stage of their life, disposed assets included.">
      {(l) => <LinkedChart kind="bar" unit="assets" empty="No IT assets yet." data={STAGE_ORDER.map((k) => ({ key: k, label: STAGE_NAME[k]!, value: l.stages[k] ?? 0 }))} link={(s) => `/lifecycle?tab=assets&stage=${encodeURIComponent(s.key)}`} />}
    </Widget>
  );
}

/** Newest installations found between two inventories of a device. */
export function RecentSoftware({ days = 30 }: { days?: number }) {
  const from = useSource('installedRows', { days });
  return (
    <Widget title="Recently installed software" from={from} to="/software?tab=changes" more="All changes" sub={`Last ${days} days`} info="Newest installations found between two inventories of the same device. The first inventory of a device is not a change.">
      {(c) => (c.items.length === 0 ? <Nothing>Nothing was installed in this period.</Nothing> : <ul className="zqd-feed">{c.items.map((r) => (
        <li key={r.id}><Icon name="apps" size={15} /><span><Link to={`/software?q=${encodeURIComponent(r.item)}`}>{r.item}</Link><small>{[r.newValue, r.hostname].filter(Boolean).join(' · ')}</small></span><time dateTime={r.detectedAt}>{fmt.ago(r.detectedAt)}</time></li>))}</ul>)}
    </Widget>
  );
}
