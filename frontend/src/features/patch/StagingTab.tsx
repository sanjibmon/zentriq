import { useEffect, useState, type ReactNode } from 'react';
import { api } from '../../api/client';
import { Link } from '../../app/router';
import { useSticky } from '../../app/sticky';
import { useApi } from '../../app/useApi';
import { useConfirm } from '../../components/Confirm';
import { Check, Choices, Field, Fields, Section } from '../../components/Form';
import { HelpSteps, Step, UiBtn, UiPath } from '../../components/Help';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { Callout, DataTable, ErrorBox, fmt, Panel, Pill, type Tone } from '../../components/ui';
import { DevicePicker } from '../deployment/DeploymentDialogs';
import { errText } from '../deployment/types';

// ---- types ----------------------------------------------------------------------------------------------------------

export interface StagingSettings {
  autoStage: boolean; classifications: string[]; testAssetIds: string[]; testGroupIds: string[]; soakDays: number; autoPromote: boolean;
  services: string[]; maxCriticalEvents: number; defaultSource: 'direct' | 'staging';
}
interface Server {
  id: string; assetId: string; device: string | null; address: string | null; port: number; storePath: string | null; retentionDays: number;
  avMode: 'defender' | 'command' | 'folder'; avCommand: string | null; avArguments: string | null; avCleanCodes: string; avFolder: string | null; avWaitSeconds: number;
  state: 'pending' | 'ready' | 'error'; message: string | null; pin: string | null; hostName: string | null; avEngine: string | null; freeBytes: number | null;
  usedBytes: number | null; files: number | null; lastReportAt: string | null; lastSeenAt: string | null; agentCapable: boolean; windows: boolean; url: string | null;
}
interface TestMachine { assetId: string; device: string; windows: boolean; capable: boolean; checkedAt: string | null; ok: boolean | null; message: string | null }
export interface StagingOverview { server: Server | null; settings: StagingSettings; counts: Record<string, number>; testMachines: TestMachine[] }
interface StagedFile { name: string; sha256: string; size: number; signer: string | null; source: string | null }
interface Item {
  id: string; kb: string | null; title: string; classification: string; severity: string; product: string | null; releasedAt: string | null; state: string;
  message: string | null; files: StagedFile[]; avResult: string | null; fastTrack: boolean; attempts: number; queuedAt: string; storedAt: string | null;
  testStartedAt: string | null; soakUntil: string | null; passedAt: string | null; decidedAt: string | null; decidedBy: string | null; updatedAt: string;
  tests: number; healthy: number; testFailed: number; missingOn: number;
}
interface TestRow {
  assetId: string; device: string | null; state: string; message: string | null; installedAt: string | null; checkedAt: string | null; updatedAt: string;
  health: { crashes?: number; critical?: number; services?: { name: string; status: string }[]; rebootPending?: boolean; lastBoot?: string } | null;
}
interface GroupLite { id: string; name: string; devices: number }
interface Ctx { tick: number; canApprove: boolean; canDeploy: boolean; changed: (t: string) => void; failed: (e: unknown) => void }

const STAGE: Record<string, [Tone, string, string]> = {
  queued: ['', 'Waiting', 'Waiting for the staging server to download it'],
  downloading: ['warn', 'Downloading', 'The staging server is downloading it from Microsoft'],
  scanning: ['warn', 'Scanning', 'The antivirus is scanning it'],
  ready: ['info', 'Stored', 'Signed by Microsoft, antivirus clean, stored; waiting for the test machines'],
  blocked: ['crit', 'Blocked', 'Not signed by Microsoft or reported by the antivirus; devices will not install it'],
  failed: ['crit', 'Download Failed', 'The staging server could not download it'],
  testing: ['warn', 'Testing', 'Installing and checking on the test machines'],
  test_failed: ['crit', 'Test Failed', 'It failed or caused a problem on a test machine'],
  untested: ['warn', 'Not Tested', 'No test machine could test it'],
  soaking: ['info', 'Watching', 'Healthy on the test machines; watched for the soak period'],
  passed: ['ok', 'Passed', 'Passed the tests; approve it for production'],
  approved: ['ok', 'Approved', 'Devices install it from the staging server'],
  rejected: ['', 'Rejected', 'Withdrawn; not installed through the staging server'],
};
const FILTERS: [string, string][] = [['attention', 'Needs You'], ['active', 'In Progress'], ['approved', 'Approved'], ['', 'All']];
const CLASSES: [string, string][] = [['critical', 'Critical Updates'], ['security', 'Security Updates'], ['updates', 'Updates'], ['update-rollup', 'Update Rollups'],
  ['service-pack', 'Service Packs'], ['feature-pack', 'Feature Packs'], ['driver', 'Drivers'], ['tools', 'Tools'], ['upgrade', 'Upgrades'], ['other', 'Other']];
