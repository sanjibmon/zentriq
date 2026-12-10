import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { api } from '../../api/client';
import type { KC, LicensingStatus, Overview, Paged, Scan } from '../../api/types';
import { useAuth } from '../../app/auth';
import { useApi } from '../../app/useApi';
import { Link, useRouter } from '../../app/router';
import { Callout, DataTable, ErrorBox, fmt, Loading, PageHead, Panel, Pill, statusTone, titleCase } from '../../components/ui';
import { useConfirm } from '../../components/Confirm';
import { Icon } from '../../components/Icon';
import { CategoryChart, CHART_KINDS, HBars, PostureBars, TrendArea, type ChartKind, type Slice } from '../../components/charts';
import { ReportWidget } from './ReportWidget';
import { deviceTypeLabel } from '../assets/deviceTypes';
import { ChangedDevices, type ChangeSummary } from '../inventory/Changes';
import { type Management, type NetworkSummary } from '../network/types';
import { total, statusLabel, type NonItSummary } from '../nonit/types';

const TYPE_LABEL: Record<string, string> = {
  laptop: 'Laptop', desktop: 'Desktop', server: 'Physical server', virtual: 'Virtual machine', other: 'Other hardware',
  network_device: 'Network device', printer: 'Printer', iot: 'IoT', 'not inventoried': 'Not inventoried yet',
};
const COVERAGE: Record<string, [string, string]> = {
  agent: ['Zentriq Agent', 'var(--ok)'], agentless: ['Agentless (credentials)', 'var(--info)'], 'discovered only': ['Discovered only — no inventory', 'var(--warn)'],
};
const HEALTH: [string, string, string][] = [
  ['online', 'Online', 'var(--ok)'], ['stale', 'Not seen recently', 'var(--warn)'],
  ['offline', 'Offline > 7 days', 'var(--crit)'], ['never', 'Never checked in', 'var(--line-strong)'],
];
const SEEN: [string, string][] = [
  ['Online now', 'var(--ok)'], ['Last 24 hours', 'var(--info)'], ['1–7 days', 'var(--warn)'], ['7–30 days', 'var(--crit)'], ['Over 30 days', 'var(--crit)'],
];
const RESULT_LABEL: Record<string, string> = {
  success: 'Inventoried', reachable_unauthenticated: 'Reachable, no credential', inventory_unavailable: 'Up, ports blocked',
  auth_failed: 'Credential rejected', inventory_failed: 'Collection failed', skipped: 'Skipped', excluded: 'Excluded', cancelled: 'Cancelled',
};
const RESULT_COLOR: Record<string, string> = { success: 'var(--ok)', reachable_unauthenticated: 'var(--warn)', inventory_unavailable: 'var(--info)', auth_failed: 'var(--crit)', inventory_failed: 'var(--crit)' };
const ORDER: Record<string, string[]> = {
  free: ['Critical (< 10% free)', 'Low (10–25% free)', 'OK (25–50% free)', 'Plenty (> 50% free)'],
};
const FREE_COLOR: Record<string, string> = { 'Critical (< 10% free)': 'var(--crit)', 'Low (10–25% free)': 'var(--warn)', 'OK (25–50% free)': 'var(--info)', 'Plenty (> 50% free)': 'var(--ok)' };
const POSTURE_FACET: Record<string, string> = { 'Disk encryption': 'encryption', 'Firewall on': 'firewall', 'Secure Boot': 'secureboot', 'TPM present': 'tpm', 'Antivirus active': 'antivirus' };

const slices = (rows: KC[], label: (k: string) => string = fmt.label, color?: (k: string) => string | undefined): Slice[] =>
  rows.map((r) => ({ key: r.key, label: label(r.key), value: r.count, color: color?.(r.key) }));
const ordered = (rows: KC[], order: string[]) => order.map((k) => ({ key: k, count: rows.find((r) => r.key === k)?.count ?? 0 }));
/** Actual sizes ("8 GB", "1.9 TB", "12 cores") in ascending order. */
const bySize = (rows: KC[]) => [...rows].sort((a, b) => size(a.key) - size(b.key));
function size(k: string) { const n = parseFloat(k); return Number.isNaN(n) ? Number.MAX_VALUE : /TB/i.test(k) ? n * 1024 : n; }

function Hero({ label, value, sub, to, meter, tone }: { label: string; value: string; sub?: string; to?: string; meter?: number; tone?: 'crit' }) {
  const body = (
    <>
      <span className="k">{titleCase(label)}</span>
      <span className="v" style={tone === 'crit' ? { color: 'var(--crit)' } : undefined}>{value}</span>
      <span className="meter" aria-hidden="true" style={meter == null ? { visibility: 'hidden' } : undefined}><i style={{ width: `${Math.min(100, Math.max(0, meter ?? 0))}%` }} /></span>
      <span className="s">{sub ?? ''}</span>
    </>
  );
  return to ? <Link to={to} className="hero-card">{body}</Link> : <div className="hero-card">{body}</div>;
}

interface SecuritySummary { distribution: { bucket: string; count: number }[]; topFailing: { rule: string; title: string; failing: number }[]; kpi: { avgScore: number | null } }
interface AccSummary { items: number; inStock: number; stockValue: number; lowStock: number; issued30d: number }
interface AccStockRow { id: string; item: string; category: string; location: string; quantity: number; reorderLevel: number; low: boolean }
interface VulnSummary { bySeverity: KC[]; aging: { bucket: string; critical: number; high: number; medium: number; low: number }[] }

