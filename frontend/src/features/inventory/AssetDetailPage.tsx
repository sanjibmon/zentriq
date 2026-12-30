import { useEffect, useState, type ReactNode } from 'react';
import { api } from '../../api/client';
import type { Asset, AssetInventory } from '../../api/types';
import { Link, useRouter } from '../../app/router';
import { useAuth } from '../../app/auth';
import { Availability, typeLabel } from '../assets/AssetsPage';
import { ServiceActionDialog, type ControlInfo, type ServiceActionRow } from './ServiceControl';
import { useApi } from '../../app/useApi';
import { AssetSecurity } from '../security/AssetSecurity';
import { AssetRemoteButtons } from '../remote/AssetRemote';
import { ChangesView } from './Changes';
import { DepartmentSelect, useDepartments } from '../departments/Departments';
import { LocationSelect, useLocations } from '../locations/Locations';
import { AssetVulnerabilities } from '../vulnerabilities/AssetVulnerabilities';
import { DeviceTypeField, useDeleteDevices } from '../assets/DeviceManagement';
import { AssetNetwork } from '../network/AssetNetwork';
import { LifecyclePanel } from '../lifecycle/LifecyclePanel';
import { DeviceExperience } from '../experience/DeviceExperience';
import { HardwareIdentityDialog, hardwareIdentityRows } from './HardwareIdentity';
import { browsePage, loadBrowse } from '../assets/browse';
import { Callout, DataTable, ErrorBox, fmt, Loading, PageHead, Panel, Pill, statusTone } from '../../components/ui';
import { ProcessesAndTasks, VirtualizationPanel } from './DeepInventory';
import { AssetAiTools } from '../aitools/AssetAiTools';
import { AssetIdentity } from '../reconciliation/AssetIdentity';

const yesNo = (b: boolean | null | undefined) => (b == null ? '—' : b ? 'Yes' : 'No');

function KV({ items }: { items: [string, ReactNode][] }) {
  return (
    <dl className="kv-grid">
      {items.map(([k, v]) => (
        <div key={k}><dt>{k}</dt><dd>{v ?? '—'}</dd></div>
      ))}
    </dl>
  );
}

type Tab = 'overview' | 'lifecycle' | 'hardware' | 'software' | 'experience' | 'network' | 'updates' | 'security' | 'services' | 'processes' | 'ai' | 'vulnerabilities' | 'changes' | 'identity';

/** Where the device was opened from: its details stay in that section (IT Asset, Hardware or Software Inventory). */
export interface DetailSection { path: string; label: string; tab?: 'hardware' | 'software' | 'network' | 'ai' }
const ASSETS_SECTION: DetailSection = { path: '/assets', label: 'All assets' };

/** Previous / Next through the list the device was opened from (same filters and order), across its pages. */
function DeviceSteps({ id, section, tab }: { id: string; section: DetailSection; tab: Tab }) {
  const { navigate } = useRouter();
  const [list, setList] = useState(() => loadBrowse(section.path));
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const i = list ? list.ids.indexOf(id) : -1;
  if (!list || i < 0) return null;
  const pos = (list.page - 1) * list.pageSize + i + 1;
  const hasPrev = pos > 1;
  const hasNext = pos < list.total;
  async function go(step: 1 | -1) {
    let l = list!;
    let j = i + step;
    setErr(null);
    if (j < 0 || j >= l.ids.length) {
      setBusy(true);
      try { l = await browsePage(l, l.page + step); }
      catch (e) { setErr(e instanceof Error ? e.message : String(e)); return; }
      finally { setBusy(false); }
      j = step > 0 ? 0 : l.ids.length - 1;
      setList(l);
      if (j < 0 || j >= l.ids.length) return;
    }
    navigate(`${l.path}/${l.ids[j]}${tab !== 'overview' ? `?tab=${tab}` : ''}`);
  }
  const prevName = i > 0 ? list.names[i - 1] : undefined;
  const nextName = i < list.ids.length - 1 ? list.names[i + 1] : undefined;
  return (
    <span className="device-steps" role="group" aria-label="Move between devices">
      <button className="btn" disabled={!hasPrev || busy} onClick={() => void go(-1)} title={prevName ? `Previous device: ${prevName}` : 'Previous device in the list'}>‹ Previous</button>
      <span className="faint" title={err ?? 'Position in the list this device was opened from'}>{err ? 'Could not load' : `${pos.toLocaleString()} of ${list.total.toLocaleString()}`}</span>
      <button className="btn" disabled={!hasNext || busy} onClick={() => void go(1)} title={nextName ? `Next device: ${nextName}` : 'Next device in the list'}>Next ›</button>
    </span>
  );
}