const AV_LABEL = { defender: 'Microsoft Defender', command: 'Command-line scanner', folder: 'Watched folder' } as const;

const stagePill = (s: string) => <Pill tone={STAGE[s]?.[0] ?? ''}><span title={STAGE[s]?.[2]}>{STAGE[s]?.[1] ?? fmt.label(s)}</span></Pill>;

// ---- the tab ----------------------------------------------------------------------------------------------------------

export function StagingTab({ tick, canApprove, canDeploy, changed, failed }: Ctx) {
  const ov = useApi(() => api.get<StagingOverview>('/patches/staging'), [tick]);
  const [editServer, setEditServer] = useState(false);
  const [editTests, setEditTests] = useState(false);
  const [catalog, setCatalog] = useState(false);
  const confirm = useConfirm();
  const d = ov.data;
  async function remove() {
    if (!(await confirm({ title: 'Remove the staging server?', danger: true, confirmLabel: 'Remove',
      message: 'The device stops serving updates and its port and firewall rule are removed (the stored files stay on it). Deployments and policies through the staging server install nothing until a staging server is set up again.' }))) return;
    try { await api.del('/patches/staging/server'); changed('Staging server removed.'); } catch (e) { failed(e); }
  }
  async function health() {
    if (!d) return;
    try { const r = await api.post<{ requested: number }>('/patches/staging/health', { assetIds: d.testMachines.map((t) => t.assetId) }); changed(`${r.requested} test machine(s) check their health now.`); }
    catch (e) { failed(e); }
  }
  return (
    <>
      <ErrorBox error={ov.error} />
      {d && !d.server && <Panel title="Patch Staging" sub="Download once, verify, scan, test, then install the same file everywhere">
        <HelpSteps>
          <Step title="Staging server">A Windows device with the Zentriq Agent downloads each Windows update once from Microsoft, checks Microsoft's signature and scans it with Microsoft Defender or your own antivirus.</Step>
          <Step title="Test machines">The update is installed on your test machines first and checked: clean restart, no crash, no critical errors, chosen services running. Then it is watched for a few days.</Step>
          <Step title="Production">Once you <UiBtn>Approve</UiBtn> it, devices install exactly that file (same SHA-256) from the staging server, never from the internet. Choose <UiPath>Through the staging server</UiPath> in a deployment or policy.</Step>
        </HelpSteps>
        <p className="faint" style={{ fontSize: 12.5, margin: '10px 0' }}>Minimum: Windows Server 2022, 4 vCPU, 8 GB memory, 200 GB for the updates, outbound HTTPS to Microsoft, inbound port 8445 from the devices. Do not use the Zentriq server, a domain controller or a test machine.</p>
        {canApprove && <button className="btn primary" onClick={() => setEditServer(true)}><Icon name="host" size={14} /> Set Up the Staging Server</button>}
      </Panel>}
      {d?.server && <div className="grid-2">
        <ServerPanel s={d.server} canApprove={canApprove} onEdit={() => setEditServer(true)} onRemove={() => void remove()} />
        <TestsPanel d={d} canApprove={canApprove} canDeploy={canDeploy} onEdit={() => setEditTests(true)} onHealth={() => void health()} />
      </div>}
      {d?.server && <Pipeline tick={tick} counts={d.counts} canApprove={canApprove} canDeploy={canDeploy} changed={changed} failed={failed} onCatalog={() => setCatalog(true)} />}
      {editServer && d && <ServerDialog server={d.server} onClose={() => setEditServer(false)} onSaved={(t) => { setEditServer(false); changed(t); }} />}
      {editTests && d && <SettingsDialog settings={d.settings} machines={d.testMachines} onClose={() => setEditTests(false)} onSaved={(t) => { setEditTests(false); changed(t); }} />}
      {catalog && <CatalogDialog onClose={() => setCatalog(false)} onDone={(t) => { setCatalog(false); changed(t); }} />}
    </>
  );
}