// ---- Widget registry ---------------------------------------------------------------------------------------
interface WidgetDef { id: string; title: string; wide?: boolean; full?: boolean; defaultOn: boolean; description: string; chart?: ChartKind; perm?: string }
const WIDGETS: WidgetDef[] = [
  { id: 'kpi.tiles', title: 'Summary tiles', full: true, defaultOn: true, description: 'Assets, servers, endpoints, coverage, offline devices, software' },
  { id: 'assets.category', chart: 'share', title: 'Assets by category', defaultOn: true, description: 'Endpoints, servers, network devices · click to list those assets' },
  { id: 'assets.type', chart: 'bar', title: 'Device type', defaultOn: true, description: 'Laptop, desktop, physical server, virtual machine' },
  { id: 'assets.coverage', chart: 'share', title: 'How assets are inventoried', defaultOn: true, description: 'Agent, agentless or discovered only' },
  { id: 'assets.trend', title: 'Asset growth', wide: true, defaultOn: true, description: 'Active assets per day, last 30 days' },
  { id: 'assets.department', chart: 'bar', title: 'Assets by department', defaultOn: true, description: 'Devices per department / unit · click to list them' },
  { id: 'assets.location', chart: 'bar', title: 'Assets by location', defaultOn: true, description: 'Devices per office, site or floor · click to list them' },
  { id: 'accessories.stock', chart: 'bar', title: 'IT accessories in stock', defaultOn: true, description: 'Mouse, keyboard, headset… on hand by category, stock value', perm: 'accessories.view' },
  { id: 'accessories.low', title: 'IT accessories to reorder', defaultOn: true, description: 'Accessories at or below their reorder level', perm: 'accessories.view' },
  { id: 'changes.hardware', title: 'Hardware changes', wide: true, defaultOn: true, description: 'Devices whose hardware changed in the last 30 days (memory, disks, CPU, serial…)' },
  { id: 'changes.software', title: 'Software changes', wide: true, defaultOn: true, description: 'Devices with software installed, uninstalled or updated in the last 30 days' },
  { id: 'network.types', chart: 'bar', title: 'Network devices', defaultOn: true, description: 'Switches, routers, firewalls, access points · click to list them' },
  { id: 'network.management', chart: 'bar', title: 'Switch management', defaultOn: true, description: 'Managed over SNMP, web interface only, no management, unmanaged switches found behind ports' },
  { id: 'network.ports', title: 'Switch port usage', defaultOn: true, description: 'Ports in use, free and disabled; link speeds; PoE' },
  { id: 'network.attention', title: 'Network attention', defaultOn: false, description: 'Alarms, neighbours down, busy ports, unmanaged switches, port errors, high CPU' },
  { id: 'nonit.groups', chart: 'bar', title: 'Non-IT assets', defaultOn: true, description: 'Furniture, appliances, vehicles and other items by category group', perm: 'nonit.view' },
  { id: 'nonit.value', title: 'Non-IT asset value', defaultOn: true, description: 'Purchase and current value, status of the items', perm: 'nonit.view' },
  { id: 'lifecycle.warranty', chart: 'bar', title: 'Warranty Expiry', defaultOn: true, description: 'IT assets in use or in stock by warranty end, and the next to end', perm: 'lifecycle.view' },
  { id: 'nonit.due', title: 'Non-IT: coming up', defaultOn: true, description: 'Warranty, AMC, insurance and maintenance due', perm: 'nonit.view' },
  { id: 'assets.seen', chart: 'bar', title: 'Last contact / offline', defaultOn: true, description: 'Online now … offline more than 30 days' },
  { id: 'assets.offline', chart: 'bar', title: 'Devices offline', defaultOn: true, description: 'Offline more than 7, 15, 30, 60 and 90 days · click to list them' },
  { id: 'assets.os', chart: 'bar', title: 'Operating systems', wide: true, defaultOn: true, description: 'Top operating systems' },
  { id: 'security.posture', title: 'Security posture', defaultOn: true, description: 'Encryption, firewall, Secure Boot, TPM, antivirus' },
  { id: 'agents.health', chart: 'bar', title: 'Agent health', defaultOn: true, description: 'Online, not seen recently, offline, never checked in' },
  { id: 'software.top', chart: 'bar', title: 'Most installed software', defaultOn: true, description: 'Top 10 applications by devices' },
  { id: 'hw.cores', chart: 'column', title: 'Processor (cores)', defaultOn: true, description: 'Devices by number of CPU cores' },
  { id: 'hw.ram', chart: 'column', title: 'Memory (RAM)', defaultOn: true, description: 'Devices by installed memory' },
  { id: 'hw.disk', chart: 'column', title: 'Disk capacity (HDD/SSD)', defaultOn: true, description: 'Devices by total disk size' },
  { id: 'hw.free', chart: 'bar', title: 'Free disk space', defaultOn: true, description: 'Lowest free space on any volume' },
  { id: 'hw.cpu', chart: 'bar', title: 'Processor models', defaultOn: false, description: 'Top CPU models' },
  { id: 'hw.vendor', chart: 'bar', title: 'Manufacturers', defaultOn: true, description: 'Hardware vendors' },
  { id: 'scans.results', chart: 'share', title: 'Discovery results', defaultOn: true, description: 'Outcome of scans in the last 30 days' },
  { id: 'license.usage', title: 'Licensing', defaultOn: true, description: 'Trial or license and device usage' },
  { id: 'scans.recent', title: 'Recent scans', defaultOn: false, description: 'Last five scans' },
  { id: 'vuln.severity', chart: 'share', title: 'Open vulnerabilities', defaultOn: false, description: 'Software and Windows findings by severity', perm: 'vuln.view' },
  { id: 'vuln.aging', chart: 'column', title: 'Vulnerability aging', defaultOn: false, description: 'How long open findings have been open', perm: 'vuln.view' },
  { id: 'security.score', chart: 'column', title: 'Security configuration score', defaultOn: false, description: 'Windows devices per compliance score band', perm: 'security.view' },
  { id: 'security.failing', chart: 'bar', title: 'Most failed security checks', defaultOn: false, description: 'Configuration checks failing on the most devices', perm: 'security.view' },
];
/** A widget on the dashboard. Saved reports are widgets too (id "report:<id>"). */
type LayoutItem = { id: string; wide: boolean; chart?: ChartKind; reportId?: string; title?: string | null };
type Layout = LayoutItem[];
const DEFAULT_LAYOUT: Layout = WIDGETS.filter((w) => w.defaultOn).map((w) => ({ id: w.id, wide: !!w.wide, chart: w.chart }));
/** The permission a widget needs: its area's view permission (IT asset widgets: the IT asset inventory). */
const permOf = (id: string) => WIDGETS.find((w) => w.id === id)?.perm ?? 'assets.view';
interface DashboardDto {
  id: string; name: string; owned: boolean; filters?: { seenWidgets?: string[] } | null;
  widgets: { type: string; title?: string | null; width: number; settings?: { chart?: ChartKind; reportId?: string } | null }[];
}
const defFor = (it: LayoutItem): WidgetDef | undefined => it.reportId
  ? { id: it.id, title: it.title || 'Saved report', defaultOn: false, description: 'Saved report', chart: 'bar' }
  : WIDGETS.find((w) => w.id === it.id);
const toBody = (layout: Layout) => layout.map((w) => ({
  type: w.reportId ? 'report' : w.id, title: w.reportId ? (w.title ?? null) : null, width: w.wide ? 8 : 4, height: 2,
  settings: { ...(w.chart ? { chart: w.chart } : {}), ...(w.reportId ? { reportId: w.reportId } : {}) },
}));
/** Widgets added in later releases: shown once on a saved dashboard until the user saves their layout. */
const NEW_WIDGETS = ['assets.department', 'changes.hardware', 'changes.software', 'network.types', 'network.management', 'network.ports', 'nonit.groups', 'nonit.value', 'nonit.due', 'assets.location', 'accessories.stock', 'accessories.low', 'lifecycle.warranty'];
const withNew = (layout: Layout, d: DashboardDto | null): Layout => {
  const seen = d?.filters?.seenWidgets ?? [];
  const add = NEW_WIDGETS.filter((id) => !seen.includes(id) && !layout.some((w) => w.id === id));
  return add.length === 0 ? layout : [...layout, ...add.map((id) => { const w = WIDGETS.find((x) => x.id === id)!; return { id, wide: !!w.wide, chart: w.chart }; })];
};
const fromDto = (d: DashboardDto | null): Layout | null => {
  // Only a layout saved by this dashboard counts. Dashboards from earlier versions (kpi.assets, assets.byOs, …)
  // would otherwise show just the two widget types that still exist; they get the default layout instead.
  const ws = d?.widgets ?? [];
  const known = ws.length > 0 && ws.every((w) => WIDGETS.some((x) => x.id === w.type) || (w.type === 'report' && !!w.settings?.reportId));
  if (!known) return null;
  return ws.map((w) => w.type === 'report'
    ? { id: `report:${w.settings!.reportId}`, reportId: w.settings!.reportId, title: w.title, wide: w.width >= 8, chart: isKind(w.settings?.chart) ? w.settings!.chart : undefined }
    : { id: w.type, wide: w.width >= 8, chart: isKind(w.settings?.chart) ? w.settings!.chart : WIDGETS.find((x) => x.id === w.type)?.chart });
};

