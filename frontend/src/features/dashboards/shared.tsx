// Cards and calculations that more than one dashboard uses, so that the same figure is always calculated the same way.
import type { KC, Overview } from '../../api/types';
import { PostureBars, type Slice } from '../../components/charts';
import { Link } from '../../app/router';
import { Icon } from '../../components/Icon';
import { fmt } from '../../components/ui';
import { deviceTypeLabel } from '../assets/deviceTypes';
import { STAGE_ORDER } from '../lifecycle/types';
import type { ExecutiveData, SecurityProblems } from './sources';
import { kcSlice } from '../assets/facets';
import { DrillLink, facet, facetOf, Facts, KpisOf, LinkedChart, Nothing, num, pct, pctText, plural, Widget, type KpiProps } from './parts';
import { useSource, type Used } from './store';

export const count = (rows: KC[] | undefined, key: string) => rows?.find((r) => r.key === key)?.count ?? 0;
export const slices = (rows: KC[] | undefined, label: (k: string) => string = (k) => k, color?: (k: string) => string | undefined): Slice[] =>
  (rows ?? []).map((r) => kcSlice(r, label, color));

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
/** A figure of the Executive Summary: the same value, without its goal and history, which are only shown there. */
export function execCard(d: ExecutiveData, key: string, label: string, info: string, to: string, unfiltered?: boolean): KpiProps[] {
  const k = d.kpis.find((x) => x.key === key);   // the server leaves out what the user may not see
  return k ? [{ label, value: k.value == null ? null : k.unit === '%' ? pctText(k.value) : num(Math.round(k.value)), sub: k.detail, none: k.detail ?? undefined, info, to, unfiltered }] : [];
}

/** Devices for each value of one property. */
export function FacetCard({ from, title, facetKey, rows, label, kind = 'bar', unit = 'devices', info, sub, empty, prefix }: {
  from: Used<'overview'>; title: string; facetKey: string; rows: (o: Overview) => KC[] | undefined; label?: (k: string) => string; kind?: 'bar' | 'column' | 'share'; unit?: string; info: string; sub?: string; empty?: string; prefix?: string;
}) {
  return (
    <Widget title={title} from={from} info={info} sub={sub}>
      {(o) => <LinkedChart kind={kind} unit={unit} empty={empty} data={slices(rows(o), label)} link={(s) => facetOf(facetKey, s, prefix ?? title)} />}
    </Widget>
  );
}

const unassigned = (rows: KC[] | undefined) => !rows?.length || (rows.length === 1 && rows[0]!.key === 'Unassigned');
export const DepartmentCard = ({ from }: { from: Used<'overview'> }) =>
  <FacetCard from={from} title="Assets by department" prefix="Department" facetKey="department" rows={(o) => (unassigned(o.byDepartment) ? [] : o.byDepartment)} empty="No departments assigned yet." info="Active devices per department. Departments after the 12 largest are added up as All others. Devices without one are Unassigned." />;
export const LocationCard = ({ from }: { from: Used<'overview'> }) =>
  <FacetCard from={from} title="Assets by location" prefix="Location" facetKey="location" rows={(o) => (unassigned(o.byLocation) ? [] : o.byLocation)} empty="No locations assigned yet." info="Active devices per location. Locations after the 12 largest are added up as All others. Devices without one are Unassigned." />;
export const OsCard = ({ from }: { from: Used<'overview'> }) =>
  <FacetCard from={from} title="Operating systems" prefix="OS" facetKey="os" rows={(o) => o.byOs} info="Active devices per operating system. Systems after the 7 most used are added up as All others." />;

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

