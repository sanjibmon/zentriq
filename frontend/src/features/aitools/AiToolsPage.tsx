import { useState } from 'react';
import { api } from '../../api/client';
import type { AiApplicationRow, AiCategory, AiDetectionRow, AiEvidenceRow, AiHistoryRow, AiSignature, AiSignatureList, AiSummary, Paged } from '../../api/types';
import { Link } from '../../app/router';
import { useAuth } from '../../app/auth';
import { useApi } from '../../app/useApi';
import { useSticky } from '../../app/sticky';
import { Modal } from '../../components/Modal';
import { Callout, DataTable, ErrorBox, fmt, Kpis, Loading, PageHead, Pager, Panel, Pill } from '../../components/ui';
import { DEVICE_TYPES } from '../assets/deviceTypes';
import { useDepartments } from '../departments/Departments';
import { useLocations } from '../locations/Locations';
import { CATEGORY_LABEL, Confidence, STATUS_FILTERS, STATUS_LABEL, StatusFlags } from './aiLabels';

type Tab = 'overview' | 'detections' | 'applications' | 'packages' | 'signatures' | 'history';
type Filters = { location: string; department: string; deviceType: string; os: string; category: string; vendor: string; status: string; q: string };
const EMPTY: Filters = { location: '', department: '', deviceType: '', os: '', category: '', vendor: '', status: '', q: '' };

/**
 * AI Tools (build 176): AI desktop apps, coding assistants, local LLM runtimes, agent frameworks, agent runtimes and
 * AI orchestration platforms on the inventoried devices, with what was observed (installed, running, service,
 * network, execution), the evidence, confidence and history, and the signature catalogue.
 */
export function AiToolsPage() {
  const initial = new URLSearchParams(window.location.search).get('tab') as Tab | null;
  const [tab, setTab] = useState<Tab>(initial && ['overview', 'detections', 'applications', 'packages', 'signatures', 'history'].includes(initial) ? initial : 'overview');
  const [filters, setFilters] = useSticky<Filters>('AiToolsPage.filters', EMPTY);
  const query = { ...filters };
  const summary = useApi(() => api.get<AiSummary>('/ai/summary', query), [JSON.stringify(filters)]);
  const go = (t: Tab, f?: Partial<Filters>) => { if (f) setFilters({ ...filters, ...f }); setTab(t); };
  const s = summary.data;
  return (
    <>
      <PageHead title="AI Asset Intelligence" icon="sparkle" desc="AI applications, local model runtimes, agent frameworks and AI services found on your devices — with the evidence for each." />
      <div className="tabs" role="tablist">
        {([['overview', 'Overview'], ['detections', 'Detections'], ['applications', 'By product'], ['packages', 'AI packages'], ['history', 'Changes'], ['signatures', 'Signature catalogue']] as [Tab, string][]).map(([k, l]) =>
          <button key={k} role="tab" aria-selected={tab === k} className={tab === k ? 'on' : ''} onClick={() => setTab(k)}>{l}</button>)}
      </div>
      {tab !== 'signatures' && tab !== 'packages' && tab !== 'history' && <FilterBar filters={filters} vendors={s?.vendors ?? []} onChange={setFilters} />}
      <ErrorBox error={summary.error} />
      {tab === 'overview' && (s ? <Overview s={s} go={go} /> : <Loading />)}
      {tab === 'detections' && <Detections filters={filters} />}
      {tab === 'applications' && <Applications filters={filters} onPick={(name) => { setFilters({ ...filters, q: name }); setTab('detections'); }} />}
      {tab === 'packages' && <Packages />}
      {tab === 'history' && <History />}
      {tab === 'signatures' && <Signatures onChanged={summary.reload} />}
    </>
  );
}