/** Adds a saved report to the user's own dashboard (creating it from the default layout when needed). */
export async function pinReportToDashboard(reportId: string, name: string, wide: boolean): Promise<'added' | 'present'> {
  const list = await api.get<DashboardDto[]>('/dashboards');
  const mine = list.find((d) => d.owned) ?? null;
  const layout = (() => { const l = fromDto(mine); return l ? withNew(l, mine) : DEFAULT_LAYOUT; })();
  if (layout.some((w) => w.reportId === reportId)) return 'present';
  const next = [...layout, { id: `report:${reportId}`, reportId, title: name, wide }];
  const body = { name: mine?.name ?? 'My dashboard', shared: false, filters: { seenWidgets: NEW_WIDGETS }, refreshSeconds: 60, widgets: toBody(next) };
  if (mine) await api.put(`/dashboards/${mine.id}`, body); else await api.post('/dashboards', body);
  return 'added';
}
const isKind = (k: unknown): k is ChartKind => CHART_KINDS.some(([c]) => c === k);

interface WarrantyExpiry { expired: number; d30: number; d90: number; d365: number; later: number; unknown: number; total: number;
  next: { id: string; name: string; warrantyEnd: string; days: number; provider: string | null; assignedTo: string | null }[] }

interface HighlightData {
  licenses: { products: number; shortfall: number; unlicensed: number; compliancePercent: number;
    detail: { expiring: number; expired: number; cloudIssues: number; notActivated: number; next: { name: string; endDate: string; days: number } | null } } | null;
  webapps: { apps: number; review: number; unsanctionedInUse: number; accounts: number; orphaned: number; inactive: number } | null;
}

/** Licence and web app problems at the top of the dashboard (only for users who can see those areas). */
function Highlights({ tick }: { tick: number }) {
  const { can } = useAuth();
  const h = useApi(() => api.get<HighlightData>('/sam/highlights').catch(() => null), [tick]);
  const wx = useApi(() => (can('lifecycle.view') ? api.get<WarrantyExpiry>('/lifecycle/warranty/expiry').catch(() => null) : Promise.resolve(null)), [tick]);
  const l = h.data?.licenses; const w = h.data?.webapps;
  const items: [number, string, string, 'crit' | 'warn'][] = [];
  if (wx.data) {
    if (wx.data.expired > 0) items.push([wx.data.expired, 'device(s) in use or in stock out of warranty', '/lifecycle?tab=assets&warranty=expired', 'crit']);
    if (wx.data.d30 > 0) items.push([wx.data.d30, 'warranty(ies) ending within 30 days', '/lifecycle?tab=assets&warranty=expiring', 'warn']);
  }
  if (l) {
    if (l.shortfall + l.unlicensed > 0) items.push([l.shortfall + l.unlicensed, 'software product(s) under-licensed or unlicensed', '/modules/licenses?tab=products&status=issues', 'crit']);
    if (l.detail.expired > 0) items.push([l.detail.expired, 'licence(s) expired', '/modules/licenses?tab=licenses&filter=expired', 'crit']);
    if (l.detail.expiring > 0) items.push([l.detail.expiring, 'licence(s) ending soon', '/modules/licenses?tab=licenses&filter=expiring', 'warn']);
    if (l.detail.cloudIssues > 0) items.push([l.detail.cloudIssues, 'Microsoft 365 licence problem(s)', '/modules/licenses?tab=cloud', 'crit']);
    if (l.detail.notActivated > 0) items.push([l.detail.notActivated, 'Windows / Office not activated', '/modules/licenses?tab=activation&filter=problems', 'warn']);
  }
  if (w) {
    if (w.orphaned > 0) items.push([w.orphaned, 'web app account(s) of people who left', '/modules/webapps?tab=accounts&filter=orphaned', 'crit']);
    if (w.unsanctionedInUse > 0) items.push([w.unsanctionedInUse, 'unsanctioned web app(s) in use', '/modules/webapps?tab=apps&filter=shadow', 'warn']);
    if (w.review > 0) items.push([w.review, 'new web app(s) to review', '/modules/webapps?tab=apps&status=review', 'warn']);
  }
  if (items.length === 0) return null;
  const crit = items.some((i) => i[3] === 'crit');
  return (
    <div className={`highlights ${crit ? 'crit' : 'warn'}`} role="status">
      <Icon name="alert" size={16} />
      <div className="hl-items">
        {items.map(([n, label, to, tone]) => <Link key={label} to={to} className={`hl ${tone}`}><b>{n.toLocaleString()}</b> {label}</Link>)}
        {l?.detail.next && l.detail.next.days <= 60 && <span className="hl-next">Next renewal: <b>{l.detail.next.name}</b> in {l.detail.next.days} d</span>}
      </div>
    </div>
  );
}

