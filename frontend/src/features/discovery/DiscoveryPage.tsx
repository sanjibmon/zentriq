import { useEffect, useState, type FormEvent } from 'react';
import { api } from '../../api/client';
import type { DirectoryConnection, DiscoveryProfile, Paged, Scan, ScanResultRow } from '../../api/types';
import { CredentialDialog, CredentialsPanel } from './CredentialsPanel';
import { DirectoryPanel, errorText } from './DirectoryPanel';
import { AddressesPanel, NetworksPanel, PortProfilesPanel, ProfilesPanel } from './DiscoverySettings';
import { methodText, REACH_HELP, REACH_LABEL, REACH_ORDER, ReachPill, ServicesText } from './reach';
import { draftFromConfig, draftReady, draftToRequest, emptyDraft, ScanFields, type ScanDraft } from './ScanFields';
import { useAuth } from '../../app/auth';
import { Link, useRouter } from '../../app/router';
import { useSticky } from '../../app/sticky';
import { useApi } from '../../app/useApi';
import { Callout, DataTable, ErrorBox, fmt, Kpis, PageHead, Pager, Panel, Pill, statusTone } from '../../components/ui';
import { useConfirm } from '../../components/Confirm';

export function DiscoveryPage() {
  const { can } = useAuth();
  const { query, navigate } = useRouter();
  const confirm = useConfirm();
  const [page, setPage] = useState(1);
  const [open, setOpen] = useState(query.get('new') === '1');
  const initialTab = query.get('tab');
  const [tab, setTab] = useState<Tab>(TABS.some((t) => t.id === initialTab) ? (initialTab as Tab) : 'scans');
  const [adConnection, setAdConnection] = useState<string | null>(null);
  const [detail, setDetail] = useState<Scan | null>(null);
  const [picked, setPicked] = useState<string[]>([]);
  const [note, setNote] = useState<{ tone: 'ok' | 'crit'; text: string } | null>(null);
  const scans = useApi(() => api.get<Paged<Scan>>('/discovery/scans', { page, pageSize: 25, status: 'all' }), [page]);

  // Live progress while scans are running.
  const running = scans.data?.items.some((s) => ['queued', 'running', 'cancelling'].includes(s.status));
  useEffect(() => {
    if (!running) return;
    const t = setInterval(scans.reload, 4000);
    return () => clearInterval(t);
  }, [running, scans.reload]);

  async function cancel(id: string) {
    await api.post(`/discovery/scans/${id}/cancel`);
    scans.reload();
  }
  const finished = (sc: Scan) => !['queued', 'running', 'cancelling'].includes(sc.status);
  async function rerun(sc: Scan) {
    if (!(await confirm({ title: `Re-run scan "${sc.name || `#${sc.number}`}"?`, confirmLabel: 'Re-run scan', message: 'A new scan starts with the same targets, exclusions, credentials and options. This scan and its results are kept.' }))) return;
    try { await api.post(`/discovery/scans/${sc.id}/rerun`); setNote({ tone: 'ok', text: `Scan "${sc.name || `#${sc.number}`}" started again.` }); setPage(1); }
    catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    scans.reload();
  }
  async function removeOne(sc: Scan) {
    if (!(await confirm({ title: `Delete scan "${sc.name || `#${sc.number}`}"?`, danger: true, message: 'The scan, its per-device results and its log are deleted. Devices it found stay in the asset inventory.' }))) return;
    try { await api.del(`/discovery/scans/${sc.id}`); setNote({ tone: 'ok', text: 'Scan deleted.' }); } catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    setPicked((p) => p.filter((x) => x !== sc.id));
    scans.reload();
  }
  async function removePicked() {
    if (!(await confirm({ title: `Delete ${picked.length} selected scan(s)?`, danger: true, message: 'The scans, their per-device results and logs are deleted. Devices they found stay in the asset inventory.' }))) return;
    try { const r = await api.post<{ deleted: number }>('/discovery/scans/delete', { ids: picked }); setNote({ tone: 'ok', text: `${r.deleted} scan(s) deleted.` }); } catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    setPicked([]);
    scans.reload();
  }
  async function removeOld() {
    const v = await confirm({ title: 'Delete old scans', danger: true, message: 'Finished scans older than the number of days you enter are deleted with their results and logs. Devices they found stay in the asset inventory.', input: { label: 'Older than (days)', defaultValue: '30', type: 'number', min: 1 } });
    if (v === null) return;
    const days = Number(v);
    if (!Number.isInteger(days) || days < 1) { setNote({ tone: 'crit', text: 'Enter a whole number of days (1 or more).' }); return; }
    try { const r = await api.post<{ deleted: number }>('/discovery/scans/delete', { olderThanDays: days }); setNote({ tone: 'ok', text: `${r.deleted} scan(s) older than ${days} days deleted.` }); } catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    setPage(1);
    scans.reload();
  }
  const pageRows = scans.data?.items ?? [];
  const selectable = pageRows.filter(finished);
  const allPicked = selectable.length > 0 && selectable.every((r) => picked.includes(r.id));

  return (
    <>
      <PageHead title="Discovery & Scans"
        actions={can('scans.run') && <button className="btn primary" onClick={() => setOpen(true)}>New scan</button>} />
      <div className="tabs" role="tablist">
        {TABS.map((t) => <button key={t.id} className={tab === t.id ? 'on' : ''} onClick={() => setTab(t.id)}>{t.label}</button>)}
      </div>
      {tab === 'credentials' ? <CredentialsPanel /> : tab === 'directory' ? <DirectoryPanel onScan={(id) => { setAdConnection(id); setOpen(true); }} />
        : tab === 'addresses' ? <AddressesPanel /> : tab === 'profiles' ? <ProfilesPanel onStarted={() => { setTab('scans'); setPage(1); scans.reload(); }} />
        : tab === 'ports' ? <PortProfilesPanel /> : tab === 'networks' ? <NetworksPanel /> : <>
      <ErrorBox error={scans.error} />
      {note && <Callout tone={note.tone} icon={note.tone === 'crit' ? 'alert' : 'info'}>{note.text}</Callout>}
      <Panel flush right={can('scans.run') && <div style={{ display: 'flex', gap: 6 }}>
          {picked.length > 0 && <button className="btn sm" onClick={() => void removePicked()}>Delete selected ({picked.length})</button>}
          <button className="btn sm" onClick={() => void removeOld()}>Delete old scans…</button>
        </div>} title="Scan history">
        {scans.data && <Pager top page={page} pageSize={25} total={scans.data.total} onPage={setPage} />}
        <DataTable rows={pageRows} empty={scans.loading ? 'Loading…' : 'No scans yet. Start one with New scan.'} columns={[
          ...(can('scans.run') ? [{ key: 'sel', label: <input type="checkbox" className="row-sel" aria-label="Select all finished scans" checked={allPicked} onChange={(e) => setPicked(e.target.checked ? selectable.map((r) => r.id) : [])} />, render: (r: Scan) => finished(r) ? <input type="checkbox" className="row-sel" aria-label={`Select scan ${r.number}`} checked={picked.includes(r.id)} onChange={(e) => setPicked((p) => e.target.checked ? [...p, r.id] : p.filter((x) => x !== r.id))} /> : null }] : []),
          { key: 'n', label: 'Scan', render: (r) => <><button className="link" onClick={() => setDetail(r)} title="Show the result for each device"><b>{r.name || `Scan #${r.number}`}</b></button><div className="faint" style={{ fontSize: 11.5 }}>#{r.number} · {fmt.label(r.scanType)}</div></> },
          { key: 's', label: 'Status', render: (r) => <Pill tone={statusTone(r.status)}>{fmt.label(r.status)}</Pill> },
          { key: 'p', label: 'Progress', render: (r) => <><div style={{ display: 'flex', gap: 8, alignItems: 'center' }}><div className="progress"><i style={{ width: `${r.totalTargets ? (r.processed / r.totalTargets) * 100 : 0}%` }} /></div><span className="muted">{r.processed}/{r.totalTargets}</span></div>{r.phase && <div className="faint" style={{ fontSize: 11.5 }}>{r.phase}</div>}</> },
          { key: 'f', label: 'Found', render: (r) => <span title="Addresses where a device answered (online, partially identified or filtered)">{r.discovered ?? '—'}</span> },
          { key: 'er', label: 'Errors', render: (r) => (r.errors ? <Pill tone="crit">{r.errors}</Pill> : <span className="faint">0</span>) },
          { key: 'r', label: 'Results', className: 'wrap', render: (r) => reachText(r) },
          { key: 'a', label: 'Assets', render: (r) => `${r.assetsCreated} new · ${r.assetsUpdated} updated` },
          { key: 't', label: 'Started', render: (r) => fmt.date(r.startedAt ?? r.createdAt) },
          { key: 'x', label: '', render: (r) => <div style={{ display: 'flex', gap: 6 }}>
            {can('scans.run') && ['queued', 'running'].includes(r.status) && <button className="btn sm" onClick={() => void cancel(r.id)}>Cancel</button>}
            {can('scans.run') && finished(r) && <button className="btn sm" title="Start this scan again with the same settings" onClick={() => void rerun(r)}>Re-run</button>}
            {can('scans.run') && finished(r) && <button className="btn sm" onClick={() => void removeOne(r)}>Delete</button>}
          </div> },
        ]} />
        {scans.data && <Pager page={page} pageSize={25} total={scans.data.total} onPage={setPage} />}
      </Panel>
      </>}
      {open && <NewScanDialog adConnection={adConnection} onClose={() => { setOpen(false); setAdConnection(null); navigate('/discovery', true); }} onStarted={() => { setOpen(false); setAdConnection(null); setTab('scans'); navigate('/discovery', true); scans.reload(); }} />}
      {detail && <ScanDetail scan={detail} onClose={() => { setDetail(null); scans.reload(); }} />}
    </>
  );
}

type Tab = 'scans' | 'addresses' | 'profiles' | 'ports' | 'networks' | 'directory' | 'credentials';
const TABS: { id: Tab; label: string }[] = [
  { id: 'scans', label: 'Scans' }, { id: 'addresses', label: 'Addresses' }, { id: 'profiles', label: 'Profiles & schedules' },
  { id: 'ports', label: 'Port profiles' }, { id: 'networks', label: 'Network ranges' }, { id: 'directory', label: 'Active Directory' }, { id: 'credentials', label: 'Credentials' },
];

/** "Online 12 · Filtered 3 · Unresponsive 240"; scans before build 173 show their result statuses. */
function reachText(r: Scan) {
  const reach = r.reachability ?? {};
  if (Object.keys(reach).length > 0) return REACH_ORDER.filter((k) => reach[k]).map((k) => `${REACH_LABEL[k]} ${reach[k]}`).join(' · ');
  return Object.entries(r.counts).map(([k, v]) => `${fmt.label(k)} ${v}`).join(' · ') || '—';
}

const RESULT_TONE: Record<string, 'ok' | 'warn' | 'crit' | ''> = {
  success: 'ok', reachable_unauthenticated: 'warn', inventory_unavailable: 'warn', auth_failed: 'crit', inventory_failed: 'crit', unreachable: '', skipped: '', cancelled: '',
};

const RUNNING = ['queued', 'running', 'cancelling'];

/** Per-host results of one scan: reachability, evidence, what was collected and why not. Live while the scan runs. */
function ScanDetail({ scan, onClose }: { scan: Scan; onClose: () => void }) {
  const [status, setStatus] = useSticky('DiscoveryPage.ScanDetail.status', '');
  const [reach, setReach] = useSticky('DiscoveryPage.ScanDetail.reach', '');
  const [q, setQ] = useSticky('DiscoveryPage.ScanDetail.q', '');
  const [page, setPage] = useState(1);
  const results = useApi(() => api.get<Paged<ScanResultRow>>(`/discovery/scans/${scan.id}/results`, { status, reachability: reach, q, page, pageSize: 50 }), [scan.id, status, reach, q, page]);
  const info = useApi(() => api.get<{ scan: Scan; log: { occurredAt: string; level: string; message: string }[]; methods: Record<string, number>; services: { name: string; category: string | null; protocol: string; devices: number }[] }>(`/discovery/scans/${scan.id}`), [scan.id]);
  const s = info.data?.scan ?? scan;
  const live = RUNNING.includes(s.status);
  useEffect(() => {
    if (!live) return;
    const t = setInterval(() => { info.reload(); results.reload(); }, 3000);
    return () => clearInterval(t);
  }, [live, info.reload, results.reload]);
  const noCreds = (s.counts.reachable_unauthenticated ?? 0) > 0 || (s.counts.inventory_unavailable ?? 0) > 0;
  const rc = s.reachability ?? {};
  const pct = s.totalTargets ? Math.round((s.processed / s.totalTargets) * 100) : 0;
  return (
    <div className="drawer-scrim" role="dialog" aria-modal="true" aria-labelledby="sd-title" onClick={(e) => e.target === e.currentTarget && onClose()}>
      <div className="drawer">
        <header><h2 id="sd-title">{s.name || `Scan #${s.number}`}</h2><Pill tone={statusTone(s.status)}>{fmt.label(s.status)}</Pill><button className="btn sm" onClick={onClose}>Close</button></header>
        <div className="body">
          <dl className="kv-grid">
            <div><dt>Type</dt><dd>{fmt.label(s.scanType)}</dd></div>
            <div><dt>Started</dt><dd>{fmt.date(s.startedAt ?? s.createdAt)}</dd></div>
            <div><dt>Finished</dt><dd>{fmt.date(s.finishedAt)}</dd></div>
            <div><dt>Assets</dt><dd>{s.assetsCreated} new · {s.assetsUpdated} updated</dd></div>
          </dl>
          <div>
            <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
              <div className="progress" style={{ flex: 1 }}><i style={{ width: `${pct}%` }} /></div>
              <span className="muted">{s.processed} / {s.totalTargets} addresses processed ({pct}%)</span>
            </div>
            {s.phase && live && <div className="faint" style={{ fontSize: 12, marginTop: 4 }}>{s.phase}…</div>}
          </div>
          <Kpis items={[
            { label: 'Devices found', value: s.discovered ?? 0, sub: 'online, partial or filtered' },
            ...REACH_ORDER.map((k) => ({ label: REACH_LABEL[k]!, value: rc[k] ?? 0 })),
          ]} />
          {s.error && <Callout tone="crit" icon="alert">{s.error}</Callout>}
          {(rc.unresponsive ?? 0) > 0 && (
            <Callout icon="info">Unresponsive addresses did not answer any probe. That does not prove they are offline: the device may be off or a firewall may drop every probe. {REACH_HELP.filtered}</Callout>
          )}
          {noCreds && (
            <Callout tone="warn" icon="alert">
              Some devices answered but sent no inventory. Add a credential (Windows: WinRM 5985 or WMI; Linux: SSH; network: SNMP) or install the Zentriq Agent. Open a row for the exact reason.
            </Callout>
          )}
          {info.data && (Object.keys(info.data.methods).length > 0 || info.data.services.length > 0) && (
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))', gap: 12 }}>
              <div>
                <div style={{ fontSize: 13, fontWeight: 600, marginBottom: 4 }}>Evidence by method</div>
                <div style={{ fontSize: 12.5 }}>{Object.entries(info.data.methods).map(([m, n]) => `${methodText([m])} ${n}`).join(' · ') || '—'}</div>
              </div>
              <div>
                <div style={{ fontSize: 13, fontWeight: 600, marginBottom: 4 }}>Services seen most</div>
                <div style={{ fontSize: 12.5 }}>{info.data.services.slice(0, 12).map((x) => `${x.name} (${x.devices})`).join(' · ') || '—'}</div>
              </div>
            </div>
          )}
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
            <select className="in" style={{ maxWidth: 220 }} value={reach} onChange={(e) => { setReach(e.target.value); setPage(1); }} aria-label="Reachability">
              <option value="">All reachability</option>
              {REACH_ORDER.filter((k) => rc[k]).map((k) => <option key={k} value={k}>{REACH_LABEL[k]} ({rc[k]})</option>)}
            </select>
            <select className="in" style={{ maxWidth: 240 }} value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }} aria-label="Inventory result">
              <option value="">All inventory results</option>
              {Object.entries(s.counts).map(([k, v]) => <option key={k} value={k}>{fmt.label(k)} ({v})</option>)}
            </select>
            <input className="in" style={{ maxWidth: 260 }} placeholder="Search address, name, MAC, service or reason…" value={q} onChange={(e) => { setQ(e.target.value); setPage(1); }} />
          </div>
          <ErrorBox error={results.error} />
          <Panel flush>
            {results.data && <Pager top page={page} pageSize={50} total={results.data.total} onPage={setPage} />}
            <DataTable rows={results.data?.items ?? []} empty={results.loading ? 'Loading…' : live ? 'Waiting for the first results…' : 'No results.'} columns={[
              { key: 't', label: 'Device', render: (r) => <><b className="mono">{r.ip ?? r.target}</b><div className="faint" style={{ fontSize: 11.5 }}>{r.hostname && r.hostname !== r.ip ? r.hostname : ''}</div>{r.mac && <div className="faint mono" style={{ fontSize: 11 }}>{r.mac}</div>}</> },
              { key: 'r', label: 'Reachability', render: (r) => <ReachPill value={r.reachability} /> },
              { key: 'm', label: 'Found by', render: (r) => <span style={{ fontSize: 12.5 }}>{methodText(r.methods)}</span> },
              { key: 'ms', label: 'Response', render: (r) => (r.responseMs != null ? `${r.responseMs} ms` : '—') },
              { key: 'p', label: 'Services', className: 'wrap', render: (r) => <ServicesText services={r.services} ports={r.openPorts} /> },
              { key: 's', label: 'Inventory', render: (r) => <><Pill tone={RESULT_TONE[r.status] ?? ''}>{fmt.label(r.status)}</Pill>{r.protocol && <div className="faint" style={{ fontSize: 11.5 }}>{r.protocol}</div>}</> },
              { key: 'd', label: 'Details', className: 'wrap', render: (r) => <span style={{ fontSize: 12.5 }}>{r.detail ?? '—'}</span> },
              { key: 'a', label: 'Asset', render: (r) => r.assetId ? <Link to={`/assets/${r.assetId}`}>{r.assetCreated ? 'New asset' : 'Open'}</Link> : '—' },
            ]} />
            {results.data && <Pager page={page} pageSize={50} total={results.data.total} onPage={setPage} />}
          </Panel>
          {(info.data?.log.length ?? 0) > 0 && (
            <div>
              <div style={{ fontSize: 13, fontWeight: 600, marginBottom: 6 }}>Scan log</div>
              <div className="log-box">{info.data!.log.map((l) => `${fmt.date(l.occurredAt)}  ${l.level.toUpperCase().padEnd(5)}  ${l.message}`).join('\n')}</div>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

function NewScanDialog({ adConnection, onClose, onStarted }: { adConnection: string | null; onClose: () => void; onStarted: () => void }) {
  const [name, setName] = useState('');
  const [draft, setDraft] = useState<ScanDraft>(emptyDraft(adConnection));
  const [profileId, setProfileId] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [addCred, setAddCred] = useState(false);
  const [credVersion, setCredVersion] = useState(0);
  const [confirmNoCreds, setConfirmNoCreds] = useState(false);
  const conns = useApi(() => api.get<DirectoryConnection[]>('/directory/connections'), []);
  const profiles = useApi(() => api.get<DiscoveryProfile[]>('/discovery/profiles'), []);

  function pickProfile(id: string) {
    setProfileId(id);
    const p = (profiles.data ?? []).find((x) => x.id === id);
    if (p) { setDraft(draftFromConfig(p.config)); if (!name) setName(p.name); }
  }

  async function start(e: FormEvent) {
    e.preventDefault();
    if (draft.credentialIds.length === 0 && !confirmNoCreds) { setConfirmNoCreds(true); return; }
    setBusy(true);
    setError(null);
    try {
      await api.post('/discovery/scans', { name: name.trim() || null, ...draftToRequest(draft, conns.data ?? []) });
      onStarted();
    } catch (err) {
      setError(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="ns-title">
      <form className="modal-card" onSubmit={start} style={{ width: 'min(720px, 100%)' }}>
        <header><h2 id="ns-title">New scan</h2></header>
        <div className="body form-v">
          <Callout>Scan only networks you are authorized to administer. Targets must fall inside the approved scan scopes set by an administrator.</Callout>
          {error && <Callout tone="crit" icon="alert">{error}</Callout>}
          <div className="form-grid">
            <label>Name <input className="in" value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Head office LAN" maxLength={120} /></label>
            {(profiles.data?.length ?? 0) > 0 && (
              <label>Start from a saved profile
                <select className="in" value={profileId} onChange={(e) => pickProfile(e.target.value)}>
                  <option value="">—</option>
                  {(profiles.data ?? []).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
                </select>
              </label>
            )}
          </div>
          <ScanFields value={draft} onChange={(d) => { setConfirmNoCreds(false); setDraft(d); }} onAddCredential={() => setAddCred(true)} credentialsReload={credVersion} />
          {draft.credentialIds.length === 0 && (
            <Callout tone="warn" icon="alert">
              {confirmNoCreds ? <><b>No credential selected.</b> This scan finds devices and recognises their type{draft.snmpPublic ? ' (and full details of devices that answer SNMP "public")' : ''}, but does not collect hardware, software or network details of computers. Click <b>Start discovery only</b> to continue, or select a credential.</>
                : <>Without a credential the scan finds devices and their type, but cannot collect hardware, software or network details of computers.</>}
            </Callout>
          )}
        </div>
        <footer>
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="submit" className="btn primary" disabled={busy || !draftReady(draft)}>{busy ? 'Starting…' : confirmNoCreds && draft.credentialIds.length === 0 ? 'Start discovery only' : 'Start discovery'}</button>
        </footer>
      </form>
      {addCred && <CredentialDialog existing={null} onClose={() => setAddCred(false)} onSaved={() => { setAddCred(false); setCredVersion((v) => v + 1); }} />}
    </div>
  );
}