// ---- Devices with security problems (phase 3.1) -----------------------------------------------------------------------------
const AREAS = 'Each device counts once, however many problems it has. The reasons and what was left out are in the card "Devices with security problems".';
export function ProblemsKpi({ from }: { from: Used<'problems'> }) {
  if (from.data && from.data.affected == null) return null;
  return (
    <KpisOf from={from} labels={['Devices with security problems']}>
      {(p) => [{ label: 'Devices with security problems', value: p.checked ? num(p.affected!) : null, sub: `${pctText(pct(p.affected!, p.checked ?? 0))} of ${num(p.checked ?? 0)} devices`, none: 'No devices yet', to: '/assets?securityProblem=any',
        tone: p.affected! > 0 ? 'warn' : undefined, info: `Different active devices with at least one security problem. ${AREAS}` }]}
    </KpisOf>
  );
}
export function ProblemsCard({ from, wide = true }: { from: Used<'problems'>; wide?: boolean | 'full' }) {
  if (from.data && from.data.affected == null) return null;
  const out = (p: SecurityProblems, why: string) => p.leftOut.filter((x) => x.why === why).map((x) => x.label).join(', ');
  return (
    <Widget title="Devices with security problems" from={from} wide={wide} to="/assets?securityProblem=any" more="All affected devices" sub={from.data?.checked ? `${num(from.data.affected!)} of ${num(from.data.checked)} active devices` : undefined}
      info="A device with several problems is in several rows, so the rows add up to more than the number of devices. “Only this” counts the devices that would have no problem left if this one were solved.">
      {(p) => (p.affected === 0 ? <Nothing>No device has a problem in the areas that are checked.</Nothing> : <>
        <div className="zqd-tbl" role="group" aria-label="Table" tabIndex={0}><table><thead><tr><th>Reason</th><th className="n">Devices</th><th className="n">Only this</th></tr></thead><tbody>
          {p.reasons.map((r) => <tr key={r.key}><td>{r.devices > 0 ? <DrillLink to={`/assets?securityProblem=${r.key}`}>{r.label}</DrillLink> : r.label}<small className="zqd-def">{r.definition}</small></td><td className="n">{num(r.devices)}</td><td className="n">{num(r.onlyReason)}</td></tr>)}
        </tbody></table></div>
        <p className="zqd-note">{p.byReasons.map((n, i) => (n > 0 ? `${plural(n, 'device')} with ${plural(i + 1, 'reason')}` : '')).filter(Boolean).join(' · ')}</p>
        {p.leftOut.length > 0 && <p className="zqd-note">Not checked, so the figure can be higher: {[out(p, 'license') && `${out(p, 'license')} (not in your license)`, out(p, 'permission') && `${out(p, 'permission')} (not in your role)`].filter(Boolean).join('; ')}.</p>}</>)}
    </Widget>
  );
}

// ---- USB policy coverage (phase 3.1) --------------------------------------------------------------------------------------------
/** What the policy says and what the devices prove are two different things, so they are two charts. */
export function UsbCard({ from }: { from: Used<'usb'> }) {
  const list = (state: string) => `/assets?usbPolicy=${state}`;
  return (
    <Widget title="USB policy coverage" wide from={from} to="/security-pack/usb?tab=policy" more="Policies" sub={from.data ? `${num(from.data.coverage.devices)} devices that can control USB drives` : undefined}
      info="Windows devices whose agent can control USB drives, by the policy that applies to them: the one of their device group, or the one for all devices. Enabled: the policy reports, allows reading only, or blocks. A policy on its own does not prove that it works, so enforcement is shown separately.">
      {({ coverage: c }) => (c.devices === 0 ? <Nothing>No device with a Security Pack agent yet.{c.unsupported > 0 && ` ${plural(c.unsupported, 'Windows device')} cannot control USB drives.`}</Nothing> : <>
        <LinkedChart kind="share" unit="devices" data={[
          { key: 'enabled', label: 'Enabled', value: c.enabled, color: 'var(--ok)' }, { key: 'disabled', label: 'Switched off', value: c.disabled, color: 'var(--warn)' }, { key: 'notconfigured', label: 'Not configured', value: c.notConfigured, color: 'var(--line-strong)' },
        ]} link={(s) => list(s.key)} />
        <p className="zqd-note">Enabled: {num(c.block)} block, {num(c.readonly)} read-only, {num(c.audit)} report only.{c.unsupported > 0 && <> <DrillLink to={list('unsupported')}>{plural(c.unsupported, 'more Windows device')}</DrillLink> cannot control USB drives.</>}</p>
        {c.enabled > 0 && <><h4 className="zqd-h4">Enforcement on the {num(c.enabled)} enabled devices</h4><Facts rows={[
          { label: 'Proven', value: num(c.enforced), to: list('enforced'), tone: c.enforced ? 'ok' as const : undefined, hint: 'The device reported that it applied the current policy to a USB drive' },
          { label: 'Failed', value: num(c.failed), to: list('failed'), tone: c.failed ? 'crit' as const : undefined, hint: 'The last attempt to apply the current policy failed' },
          { label: 'Received, not proven', value: num(c.unproven), to: list('unproven'), hint: 'No USB drive was connected since the policy last changed' },
          { label: 'Waiting for the policy', value: num(c.waiting), to: list('waiting'), tone: c.waiting ? 'warn' as const : undefined, hint: 'The device has not fetched the current policy' },
          { label: 'Report only', value: num(c.monitoring), to: list('monitoring'), hint: 'Nothing to enforce' },
        ]} /></>}</>)}
    </Widget>
  );
}