export function DashboardPage() {
  const { me, can } = useAuth();
  const { navigate } = useRouter();
  const confirm = useConfirm();
  const [tick, setTick] = useState(0);
  // IT asset widgets come from the overview; users without the IT inventory (for example a non-IT asset role) skip it.
  const itAssets = can('assets.view');
  const ov = useApi(() => (itAssets ? api.get<Overview>('/dashboard/overview') : Promise.resolve(null)), [tick, itAssets]);
  const lic = useApi(() => (itAssets ? api.get<LicensingStatus>('/licensing/status') : Promise.resolve(null)), [itAssets]);
  const scans = useApi(() => (itAssets ? api.get<Paged<Scan>>('/discovery/scans', { pageSize: 5 }) : Promise.resolve(null)), [tick, itAssets]);
  const dashboards = useApi(() => api.get<DashboardDto[]>('/dashboards'), []);
  const org = useApi(() => api.get<{ profile: { name?: string | null } | null }>('/organization'), []);
  const company = org.data?.profile?.name?.trim();
  const [msg, setMsg] = useState<string | null>(null);
  const [editing, setEditing] = useState(false);
  useEffect(() => { const t = setInterval(() => setTick((x) => x + 1), 60000); return () => clearInterval(t); }, []);

  const mine = dashboards.data?.find((d) => d.owned) ?? null;
  const saved: Layout | null = useMemo(() => { const l = fromDto(mine); return l ? withNew(l, mine) : null; }, [mine]);
  // Only the widgets of areas the user may see; saved reports only when their data source is allowed (the report list
  // contains only those).
  const pinned = (saved ?? []).some((w) => w.reportId);
  const usable = useApi(() => (pinned && can('reports.view') ? api.get<{ id: string }[]>('/reports') : Promise.resolve([] as { id: string }[])), [pinned]);
  const usableIds = new Set((usable.data ?? []).map((r) => r.id));
  const layout = (saved ?? DEFAULT_LAYOUT).filter((w) => (w.reportId ? usableIds.has(w.reportId) : can(permOf(w.id))));
  const wantsVulns = layout.some((w) => w.id.startsWith('vuln.')) && can('vuln.view');
  const vulns = useApi(() => (wantsVulns ? api.get<VulnSummary>('/vulnerabilities/overview') : Promise.resolve(null)), [tick, wantsVulns]);
  const wantsChanges = layout.some((w) => w.id.startsWith('changes.'));
  const changes = useApi(() => (wantsChanges ? api.get<ChangeSummary>('/inventory/changes/summary', { days: 30 }) : Promise.resolve(null)), [tick, wantsChanges]);
  const wantsNetwork = layout.some((w) => w.id.startsWith('network.'));
  const net = useApi(() => (wantsNetwork ? api.get<NetworkSummary>('/network/summary') : Promise.resolve(null)), [tick, wantsNetwork]);
  const wantsNonIt = layout.some((w) => w.id.startsWith('nonit.'));
  const wantsAcc = layout.some((w) => w.id.startsWith('accessories.'));
  const acc = useApi(() => (wantsAcc ? Promise.all([api.get<AccSummary>('/accessories/summary'), api.get<AccStockRow[]>('/accessories/stock')]) : Promise.resolve(null)), [tick, wantsAcc]);
  const nonit = useApi(() => (wantsNonIt ? api.get<NonItSummary>('/nonit/summary') : Promise.resolve(null)), [tick, wantsNonIt]);
  const wantsWarranty = layout.some((w) => w.id === 'lifecycle.warranty') && can('lifecycle.view');
  const warranty = useApi(() => (wantsWarranty ? api.get<WarrantyExpiry>('/lifecycle/warranty/expiry') : Promise.resolve(null)), [tick, wantsWarranty]);
  const wantsSecurity = layout.some((w) => w.id.startsWith('security.') && w.id !== 'security.posture') && can('security.view');
  const sec = useApi(() => (wantsSecurity ? api.get<SecuritySummary>('/security/overview') : Promise.resolve(null)), [tick, wantsSecurity]);

  const o = ov.data;
  const k = o?.kpi;
  const pctOf = (a: number, b: number) => (b ? Math.round((a / b) * 100) : 0);
  const go = (facet: string, value: string, label: string) => navigate(`/assets?facet=${encodeURIComponent(facet)}&value=${encodeURIComponent(value)}&label=${encodeURIComponent(label)}`);

  async function collectAll() {
    if (!(await confirm({ title: 'Collect inventory now from every asset?', confirmLabel: 'Collect now', message: 'Agents report at their next check-in; assets without an agent are scanned agentlessly with your stored credentials.' }))) return;
    try { setMsg((await api.post<{ message: string }>('/assets/collect', { all: true })).message); } catch (e) { setMsg(e instanceof Error ? e.message : String(e)); }
  }
  async function saveLayout(next: Layout) {
    const body = { name: mine?.name ?? 'My dashboard', shared: false, filters: { seenWidgets: NEW_WIDGETS }, refreshSeconds: 60, widgets: toBody(next) };
    try {
      if (mine) await api.put(`/dashboards/${mine.id}`, body); else await api.post('/dashboards', body);
      dashboards.reload();
      setEditing(false);
      setMsg('Dashboard layout saved.');
    } catch (e) {
      // Keep the dialog open and say why (e.g. the server is older than this console).
      throw e;   // shown in the dialog, which stays open
    }
  }

  function render(id: string, chart: ChartKind = 'bar'): ReactNode {
    const fromOverview = permOf(id) === 'assets.view' && !id.startsWith('network.') && !id.startsWith('changes.');
    if (fromOverview && (!o || !k)) return null;
    return renderArea(id, chart);
  }

  function renderArea(id: string, chart: ChartKind = 'bar'): ReactNode {
    // Overview data is there for every widget that uses it (checked above).
    const o = ov.data!; const k = o?.kpi as Overview['kpi'];
    const C = (data: Slice[], onSelect?: (s: Slice) => void, opts: { centerLabel?: string; color?: string; max?: number } = {}) =>
      <CategoryChart kind={chart} data={data} onSelect={onSelect} {...opts} />;
    switch (id) {
      case 'vuln.severity': {
        if (!can('vuln.view')) return <div className="chart-empty">You do not have access to vulnerability data.</div>;
        const v = vulns.data;
        if (!v) return <div className="chart-empty">Loading…</div>;
        const SEV: Record<string, string> = { critical: 'var(--crit)', high: '#e8590c', medium: 'var(--warn)', low: 'var(--info)', none: 'var(--line-strong)' };
        return C(v.bySeverity.map((r) => ({ key: r.key, label: fmt.label(r.key), value: r.count, color: SEV[r.key] })),
          (s) => navigate(`/vulnerabilities?tab=findings&severity=${encodeURIComponent(s.key)}`), { centerLabel: 'open' });
      }
      case 'vuln.aging': {
        if (!can('vuln.view')) return <div className="chart-empty">You do not have access to vulnerability data.</div>;
        const v = vulns.data;
        if (!v) return <div className="chart-empty">Loading…</div>;
        return C(v.aging.map((b) => ({ key: b.bucket, label: b.bucket, value: b.critical + b.high + b.medium + b.low })),
          () => navigate('/vulnerabilities?tab=findings&sort=age'), { centerLabel: 'open' });
      }
      case 'network.types':
      case 'network.management':
      case 'network.ports':
      case 'network.attention': {
        const v = net.data;
        if (!v) return <div className="chart-empty">{net.error ? net.error.message : 'Loading…'}</div>;
        if (v.devices === 0) return <div className="chart-empty">No network devices yet. <Link to="/discovery?new=1">Scan your network</Link> with an SNMP credential.</div>;
        const toNet = (q: string) => () => navigate(`/network?${q}`);
        if (id === 'network.types')
          return C(Object.entries(v.byType).sort((a, b) => b[1] - a[1]).map(([t, n]) => ({ key: t, label: deviceTypeLabel(t) ?? fmt.label(t), value: n })),
            (sl) => navigate(`/network?tab=devices&type=${encodeURIComponent(sl.key)}`), { centerLabel: 'devices' });
        if (id === 'network.management')
          return C([
            { key: 'snmp', label: 'Managed (SNMP)', value: v.switchesManaged, color: 'var(--ok)' },
            { key: 'web', label: 'Web interface only', value: v.switchesWebOnly, color: 'var(--warn)' },
            { key: 'none', label: 'No management found', value: v.switchesNoManagement, color: 'var(--line-strong)' },
            { key: 'unmanaged', label: 'Unmanaged (behind ports)', value: v.unmanagedSuspected, color: 'var(--crit)' },
          ], (sl) => (sl.key === 'unmanaged' ? navigate('/network?tab=unmanaged') : navigate(`/network?tab=devices&type=switch&management=${sl.key as Management}`)), { centerLabel: 'switches' });
        if (id === 'network.ports') {
          const free = v.portsTotal - v.portsUp - v.portsAdminDown;
          return (
            <div className="stack-v">
              <div className="big-stat"><b>{pctOf(v.portsUp, v.portsTotal)}%</b> <span className="muted">of {v.portsTotal.toLocaleString()} switch ports in use</span></div>
              <HBars data={[
                { key: 'up', label: 'In use (up)', value: v.portsUp, color: 'var(--ok)' },
                { key: 'down', label: 'Free (not connected)', value: Math.max(0, free), color: 'var(--info)' },
                { key: 'disabled', label: 'Disabled', value: v.portsAdminDown, color: 'var(--line-strong)' },
              ]} max={Math.max(1, v.portsTotal)} onSelect={(sl) => navigate(`/network?tab=ports&filter=${sl.key}`)} />
              <div className="faint" style={{ fontSize: 12 }}>
                {Object.entries(v.speeds).filter(([sp]) => sp !== 'unknown').map(([sp, n]) => `${n} at ${sp}`).join(' · ') || 'No link speeds yet'}
                {v.poeBudgetWatts > 0 ? ` · PoE ${v.poeUsedWatts} of ${v.poeBudgetWatts} W` : ''}
              </div>
            </div>
          );
        }
        const items: [string, number, string, string][] = [
          ['Fan / power / temperature alarms', v.componentsBad ?? 0, 'tab=devices', 'var(--crit)'],
          ['Routing neighbours down', v.peersDown ?? 0, 'tab=devices', 'var(--crit)'],
          ['Busy ports (≥ 70 %)', v.busyPorts ?? 0, 'tab=ports&filter=busy', 'var(--warn)'],
          ['Suspected unmanaged switches', v.unmanagedSuspected, 'tab=unmanaged', 'var(--warn)'],
          ['Ports with errors', v.portsWithErrors, 'tab=ports&filter=errors', 'var(--crit)'],
          ['Ports at half duplex', v.portsHalfDuplex, 'tab=ports&filter=halfduplex', 'var(--warn)'],
          ['Devices with CPU ≥ 80%', v.highCpu, 'tab=devices', 'var(--crit)'],
          ['Devices not seen 7+ days', v.staleDevices, 'tab=devices', 'var(--warn)'],
          ['Switches without SNMP management', v.switchesWebOnly + v.switchesNoManagement, 'tab=unmanaged', 'var(--info)'],
        ];
        return <HBars data={items.map(([label, n, , color]) => ({ key: label, label, value: n, color }))} onSelect={(sl) => toNet(items.find((x) => x[0] === sl.key)![2])()} />;
      }
      case 'assets.location': {
        const rows = o.byLocation ?? [];
        if (rows.length === 0 || (rows.length === 1 && rows[0]!.key === 'Unassigned'))
          return <div className="chart-empty">No locations assigned yet. Select devices in IT Asset Inventory and choose <b>Department / location</b>.</div>;
        return C(slices(rows, (k) => k), (s) => go('location', s.key, `Location: ${s.label}`), { centerLabel: 'assets' });
      }
      case 'accessories.stock':
      case 'accessories.low': {
        if (!acc.data) return <div className="chart-empty">{acc.error ? acc.error.message : 'Loading…'}</div>;
        const [sum, stock] = acc.data;
        if (sum.items === 0) return <div className="chart-empty">No IT accessories yet. <Link to="/accessories">Add accessories and receive stock</Link>.</div>;
        if (id === 'accessories.stock') {
          const byCat = new Map<string, number>();
          for (const r of stock) byCat.set(r.category, (byCat.get(r.category) ?? 0) + r.quantity);
          return (
            <div className="stack-v">
              <div className="big-stat"><b>{sum.inStock.toLocaleString()}</b> <span className="muted">in stock · {total(sum.stockValue)} value · {sum.issued30d.toLocaleString()} issued in 30 days</span></div>
              {C([...byCat.entries()].sort((a, b) => b[1] - a[1]).map(([k, n]) => ({ key: k, label: k, value: n })), () => navigate('/accessories'), { centerLabel: 'in stock' })}
            </div>
          );
        }
        const low = stock.filter((r) => r.low).sort((a, b) => a.quantity - b.quantity);
        return low.length === 0 ? <div className="chart-empty">Nothing to reorder: every accessory is above its reorder level.</div> : (
          <div className="mini-list">
            {low.slice(0, 8).map((r) => (
              <div key={r.id} className="mi" onClick={() => navigate('/accessories?tab=stock&low=1')}>
                <span><b>{r.item}</b> <span className="faint">{r.location}</span></span>
                <span className="r"><span className={`stock-qty ${r.quantity === 0 ? 'out' : 'low'}`}>{r.quantity}</span> <span className="faint">/ {r.reorderLevel}</span></span>
              </div>
            ))}
          </div>
        );
      }
      case 'lifecycle.warranty': {
        const v = warranty.data;
        if (!v) return <div className="chart-empty">{warranty.error ? warranty.error.message : 'Loading…'}</div>;
        if (v.total === 0) return <div className="chart-empty">No IT assets in use or in stock.</div>;
        return (
          <div className="stack-v">
            {C([
              { key: 'expired', label: 'Expired', value: v.expired, color: 'var(--crit)' },
              { key: 'expiring', label: 'Within 30 days', value: v.d30, color: '#e8590c' },
              { key: 'expiring90', label: '31–90 days', value: v.d90, color: 'var(--warn)' },
              { key: 'active', label: '3–12 months', value: v.d365, color: 'var(--ok)' },
              { key: 'later', label: 'More than a year', value: v.later, color: '#2b8a3e' },
              { key: 'none', label: 'Unknown', value: v.unknown, color: 'var(--faint)' },
            ], (sl) => navigate(`/lifecycle?tab=assets&warranty=${sl.key === 'expiring90' ? 'expiring' : sl.key === 'later' ? 'active' : sl.key}`), { centerLabel: 'devices' })}
            {v.next.length > 0 && <div className="mini-list">
              {v.next.slice(0, 5).map((u) => (
                <div key={u.id} className="mi" onClick={() => navigate(`/lifecycle/assets/${u.id}`)}>
                  <span><b>{u.name}</b> <span className="faint">{[u.provider, u.assignedTo].filter(Boolean).join(' · ')}</span></span>
                  <span className="r faint">{u.days} d</span>
                </div>
              ))}
            </div>}
          </div>
        );
      }
      case 'nonit.groups':
      case 'nonit.value':
      case 'nonit.due': {
        const v = nonit.data;
        if (!v) return <div className="chart-empty">{nonit.error ? nonit.error.message : 'Loading…'}</div>;
        if (v.total === 0) return <div className="chart-empty">No non-IT assets yet. <Link to="/non-it">Add items or upload the Excel form</Link>.</div>;
        if (id === 'nonit.groups')
          return C(v.byGroup.map((g) => ({ key: g.key, label: g.key, value: g.count })), () => navigate('/non-it'), { centerLabel: 'assets' });
        if (id === 'nonit.value')
          return (
            <div className="stack-v">
              <div className="big-stat"><b>{total(v.purchaseValue)}</b> <span className="muted">purchase value · {total(v.currentValue)} today</span></div>
              <HBars data={v.byStatus.map((x) => ({ key: x.key, label: statusLabel(x.key), value: x.count }))} onSelect={(sl) => navigate(`/non-it?tab=assets&status=${sl.key}`)} />
            </div>
          );
        return v.upcoming.length === 0 ? <div className="chart-empty">Nothing due in the next 90 days.</div> : (
          <div className="mini-list">
            {v.upcoming.slice(0, 8).map((u, i) => (
              <div key={i} className="mi" onClick={() => navigate(`/non-it?id=${u.id}`)}>
                <span><b>{u.name}</b> <span className="faint">{u.what}</span></span>
                <span className="r faint">{new Date(`${u.date}T00:00:00`).toLocaleDateString(undefined, { day: 'numeric', month: 'short' })}</span>
              </div>
            ))}
          </div>
        );
      }
      case 'assets.department': {
        const rows = o.byDepartment ?? [];
        if (rows.length === 0 || (rows.length === 1 && rows[0]!.key === 'Unassigned'))
          return <div className="chart-empty">No departments assigned yet. Select assets in IT Asset Inventory and choose <b>Assign department</b>.</div>;
        return C(slices(rows, (k) => k), (s) => go('department', s.key, `Department: ${s.label}`), { centerLabel: 'assets' });
      }
      case 'changes.hardware':
      case 'changes.software': {
        const v = changes.data;
        if (!v) return <div className="chart-empty">Loading…</div>;
        const hw = id === 'changes.hardware';
        return (
          <>
            <div className="faint" style={{ fontSize: 12, marginBottom: 6 }}>
              {hw ? `${v.kpi.hardware} change(s) on ${v.kpi.hardwareDevices} device(s)` : `${v.kpi.installed} installed · ${v.kpi.uninstalled} uninstalled · ${v.kpi.updated} updated · ${v.kpi.windowsUpdates} Windows updates on ${v.kpi.softwareDevices} device(s)`} — last 30 days ·{' '}
              <Link to={hw ? '/hardware?tab=changes' : '/software?tab=changes'}>All changes</Link>
            </div>
            <ChangedDevices compact rows={hw ? v.hardwareDevices : v.softwareDevices} empty={hw ? 'No hardware changes in the last 30 days.' : 'No software changes in the last 30 days.'} />
          </>
        );
      }
      case 'security.score':
      case 'security.failing': {
        if (!can('security.view')) return <div className="chart-empty">You do not have access to security configuration data.</div>;
        const v = sec.data;
        if (!v) return <div className="chart-empty">Loading…</div>;
        if (id === 'security.score') {
          const BAND: Record<string, string> = { '0–49': 'var(--crit)', '50–69': '#e8590c', '70–89': 'var(--warn)', '90–100': 'var(--ok)' };
          const rows = v.distribution;
          if (rows.length === 0) return <div className="chart-empty">No devices assessed yet.</div>;
          return C(rows.map((b) => ({ key: b.bucket, label: b.bucket, value: b.count, color: BAND[b.bucket] })), () => navigate('/security?tab=devices'),
            { centerLabel: v.kpi.avgScore != null ? `avg ${v.kpi.avgScore}` : 'devices' });
        }
        if (v.topFailing.length === 0) return <div className="chart-empty">No failing checks.</div>;
        return C(v.topFailing.map((r) => ({ key: r.rule, label: `${r.rule} ${r.title}`, value: r.failing })), (s) => navigate(`/security?tab=checks&rule=${encodeURIComponent(s.key)}`),
          { centerLabel: 'devices' });
      }
      case 'kpi.tiles':
        return (
          <div className="dash-hero">
            <Hero label="Assets" value={k.assets.toLocaleString()} sub={`+${k.newLast7} in the last 7 days`} to="/assets" />
            <Hero label="Servers" value={k.servers.toLocaleString()} sub={`${k.virtual} virtual machines in total`} to="/assets?category=server" />
            <Hero label="Endpoints" value={k.endpoints.toLocaleString()} sub="laptops and desktops" to="/assets?category=endpoint" />
            <Hero label="Network & other" value={k.networkDevices.toLocaleString()} sub="switches, printers, IoT" to="/assets?category=network_device" />
            <Hero label="Inventory coverage" value={`${pctOf(k.inventoried, k.assets)}%`} meter={pctOf(k.inventoried, k.assets)} sub={`${k.inventoried} of ${k.assets} with hardware & software`} to="/assets?inventory=missing" />
            <Hero label="Agent coverage" value={`${pctOf(k.withAgent, k.assets)}%`} meter={pctOf(k.withAgent, k.assets)} sub={`${k.agentsOnline} of ${k.agents} agents online`} to="/assets?agent=without" />
            <Hero label="Offline 7+ days" value={(k.offline7 ?? 0).toLocaleString()} tone={(k.offline7 ?? 0) > 0 ? 'crit' : undefined} sub="no agent check-in, scan or inventory" to="/assets?offlineDays=7" />
            <Hero label="Software" value={k.softwareTitles.toLocaleString()} sub={`${k.softwareInstalls.toLocaleString()} installations`} to="/software" />
          </div>
        );
      case 'assets.category':
        return C(slices(o.byCategory), (s) => navigate(`/assets?category=${encodeURIComponent(s.key)}`), { centerLabel: 'assets' });
      case 'assets.type':
        return C(slices(o.byType, (t) => TYPE_LABEL[t] ?? deviceTypeLabel(t) ?? fmt.label(t)), (s) => go('type', s.key, `Type: ${s.label}`), { centerLabel: 'devices' });
      case 'assets.coverage':
        return C(slices(o.coverage, (c) => COVERAGE[c]?.[0] ?? c, (c) => COVERAGE[c]?.[1]), (s) => go('coverage', s.key, `Inventoried by: ${s.label}`), { centerLabel: 'assets' });
      case 'assets.trend':
        return <TrendArea points={o.trend.map((t) => ({ label: new Date(t.day).toLocaleDateString(undefined, { day: 'numeric', month: 'short' }), total: t.total, added: t.new }))} />;
      case 'assets.seen':
        return C(SEEN.map(([key, color]) => ({ key, label: key === 'Online now' ? 'Online now' : key === 'Last 24 hours' ? 'Last 24 hours' : `Offline ${key}`, value: o.seen.find((r) => r.key === key)?.count ?? 0, color })),
          (s) => go('seen', s.key, `Last contact: ${s.label}`), { centerLabel: 'assets' });
      case 'assets.offline': {
        // Build 169: cumulative (a device offline 40 days counts in 7, 15 and 30).
        const tones = ['var(--warn)', 'var(--warn)', 'var(--crit)', 'var(--crit)', 'var(--crit)'];
        const rows = o.offline ?? [7, 15, 30, 60, 90].map((days) => ({ days, count: (k as unknown as Record<string, number | undefined>)[`offline${days}`] ?? 0 }));
        return C(rows.map((r, i) => ({ key: String(r.days), label: `More than ${r.days} days`, value: r.count, color: tones[i] })),
          (s) => navigate(`/assets?offlineDays=${s.key}`), { centerLabel: 'devices', max: Math.max(1, k.assets) });
      }
      case 'assets.os':
        return C(slices(o.byOs, (x) => x), (s) => go('os', s.key, `OS: ${s.label}`), { centerLabel: 'assets' });
      case 'security.posture':
        return <PostureBars rows={o.posture} onSelect={(key, part) => go(POSTURE_FACET[key]!, part, `${key}: ${part === 'yes' ? 'compliant' : part === 'no' ? 'not compliant' : 'unknown'}`)} />;
      case 'agents.health': {
        const total = o.agentHealth.reduce((a, r) => a + r.count, 0);
        const online = o.agentHealth.find((r) => r.key === 'online')?.count ?? 0;
        return total === 0 ? <div className="chart-empty">No agents yet. <Link to="/agents">Deploy the agent</Link>.</div> : (
          <div className="stack-v">
            <div className="big-stat"><b>{pctOf(online, total)}%</b> <span className="muted">of {total} agents online</span></div>
            {C(HEALTH.map(([key, label, color]) => ({ key, label, value: o.agentHealth.find((r) => r.key === key)?.count ?? 0, color })),
              (s) => go('health', s.key, `Agent: ${s.label}`), { max: total, centerLabel: 'agents' })}
          </div>
        );
      }
      case 'software.top':
        return C(slices(o.topSoftware, (x) => x), (s) => navigate(`/software?q=${encodeURIComponent(s.key)}`), { centerLabel: 'installs' });
      case 'hw.cores':
        return C(slices(bySize(o.cores), (x) => x), (s) => go('cores', s.key, `Processor: ${s.label}`), { centerLabel: 'devices' });
      case 'hw.cpu':
        return C(slices(o.cpu, (x) => x), (s) => go('cpu', s.key, `CPU: ${s.label}`), { centerLabel: 'devices' });
      case 'hw.ram':
        return C(slices(bySize(o.ram), (x) => x), (s) => go('ram', s.key, `Memory: ${s.label}`), { centerLabel: 'devices' });
      case 'hw.disk':
        return C(slices(bySize(o.disk), (x) => x), (s) => go('disk', s.key, `Disk capacity: ${s.label}`), { centerLabel: 'devices' });
      case 'hw.free':
        return C(slices(ordered(o.free, ORDER.free!), (x) => x, (x) => FREE_COLOR[x]), (s) => go('free', s.key, `Free disk: ${s.label}`), { centerLabel: 'devices' });
      case 'hw.vendor':
        return C(slices(o.byManufacturer, (x) => x), (s) => go('vendor', s.key, `Manufacturer: ${s.label}`), { centerLabel: 'devices' });
      case 'scans.results':
        return C(slices(o.scanResults, (r) => RESULT_LABEL[r] ?? fmt.label(r), (r) => RESULT_COLOR[r]), () => navigate('/discovery'), { centerLabel: 'results' });
      case 'license.usage':
        return lic.data ? (
          <div className="stack-v">
            <div><Pill tone={statusTone(lic.data.mode)}>{fmt.label(lic.data.mode)}</Pill> <span className="muted">{lic.data.summary}</span></div>
            <HBars data={lic.data.usage.filter((u) => u.metric !== false && (u.limit != null || u.billable > 0)).map((u) => ({ key: u.workload, label: `${u.title || fmt.label(u.workload)}${u.limit != null ? ` (used of ${u.limit} entitled)` : ' (used)'}`, value: u.billable }))}
              max={Math.max(1, ...lic.data.usage.filter((u) => u.metric !== false).map((u) => u.limit ?? u.billable))} onSelect={() => navigate('/licensing')} />
          </div>
        ) : <ErrorBox error={lic.error} />;
      case 'scans.recent':
        return scans.data ? (
          <DataTable rows={scans.data.items} empty="No scans yet." columns={[
            { key: 'n', label: 'Scan', render: (r) => <b>{r.name || `Scan #${r.number}`}</b> },
            { key: 's', label: 'Status', render: (r) => <Pill tone={statusTone(r.status)}>{fmt.label(r.status)}</Pill> },
            { key: 't', label: 'Started', render: (r) => fmt.ago(r.startedAt ?? r.createdAt) },
          ]} />
        ) : null;
      default:
        return null;
    }
  }

  const sub: Record<string, string> = {
    'assets.type': 'From hardware inventory', 'assets.trend': 'Green bars = newly discovered', 'security.posture': 'Windows devices · click a colour to list devices',
    'assets.seen': 'Online = agent checked in (45 min); otherwise last scan or inventory', 'assets.offline': 'No agent check-in, scan or inventory for that long', 'agents.health': 'Online = checked in within 45 min; not seen recently = up to 7 days', 'hw.free': 'Lowest free space on any volume', 'scans.results': `${k?.scans30 ?? 0} scans in the last 30 days`,
    'network.types': net.data ? `${net.data.devices} device(s) · ${net.data.links} LLDP/CDP links` : '',
    'network.management': 'Switches by how they can be managed', 'network.ports': 'Ethernet ports of managed switches and routers',
  };
  const links: Record<string, ReactNode> = {
    'agents.health': <Link to="/agents" className="btn sm">Agents</Link>, 'software.top': <Link to="/software" className="btn sm">All software</Link>,
    'scans.results': <Link to="/discovery" className="btn sm">Scans</Link>, 'license.usage': <Link to="/licensing" className="btn sm">Details</Link>,
    'scans.recent': <Link to="/discovery" className="btn sm">All scans</Link>,
    'accessories.stock': <Link to="/accessories" className="btn sm">Open</Link>, 'accessories.low': <Link to="/accessories?tab=stock&low=1" className="btn sm">All</Link>,
    'lifecycle.warranty': <Link to="/lifecycle?tab=contracts" className="btn sm">Warranty</Link>, 'nonit.groups': <Link to="/non-it" className="btn sm">Open</Link>, 'nonit.due': <Link to="/non-it?tab=assets&due=maintenance" className="btn sm">All</Link>,
    'network.types': <Link to="/network" className="btn sm">Network Inventory</Link>, 'network.ports': <Link to="/network?tab=ports" className="btn sm">Port map</Link>,
    'network.management': <Link to="/network?tab=unmanaged" className="btn sm">Unmanaged</Link>, 'network.attention': <Link to="/network" className="btn sm">Open</Link>,
  };

  return (
    <>
      <PageHead title={company ? `${company} Dashboard` : 'Dashboard'} desc={`Welcome back, ${me?.displayName ?? ''}`} crumbs={false}
        actions={<>
          <button className="btn" onClick={() => setEditing(true)}>Customize</button>
          {can('scans.run') && <button className="btn" onClick={() => void collectAll()}>Collect inventory now</button>}
          {can('scans.run') && <Link to="/discovery?new=1" className="btn primary">New scan</Link>}
        </>} />
      {msg && <Callout icon="info">{msg}</Callout>}
      <Highlights tick={tick} />
      <ErrorBox error={ov.error} />
      {itAssets && (!o || !k) ? <Loading /> : layout.length === 0 ? <Callout icon="info">Nothing to show for your role yet. <b>Customize</b> to add widgets or saved reports.</Callout> : (
        <>
          <div className="dash-grid">
            {layout.map((item) => {
              const { id, wide, chart } = item;
              const def = defFor(item);
              if (!def) return null;
              if (def.full) return <div key={id} className="dash-full">{render(id)}</div>;
              if (item.reportId) return (
                <div key={id} className={`dash-tile${wide ? ' dash-wide' : ''}`}>
                  <Panel title={def.title} sub="Saved report" right={<Link to={`/reports/${item.reportId}`} className="btn sm">Open</Link>}>
                    <ReportWidget reportId={item.reportId} chart={chart} tick={tick} />
                  </Panel>
                </div>
              );
              return (
                <div key={id} className={`dash-tile${wide ? ' dash-wide' : ''}`}>
                  <Panel title={def.title} sub={sub[id]} right={links[id]} flush={id === 'scans.recent'}>{render(id, chart ?? def.chart)}</Panel>
                </div>
              );
            })}
          </div>
          <p className="faint" style={{ fontSize: 12 }}>{o ? `Updated ${fmt.ago(o.generatedAt)} · ` : ''}refreshes every minute.</p>
        </>
      )}
      {editing && <CustomizeDialog layout={layout} allowed={(id) => can(permOf(id))} onClose={() => setEditing(false)} onSave={saveLayout} />}
    </>
  );
}