function ServerPanel({ s, canApprove, onEdit, onRemove }: { s: Server; canApprove: boolean; onEdit: () => void; onRemove: () => void }) {
  const state: [Tone, string] = s.state === 'ready' ? ['ok', 'Ready'] : s.state === 'error' ? ['crit', 'Problem'] : ['warn', 'Setting Up'];
  const rows: [string, ReactNode][] = [
    ['Device', <Link key="d" to={`/assets/${s.assetId}`}>{s.device ?? s.assetId}</Link>],
    ['Address', s.url ? <code key="u">{s.url}</code> : <span className="faint">reported when it is ready</span>],
    ['Antivirus', <>{AV_LABEL[s.avMode]}{s.avEngine && <div className="faint" style={{ fontSize: 11.5 }}>{s.avEngine}</div>}</>],
    ['Storage', <>{s.storePath ?? '%ProgramData%\\Zentriq\\PatchStore'}<div className="faint" style={{ fontSize: 11.5 }}>
      {s.files != null ? `${s.files} file(s), ${fmt.bytes(s.usedBytes ?? 0)}` : '—'}{s.freeBytes != null ? ` · ${fmt.bytes(s.freeBytes)} free` : ''} · kept {s.retentionDays} days</div></>],
    ['Certificate', s.pin ? <code key="p" title="Key pin (SHA-256 of the public key) that devices check" style={{ fontSize: 11 }}>{s.pin.slice(0, 22)}…</code> : <span className="faint">—</span>],
    ['Last Report', s.lastReportAt ? fmt.ago(s.lastReportAt) : <span className="faint">not yet</span>],
  ];
  return (
    <Panel title="Staging Server" right={<Pill tone={state[0]}>{state[1]}</Pill>}>
      {!s.agentCapable && <Callout tone="warn" icon="alert">The agent on {s.device} is older than build 152. Update it in <Link to="/agents">Agents</Link>.</Callout>}
      {s.message && s.state !== 'ready' && <Callout tone={s.state === 'error' ? 'crit' : 'info'} icon={s.state === 'error' ? 'alert' : 'info'}>{s.message}</Callout>}
      {s.state === 'pending' && !s.message && <Callout tone="info">Waiting for the agent on {s.device} to set up the role (certificate, port {s.port}, firewall rule). This takes a minute after its next check-in.</Callout>}
      <dl className="kv" style={{ display: 'grid', gridTemplateColumns: '110px 1fr', gap: '6px 12px', fontSize: 13, margin: '6px 0 12px' }}>
        {rows.flatMap(([k, v]) => [<dt key={`k-${k}`} className="faint">{k}</dt>, <dd key={`v-${k}`} style={{ margin: 0 }}>{v}</dd>])}
      </dl>
      {canApprove && <div style={{ display: 'flex', gap: 8 }}>
        <button className="btn sm" onClick={onEdit}><Icon name="edit" size={13} /> Edit</button>
        <button className="btn sm danger" onClick={onRemove}><Icon name="trash" size={13} /> Remove</button>
      </div>}
    </Panel>
  );
}

function TestsPanel({ d, canApprove, canDeploy, onEdit, onHealth }: { d: StagingOverview; canApprove: boolean; canDeploy: boolean; onEdit: () => void; onHealth: () => void }) {
  const s = d.settings;
  return (
    <Panel title="Testing" sub={`${s.soakDays === 0 ? 'No soak period' : `Watched ${s.soakDays} day(s)`} · ${s.autoPromote ? 'approved automatically after passing' : 'you approve each update'} · new updates ${s.autoStage ? 'staged automatically' : 'staged when you send them'}`}
      right={canApprove ? <button className="btn sm" onClick={onEdit}><Icon name="sliders" size={13} /> Settings</button> : undefined}>
      {d.testMachines.length === 0
        ? <Callout tone="warn" icon="alert">No test machines yet. Choose Windows devices (or a device group) like the ones in production — one per Windows version and role. Without them, updates stop at <b>Not Tested</b> and need a fast-track approval.</Callout>
        : <DataTable rows={d.testMachines.map((m) => ({ ...m, id: m.assetId }))} columns={[
          { key: 'd', label: 'Test Machine', render: (m) => <><Link to={`/assets/${m.assetId}`}><b>{m.device}</b></Link>{!m.windows && <div className="faint" style={{ fontSize: 11.5 }}>Not Windows: not used</div>}{m.windows && !m.capable && <div className="faint" style={{ fontSize: 11.5 }}>Agent older than build 152</div>}</> },
          { key: 'h', label: 'Last Health Check', className: 'wrap', render: (m) => m.checkedAt ? <><Pill tone={m.ok ? 'ok' : 'crit'}>{m.ok ? 'Healthy' : 'Unhealthy'}</Pill> <span className="faint" style={{ fontSize: 11.5 }}>{fmt.ago(m.checkedAt)}</span>
            <div className="faint" style={{ fontSize: 11.5 }}>{m.message}</div></> : <span className="faint">Not yet</span> },
        ]} />}
      <div className="faint" style={{ fontSize: 12, margin: '8px 0' }}>
        Checks after each update: no crash or unexpected shutdown, at most {s.maxCriticalEvents} critical event(s) in the System log{s.services.length ? `, services running: ${s.services.join(', ')}` : ''}.
        New deployments and policies use <b>{s.defaultSource === 'staging' ? 'the staging server' : 'each device\'s own update source'}</b> unless you choose otherwise.
      </div>
      {canDeploy && d.testMachines.length > 0 && <button className="btn sm" onClick={onHealth}><Icon name="activity" size={13} /> Check Health Now</button>}
    </Panel>
  );
}

