import { useEffect, useState } from 'react';
import { api } from '../../api/client';
import type { Asset, Paged } from '../../api/types';
import { useAuth } from '../../app/auth';
import { readDeviceFilter } from '../../app/deviceFilter';
import { Link, useRouter } from '../../app/router';
import { useSticky } from '../../app/sticky';
import { useApi } from '../../app/useApi';
import { Callout, DataTable, ErrorBox, fmt, PageHead, Pager, Panel, Pill, statusTone, type Column, type Tone } from '../../components/ui';
import { Icon } from '../../components/Icon';
import { useConfirm } from '../../components/Confirm';
import { DeployAgentDialog } from './DeployAgentDialog';
import { useDepartments } from '../departments/Departments';
import { AssignOrgDialog, ManageOrgDialog, useLocations } from '../locations/Locations';
import { useColumns } from '../../components/columns';
import { AddDeviceDialog, DeviceTypeSelect, DuplicatesDialog, useDeleteDevices, useDuplicates } from './DeviceManagement';
import { deviceTypeLabel } from './deviceTypes';
import { loadBrowse, saveBrowse } from './browse';

const CATEGORIES = ['endpoint', 'server', 'virtual_host', 'network_device', 'printer', 'iot', 'other'];
const AGENT: Record<string, [string, Tone]> = { online: ['Online', 'ok'], stale: ['Not seen recently', 'warn'], offline: ['Offline', 'crit'], never: ['Never checked in', ''] };

export function typeLabel(a: { chassis?: string | null; category: string; isVirtual?: boolean | null; deviceType?: string | null; deviceTypeManual?: boolean }) {
  if (a.deviceTypeManual && deviceTypeLabel(a.deviceType)) return deviceTypeLabel(a.deviceType)!;
  if (a.isVirtual || a.chassis === 'virtual') return 'Virtual machine';
  if (deviceTypeLabel(a.deviceType)) return deviceTypeLabel(a.deviceType)!;
  if (a.chassis === 'server') return 'Physical server';
  return a.chassis ? fmt.label(a.chassis) : fmt.label(a.category);
}

function Ips({ list, primary }: { list?: string[] | null; primary?: string | null }) {
  const all = list && list.length > 0 ? list : primary ? [primary] : [];
  if (all.length === 0) return <span className="muted">—</span>;
  return <span className="mono" title={all.join('\n')}>{all[0]}{all.length > 1 && <span className="muted"> +{all.length - 1}</span>}</span>;
}

/** "Online" for agents that checked in recently, otherwise how long the device has been out of contact. */
export function Availability({ a, long }: { a: Asset; long?: boolean }) {
  const last = a.lastContactAt ?? a.lastSeenAt;
  const days = a.offlineDays ?? Math.floor((Date.now() - new Date(last).getTime()) / 86400000);
  const when = fmt.date(last);
  if (a.online) return <span title={`Agent checked in ${when}`}><Pill tone="ok">Online</Pill></span>;
  // An agent that missed its check-ins: connection lost, show when the server last heard from it.
  if (days < 1 && a.agentId && a.online === false) return <span title={`Last contact ${when} (agent checks in every ${a.agentCheckinMinutes ?? '?'} min)`}><Pill tone="warn">No contact</Pill> <span className="faint">{fmt.ago(last)}</span></span>;
  if (days < 1) return <span title={when}>{fmt.ago(last)}</span>;
  const tone: Tone = days >= 30 ? 'crit' : days >= 7 ? 'crit' : 'warn';
  return (
    <span title={`Last contact ${when}${a.agentId ? ' (agent)' : ' (scan or inventory)'}`} className="offline-days">
      <Pill tone={tone}>Offline {days} day{days === 1 ? '' : 's'}</Pill>{long && <span className="muted"> · since {fmt.day(last)}</span>}
    </span>
  );
}

/** Whether the Zentriq Agent is installed on the device: its version, or how the device is collected without it. */
function AgentCell({ a }: { a: Asset }) {
  if (!a.agentId) return <span title="No Zentriq Agent on this device; inventory comes from scans"><Pill>Not installed</Pill></span>;
  const tip = [`Zentriq Agent${a.agentVersion ? ` ${a.agentVersion}` : ''}`, a.agentEnrolledAt && `installed ${fmt.date(a.agentEnrolledAt)}`, a.agentHealth && AGENT[a.agentHealth]?.[0].toLowerCase()].filter(Boolean).join(' · ');
  return <span title={tip}><Pill tone="ok">Installed</Pill>{a.agentVersion && <>{' '}<div className="faint mono" style={{ fontSize: 11.5 }}>{a.agentVersion}</div></>}</span>;
}