function CustomizeDialog({ layout, allowed, onClose, onSave }: { layout: Layout; allowed: (id: string) => boolean; onClose: () => void; onSave: (l: Layout) => Promise<void> }) {
  // Visible widgets in their order, then the hidden ones.
  const [items, setItems] = useState<(LayoutItem & { on: boolean })[]>(() => [
    ...layout.map((l) => ({ ...l, chart: l.chart ?? defFor(l)?.chart, on: true })),
    ...WIDGETS.filter((w) => allowed(w.id) && !layout.some((l) => l.id === w.id)).map((w) => ({ id: w.id, wide: !!w.wide, chart: w.chart, on: false })),
  ]);
  const [drag, setDrag] = useState<number | null>(null);
  const [busy, setBusy] = useState(false);
  const move = (from: number, to: number) => setItems((xs) => {
    if (to < 0 || to >= xs.length) return xs;
    const copy = [...xs];
    const [x] = copy.splice(from, 1);
    copy.splice(to, 0, x!);
    return copy;
  });
  const set = (i: number, patch: Partial<{ on: boolean; wide: boolean; chart: ChartKind }>) => setItems((xs) => xs.map((x, j) => (j === i ? { ...x, ...patch } : x)));
  const [error, setError] = useState<string | null>(null);
  const reports = useApi(() => api.get<{ id: string; name: string; definition?: unknown }[]>('/reports'), []);
  const addable = (reports.data ?? []).filter((r) => !items.some((x) => x.reportId === r.id));
  async function save(next: Layout) {
    setBusy(true); setError(null);
    try { await onSave(next); } catch (e) { setError(e instanceof Error ? e.message : String(e)); } finally { setBusy(false); }
  }

  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="cz-title">
      <div className="modal-card" style={{ width: 'min(640px, 100%)' }}>
        <header><h2 id="cz-title">Customize dashboard</h2></header>
        <div className="body form-v">
          {error && <Callout tone="crit" icon="alert">The layout was not saved: {error}</Callout>}
          <small className="muted">Tick the charts you want, choose how each is drawn (share bar, bar, column or pie), drag them (or use the arrows) to change the order, and choose which ones are wide. Saved reports can be added as charts too. Saved for your account.</small>
          {/* Build 169: the saved-report picker sits above the list (always visible); an added report goes to the top. */}
          <label className="cz-add">
            <span>Add a Saved Report</span>
            <select className="in" value="" disabled={addable.length === 0} onChange={(e) => {
              const r = addable.find((x) => x.id === e.target.value);
              if (r) setItems((xs) => [{ id: `report:${r.id}`, reportId: r.id, title: r.name, wide: false, chart: 'bar' as ChartKind, on: true }, ...xs]);
            }}>
              <option value="">{reports.loading ? 'Loading reports…' : addable.length === 0 ? 'No other saved reports' : 'Choose a report…'}</option>
              {addable.map((r) => <option key={r.id} value={r.id}>{r.name}</option>)}
            </select>
          </label>
          <ul className="cz-list">
            {items.map((it, i) => {
              const def = defFor(it)!;
              return (
                <li key={it.id} draggable onDragStart={() => setDrag(i)} onDragOver={(e) => e.preventDefault()} onDrop={() => { if (drag != null) move(drag, i); setDrag(null); }}
                  className={it.on ? '' : 'off'}>
                  <span className="grip" aria-hidden="true">⋮⋮</span>
                  <label className="row-check" style={{ flex: 1 }}>
                    <input type="checkbox" checked={it.on} onChange={(e) => set(i, { on: e.target.checked })} />
                    <span><b>{def.title}</b><br /><small className="muted">{def.description}</small></span>
                  </label>
                  {def.chart && (
                    <select className="in sm" aria-label={`Chart type for ${def.title}`} value={it.chart ?? def.chart} disabled={!it.on} onChange={(e) => set(i, { chart: e.target.value as ChartKind })}>
                      {CHART_KINDS.map(([k, l]) => <option key={k} value={k}>{l}</option>)}
                    </select>
                  )}
                  {!def.full && <label className="row-check" title="Wide: spans two columns"><input type="checkbox" checked={it.wide} disabled={!it.on} onChange={(e) => set(i, { wide: e.target.checked })} /> Wide</label>}
                  <button type="button" className="btn sm" aria-label={`Move ${def.title} up`} disabled={i === 0} onClick={() => move(i, i - 1)}>↑</button>
                  <button type="button" className="btn sm" aria-label={`Move ${def.title} down`} disabled={i === items.length - 1} onClick={() => move(i, i + 1)}>↓</button>
                </li>
              );
            })}
          </ul>
        </div>
        <footer>
          <button type="button" className="btn" style={{ marginRight: 'auto' }} disabled={busy} onClick={() => void save(DEFAULT_LAYOUT)}>Reset to default</button>
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="button" className="btn primary" disabled={busy || !items.some((x) => x.on)} onClick={() => void save(items.filter((x) => x.on).map(({ id, wide, chart, reportId, title }) => ({ id, wide, chart, reportId, title })))}>{busy ? 'Saving…' : 'Save'}</button>
        </footer>
      </div>
    </div>
  );
}