export function AssetDetailPage({ id, section = ASSETS_SECTION }: { id: string; section?: DetailSection }) {
  const asset = useApi(() => api.get<Asset>(`/assets/${id}`), [id]);
  const inv = useApi(() => api.get<AssetInventory>(`/assets/${id}/inventory`), [id]);
  const { query, navigate } = useRouter();
  const deleteDevices = useDeleteDevices();
  const [tab, setTab] = useState<Tab>((['overview', 'lifecycle', 'hardware', 'software', 'experience', 'network', 'updates', 'security', 'services', 'processes', 'ai', 'vulnerabilities', 'changes', 'identity'] as Tab[]).find((t) => t === query.get('tab')) ?? section.tab ?? 'overview');
  const [filter, setFilter] = useState('');
  const { can, me } = useAuth();
  const control = useApi(() => (can('assets.control') ? api.get<ControlInfo>(`/assets/${id}/control`) : Promise.resolve(null)), [id]);
  const actions = useApi(() => api.get<ServiceActionRow[]>(`/assets/${id}/actions`), [id]);
  const [pending, setPending] = useState<{ name: string; display: string; op: string } | null>(null);
  const [note, setNote] = useState<{ tone: 'info' | 'crit'; text: string } | null>(null);
  const [editHw, setEditHw] = useState(false);
  const open = (actions.data ?? []).some((x) => ['queued', 'sent', 'running'].includes(x.status));
  useEffect(() => {
    if (!open) return;
    const t = setInterval(() => { actions.reload(); inv.reload(); }, 5000);
    return () => clearInterval(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- reload() only bumps a counter
  }, [open]);
  async function collectNow() {
    setNote(null);
    try { setNote({ tone: 'info', text: (await api.post<{ message: string }>('/assets/collect', { assetIds: [id] })).message }); }
    catch (e) { setNote({ tone: 'crit', text: e instanceof Error ? e.message : String(e) }); }
  }
  const a = asset.data;
  const d = inv.data?.document ?? null;
  const sw = inv.data?.software ?? [];

  if (asset.error) return <ErrorBox error={asset.error} />;
  if (!a) return <Loading />;
  const lifecycleOn = (!!me?.license.sections?.find((x) => x.id === 'infrastructure' && x.installed && (x.enabled || !me.license.featuresEnabled)) || !me?.license.sections) && can('lifecycle.view');
  const tabs: [Tab, string, number?][] = [
    ['overview', 'Overview'], ...(lifecycleOn ? [['lifecycle', 'Lifecycle'] as [Tab, string]] : []), ['hardware', 'Hardware'], ['software', 'Software', sw.length],
    ...(d?.os.family === 'windows' || d?.os.family === 'linux' ? [['experience', 'Experience'] as [Tab, string]] : []), ['network', 'Network', d?.network.length],
    ['updates', 'Updates', d?.patches.length], ['security', 'Security'], ['services', 'Services', d?.services.length],
    ...(d?.processes || d?.scheduledTasks ? [['processes', 'Processes & tasks', d?.processes?.length] as [Tab, string, number?]] : []),
    ['ai', 'AI Tools'],
    ...(can('vuln.view') ? [['vulnerabilities', 'Vulnerabilities'] as [Tab, string]] : []),
    ['changes', 'Changes'],
    ['identity', 'Identity & history'],
  ];
  const f = filter.trim().toLowerCase();
  const hw = hardwareIdentityRows(a, { manufacturer: d?.device.manufacturer ?? inv.data?.hardware?.vendor, model: d?.device.model ?? inv.data?.hardware?.model, serialNumber: d?.device.serialNumber },
    can('assets.manage'), () => setEditHw(true));

  return (
    <>
      <PageHead title={a.hostname ?? a.ip ?? 'Asset'} desc={<>{typeLabel({ ...a, chassis: d?.device.chassis ?? a.chassis, isVirtual: d?.hardware.isVirtual ?? a.isVirtual })} · {a.osName ?? fmt.label(a.osFamily)} · <Pill tone={statusTone(a.status)}>{fmt.label(a.status)}</Pill> · <Availability a={a} long /></>}
        actions={<>
          {can('remote.start') && <AssetRemoteButtons assetId={id} onError={(m) => setNote({ tone: 'crit', text: m })} />}
          {can('scans.run') && <button className="btn primary" onClick={() => void collectNow()}>Collect inventory now</button>}
          {can('assets.manage') && <button className="btn danger" onClick={() => void (async () => {
            try { if (await deleteDevices([id], a.hostname ?? a.ip ?? undefined)) navigate(section.path); }
            catch (e) { setNote({ tone: 'crit', text: e instanceof Error ? e.message : String(e) }); }
          })()}>Delete</button>}
          <DeviceSteps id={id} section={section} tab={tab} />
          <Link className="btn" to={section.path}>{section.label}</Link>
        </>} />
      {note && <Callout tone={note.tone} icon={note.tone === 'crit' ? 'alert' : 'info'}>{note.text}</Callout>}
      <ErrorBox error={inv.error} />
      {!inv.data?.document && !inv.loading && (
        <Callout>No detailed inventory yet. Install the Zentriq Agent on this device or scan it with a Windows, SSH or SNMP credential.</Callout>
      )}
      <div className="tabs" role="tablist">
        {tabs.map(([t, label, n]) => (
          <button key={t} className={tab === t ? 'on' : ''} onClick={() => { setTab(t); setFilter(''); }}>{label}{n != null && <span className="cnt">{n}</span>}</button>
        ))}
      </div>

      {tab === 'overview' && (
        <div className="grid-2">
          <Panel title="Device">
            <KV items={[
              ['Hostname', a.hostname], ['FQDN', d?.device.fqdn ?? a.fqdn], ['Domain / workgroup', d?.device.domain], ['IPv4 address', <span className="mono">{(a.ipv4 && a.ipv4.length ? a.ipv4 : a.ip ? [a.ip] : []).join(', ') || '—'}</span>],
              ...(a.ipv6 ? [['IPv6 address', <span className="mono">{a.ipv6.join(', ') || '—'}</span>] as [string, ReactNode]] : []),
              ...hw.rows,
              ['Device type', <DeviceTypeField asset={a} canEdit={can('assets.manage')} onSaved={asset.reload} />],
              ...(a.identifiedBy && a.identifiedBy.length > 0 ? [['Recognised by', <span className="faint" style={{ fontSize: 12.5 }}>{a.identifiedBy.join('; ')}</span>] as [string, ReactNode]] : []),
              ...(d?.device.location || d?.device.contact ? [['Location / contact', [d?.device.location, d?.device.contact].filter(Boolean).join(' · ')] as [string, ReactNode]] : []),
              ['Department / unit', <DepartmentField asset={a} onSaved={asset.reload} />],
              ['Location', <LocationField asset={a} onSaved={asset.reload} />],
              ['Logged-on user', d?.users.loggedOn], ['Owner', a.ownerName], ['Criticality', a.criticality],
            ]} />
          </Panel>
          <Panel title="Operating system & collection">
            <KV items={[
              ['Operating system', (d?.os.name as string | null) ?? a.osName],
              ['Version', [d?.os.displayVersion ?? d?.os.version, d?.os.build && `build ${d.os.build}`, d?.os.lts === true && 'LTS'].filter(Boolean).join(' ') || null],
              ...(d?.os.family === 'linux' ? [
                ['Distribution', [d.os.distribution, d.os.distributionFamily && d.os.distributionFamily !== d.os.distribution && `(${d.os.distributionFamily} family)`].filter(Boolean).join(' ') || null],
                ['Edition', d.os.editionId as string | null],
                ['Server or desktop', d.os.isServer == null ? null : d.os.isServer ? `Server${d.os.installationType ? ` (${d.os.installationType})` : ''}` : `Desktop${d.os.installationType ? ` (${d.os.installationType})` : ''}`],
                ['Desktop environment', (d.os.desktopEnvironment as string | null) ?? 'None (headless)'],
                ['Kernel', <span className="mono">{(d.os.kernel as string | null) ?? '—'}</span>],
                ['Packages', d.os.packageManager ? `${d.os.packageManager}` : null],
              ] as [string, ReactNode][] : d?.os.editionId ? [['Edition', [d.os.editionId, d.os.installationType && `(${d.os.installationType})`].filter(Boolean).join(' ')]] as [string, ReactNode][] : []),
              ['Architecture', d?.os.architecture as string | null], ['Installed', fmt.day(d?.os.installDate as string | null)], ['Last boot', fmt.date(d?.os.lastBoot as string | null)],
              ['Inventory source', inv.data?.source ? fmt.label(inv.data.source) : null], ['Collected', fmt.date(inv.data?.collectedAt)],
              ['Agent', inv.data?.agent ? <><Pill tone={inv.data.agent.status === 'active' ? 'ok' : 'crit'}>{fmt.label(inv.data.agent.status)}</Pill> {inv.data.agent.version} · checked in {fmt.ago(inv.data.agent.lastCheckinAt)}</> : 'Not installed'],
              ['First seen', fmt.date(a.firstSeenAt)], ['Last contact', <><Availability a={a} long /> <span className="muted">{fmt.date(a.lastContactAt ?? a.lastSeenAt)}</span></>],
            ]} />
            {d && d.errors.length > 0 && <Callout tone="warn" icon="alert">Some sections could not be collected: {d.errors.join('; ')}</Callout>}
          </Panel>
          {d?.printer && (
            <Panel title="Printer" sub="From the printer (Printer-MIB)">
              <KV items={[
                ['Status', d.printer.status ? fmt.label(d.printer.status) : null],
                ['Pages printed', d.printer.pageCount != null ? d.printer.pageCount.toLocaleString() : null],
              ]} />
              {d.printer.supplies.length > 0 && <div style={{ marginTop: 8 }}>
                {d.printer.supplies.map((x, i) => (
                  <div key={i} className="supply">
                    <span>{x.name}</span>
                    <span className="bar">{x.levelPercent != null && <span className={x.levelPercent <= 15 ? 'low' : ''} style={{ width: `${x.levelPercent}%` }} />}</span>
                    <span className="mono">{x.levelPercent != null ? `${x.levelPercent}%` : '—'}</span>
                  </div>
                ))}
              </div>}
            </Panel>
          )}
          {d?.ports && (
            <Panel title="Ports" sub="Ethernet interfaces (SNMP)">
              <KV items={[
                ['Physical ports', d.ports.physical], ['Connected (up)', d.ports.up], ['Not connected', d.ports.physical - d.ports.up],
                ['Switching', yesNo(d.ports.switching)], ['IP routing', yesNo(d.ports.routing)],
              ]} />
            </Panel>
          )}
          {inv.data && inv.data.identifiers.length > 0 && (
            <Panel title="Identifiers" sub="Used to merge records from agents and scans" flush>
              <DataTable rows={inv.data.identifiers.map((x, i) => ({ ...x, id: i }))} columns={[
                { key: 'k', label: 'Kind', render: (x) => fmt.label(x.kind) },
                { key: 'v', label: 'Value', render: (x) => <span className="mono">{x.value}</span> },
              ]} />
            </Panel>
          )}
        </div>
      )}

      {tab === 'hardware' && (
        <>
          <Panel title="System">
            <KV items={[
              ['Processor', d?.hardware.cpuName ?? inv.data?.hardware?.cpu], ['Cores / threads', [d?.hardware.cpuCores ?? inv.data?.hardware?.cpuCores, d?.hardware.cpuThreads].filter((x) => x != null).join(' / ') || null],
              ['Memory', d?.hardware.memoryBytes ? fmt.bytes(d.hardware.memoryBytes) : inv.data?.hardware?.ramGb != null ? `${inv.data.hardware.ramGb} GB` : null],
              ['BIOS', [d?.hardware.biosVendor, d?.hardware.biosVersion].filter(Boolean).join(' ') || null], ['BIOS date', fmt.day(d?.hardware.biosDate)],
              ['SMBIOS UUID', <span className="mono">{d?.device.smbiosUuid ?? inv.data?.hardware?.smbiosUuid ?? '—'}</span>],
              ['TPM', d?.hardware.tpmPresent == null ? null : d.hardware.tpmPresent ? `Present ${d.hardware.tpmVersion ?? ''}` : 'Not present'], ['Virtual machine', yesNo(d?.hardware.isVirtual)],
            ]} />
          </Panel>
          <div className="grid-2">
            <Panel title="Disks" flush>
              <DataTable rows={(d?.hardware.disks ?? []).map((x, i) => ({ ...x, id: i }))} empty="No disk data." columns={[
                { key: 'm', label: 'Model', className: 'wrap', render: (x) => x.model ?? '—' },
                { key: 's', label: 'Size', render: (x) => (x.sizeBytes ? fmt.bytes(x.sizeBytes) : '—') },
                { key: 't', label: 'Type', render: (x) => [x.mediaType, x.interface].filter(Boolean).join(' · ') || '—' },
                { key: 'n', label: 'Serial', render: (x) => <span className="mono">{x.serial ?? '—'}</span> },
              ]} />
            </Panel>
            <Panel title="Volumes" flush>
              <DataTable rows={(d?.hardware.volumes ?? []).map((x, i) => ({ ...x, id: i }))} empty="No volume data." columns={[
                { key: 'n', label: 'Volume', render: (x) => x.name ?? '—' },
                { key: 'f', label: 'File system', render: (x) => x.fileSystem ?? '—' },
                { key: 's', label: 'Size', render: (x) => (x.sizeBytes ? fmt.bytes(x.sizeBytes) : '—') },
                { key: 'u', label: 'Free', render: (x) => (x.freeBytes != null && x.sizeBytes ? `${fmt.bytes(x.freeBytes)} (${Math.round((x.freeBytes / x.sizeBytes) * 100)}%)` : '—') },
                { key: 'e', label: 'Encrypted', render: (x) => yesNo(x.encrypted) },
              ]} />
            </Panel>
          </div>
          <VirtualizationPanel assetId={id} />
        </>
      )}

      {tab === 'software' && (
        <Panel flush title={`${sw.length} installed applications`} right={<input className="in" placeholder="Filter…" value={filter} onChange={(e) => setFilter(e.target.value)} aria-label="Filter software" />}>
          <DataTable rows={sw.filter((s) => !f || s.name.toLowerCase().includes(f) || (s.publisher ?? '').toLowerCase().includes(f)).map((s, i) => ({ ...s, id: i }))} empty="No software collected." columns={[
            { key: 'n', label: 'Name', className: 'wrap', render: (s) => <b>{s.name}</b> },
            { key: 'v', label: 'Version', render: (s) => s.version ?? '—' },
            { key: 'p', label: 'Publisher', className: 'wrap', render: (s) => s.publisher ?? '—' },
            { key: 'd', label: 'Installed', render: (s) => fmt.day(s.installedOn) },
            { key: 'a', label: 'Arch', render: (s) => s.architecture ?? '—' },
            ...(sw.some((s) => s.installLocation) ? [{ key: 'l', label: 'Location', className: 'wrap', render: (s: { installLocation?: string | null }) => <span className="mono faint" style={{ fontSize: 11 }}>{s.installLocation ?? '—'}</span> }] : []),
          ]} />
        </Panel>
      )}

      {tab === 'processes' && d && <ProcessesAndTasks doc={d} />}
      {tab === 'ai' && <AssetAiTools assetId={id} />}
      {tab === 'experience' && <DeviceExperience assetId={id} />}
      {tab === 'network' && <AssetNetwork assetId={id} />}
      {tab === 'network' && (a.category !== 'network_device' || (d?.network.length ?? 0) > 0) && (
        <Panel flush title="Network adapters">
          <DataTable rows={(d?.network ?? []).map((x, i) => ({ ...x, id: i }))} empty="No network data." columns={[
            { key: 'n', label: 'Adapter', className: 'wrap', render: (x) => x.name ?? '—' },
            { key: 'm', label: 'MAC', render: (x) => <span className="mono">{x.mac ?? '—'}</span> },
            { key: '4', label: 'IPv4', render: (x) => <span className="mono">{x.ipv4.join(', ') || '—'}</span> },
            ...(a.ipv6 ? [{ key: '6', label: 'IPv6', render: (x: { ipv6: string[] }) => <span className="mono">{x.ipv6.join(', ') || '—'}</span> }] : []),
            { key: 'g', label: 'Gateway', render: (x) => <span className="mono">{x.gateway ?? '—'}</span> },
            { key: 'd', label: 'DHCP', render: (x) => yesNo(x.dhcp) },
            { key: 's', label: 'Speed', render: (x) => (x.speedMbps ? `${x.speedMbps.toLocaleString()} Mbps` : '—') },
          ]} />
        </Panel>
      )}

      {tab === 'updates' && (
        <Panel flush title="Installed Updates" right={can('patch.view') ? <Link to={`/modules/patch?tab=devices&device=${id}`} className="btn sm">Missing Updates</Link> : undefined}>
          <DataTable rows={(d?.patches ?? []).map((x, i) => ({ ...x, id: i }))} empty="No update history collected." columns={[
            { key: 'i', label: 'Update', render: (x) => <span className="mono">{x.id}</span> },
            { key: 'd', label: 'Description', render: (x) => x.description ?? '—' },
            { key: 'o', label: 'Installed', render: (x) => fmt.day(x.installedOn) },
          ]} />
        </Panel>
      )}

      {tab === 'security' && can('security.view') && <AssetSecurity assetId={id} />}
      {tab === 'lifecycle' && <LifecyclePanel assetId={id} onMessage={() => asset.reload()} />}
      {tab === 'security' && (
        <div className="grid-2">
          <Panel title="Protection">
            <KV items={[
              ['Firewall enabled', yesNo(d?.security.firewallEnabled)], ['Disk encryption', yesNo(d?.security.diskEncryption)], ['Secure Boot', yesNo(d?.security.secureBoot)],
              ['TPM', yesNo(d?.hardware.tpmPresent)],
            ]} />
          </Panel>
          <Panel title="Antivirus" flush>
            <DataTable rows={(d?.security.antivirus ?? []).map((x, i) => ({ ...x, id: i }))} empty="No antivirus reported (Windows Server has no Security Center; Defender status is shown when available)." columns={[
              { key: 'n', label: 'Product', render: (x) => x.name },
              { key: 'e', label: 'Enabled', render: (x) => yesNo(x.enabled) },
              { key: 'u', label: 'Up to date', render: (x) => yesNo(x.upToDate) },
            ]} />
          </Panel>
          <Panel title="Local administrators" flush>
            <DataTable rows={(d?.users.localAdmins ?? []).map((x, i) => ({ name: x, id: i }))} empty="Not collected." columns={[{ key: 'n', label: 'Member', render: (x) => <span className="mono">{x.name}</span> }]} />
          </Panel>
        </div>
      )}

      {tab === 'vulnerabilities' && <AssetVulnerabilities assetId={id} />}
      {tab === 'changes' && <ChangesView assetId={id} title="Hardware and software changes" />}
      {tab === 'identity' && <AssetIdentity assetId={id} />}

      {tab === 'services' && (
        <>
          {control.data?.note && <Callout tone="warn" icon="alert">{control.data.note}</Callout>}
          <Panel flush right={<input className="in" placeholder="Filter…" value={filter} onChange={(e) => setFilter(e.target.value)} aria-label="Filter services" />} title="Services"
            sub={<>{control.data ? (control.data.channel === 'agent' ? 'Start, stop and restart run through the Zentriq Agent · ' : 'Start, stop and restart run over WinRM/WMI with an administrator account · ') : ''}<Link to={`/activity?assetId=${id}`}>Activity log</Link></>}>
            <DataTable rows={(d?.services ?? []).filter((s) => !f || s.name.toLowerCase().includes(f) || (s.displayName ?? '').toLowerCase().includes(f)).map((x, i) => ({ ...x, id: i }))} empty="No services collected." columns={[
              { key: 'n', label: 'Service', className: 'wrap', render: (x) => <><b>{x.displayName ?? x.name}</b><div className="faint mono" style={{ fontSize: 11 }}>{x.name}</div></> },
              { key: 's', label: 'State', render: (x) => <Pill tone={/^running$/i.test(x.state ?? '') ? 'ok' : /pending/i.test(x.state ?? '') ? 'warn' : ''}>{x.state ?? '—'}</Pill> },
              { key: 'm', label: 'Start mode', render: (x) => x.startMode ?? '—' },
              ...(d?.services.some((x) => x.account || x.path) ? [{ key: 'u', label: 'Runs as', className: 'wrap', render: (x: { account?: string | null; path?: string | null; pid?: number | null }) => <>{x.account ?? '—'}{x.path && <div className="faint mono" style={{ fontSize: 11 }} title={x.path}>{x.path.length > 70 ? x.path.slice(0, 70) + '…' : x.path}</div>}</> }] : []),
              ...(control.data && a.osFamily !== 'linux' ? [{
                key: 'x', label: '', render: (x: { name: string; displayName?: string | null; state?: string | null; startMode?: string | null }) => {
                  const running = /^running$/i.test(x.state ?? '');
                  const prot = control.data!.protectedServices.some((p) => p.toLowerCase() === x.name.toLowerCase());
                  const disabled = /^disabled$/i.test(x.startMode ?? '');
                  const go = (op: string) => setPending({ name: x.name, display: x.displayName ?? x.name, op });
                  return (
                    <div style={{ display: 'flex', gap: 6, justifyContent: 'flex-end' }}>
                      {!running && <button className="btn sm" disabled={disabled} title={disabled ? 'Disabled service' : undefined} onClick={() => go('start')}>Start</button>}
                      {running && <button className="btn sm" disabled={prot} title={prot ? 'Protected: manage it on the device' : undefined} onClick={() => go('restart')}>Restart</button>}
                      {running && <button className="btn sm danger" disabled={prot} title={prot ? 'Protected: manage it on the device' : undefined} onClick={() => go('stop')}>Stop</button>}
                    </div>
                  );
                },
              }] : []),
            ]} />
          </Panel>
        </>
      )}
      {pending && control.data && (
        <ServiceActionDialog assetId={id} host={a.hostname ?? a.ip ?? 'device'} service={pending.name} display={pending.display} operation={pending.op} info={control.data}
          onClose={() => setPending(null)} onDone={(m) => { setPending(null); setNote({ tone: 'info', text: m }); actions.reload(); }} />
      )}
      {editHw && <HardwareIdentityDialog asset={a} detected={hw.detected} onClose={() => setEditHw(false)}
        onSaved={(m) => { setEditHw(false); setNote({ tone: 'info', text: m }); asset.reload(); }} />}
    </>
  );
}

/** Department of the device; editable in place by asset managers. */
function DepartmentField({ asset, onSaved }: { asset: Asset; onSaved: () => void }) {
  const { can } = useAuth();
  const deps = useDepartments();
  const [error, setError] = useState<string | null>(null);
  if (!can('assets.manage')) return <>{asset.department ?? '—'}</>;
  async function set(id: string) {
    setError(null);
    try { await api.post('/assets/department', { assetIds: [asset.id], departmentId: id || null }); onSaved(); deps.reload(); }
    catch (e) { setError(e instanceof Error ? e.message : String(e)); }
  }
  return (
    <span style={{ display: 'inline-grid', gap: 2, minWidth: 220 }}>
      <DepartmentSelect value={asset.departmentId ?? ''} onChange={(v) => void set(v)} list={deps.data?.items ?? []} onAdded={deps.reload} canAdd />
      {error && <small style={{ color: 'var(--crit)' }}>{error}</small>}
    </span>
  );
}

/** Location of the device; editable in place by asset managers. */
function LocationField({ asset, onSaved }: { asset: Asset; onSaved: () => void }) {
  const { can } = useAuth();
  const locs = useLocations();
  const [error, setError] = useState<string | null>(null);
  if (!can('assets.manage')) return <>{asset.location ?? '—'}</>;
  async function set(id: string) {
    setError(null);
    try { await api.post('/assets/location', { assetIds: [asset.id], locationId: id || null }); onSaved(); locs.reload(); }
    catch (e) { setError(e instanceof Error ? e.message : String(e)); }
  }
  return (
    <span style={{ display: 'inline-grid', gap: 2, minWidth: 220 }}>
      <LocationSelect value={asset.locationId ?? ''} onChange={(v) => void set(v)} list={locs.data?.items ?? []} onAdded={locs.reload} canAdd />
      {error && <small style={{ color: 'var(--crit)' }}>{error}</small>}
    </span>
  );
}