// ---- the pipeline -----------------------------------------------------------------------------------------------------

function Pipeline({ tick, counts, canApprove, changed, failed, onCatalog }: Ctx & { counts: Record<string, number>; onCatalog: () => void }) {
  const [filter, setFilter] = useSticky('PatchPage.Staging.filter', 'attention');
  const [q, setQ] = useState('');
  const [search, setSearch] = useState('');
  const [open, setOpen] = useState<Item | null>(null);
  const list = useApi(() => api.get<Item[]>('/patches/staging/items', { state: filter, q: search }), [tick, filter, search]);
  const confirm = useConfirm();
  const rows = list.data ?? [];
  const busy = rows.some((r) => ['queued', 'downloading', 'scanning', 'testing'].includes(r.state));
  useEffect(() => {
    if (!busy) return;
    const t = setInterval(list.reload, 10000);
    return () => clearInterval(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- reload only bumps a counter
  }, [busy]);
  const n = (keys: string[]) => keys.reduce((a, k) => a + (counts[k] ?? 0), 0);
  const filterCount: Record<string, number> = {
    attention: n(['blocked', 'failed', 'test_failed', 'untested', 'passed']), active: n(['queued', 'downloading', 'scanning', 'ready', 'testing', 'soaking']),
    approved: n(['approved']), '': Object.values(counts).reduce((a, b) => a + b, 0),
  };
  async function decide(item: Item, action: 'approve' | 'reject' | 'retry', fastTrack = false) {
    if (fastTrack && !(await confirm({ title: 'Approve with fast-track?', confirmLabel: 'Approve',
      message: `${item.title} goes to production ${item.state === 'untested' ? 'without being tested' : item.state === 'soaking' ? 'before the soak period ends' : 'before testing has finished'}. The signature check and antivirus scan were done. Use this for urgent security fixes.` }))) return;
    if (action === 'reject' && !(await confirm({ title: 'Reject this update?', danger: true, confirmLabel: 'Reject', message: 'Deployments and policies through the staging server will not install it. You can test it again later.' }))) return;
    try {
      const r = await api.post<{ changed: number }>('/patches/staging/decide', { ids: [item.id], action, fastTrack });
      changed(r.changed ? `${item.title}: ${action === 'approve' ? 'approved for production' : action === 'reject' ? 'rejected' : 'sent through staging again'}.` : 'Nothing changed: the update is in another state now.');
    } catch (e) { failed(e); }
  }
  return (
    <Panel title="Updates Through Staging" flush right={canApprove ? <button className="btn sm" onClick={onCatalog}><Icon name="plus" size={13} /> From the Catalog</button> : undefined}>
      <div className="toolbar-row" style={{ padding: '10px 12px 0' }}>
        <div className="seg" role="tablist" aria-label="Show">
          {FILTERS.map(([k, l]) => <button key={k || 'all'} type="button" role="tab" aria-selected={filter === k} className={filter === k ? 'on' : ''} onClick={() => setFilter(k)}>{l}<span className="seg-n">{filterCount[k] ?? 0}</span></button>)}
        </div>
        <form style={{ display: 'flex', gap: 6, flex: 1 }} onSubmit={(e) => { e.preventDefault(); setSearch(q); }}>
          <input className="in grow" placeholder="Search title or KB…" value={q} onChange={(e) => { setQ(e.target.value); if (!e.target.value.trim()) setSearch(''); }} aria-label="Search staged updates" />
          <button className="btn" type="submit">Search</button>
        </form>
      </div>
      <ErrorBox error={list.error} />
      <DataTable rows={rows} onRow={setOpen} rowTitle="Show the files and test results" empty={list.loading ? 'Loading…' : filter === 'attention' ? 'Nothing needs you.' : 'No updates here. New Windows updates come here by themselves when automatic staging is on, or use Missing Updates › Send to Staging.'} columns={[
        { key: 't', label: 'Update', className: 'wrap', render: (r) => <><b>{r.title}</b><div className="faint" style={{ fontSize: 11.5 }}>{[r.kb ? `KB${r.kb}` : null, r.product, r.missingOn ? `missing on ${r.missingOn} device(s)` : null].filter(Boolean).join(' · ')}</div></> },
        { key: 's', label: 'State', render: (r) => <>{stagePill(r.state)}{r.fastTrack && <div className="faint" style={{ fontSize: 11 }}>fast-track</div>}</> },
        { key: 'm', label: 'Detail', className: 'wrap', render: (r) => <span style={{ fontSize: 12.5 }}>{r.message}{r.state === 'soaking' && r.soakUntil ? <span className="faint"> · until {fmt.date(r.soakUntil)}</span> : null}</span> },
        { key: 'f', label: 'Files', render: (r) => r.files.length ? <span title={r.files.map((f) => `${f.name}\n${f.sha256}\n${f.signer ?? ''}`).join('\n\n')}>{r.files.length} · {fmt.bytes(r.files.reduce((a, f) => a + f.size, 0))}</span> : <span className="faint">—</span> },
        { key: 'x', label: 'Tests', render: (r) => r.tests ? <>{r.healthy}/{r.tests} healthy{r.testFailed > 0 && <> · <span style={{ color: 'var(--crit)' }}>{r.testFailed} failed</span></>}</> : <span className="faint">—</span> },
        { key: 'a', label: '', render: (r) => <div className="row-actions" onClick={(e) => e.stopPropagation()}>
          {canApprove && r.state === 'passed' && <button className="btn sm primary" onClick={() => void decide(r, 'approve')}>Approve</button>}
          {canApprove && ['ready', 'testing', 'untested', 'soaking'].includes(r.state) && <button className="btn sm" onClick={() => void decide(r, 'approve', true)}>Fast-Track</button>}
          {canApprove && ['blocked', 'failed', 'test_failed', 'untested', 'rejected'].includes(r.state) && <button className="btn sm" onClick={() => void decide(r, 'retry')}><Icon name="retry" size={13} /> Retry</button>}
          {canApprove && !['rejected', 'downloading', 'scanning'].includes(r.state) && <button className="btn sm danger" aria-label={`Reject ${r.title}`} onClick={() => void decide(r, 'reject')}><Icon name="x" size={13} /></button>}
        </div> },
      ]} />
      {open && <ItemDialog item={open} onClose={() => setOpen(null)} />}
    </Panel>
  );
}

function ItemDialog({ item, onClose }: { item: Item; onClose: () => void }) {
  const tests = useApi(() => api.get<TestRow[]>(`/patches/staging/items/${encodeURIComponent(item.id)}/tests`), [item.id]);
  const steps: [string, string | null][] = [['Queued', item.queuedAt], ['Stored', item.storedAt], ['Testing started', item.testStartedAt], ['Passed', item.passedAt], ['Decided', item.decidedAt]];
  return (
    <Modal wide title={item.title} onClose={onClose} footer={<button className="btn" onClick={onClose}>Close</button>}>
      <div className="form-v">
        <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>{stagePill(item.state)}<span style={{ fontSize: 13 }}>{item.message}</span></div>
        <div className="faint" style={{ fontSize: 12 }}>{steps.filter(([, t]) => t).map(([l, t]) => `${l} ${fmt.date(t)}`).join(' · ')}{item.decidedBy ? ` by ${item.decidedBy}` : ''}</div>
        {item.avResult && <div style={{ fontSize: 12.5 }}><b>Antivirus:</b> {item.avResult}</div>}
        {item.files.length > 0 && <>
          <b style={{ fontSize: 13 }}>Stored Files</b>
          <DataTable rows={item.files.map((f) => ({ ...f, id: f.sha256 }))} columns={[
            { key: 'n', label: 'File', className: 'wrap', render: (f) => <><b>{f.name}</b><div className="faint" style={{ fontSize: 11 }}><code>{f.sha256}</code></div></> },
            { key: 's', label: 'Size', render: (f) => fmt.bytes(f.size) },
            { key: 'g', label: 'Verified', className: 'wrap', render: (f) => <span style={{ fontSize: 12 }}>{f.signer ?? '—'}</span> },
          ]} />
        </>}
        <b style={{ fontSize: 13 }}>Test Machines</b>
        <ErrorBox error={tests.error} />
        <DataTable rows={(tests.data ?? []).map((t) => ({ ...t, id: t.assetId }))} empty={tests.loading ? 'Loading…' : 'Not tested yet.'} columns={[
          { key: 'd', label: 'Device', render: (t) => <Link to={`/assets/${t.assetId}`}><b>{t.device ?? '—'}</b></Link> },
          { key: 's', label: 'Result', render: (t) => <Pill tone={t.state === 'healthy' ? 'ok' : t.state === 'failed' || t.state === 'unhealthy' ? 'crit' : 'warn'}>{fmt.label(t.state)}</Pill> },
          { key: 'm', label: 'Detail', className: 'wrap', render: (t) => <span style={{ fontSize: 12.5 }}>{t.message}{t.health?.services?.length ? <div className="faint" style={{ fontSize: 11.5 }}>{t.health.services.map((s) => `${s.name}: ${s.status}`).join(', ')}</div> : null}</span> },
          { key: 't', label: 'When', render: (t) => fmt.ago(t.checkedAt ?? t.installedAt ?? t.updatedAt) },
        ]} />
      </div>
    </Modal>
  );
}

// ---- dialogs ----------------------------------------------------------------------------------------------------------

function ServerDialog({ server, onClose, onSaved }: { server: Server | null; onClose: () => void; onSaved: (m: string) => void }) {
  const [device, setDevice] = useState<{ id: string; name: string } | null>(server ? { id: server.assetId, name: server.device ?? server.assetId } : null);
  const [f, setF] = useState({
    address: server?.address ?? '', port: server?.port ?? 8445, storePath: server?.storePath ?? '', retentionDays: server?.retentionDays ?? 90,
    avMode: server?.avMode ?? 'defender', avCommand: server?.avCommand ?? '', avArguments: server?.avArguments ?? '{file}', avCleanCodes: server?.avCleanCodes ?? '0',
    avFolder: server?.avFolder ?? '', avWaitSeconds: server?.avWaitSeconds ?? 120,
  });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  async function save() {
    if (!device) return;
    setBusy(true); setError(null);
    try {
      await api.put('/patches/staging/server', { ...f, assetId: device.id, address: f.address || null, storePath: f.storePath || null });
      onSaved(`${device.name} is the staging server. It sets itself up within a minute or two (certificate, port ${f.port}, firewall rule).`);
    } catch (e) { setError(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal wide title={server ? 'Edit the Staging Server' : 'Set Up the Staging Server'} onClose={onClose} footer={<>
      <button className="btn" onClick={onClose} disabled={busy}>Cancel</button>
      <button className="btn primary" disabled={busy || !device} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
    </>}>
      <div className="form-v">
        {error && <Callout tone="crit" icon="alert">{error}</Callout>}
        <Section title="Device" sub="A Windows device with the Zentriq Agent of build 152 or later. It needs outbound HTTPS to Microsoft and must be reachable by the devices on the port below.">
          {device ? <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}><b>{device.name}</b><button type="button" className="btn sm" onClick={() => setDevice(null)}>Change</button></div>
            : <DevicePicker onPick={setDevice} />}
          <Fields>
            <Field label="Address devices use" optional hint="Host name or IP address; empty: the device's full computer name."><input className="in" value={f.address} onChange={(e) => setF({ ...f, address: e.target.value })} placeholder="patchstage.corp.example" maxLength={255} /></Field>
            <Field label="Port (HTTPS)"><input className="in" type="number" min={1024} max={65535} value={f.port} onChange={(e) => setF({ ...f, port: Number(e.target.value) })} /></Field>
            <Field label="Folder for the updates" optional hint="A dedicated data disk is best; empty: %ProgramData%\Zentriq\PatchStore."><input className="in" value={f.storePath} onChange={(e) => setF({ ...f, storePath: e.target.value })} placeholder="D:\ZentriqPatches" /></Field>
            <Field label="Keep files (days)" hint="Files of rejected or replaced updates are deleted after this."><input className="in" type="number" min={7} max={3650} value={f.retentionDays} onChange={(e) => setF({ ...f, retentionDays: Number(e.target.value) })} /></Field>
          </Fields>
        </Section>
        <Section title="Antivirus" sub="Every file is scanned before it is stored; a detection blocks the update.">
          <Field label="Scan with">
            <select className="in" value={f.avMode} onChange={(e) => setF({ ...f, avMode: e.target.value as typeof f.avMode })}>
              <option value="defender">Microsoft Defender (built into Windows Server)</option>
              <option value="command">Our own antivirus: command-line scanner</option>
              <option value="folder">Our own antivirus: a folder it watches</option>
            </select>
          </Field>
          {f.avMode === 'command' && <Fields>
            <Field label="Scanner program" required hint="Full path on the staging server."><input className="in" value={f.avCommand} onChange={(e) => setF({ ...f, avCommand: e.target.value })} placeholder="C:\Program Files\Vendor\scan.exe" /></Field>
            <Field label="Arguments" hint="{file} is replaced by the file to scan."><input className="in" value={f.avArguments} onChange={(e) => setF({ ...f, avArguments: e.target.value })} placeholder="/scan {file}" /></Field>
            <Field label="Exit codes that mean clean"><input className="in" value={f.avCleanCodes} onChange={(e) => setF({ ...f, avCleanCodes: e.target.value })} placeholder="0" /></Field>
          </Fields>}
          {f.avMode === 'folder' && <Fields>
            <Field label="Watched folder" required hint="A folder your antivirus scans on access. A copy of each file is put there; if the antivirus removes or changes it, the update is blocked."><input className="in" value={f.avFolder} onChange={(e) => setF({ ...f, avFolder: e.target.value })} placeholder="D:\AVScan" /></Field>
            <Field label="Wait (seconds)"><input className="in" type="number" min={10} max={3600} value={f.avWaitSeconds} onChange={(e) => setF({ ...f, avWaitSeconds: Number(e.target.value) })} /></Field>
          </Fields>}
        </Section>
      </div>
    </Modal>
  );
}

function SettingsDialog({ settings, machines, onClose, onSaved }: { settings: StagingSettings; machines: TestMachine[]; onClose: () => void; onSaved: (m: string) => void }) {
  const [f, setF] = useState({ ...settings, servicesText: settings.services.join(', ') });
  const names = Object.fromEntries(machines.map((m) => [m.assetId, m.device]));
  const [assets, setAssets] = useState<{ id: string; name: string }[]>(settings.testAssetIds.map((id) => ({ id, name: names[id] ?? id })));
  const groups = useApi(() => api.get<GroupLite[]>('/deployment/groups').catch(() => [] as GroupLite[]), []);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const toggle = (list: string[], v: string) => (list.includes(v) ? list.filter((x) => x !== v) : [...list, v]);
  async function save() {
    setBusy(true); setError(null);
    try {
      const { servicesText, ...rest } = f;
      await api.put('/patches/staging/settings', { ...rest, testAssetIds: assets.map((a) => a.id), services: servicesText.split(/[,;\n]/).map((s) => s.trim()).filter(Boolean) });
      onSaved('Staging settings saved.');
    } catch (e) { setError(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal wide title="Staging Settings" onClose={onClose} footer={<>
      <button className="btn" onClick={onClose} disabled={busy}>Cancel</button>
      <button className="btn primary" disabled={busy || (f.autoStage && f.classifications.length === 0)} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
    </>}>
      <div className="form-v">
        {error && <Callout tone="crit" icon="alert">{error}</Callout>}
        <Section title="Which Updates" sub="Windows updates and other Microsoft software from Windows Update. Microsoft Defender definition updates always come from each device's own source (several a day).">
          <Check checked={f.autoStage} onChange={(v) => setF({ ...f, autoStage: v })} hint="Off: only updates you send from Missing Updates go through staging.">Send new updates that devices miss to the staging server automatically</Check>
          <Choices>{CLASSES.map(([k, l]) => <Check key={k} checked={f.classifications.includes(k)} disabled={!f.autoStage} onChange={() => setF({ ...f, classifications: toggle(f.classifications, k) })}>{l}</Check>)}</Choices>
        </Section>
        <Section title="Windows Test Machines" sub="Devices like the ones in production: one per Windows version and role. Virtual machines with snapshots are easiest to put back after a failed test. Linux test machines come with Linux staging.">
          <DevicePicker onPick={(d) => { if (!assets.some((a) => a.id === d.id)) setAssets([...assets, d]); }} />
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6 }}>{assets.map((a) => <span key={a.id} className="chip">{a.name}<button type="button" className="btn sm" aria-label={`Remove ${a.name}`} onClick={() => setAssets(assets.filter((x) => x.id !== a.id))}>✕</button></span>)}</div>
          {(groups.data ?? []).length > 0 && <div className="ff"><span className="ff-l">Device groups<span className="opt">optional</span></span>
            <Choices>{(groups.data ?? []).map((g) => <Check key={g.id} checked={f.testGroupIds.includes(g.id)} onChange={() => setF({ ...f, testGroupIds: toggle(f.testGroupIds, g.id) })}>{g.name} ({g.devices})</Check>)}</Choices>
          </div>}
        </Section>
        <Section title="Checks and Approval">
          <Fields>
            <Field label="Watch after installing (days)" hint="The soak period: the update stays on the test machines this long before it passes. 0: passes after the first check."><input className="in" type="number" min={0} max={60} value={f.soakDays} onChange={(e) => setF({ ...f, soakDays: Number(e.target.value) })} /></Field>
            <Field label="Critical events allowed" hint="Critical events in the System log after the update. Crashes and unexpected shutdowns always fail the test."><input className="in" type="number" min={0} max={1000} value={f.maxCriticalEvents} onChange={(e) => setF({ ...f, maxCriticalEvents: Number(e.target.value) })} /></Field>
          </Fields>
          <Field label="Services that must be running" optional hint="Windows service names, separated by commas (for example Spooler, MSSQLSERVER, W3SVC)."><input className="in" value={f.servicesText} onChange={(e) => setF({ ...f, servicesText: e.target.value })} placeholder="Spooler, W3SVC" /></Field>
          <Check checked={f.autoPromote} onChange={(v) => setF({ ...f, autoPromote: v })} hint="Off: each update waits at Passed until someone approves it.">Approve for production automatically once an update passes</Check>
        </Section>
        <Section title="Default Source for Windows Updates" sub="Used by new deployments and policies; each one can choose otherwise.">
          <select className="in" value={f.defaultSource} onChange={(e) => setF({ ...f, defaultSource: e.target.value as 'direct' | 'staging' })}>
            <option value="direct">Each device's own source (Windows Update / WSUS)</option>
            <option value="staging">Through the staging server (only approved updates)</option>
          </select>
        </Section>
      </div>
    </Modal>
  );
}

function CatalogDialog({ onClose, onDone }: { onClose: () => void; onDone: (m: string) => void }) {
  const [f, setF] = useState({ updateId: '', title: '', kb: '', classification: 'security', product: '' });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  async function go() {
    setBusy(true); setError(null);
    try { await api.post('/patches/staging/catalog', { ...f, kb: f.kb || null, product: f.product || null }); onDone(`${f.title} sent to the staging server.`); }
    catch (e) { setError(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal title="Stage an Update From the Microsoft Update Catalog" onClose={onClose} footer={<>
      <button className="btn" onClick={onClose} disabled={busy}>Cancel</button>
      <button className="btn primary" disabled={busy || !f.updateId.trim() || !f.title.trim()} onClick={() => void go()}>{busy ? 'Sending…' : 'Send to Staging'}</button>
    </>}>
      <div className="form-v">
        {error && <Callout tone="crit" icon="alert">{error}</Callout>}
        <p className="faint" style={{ fontSize: 12.5, margin: 0 }}>For an update no device has reported yet. On catalog.update.microsoft.com, open the update: its id is the GUID after <code>updateid=</code> in the address.</p>
        <Field label="Update id" required><input className="in" value={f.updateId} onChange={(e) => setF({ ...f, updateId: e.target.value })} placeholder="00000000-0000-0000-0000-000000000000" /></Field>
        <Field label="Title" required><input className="in" value={f.title} onChange={(e) => setF({ ...f, title: e.target.value })} maxLength={500} placeholder="2026-12 Cumulative Update for Windows Server 2022 (KB…)" /></Field>
        <Fields>
          <Field label="KB" optional><input className="in" value={f.kb} onChange={(e) => setF({ ...f, kb: e.target.value })} placeholder="5048654" /></Field>
          <Field label="Classification"><select className="in" value={f.classification} onChange={(e) => setF({ ...f, classification: e.target.value })}>{CLASSES.map(([k, l]) => <option key={k} value={k}>{l}</option>)}</select></Field>
        </Fields>
        <Field label="Product" optional><input className="in" value={f.product} onChange={(e) => setF({ ...f, product: e.target.value })} placeholder="Windows Server 2022" /></Field>
      </div>
    </Modal>
  );
}