/** Names of the filters that the dashboards set (SecurityProblems.cs and UsbCoverage.cs on the server). */
const PROBLEM: Record<string, string> = { any: 'any', vuln_critical: 'critical vulnerability', vuln_high: 'high vulnerability', vuln_exploited: 'exploited vulnerability', config: 'insecure configuration', patch: 'urgent update missing', encryption: 'disk not encrypted', firewall: 'firewall off', antivirus: 'no active antivirus', admins: 'administrators to remove' };
const USB_POLICY: Record<string, string> = { enabled: 'enabled', disabled: 'switched off', notconfigured: 'not configured', audit: 'report only', readonly: 'read-only', block: 'block', enforced: 'enforcement proven', failed: 'enforcement failed', unproven: 'received, not proven', monitoring: 'report only', waiting: 'waiting for the policy', unsupported: 'not supported by the device' };

export function AssetsPage() {
  const { query } = useRouter();
  const { can } = useAuth();
  const confirm = useConfirm();
  const [q, setQ] = useSticky('AssetsPage.AssetsPage.q', '', 'q');
  const [search, setSearch] = useSticky('AssetsPage.AssetsPage.search', '', 'q');
  const [category, setCategory] = useSticky('AssetsPage.AssetsPage.category', '', 'category');
  const [deviceType, setDeviceType] = useSticky('AssetsPage.AssetsPage.deviceType', '', 'deviceType');
  const [adding, setAdding] = useState(false);
  const [showDups, setShowDups] = useState(false);
  const dups = useDuplicates();
  const deleteDevices = useDeleteDevices();
  const [department, setDepartment] = useSticky('AssetsPage.AssetsPage.department', '', 'department');
  const [location, setLocation] = useSticky('AssetsPage.AssetsPage.location', '', 'location');
  const locs = useLocations();
  const [assign, setAssign] = useState(false);
  const [manageDeps, setManageDeps] = useState(false);
  const deps = useDepartments();
  const [status, setStatus] = useSticky('AssetsPage.AssetsPage.status', '', 'status');
  const [agent, setAgent] = useSticky('AssetsPage.AssetsPage.agent', '', 'agent');
  const [inventory, setInventory] = useSticky('AssetsPage.AssetsPage.inventory', '', 'inventory');
  // From the dashboards: whether "Other" is a name or the sum of the smaller values, devices by security problem, and by USB policy.
  const [rest, setRest] = useState(query.get('rest') ?? '');
  const [problem, setProblem] = useState(query.get('securityProblem') ?? '');
  const [usb, setUsb] = useState(query.get('usbPolicy') ?? '');
  const device = readDeviceFilter(query), deviceKey = JSON.stringify(device);
  const [facet, setFacet] = useState<{ facet: string; value: string; label: string } | null>(
    query.get('facet') && query.get('value') != null ? { facet: query.get('facet')!, value: query.get('value')!, label: query.get('label') ?? `${query.get('facet')}: ${query.get('value')}` } : null);
  const [offline, setOffline] = useSticky('AssetsPage.AssetsPage.offline', '', 'offlineDays');
  // Back from a device page: stay on the page of the list that Previous / Next reached.
  const [page, setPage] = useState(() => {
    const b = loadBrowse('/assets');
    const now = { q: search, category, deviceType, department, location, status, agent, inventory, facet: facet?.facet, value: facet?.value, rest: facet ? rest : '', securityProblem: problem, usbPolicy: usb, ...device, offlineDays: offline, sort: offline ? 'offline' : 'hostname' };
    return b && JSON.stringify(b.params) === JSON.stringify(now) ? b.page : 1;
  });
  const [picked, setPicked] = useState<string[]>([]);
  const [msg, setMsg] = useState<{ tone: 'info' | 'crit'; text: string } | null>(null);
  const [deploy, setDeploy] = useState(false);
  const [busy, setBusy] = useState(false);
  const pageSize = 50;
  // Availability (online / no contact) changes within seconds for agents with a live connection.
  const [refresh, setRefresh] = useState(0);
  useEffect(() => { const t = setInterval(() => { if (!document.hidden) setRefresh((x) => x + 1); }, 30000); return () => clearInterval(t); }, []);
  const listParams = { q: search, category, deviceType, department, location, status, agent, inventory, facet: facet?.facet, value: facet?.value, rest: facet ? rest : '', securityProblem: problem, usbPolicy: usb, ...device, offlineDays: offline, sort: offline ? 'offline' : 'hostname' };
  const data = useApi(() => api.get<Paged<Asset>>('/assets', { ...listParams, page, pageSize }), [search, category, deviceType, department, location, status, agent, inventory, facet, rest, problem, usb, deviceKey, offline, page, refresh]);
  // Remember this list, so a device opened from it can step to the previous and next device.
  useEffect(() => {
    if (data.data) saveBrowse({ path: '/assets', params: listParams, page, pageSize, total: data.data.total }, data.data.items);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- listParams is rebuilt from the filters each render
  }, [data.data]);
  const settings = useApi(() => (can('settings.manage') ? api.get<Record<string, unknown>>('/system/settings') : Promise.resolve(null)), []);
  const rows = data.data?.items ?? [];
  const showV6 = rows.some((r) => r.ipv6 != null) || settings.data?.['display.show_ipv6'] === true;
  const allPicked = rows.length > 0 && rows.every((r) => picked.includes(r.id));

  async function collect(all: boolean) {
    const n = picked.length;
    if (!(await confirm({ title: `Collect inventory now from ${all ? 'every active device' : `${n} asset(s)`}?`, confirmLabel: 'Collect now', message: (all ? 'This is not limited to the devices in the list. ' : '') + 'Assets with an agent report at their next check-in; the others are collected agentlessly with your stored credentials (a scan is started).' }))) return;
    setBusy(true); setMsg(null);
    try {
      const r = await api.post<{ message: string }>('/assets/collect', all ? { all: true } : { assetIds: picked });
      setMsg({ tone: 'info', text: r.message });
      setPicked([]);
    } catch (e) { setMsg({ tone: 'crit', text: e instanceof Error ? e.message : String(e) }); } finally { setBusy(false); }
  }
  async function toggleV6(on: boolean) {
    await api.put('/system/settings/display.show_ipv6', { value: on });
    settings.reload(); data.reload();
  }
  const reset = () => { setPage(1); setPicked([]); };
  async function remove() {
    try {
      const m = await deleteDevices(picked, rows.find((r) => r.id === picked[0])?.hostname ?? undefined);
      if (m) { setMsg({ tone: 'info', text: m }); setPicked([]); data.reload(); dups.reload(); }
    } catch (e) { setMsg({ tone: 'crit', text: e instanceof Error ? e.message : String(e) }); }
  }

  const allColumns: Column<Asset>[] = [
          ...(can('scans.run') || can('assets.manage') ? [{
            key: 'sel', label: <input type="checkbox" className="row-sel" aria-label="Select all on this page" checked={allPicked} onChange={(e) => setPicked(e.target.checked ? rows.map((r) => r.id) : [])} />,
            render: (r: Asset) => <input type="checkbox" className="row-sel" aria-label={`Select ${r.hostname ?? r.ip}`} checked={picked.includes(r.id)} onChange={(e) => setPicked((p) => e.target.checked ? [...p, r.id] : p.filter((x) => x !== r.id))} />,
          }] : []),
          { key: 'h', label: 'Hostname', render: (r) => <><Link to={`/assets/${r.id}`}><b>{r.hostname ?? r.ip ?? '—'}</b></Link>{r.fqdn && r.fqdn.toLowerCase() !== r.hostname?.toLowerCase() && <div className="faint" style={{ fontSize: 11.5 }}>{r.fqdn}</div>}</> },
          { key: 'ip', label: 'IPv4 address', render: (r) => <Ips list={r.ipv4} primary={r.ip?.includes('.') ? r.ip : null} /> },
          ...(showV6 ? [{ key: 'ip6', label: 'IPv6 address', render: (r: Asset) => <Ips list={r.ipv6} /> }] : []),
          { key: 'dep', label: 'Department', render: (r) => r.department ?? <span className="muted">—</span> },
          { key: 'loc', label: 'Location', render: (r) => r.location ?? <span className="muted">—</span> },
          { key: 'u', label: 'Logged-on user', render: (r) => r.loggedOnUser ? <span title={r.loggedOnUser}>{r.loggedOnUser}</span> : <span className="muted">—</span> },
          { key: 't', label: 'Type', render: (r) => typeLabel(r) },
          { key: 'os', label: 'Operating system', render: (r) => r.osName ?? fmt.label(r.osFamily) },
          { key: 'ag', label: 'Agent', render: (r) => <AgentCell a={r} /> },
          { key: 'inv', label: 'Inventory', render: (r) => <span title={r.lastInventoryAt ? `${fmt.label(r.inventorySource)} · ${fmt.date(r.lastInventoryAt)}` : undefined}><Pill tone={r.inventoryStatus === 'success' ? 'ok' : r.inventoryStatus === 'not_collected' ? '' : 'warn'}>{fmt.label(r.inventoryStatus)}</Pill></span> },
          { key: 'ls', label: 'Last contact', render: (r) => <><Availability a={r} />{r.agentHealth && !r.online && <div className="faint" style={{ fontSize: 11.5 }}>Agent: {AGENT[r.agentHealth]![0].toLowerCase()}</div>}</> },
          ...(status ? [{ key: 'st', label: 'Status', render: (r: Asset) => <Pill tone={statusTone(r.status)}>{fmt.label(r.status)}</Pill> }] : []),
          { key: 'cat', label: 'Category', optional: true, render: (r) => fmt.label(r.category) },
          { key: 'man', label: 'Manufacturer', optional: true, render: (r) => r.manufacturer ?? <span className="muted">—</span> },
          { key: 'mod', label: 'Model', optional: true, className: 'wrap', render: (r) => r.model ?? <span className="muted">—</span> },
          { key: 'sn', label: 'Serial number', optional: true, render: (r) => r.serialNumber ? <span className="mono">{r.serialNumber}</span> : <span className="muted">—</span> },
          { key: 'own', label: 'Owner', optional: true, render: (r) => r.ownerName ?? <span className="muted">—</span> },
          { key: 'crit', label: 'Criticality', optional: true, render: (r) => r.criticality },
          { key: 'src', label: 'Found by', optional: true, render: (r) => fmt.label(r.source) },
          { key: 'first', label: 'First seen', optional: true, render: (r) => <span title={fmt.date(r.firstSeenAt)}>{fmt.day(r.firstSeenAt)}</span> },
  ];
  const { columns, chooser } = useColumns('assets', allColumns);

  return (
    <>
      <PageHead title="IT Asset Inventory"
        actions={<>
          {can('assets.manage') && <button className="btn" onClick={() => setAdding(true)}>Add device</button>}
          <button className="btn" onClick={() => setShowDups(true)}>Duplicates{dups.data ? ` (${dups.data.devices})` : ''}</button>
          <button className="btn" onClick={() => setManageDeps(true)}>Departments &amp; locations</button>
          {can('assets.manage') && picked.length > 0 && <button className="btn" onClick={() => setAssign(true)}>Department / location ({picked.length})</button>}
          {can('assets.manage') && picked.length > 0 && <button className="btn danger" onClick={() => void remove()}>Delete ({picked.length})</button>}
          {can('agents.manage') && <button className="btn" onClick={() => setDeploy(true)}>Deploy agent</button>}
          {can('scans.run') && (picked.length > 0
            ? <button className="btn primary" disabled={busy} onClick={() => void collect(false)}>Collect inventory now ({picked.length})</button>
            : <button className="btn primary" disabled={busy || !data.data?.total} onClick={() => void collect(true)}>Collect inventory now (all)</button>)}
        </>} />
      {msg && <Callout tone={msg.tone} icon={msg.tone === 'crit' ? 'alert' : 'info'}>{msg.text}</Callout>}
      <form className="toolbar-2" onSubmit={(e) => { e.preventDefault(); reset(); setSearch(q); }}>
        <div className="toolbar-row toolbar-main">
        <input className="in grow" placeholder="Search hostname, IP, logged-on user, serial, OS or owner…" value={q} onChange={(e) => { setQ(e.target.value); if (!e.target.value.trim()) { reset(); setSearch(''); } }} aria-label="Search assets" />
        <button className="btn" type="submit"><Icon name="search" size={13} /> Search</button>
        {chooser}
        {can('settings.manage') && settings.data && (
          <label className="row-check" title="Show IPv6 addresses in the inventory (System Settings › Display)">
            <input type="checkbox" checked={settings.data['display.show_ipv6'] === true} onChange={(e) => void toggleV6(e.target.checked)} /> IPv6
          </label>
        )}
        </div>
        <div className="toolbar-filters" aria-label="Filters">
        <select className="in" value={category} onChange={(e) => { reset(); setCategory(e.target.value); }} aria-label="Category">
          <option value="">All categories</option>
          {CATEGORIES.map((c) => <option key={c} value={c}>{fmt.label(c)}</option>)}
        </select>
        <DeviceTypeSelect value={deviceType} onChange={(v) => { reset(); setDeviceType(v); }} ariaLabel="Device type filter" emptyLabel="All device types" />
        <select className="in" value={department} onChange={(e) => { reset(); setDepartment(e.target.value); }} aria-label="Department">
          <option value="">All departments</option>
          <option value="none">Not assigned</option>
          {(deps.data?.items ?? []).map((d) => <option key={d.id} value={d.id}>{d.name} ({d.assets})</option>)}
        </select>
        <select className="in" value={location} onChange={(e) => { reset(); setLocation(e.target.value); }} aria-label="Location">
          <option value="">All locations</option>
          <option value="none">No location</option>
          {(locs.data?.items ?? []).map((l) => <option key={l.id} value={l.id}>{l.name} ({l.assets})</option>)}
        </select>
        <select className="in" value={agent} onChange={(e) => { reset(); setAgent(e.target.value); }} aria-label="Agent">
          <option value="">Agent: any</option>
          <option value="with">With agent</option>
          <option value="without">Without agent</option>
        </select>
        <select className="in" value={inventory} onChange={(e) => { reset(); setInventory(e.target.value); }} aria-label="Inventory">
          <option value="">Inventory: any</option>
          <option value="success">Inventoried</option>
          <option value="missing">Not inventoried</option>
        </select>
        <select className="in" value={offline} onChange={(e) => { reset(); setOffline(e.target.value); }} aria-label="Offline for">
          <option value="">Last contact: any</option>
          <option value="1">Offline more than 1 day</option>
          <option value="7">Offline more than 7 days</option>
          <option value="15">Offline more than 15 days</option>
          <option value="30">Offline more than 30 days</option>
          <option value="60">Offline more than 60 days</option>
          <option value="90">Offline more than 90 days</option>
        </select>
        <select className="in" value={status} onChange={(e) => { reset(); setStatus(e.target.value); }} aria-label="Status">
          <option value="">Active</option>
          <option value="retired">Retired</option>
          <option value="all">All statuses</option>
        </select>
        </div>
      </form>
      {facet && (
        <div style={{ marginBottom: 10 }}>
          <span className="filter-chip">Filtered from dashboard: {facet.label}<button type="button" aria-label="Clear dashboard filter" onClick={() => { reset(); setFacet(null); setRest(''); }}>×</button></span>
        </div>
      )}
      {problem && <div style={{ marginBottom: 10 }}><span className="filter-chip">Security problem: {PROBLEM[problem] ?? problem}<button type="button" aria-label="Clear the filter Security problem" onClick={() => { reset(); setProblem(''); }}>×</button></span></div>}
      {usb && <div style={{ marginBottom: 10 }}><span className="filter-chip">USB policy: {USB_POLICY[usb] ?? usb}<button type="button" aria-label="Clear the filter USB policy" onClick={() => { reset(); setUsb(''); }}>×</button></span></div>}
      <ErrorBox error={data.error} />
      <Panel flush>
        {data.data && <Pager top page={page} pageSize={pageSize} total={data.data.total} onPage={(p) => { setPage(p); setPicked([]); }} />}
        <DataTable rows={rows} empty={data.loading ? 'Loading…' : 'No assets match. Run a discovery scan to find devices.'} columns={columns} />
        {data.data && <Pager page={page} pageSize={pageSize} total={data.data.total} onPage={(p) => { setPage(p); setPicked([]); }} />}
      </Panel>
      {deploy && <DeployAgentDialog onClose={() => setDeploy(false)} />}
      {assign && <AssignOrgDialog assetIds={picked} onClose={() => setAssign(false)} onDone={(m) => { setAssign(false); setPicked([]); setMsg({ tone: 'info', text: m }); data.reload(); deps.reload(); locs.reload(); }} />}
      {adding && <AddDeviceDialog onClose={() => setAdding(false)} onDone={(a) => { setAdding(false); setMsg({ tone: 'info', text: `Added ${a.hostname ?? a.ip}.` }); data.reload(); }} />}
      {showDups && <DuplicatesDialog canEdit={can('assets.manage')} canSettings={can('settings.manage')} onClose={() => { setShowDups(false); dups.reload(); }} onChanged={() => { data.reload(); dups.reload(); }} />}
      {manageDeps && <ManageOrgDialog canEdit={can('assets.manage')} onClose={() => { setManageDeps(false); deps.reload(); locs.reload(); data.reload(); }} />}
    </>
  );
}