function FilterBar({ filters, vendors, onChange }: { filters: Filters; vendors: string[]; onChange: (f: Filters) => void }) {
  const deps = useDepartments();
  const locs = useLocations();
  const [q, setQ] = useState(filters.q);
  const set = (k: keyof Filters, v: string) => onChange({ ...filters, [k]: v });
  const any = Object.values(filters).some((v) => v);
  return (
    <form className="toolbar-row" onSubmit={(e) => { e.preventDefault(); set('q', q.trim()); }} style={{ flexWrap: 'wrap' }}>
      <input className="in grow" placeholder="Search product or device…" value={q} onChange={(e) => { setQ(e.target.value); if (!e.target.value) set('q', ''); }} aria-label="Search AI tools" />
      <select className="in" value={filters.category} onChange={(e) => set('category', e.target.value)} aria-label="AI category">
        <option value="">All AI categories</option>
        {(Object.keys(CATEGORY_LABEL) as AiCategory[]).map((c) => <option key={c} value={c}>{CATEGORY_LABEL[c]}</option>)}
      </select>
      <select className="in" value={filters.status} onChange={(e) => set('status', e.target.value)} aria-label="Installed or running">
        <option value="">Installed or running</option>
        {STATUS_FILTERS.map(([k, l]) => <option key={k} value={k}>{l}</option>)}
      </select>
      <select className="in" value={filters.vendor} onChange={(e) => set('vendor', e.target.value)} aria-label="Vendor">
        <option value="">All vendors</option>
        {vendors.map((v) => <option key={v} value={v}>{v}</option>)}
      </select>
      <select className="in" value={filters.os} onChange={(e) => set('os', e.target.value)} aria-label="Operating system">
        <option value="">All operating systems</option><option value="windows">Windows</option><option value="linux">Linux</option><option value="macos">macOS</option>
      </select>
      <select className="in" value={filters.deviceType} onChange={(e) => set('deviceType', e.target.value)} aria-label="Device type">
        <option value="">All device types</option>
        {DEVICE_TYPES.map((t) => <option key={t.key} value={t.key}>{t.label}</option>)}
      </select>
      <select className="in" value={filters.department} onChange={(e) => set('department', e.target.value)} aria-label="Department">
        <option value="">All departments</option><option value="none">Not assigned</option>
        {(deps.data?.items ?? []).map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}
      </select>
      <select className="in" value={filters.location} onChange={(e) => set('location', e.target.value)} aria-label="Location">
        <option value="">All locations</option><option value="none">No location</option>
        {(locs.data?.items ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
      </select>
      <button className="btn" type="submit">Search</button>
      {any && <button className="btn" type="button" onClick={() => { setQ(''); onChange(EMPTY); }}>Clear</button>}
    </form>
  );
}

function Overview({ s, go }: { s: AiSummary; go: (t: Tab, f?: Partial<Filters>) => void }) {
  const cats = Object.entries(s.byCategory).sort((a, b) => b[1] - a[1]);
  const max = Math.max(1, ...cats.map((c) => c[1]));
  return (
    <>
      <Kpis items={[
        { label: 'AI applications detected', value: s.applications, sub: `${s.detections} detection(s)` },
        { label: 'AI-enabled endpoints', value: s.endpoints },
        { label: 'Local LLM runtimes', value: s.runtimes, sub: `${s.runtimesRunning} running · ${s.models} model(s) seen` },
        { label: 'Agent frameworks', value: s.frameworks, sub: `${s.frameworksInUse} in use by a running application` },
        { label: 'Identified AI services', value: s.services, sub: `${s.servicesRunning} running` },
        { label: 'Running AI tools', value: s.running, sub: `${s.agentInstances} agent instance(s)` },
        { label: 'New in the last 7 days', value: s.newLast7Days },
        { label: 'Average confidence', value: s.averageConfidence == null ? '—' : `${s.averageConfidence}%`, sub: `Last detection ${fmt.ago(s.lastDetection)}` },
      ]} />
      <div className="grid-2">
        <Panel title="By AI category" sub="Click a category to see its detections.">
          {cats.length === 0 ? <div className="faint">Nothing detected yet. AI tools are found by the Zentriq Agent and by scans with credentials (WinRM, SSH); scans with the "AI services" port profile find AI services that answer on the network.</div> :
            cats.map(([c, n]) => (
              <button key={c} className="linkish" style={{ display: 'block', width: '100%', textAlign: 'left', margin: '6px 0' }} onClick={() => go('detections', { category: c })}>
                <div style={{ display: 'flex', justifyContent: 'space-between' }}><span>{CATEGORY_LABEL[c as AiCategory] ?? c}</span><b>{n}</b></div>
                <div style={{ height: 6, background: 'var(--line, #e5e7eb)', borderRadius: 3 }}><div style={{ width: `${(n / max) * 100}%`, height: 6, borderRadius: 3, background: 'var(--accent, #6d5efc)' }} /></div>
              </button>
            ))}
        </Panel>
        <Panel title="By what was observed" sub="The strongest status of each detection.">
          {['execution_observed', 'running', 'network_reachable', 'service_registered', 'installed', 'unknown'].filter((k) => s.byStatus[k]).map((k) => (
            <div key={k} style={{ display: 'flex', justifyContent: 'space-between', margin: '6px 0' }}>
              <button className="linkish" onClick={() => go('detections', { status: k === 'running' ? 'running' : k === 'installed' ? 'installed_only' : k })}>{STATUS_LABEL[k]}</button><b>{s.byStatus[k]}</b>
            </div>
          ))}
          <Callout tone="info" icon="info">
            Installed is not running, and running is not an agent: a Python library alone, an open port, a desktop app or a host name is never reported as an active agent.
            Signature catalogue {s.catalogVersion} · {s.signatures} signatures.
          </Callout>
        </Panel>
      </div>
    </>
  );
}

function Detections({ filters }: { filters: Filters }) {
  const [page, setPage] = useState(1);
  const pageSize = 50;
  const data = useApi(() => api.get<Paged<AiDetectionRow>>('/ai/detections', { ...filters, page, pageSize }), [JSON.stringify(filters), page]);
  const [open, setOpen] = useState<AiDetectionRow | null>(null);
  return (
    <Panel flush>
      <ErrorBox error={data.error} />
      <DataTable rows={data.data?.items ?? []} empty={data.loading ? 'Loading…' : 'No AI tools match these filters.'} onRow={setOpen} rowTitle="Show the evidence" columns={[
        { key: 'n', label: 'AI tool', className: 'wrap', render: (d) => <><b>{d.name}</b>{d.version && <span className="faint"> {d.version}</span>}<div className="faint" style={{ fontSize: 11 }}>{d.vendor ?? ''} · {CATEGORY_LABEL[d.category] ?? d.category}{d.source === 'network' ? ' · from a network scan' : ''}</div></> },
        { key: 'dev', label: 'Device', render: (d) => <Link to={`/ai-tools/devices/${d.assetId}`}>{d.device ?? d.ip ?? d.assetId}</Link> },
        { key: 's', label: 'Observed', className: 'wrap', render: (d) => <StatusFlags d={d} /> },
        { key: 'm', label: 'Models / endpoints', className: 'wrap', render: (d) => <span className="faint" style={{ fontSize: 11 }}>{[...d.models.slice(0, 3), ...d.endpoints.slice(0, 2)].join(', ') || '—'}</span> },
        { key: 'c', label: 'Confidence', render: (d) => <Confidence value={d.confidence} /> },
        { key: 'os', label: 'OS', render: (d) => d.os ?? '—' },
        { key: 'f', label: 'First seen', render: (d) => fmt.day(d.firstSeen) },
        { key: 'l', label: 'Last detection', render: (d) => fmt.ago(d.lastSeen) },
      ]} />
      {data.data && <Pager page={page} pageSize={pageSize} total={data.data.total} onPage={setPage} />}
      {open && <EvidenceDialog id={open.id} onClose={() => setOpen(null)} />}
    </Panel>
  );
}

export function EvidenceDialog({ id, onClose }: { id: number; onClose: () => void }) {
  const data = useApi(() => api.get<{ detection: AiDetectionRow & { signatureVersion: string | null }; evidence: AiEvidenceRow[]; history: AiHistoryRow[] }>(`/ai/detections/${id}`), [id]);
  const d = data.data?.detection;
  return (
    <Modal title={d ? `${d.name} on ${d.device ?? 'device'}` : 'Evidence'} wide onClose={onClose} footer={<button className="btn" onClick={onClose}>Close</button>}>
      <ErrorBox error={data.error} />
      {!d ? <Loading /> : <>
        <div style={{ display: 'flex', gap: 12, flexWrap: 'wrap', alignItems: 'center', marginBottom: 10 }}>
          <StatusFlags d={d} /><Confidence value={d.confidence} />
          <span className="faint">{CATEGORY_LABEL[d.category]} · {d.vendor ?? ''}{d.version ? ` · version ${d.version}` : ''} · signature {d.signatureVersion ?? '—'}</span>
        </div>
        {d.models.length > 0 && <p><b>Models</b> (from the runtime's own local interface): {d.models.join(', ')}</p>}
        {d.endpoints.length > 0 && <p><b>Endpoints</b>: <span className="mono">{d.endpoints.join(', ')}</span></p>}
        <DataTable rows={(data.data?.evidence ?? []).map((e, i) => ({ ...e, id: i }))} filters={false} columns={[
          { key: 't', label: 'Evidence', render: (e) => e.type },
          { key: 's', label: 'Shows', render: (e) => <Pill tone={e.status === 'supporting' ? '' : e.status === 'installed' ? '' : 'info'}>{STATUS_LABEL[e.status] ?? e.status}</Pill> },
          { key: 'd', label: 'Detail', className: 'wrap', render: (e) => <span style={{ fontSize: 12 }}>{e.detail}</span> },
          { key: 'c', label: 'Confidence', render: (e) => `${e.confidence}%` },
        ]} />
        <h4>History</h4>
        <DataTable rows={(data.data?.history ?? []).map((h, i) => ({ ...h, id: i }))} filters={false} empty="No changes recorded." columns={[
          { key: 'a', label: 'When', render: (h) => fmt.date(h.at) },
          { key: 'e', label: 'Event', render: (h) => <Pill tone={h.event === 'removed' ? 'warn' : h.event === 'detected' ? 'ok' : 'info'}>{h.event}</Pill> },
          { key: 'd', label: 'Detail', className: 'wrap', render: (h) => <span style={{ fontSize: 12 }}>{h.detail ?? `${STATUS_LABEL[h.status ?? ''] ?? ''} ${h.version ?? ''}`}</span> },
        ]} />
      </>}
    </Modal>
  );
}

function Applications({ filters, onPick }: { filters: Filters; onPick: (name: string) => void }) {
  const data = useApi(() => api.get<AiApplicationRow[]>('/ai/applications', { ...filters }), [JSON.stringify(filters)]);
  return (
    <Panel flush>
      <ErrorBox error={data.error} />
      <DataTable rows={(data.data ?? []).map((r) => ({ ...r, id: r.key }))} empty={data.loading ? 'Loading…' : 'No AI tools match these filters.'} onRow={(r) => onPick(r.name)} rowTitle="Show the devices" columns={[
        { key: 'n', label: 'Product', className: 'wrap', render: (r) => <><b>{r.name}</b><div className="faint" style={{ fontSize: 11 }}>{r.vendor ?? ''}</div></> },
        { key: 'c', label: 'Category', render: (r) => CATEGORY_LABEL[r.category] ?? r.category },
        { key: 'd', label: 'Devices', render: (r) => r.devices },
        { key: 'i', label: 'Installed', render: (r) => r.installed },
        { key: 'r', label: 'Running', render: (r) => r.running },
        { key: 'x', label: 'Executing', render: (r) => r.executing },
        { key: 'w', label: 'Network', render: (r) => r.network },
        { key: 'v', label: 'Versions', className: 'wrap', render: (r) => r.versions.join(', ') || '—' },
        { key: 'cf', label: 'Confidence', render: (r) => <Confidence value={r.confidence} /> },
        { key: 'l', label: 'Last detection', render: (r) => fmt.ago(r.lastSeen) },
      ]} />
    </Panel>
  );
}

function Packages() {
  const [eco, setEco] = useState('pypi');
  const [q, setQ] = useState('');
  const [search, setSearch] = useState('');
  const data = useApi(() => api.get<{ ecosystem: string; name: string; devices: number; versions: string[] | null }[]>('/ai/packages', { ecosystem: eco, q: search }), [eco, search]);
  return (
    <Panel flush title="Packages on devices" sub="Python, Node.js, Store app and editor-extension packages the inventory found — the input the AI signatures match. A package is installed, not proof that anything runs.">
      <form className="toolbar-row" style={{ padding: '0 12px' }} onSubmit={(e) => { e.preventDefault(); setSearch(q); }}>
        <select className="in" value={eco} onChange={(e) => setEco(e.target.value)} aria-label="Ecosystem">
          <option value="pypi">Python (pip)</option><option value="npm">Node.js (npm)</option><option value="appx">Windows Store apps</option><option value="vscode">Editor extensions</option>
        </select>
        <input className="in grow" placeholder="Package name…" value={q} onChange={(e) => setQ(e.target.value)} aria-label="Package name" />
        <button className="btn" type="submit">Search</button>
      </form>
      <ErrorBox error={data.error} />
      <DataTable rows={(data.data ?? []).map((r) => ({ ...r, id: r.ecosystem + r.name }))} empty={data.loading ? 'Loading…' : 'No packages collected yet (agents from build 176, SSH scans).'} columns={[
        { key: 'n', label: 'Package', render: (r) => <span className="mono">{r.name}</span> },
        { key: 'd', label: 'Devices', render: (r) => r.devices },
        { key: 'v', label: 'Versions', className: 'wrap', render: (r) => (r.versions ?? []).join(', ') || '—' },
      ]} />
    </Panel>
  );
}

function History() {
  const data = useApi(() => api.get<AiHistoryRow[]>('/ai/history', { days: 30 }), []);
  return (
    <Panel flush title="Changes in the last 30 days" sub="AI tools that appeared, changed status or version, or disappeared.">
      <ErrorBox error={data.error} />
      <DataTable rows={(data.data ?? []).map((h, i) => ({ ...h, id: i }))} empty={data.loading ? 'Loading…' : 'No changes.'} columns={[
        { key: 'a', label: 'When', render: (h) => fmt.date(h.at) },
        { key: 'dev', label: 'Device', render: (h) => h.assetId ? <Link to={`/ai-tools/devices/${h.assetId}`}>{h.device ?? h.assetId}</Link> : '—' },
        { key: 'n', label: 'AI tool', render: (h) => <b>{h.name}</b> },
        { key: 'e', label: 'Event', render: (h) => <Pill tone={h.event === 'removed' ? 'warn' : h.event === 'detected' ? 'ok' : 'info'}>{h.event === 'detected' ? 'New' : h.event === 'removed' ? 'Gone' : 'Changed'}</Pill> },
        { key: 'd', label: 'Detail', className: 'wrap', render: (h) => <span style={{ fontSize: 12 }}>{h.detail ?? ''}</span> },
        { key: 's', label: 'Source', render: (h) => h.source === 'network' ? 'Network scan' : 'Inventory' },
      ]} />
    </Panel>
  );
}

const TEMPLATE: AiSignature = {
  key: 'my-ai-tool', name: 'My AI tool', vendor: 'Example Ltd', category: 'agent_runtime', os: ['windows', 'linux'], confidence: 'high',
  description: 'In-house agent service.', software: [{ name: '^My AI Tool$' }], packages: [{ ecosystem: 'pypi', name: 'my-ai-tool' }],
  executables: ['my-ai-tool', 'my-ai-tool.exe'], services: ['my-ai-tool'], containers: ['registry.example.com/my-ai-tool'], ports: [9900],
  endpoints: [{ port: 9900, path: '/health', contains: '"service"\\s*:\\s*"my-ai-tool"', versionPattern: '"version"\\s*:\\s*"([^"]+)"', network: true }],
};

function Signatures({ onChanged }: { onChanged: () => void }) {
  const { can } = useAuth();
  const manage = can('scans.profiles');
  const data = useApi(() => api.get<AiSignatureList>('/ai/signatures'), []);
  const [edit, setEdit] = useState<{ key: string | null; text: string } | null>(null);
  const [view, setView] = useState<AiSignature | null>(null);
  const [msg, setMsg] = useState<{ tone: 'info' | 'crit'; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [filter, setFilter] = useState('');
  async function act(fn: () => Promise<unknown>, ok: string) {
    setBusy(true); setMsg(null);
    try { await fn(); setMsg({ tone: 'info', text: ok }); data.reload(); onChanged(); } catch (e) { setMsg({ tone: 'crit', text: e instanceof Error ? e.message : String(e) }); } finally { setBusy(false); }
  }
  const f = filter.trim().toLowerCase();
  const rows = [
    ...(data.data?.custom ?? []).filter((c) => c.signature).map((c) => ({ id: 'c:' + c.signature!.key, sig: c.signature!, builtin: false, overridden: false, enabled: c.enabled, devices: c.devices })),
    ...(data.data?.builtin ?? []).map((b) => ({ id: 'b:' + b.signature.key, sig: b.signature, builtin: true, overridden: b.overridden, enabled: b.enabled, devices: b.devices })),
  ].filter((r) => !f || r.sig.name.toLowerCase().includes(f) || r.sig.key.includes(f) || (r.sig.vendor ?? '').toLowerCase().includes(f));
  return (
    <>
      {msg && <Callout tone={msg.tone} icon={msg.tone === 'crit' ? 'alert' : 'info'}>{msg.text}</Callout>}
      <Panel flush title={`Signature catalogue ${data.data?.catalogVersion ?? ''}`}
        sub="Each signature names what identifies a product: programs, registry keys, packages, executables, paths, services, containers and HTTP endpoints. Ports only support other evidence. New signatures need no agent or server update."
        right={<div style={{ display: 'flex', gap: 6 }}>
          <input className="in" placeholder="Filter…" value={filter} onChange={(e) => setFilter(e.target.value)} aria-label="Filter signatures" />
          {manage && <button className="btn sm" disabled={busy} onClick={() => void act(() => api.post('/ai/reevaluate'), 'The catalogue was applied to every device\'s stored inventory.')}>Apply to stored inventory</button>}
          {manage && <button className="btn sm primary" onClick={() => setEdit({ key: null, text: JSON.stringify(TEMPLATE, null, 2) })}>Add signature</button>}
        </div>}>
        <ErrorBox error={data.error} />
        <DataTable rows={rows} empty={data.loading ? 'Loading…' : 'No signatures.'} onRow={(r) => setView(r.sig)} rowTitle="Show the signature" columns={[
          { key: 'n', label: 'Product', className: 'wrap', render: (r) => <><b>{r.sig.name}</b><div className="faint mono" style={{ fontSize: 11 }}>{r.sig.key}</div></> },
          { key: 'v', label: 'Vendor', render: (r) => r.sig.vendor ?? '—' },
          { key: 'c', label: 'Category', render: (r) => CATEGORY_LABEL[r.sig.category] ?? r.sig.category },
          { key: 'o', label: 'OS', render: (r) => r.sig.os.join(', ') },
          { key: 'i', label: 'Identifiers', className: 'wrap', render: (r) => <span className="faint" style={{ fontSize: 11 }}>{identifiers(r.sig)}</span> },
          { key: 'cf', label: 'Confidence', render: (r) => r.sig.confidence },
          { key: 'sv', label: 'Version', render: (r) => <span className="mono" style={{ fontSize: 11 }}>{r.sig.signatureVersion ?? '—'}</span> },
          { key: 'd', label: 'Devices', render: (r) => r.devices },
          { key: 't', label: '', render: (r) => <span style={{ display: 'inline-flex', gap: 4 }}>{r.builtin ? <Pill>{r.overridden ? 'Built-in (customised)' : 'Built-in'}</Pill> : <Pill tone="info">Custom</Pill>}{!r.enabled && <Pill tone="warn">Off</Pill>}</span> },
          ...(manage ? [{
            key: 'x', label: '', render: (r: { sig: AiSignature; builtin: boolean; enabled: boolean }) => (
              <span style={{ display: 'inline-flex', gap: 4 }} onClick={(e) => e.stopPropagation()}>
                <button className="btn sm" onClick={() => setEdit({ key: r.sig.key, text: JSON.stringify(r.sig, null, 2) })}>{r.builtin ? 'Customise' : 'Edit'}</button>
                <button className="btn sm" disabled={busy} onClick={() => void act(() => api.post(`/ai/signatures/${r.sig.key}/enabled`, { enabled: !r.enabled }), `${r.sig.name} switched ${r.enabled ? 'off' : 'on'}.`)}>{r.enabled ? 'Switch off' : 'Switch on'}</button>
                {!r.builtin && <button className="btn sm danger" disabled={busy} onClick={() => void act(() => api.del(`/ai/signatures/${r.sig.key}`), `${r.sig.name} deleted.`)}>Delete</button>}
              </span>
            ),
          }] : []),
        ]} />
      </Panel>
      {view && <Modal title={view.name} wide onClose={() => setView(null)} footer={<button className="btn" onClick={() => setView(null)}>Close</button>}>
        <p className="faint">{view.description}</p>
        <pre className="mono" style={{ fontSize: 12, whiteSpace: 'pre-wrap', maxHeight: 480, overflow: 'auto' }}>{JSON.stringify(view, null, 2)}</pre>
      </Modal>}
      {edit && <SignatureEditor initial={edit} onClose={() => setEdit(null)} onSaved={(t) => { setEdit(null); setMsg({ tone: 'info', text: t }); data.reload(); onChanged(); }} />}
    </>
  );
}

function identifiers(s: AiSignature): string {
  const parts: string[] = [];
  if (s.software?.length) parts.push(`${s.software.length} program`);
  if (s.registry?.length) parts.push(`${s.registry.length} registry`);
  if (s.packages?.length) parts.push(s.packages.map((p) => `${p.ecosystem}:${p.name}`).slice(0, 3).join(' '));
  if (s.executables?.length) parts.push(s.executables.slice(0, 2).join(' '));
  if (s.services?.length) parts.push(`service ${s.services.join(' ')}`);
  if (s.containers?.length) parts.push(`image ${s.containers[0]}`);
  if (s.endpoints?.length) parts.push(`${s.endpoints.length} endpoint`);
  return parts.join(' · ');
}

function SignatureEditor({ initial, onClose, onSaved }: { initial: { key: string | null; text: string }; onClose: () => void; onSaved: (msg: string) => void }) {
  const [text, setText] = useState(initial.text);
  const [errors, setErrors] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  function parse(): AiSignature | null {
    try { return JSON.parse(text) as AiSignature; } catch (e) { setErrors([`Not valid JSON: ${e instanceof Error ? e.message : String(e)}`]); return null; }
  }
  async function validate() {
    const sig = parse(); if (!sig) return;
    const r = await api.post<{ valid: boolean; errors: string[] }>('/ai/signatures/validate', sig);
    setErrors(r.valid ? ['Valid.'] : r.errors);
  }
  async function save() {
    const sig = parse(); if (!sig) return;
    setBusy(true);
    try {
      if (initial.key) await api.put(`/ai/signatures/${initial.key}`, sig); else await api.post('/ai/signatures', sig);
      onSaved(`Signature ${sig.name} saved. It applies to the next inventory of each device; use "Apply to stored inventory" to apply it now.`);
    } catch (e) { setErrors([e instanceof Error ? e.message : String(e)]); } finally { setBusy(false); }
  }
  return (
    <Modal title={initial.key ? `Signature ${initial.key}` : 'New AI signature'} wide onClose={onClose}
      footer={<><button className="btn" onClick={onClose}>Cancel</button><button className="btn" disabled={busy} onClick={() => void validate()}>Check</button><button className="btn primary" disabled={busy} onClick={() => void save()}>Save</button></>}>
      <p className="faint" style={{ marginTop: 0 }}>
        Fields: key, name, vendor, category ({Object.keys(CATEGORY_LABEL).join(', ')}), os, confidence (high / medium / low), software (name / publisher patterns), registry,
        packages (pypi, npm, appx, vscode), executables, paths, services, containers, ports (supporting only), endpoints (port, path, contains, versionPattern, models, loadedPattern,
        network, requiresOther), versionPattern. Patterns are regular expressions. Saving a built-in key customises that built-in signature.
      </p>
      <textarea className="in mono" style={{ width: '100%', minHeight: 360, fontSize: 12 }} value={text} onChange={(e) => setText(e.target.value)} aria-label="Signature JSON" spellCheck={false} />
      {errors.length > 0 && <Callout tone={errors[0] === 'Valid.' ? 'info' : 'crit'} icon={errors[0] === 'Valid.' ? 'info' : 'alert'}>{errors.map((e, i) => <div key={i}>{e}</div>)}</Callout>}
    </Modal>
  );
}
