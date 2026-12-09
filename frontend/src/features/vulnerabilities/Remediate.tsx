import { useMemo, useState } from 'react';
import { api } from '../../api/client';
import { useAuth } from '../../app/auth';
import { Link } from '../../app/router';
import { useApi } from '../../app/useApi';
import { Icon } from '../../components/Icon';
import { Callout, DataTable, ErrorBox, fmt, Panel, Pill } from '../../components/ui';
import { errorText, type Remediation } from './types';

/** The remediation route (build 166) and the remediation servers (the patch staging servers). */
export interface RouteView {
  defaultRoute: 'direct' | 'server'; serverOnly: boolean;
  windows: { name: string; ready: boolean; state: string } | null; linux: { name: string; ready: boolean; state: string } | null;
}
interface DeviceUpdate { id: string; title: string; kb: string | null; version: string | null; kind: string; platform: string; serverCapable: boolean; stageState: string | null }
interface Device { assetId: string; name: string; family: string; findings: number; cves: number; reason: string | null; updates: DeviceUpdate[] }
interface DevicesAnswer { devices: Device[]; route: RouteView; patchModule: boolean; canDeploy: boolean; canApprove: boolean }
export interface RemediationRun {
  id: string; number: string; source: string; vendor: string; product: string; action: string; route: 'direct' | 'server'; urgent: boolean;
  state: 'waiting' | 'deploying' | 'done' | 'failed' | 'cancelled'; message: string | null; devices: number; updates: number; skipped: number;
  findings: number; fixedFindings: number; patchJobId: string | null; createdBy: string | null; createdAt: string; releasedAt: string | null; completedAt: string | null;
  installed: number; failed: number; pending: number; skippedDevices: { assetId: string; name: string; reason: string }[]; note: string | null;
}

export const RUN_STATE: Record<RemediationRun['state'], [string, 'info' | 'warn' | 'ok' | 'crit' | '']> = {
  waiting: ['Waiting for the remediation server', 'warn'], deploying: ['Installing', 'info'], done: ['Installed', 'ok'], failed: ['Failed', 'crit'], cancelled: ['Cancelled', ''],
};

const STAGE_LABEL: Record<string, string> = {
  queued: 'queued', downloading: 'downloading', scanning: 'scanning', ready: 'stored', blocked: 'blocked', failed: 'download failed', testing: 'testing',
  test_failed: 'test failed', untested: 'not tested', soaking: 'watching', passed: 'passed', approved: 'approved', rejected: 'rejected',
};

export const routeText = (r: 'direct' | 'server') => r === 'server' ? 'Through the remediation server' : 'Directly from the internet';

function ServerLine({ label, s }: { label: string; s: RouteView['windows'] }) {
  return <span className="rem-server">
    <span className={`dot ${s?.ready ? 'ok' : s ? 'warn' : ''}`} />{label}: {s ? <><b>{s.name}</b> {s.ready ? 'ready' : `(${s.state})`}</> : <span className="muted">not set up</span>}
  </span>;
}

/** The route remediation takes, with the remediation servers and who may change it. */
export function RouteCard({ route, onChanged }: { route: RouteView | null; onChanged: () => void }) {
  const { can } = useAuth();
  const [edit, setEdit] = useState(false);
  if (!route) return null;
  return (
    <div className="rem-route">
      <div className="rem-route-main">
        <Icon name={route.defaultRoute === 'server' ? 'host' : 'globe'} size={18} />
        <div>
          <div><b>Remediation route:</b> {routeText(route.defaultRoute)}{route.serverOnly && <> · <Pill tone="info">Server only</Pill></>}</div>
          <div className="faint" style={{ fontSize: 12 }}>
            {route.defaultRoute === 'server'
              ? 'Updates are downloaded once by the remediation server, verified, scanned with the antivirus and tested before devices install them from it.'
              : 'Each device downloads its updates from its own source: Windows Update or WSUS, its Linux repositories, winget.'}
          </div>
        </div>
      </div>
      <div className="rem-route-side">
        <ServerLine label="Windows" s={route.windows} />
        <ServerLine label="Linux" s={route.linux} />
        <span style={{ display: 'flex', gap: 6 }}>
          {(!route.windows || !route.linux) && can('patch.view') && <Link className="btn sm" to="/modules/patch?tab=staging">Set Up Remediation Server</Link>}
          {can('vuln.manage') && can('patch.approve') && <button className="btn sm" onClick={() => setEdit(true)}>Change…</button>}
        </span>
      </div>
      {edit && <RouteDialog route={route} onClose={() => setEdit(false)} onSaved={() => { setEdit(false); onChanged(); }} />}
    </div>
  );
}

function RouteDialog({ route, onClose, onSaved }: { route: RouteView; onClose: () => void; onSaved: () => void }) {
  const [mode, setMode] = useState<'direct' | 'server' | 'only'>(route.serverOnly ? 'only' : route.defaultRoute);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const save = async () => {
    setBusy(true); setError(null);
    try { await api.put('/vulnerabilities/remediation-route', { defaultRoute: mode === 'direct' ? 'direct' : 'server', serverOnly: mode === 'only' }); onSaved(); }
    catch (e) { setError(errorText(e)); setBusy(false); }
  };
  const noServer = !route.windows && !route.linux;
  const opts: [typeof mode, string, string][] = [
    ['direct', 'Directly from the internet (default per remediation)', 'Each device takes the update from its own source. Choosing the remediation server stays possible for each remediation.'],
    ['server', 'Through the remediation server (default per remediation)', 'New remediations go through the remediation server; direct installation stays possible when someone chooses it.'],
    ['only', 'Only through the remediation server', 'Nothing is installed directly from the internet: vulnerability remediation, patch deployments and automatic deployment policies all take the remediation server. Applications from winget cannot be remediated this way; Defender definition updates still come from each device\'s source.'],
  ];
  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="route-title" onClick={(e) => e.target === e.currentTarget && onClose()}>
      <div className="modal">
        <div className="modal-h"><h2 id="route-title">Remediation Route</h2></div>
        <div className="modal-b">
          {opts.map(([v, title, help]) => (
            <label key={v} className="radio-card">
              <input type="radio" name="route" checked={mode === v} onChange={() => setMode(v)} />
              <span><b>{title}</b><span className="faint" style={{ display: 'block', fontSize: 12, marginTop: 2 }}>{help}</span></span>
            </label>
          ))}
          {mode !== 'direct' && noServer && <Callout tone="warn" icon="alert">No remediation server is set up yet. Set one up in Patch Management › Staging (a Windows server for Windows updates, a Linux machine for Linux packages); until then nothing can be remediated through it.</Callout>}
          <ErrorBox error={error ? new Error(error) : null} />
        </div>
        <div className="modal-f">
          <button className="btn" onClick={onClose}>Cancel</button>
          <button className="btn primary" disabled={busy} onClick={() => void save()}>Save</button>
        </div>
      </div>
    </div>
  );
}

/** Starts the remediation of one action of the plan: the affected devices, the updates that close their findings and the route. */
export function RemediateDialog({ item, onClose, onStarted }: { item: Remediation; onClose: () => void; onStarted: (msg: string) => void }) {
  const d = useApi(() => api.get<DevicesAnswer>('/vulnerabilities/remediations/devices', { source: item.source, vendor: item.vendor, product: item.product }), [item.source, item.vendor, item.product]);
  const [route, setRoute] = useState<'direct' | 'server' | null>(null);
  const [urgent, setUrgent] = useState(false);
  const [reboot, setReboot] = useState<'when-needed' | 'never'>('when-needed');
  const [note, setNote] = useState('');
  const [picked, setPicked] = useState<Set<string> | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const a = d.data;
  const r = route ?? a?.route.defaultRoute ?? 'direct';
  const devices = a?.devices ?? [];
  const usable = (x: Device) => x.reason === null && (r === 'direct' || x.updates.some((u) => u.serverCapable));
  const sel = picked ?? new Set(devices.filter(usable).map((x) => x.assetId));
  const chosen = devices.filter((x) => sel.has(x.assetId) && usable(x));
  const updates = useMemo(() => {
    const m = new Map<string, DeviceUpdate>();
    chosen.forEach((x) => x.updates.filter((u) => r === 'direct' || u.serverCapable).forEach((u) => m.set(u.id, u)));
    return [...m.values()];
  }, [chosen, r]);
  const families = new Set(chosen.map((x) => x.family));
  const missingServer = r === 'server' && a ? [...families].filter((f) => !(f === 'linux' ? a.route.linux : a.route.windows)) : [];
  const appOnly = r === 'server' && devices.some((x) => x.reason === null && !x.updates.some((u) => u.serverCapable));
  const toggle = (id: string) => { const n = new Set(sel); if (n.has(id)) n.delete(id); else n.add(id); setPicked(n); };
  const start = async () => {
    setBusy(true); setError(null);
    try {
      const res = await api.post<{ number: string; state: string; devices: number; updates: number; skipped: number; message: string }>('/vulnerabilities/remediations/start', {
        source: item.source, vendor: item.vendor, product: item.product, action: item.action, route: r, urgent: r === 'server' && urgent, reboot, note: note.trim() || null,
        assetIds: chosen.map((x) => x.assetId),
      });
      onStarted(`${res.number} started: ${res.message}`);
    } catch (e) { setError(errorText(e)); setBusy(false); }
  };
  const blocked = !a || !a.patchModule || !a.canDeploy || chosen.length === 0 || missingServer.length > 0;
  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="rem-title" onClick={(e) => e.target === e.currentTarget && onClose()}>
      <div className="modal wide">
        <div className="modal-h"><h2 id="rem-title">Remediate</h2><span style={{ flex: 1 }} /><button className="btn sm" onClick={onClose}>Close</button></div>
        <div className="modal-b">
          <p style={{ marginTop: 0 }}><b>{item.action}</b><br /><span className="faint">{item.findings.toLocaleString()} open finding(s) on {item.devices.toLocaleString()} device(s) · {item.cves} CVE(s)</span></p>
          <ErrorBox error={d.error} />
          {!a && !d.error && <p className="muted">Finding the updates that fix it on each device…</p>}
          {a && <>
            {!a.patchModule && <Callout tone="warn" icon="alert">Remediation installs updates with Patch Management, which this licence does not include.</Callout>}
            {a.patchModule && !a.canDeploy && <Callout tone="warn" icon="alert">Starting a remediation needs the permission to install updates (patch.deploy).</Callout>}
            <h4 className="rem-h">How the updates reach the devices</h4>
            <div className="rem-routes">
              <label className={`radio-card ${a.route.serverOnly ? 'disabled' : ''}`}>
                <input type="radio" name="r" disabled={a.route.serverOnly} checked={r === 'direct'} onChange={() => setRoute('direct')} />
                <span><b><Icon name="globe" size={14} /> Directly from the internet</b>
                  <span className="faint" style={{ display: 'block', fontSize: 12 }}>{a.route.serverOnly ? 'Not allowed: remediation goes through the remediation server only.' : 'Each device downloads from its own source (Windows Update or WSUS, its repositories, winget). Fastest.'}</span></span>
              </label>
              <label className={`radio-card ${!a.route.windows && !a.route.linux ? 'disabled' : ''}`}>
                <input type="radio" name="r" disabled={!a.route.windows && !a.route.linux} checked={r === 'server'} onChange={() => setRoute('server')} />
                <span><b><Icon name="host" size={14} /> Through the remediation server</b>
                  <span className="faint" style={{ display: 'block', fontSize: 12 }}>{!a.route.windows && !a.route.linux ? 'No remediation server is set up (Patch Management › Staging).'
                    : 'Downloaded once, signature checked, scanned with the antivirus and tested on the test machines; devices install the same file from the server, never from the internet.'}</span></span>
              </label>
            </div>
            {r === 'server' && a.canApprove && <label className="check-inline" style={{ marginTop: 8 }}>
              <input type="checkbox" checked={urgent} onChange={(e) => setUrgent(e.target.checked)} />
              <span>Urgent: install as soon as the server has downloaded, verified and scanned the updates (skip testing and the waiting period)</span>
            </label>}
            {missingServer.length > 0 && <Callout tone="warn" icon="alert">No {missingServer.map((f) => f === 'linux' ? 'Linux' : 'Windows').join(' or ')} remediation server is set up for some chosen devices. <Link to="/modules/patch?tab=staging">Set it up</Link> or untick those devices.</Callout>}
            {appOnly && <Callout tone="info" icon="info">Application updates from winget come from the internet only, so those devices cannot take the remediation server. Deploy the fixed version as a Software Deployment package instead.</Callout>}
            <h4 className="rem-h">Devices <span className="faint" style={{ fontWeight: 400 }}>· {chosen.length} of {devices.length} selected · {updates.length} update(s)</span></h4>
            <div className="tbl-wrap" style={{ maxHeight: 300, overflow: 'auto' }}>
              <table className="t"><thead><tr><th style={{ width: 28 }} /><th>Device</th><th>Findings</th><th>Update that fixes it</th></tr></thead>
                <tbody>{devices.map((x) => {
                  const ok = usable(x);
                  const ups = x.updates.filter((u) => r === 'direct' || u.serverCapable);
                  return <tr key={x.assetId} className={ok ? '' : 'muted'}>
                    <td><input type="checkbox" aria-label={`Remediate ${x.name}`} disabled={!ok} checked={ok && sel.has(x.assetId)} onChange={() => toggle(x.assetId)} /></td>
                    <td><Link to={`/assets/${x.assetId}`}>{x.name}</Link></td>
                    <td>{x.findings}</td>
                    <td className="wrap">{x.reason ? <span className="faint">{x.reason}</span>
                      : ups.length === 0 ? <span className="faint">Only an application update from winget (internet) fixes this.</span>
                      : ups.map((u) => <div key={u.id} style={{ fontSize: 12.5 }}>{u.title}
                        {r === 'server' && u.stageState && <span className="faint"> · remediation server: {STAGE_LABEL[u.stageState] ?? u.stageState}</span>}</div>)}</td>
                  </tr>;
                })}</tbody></table>
            </div>
            <div className="form-grid-2" style={{ marginTop: 12 }}>
              <label>Restart
                <select className="in" value={reboot} onChange={(e) => setReboot(e.target.value as 'when-needed' | 'never')}>
                  <option value="when-needed">Restart when the updates need it (users are warned)</option><option value="never">Do not restart</option>
                </select></label>
              <label>Note (optional)<input className="in" maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} placeholder="Change ticket, reason…" /></label>
            </div>
          </>}
          <ErrorBox error={error ? new Error(error) : null} />
        </div>
        <div className="modal-f">
          <span className="faint" style={{ marginRight: 'auto', fontSize: 12 }}>The findings become <i>In progress</i> and close at each device's next inventory after the update.</span>
          <button className="btn" onClick={onClose}>Cancel</button>
          <button className="btn primary" disabled={busy || blocked} onClick={() => void start()}>
            {r === 'server' ? 'Send Through Remediation Server' : `Install on ${chosen.length} Device${chosen.length === 1 ? '' : 's'}`}
          </button>
        </div>
      </div>
    </div>
  );
}

/** Remediations started from the plan, with their progress. */
export function RunsPanel({ runs, onChanged }: { runs: RemediationRun[]; onChanged: () => void }) {
  const { can } = useAuth();
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<RemediationRun | null>(null);
  if (runs.length === 0) return null;
  const cancel = async (x: RemediationRun) => {
    setError(null);
    try { await api.post(`/vulnerabilities/remediations/runs/${x.id}/cancel`, {}); onChanged(); } catch (e) { setError(errorText(e)); }
  };
  return (
    <>
      <h3 className="rem-h" style={{ marginTop: 18 }}>Remediations</h3>
      <ErrorBox error={error ? new Error(error) : null} />
      <Panel flush>
        <DataTable rows={runs} columns={[
          { key: 'n', label: 'Remediation', className: 'wrap', render: (x) => <><button className="link mono" onClick={() => setOpen(x)}>{x.number}</button>
            <div style={{ fontSize: 12.5 }}>{x.action}</div></> },
          { key: 'r', label: 'Route', render: (x) => <span title={routeText(x.route)}><Icon name={x.route === 'server' ? 'host' : 'globe'} size={13} /> {x.route === 'server' ? 'Remediation server' : 'Internet'}{x.urgent ? ' · urgent' : ''}</span> },
          { key: 's', label: 'State', className: 'wrap', render: (x) => <><Pill tone={RUN_STATE[x.state][1]}>{RUN_STATE[x.state][0]}</Pill>
            {x.message && <div className="faint" style={{ fontSize: 11.5, marginTop: 2 }}>{x.message}</div>}</> },
          { key: 'p', label: 'Devices', render: (x) => {
            const total = Math.max(1, x.devices);
            return <span className="rem-progress" title={`${x.installed} installed · ${x.failed} failed · ${x.pending} waiting · ${x.skipped} left out`}>
              <span className="track"><i className="ok" style={{ width: `${(100 * x.installed) / total}%` }} /><i className="bad" style={{ width: `${(100 * x.failed) / total}%` }} /></span>
              <b>{x.installed}</b>/{x.devices}</span>;
          } },
          { key: 'f', label: 'Findings fixed', render: (x) => `${x.fixedFindings} / ${x.findings}` },
          { key: 'w', label: 'Started', render: (x) => <span title={fmt.date(x.createdAt)}>{fmt.day(x.createdAt)}{x.createdBy ? ` · ${x.createdBy}` : ''}</span> },
          { key: 'a', label: '', render: (x) => <span style={{ display: 'flex', gap: 6 }}>
            {x.patchJobId && can('patch.view') && <Link className="btn sm" to={`/modules/patch?tab=deployments&job=${x.patchJobId}`}>Deployment</Link>}
            {(x.state === 'waiting' || x.state === 'deploying') && can('vuln.manage') && <button className="btn sm" onClick={() => void cancel(x)}>Cancel</button>}
          </span> },
        ]} />
      </Panel>
      {open && <RunDialog run={open} onClose={() => setOpen(null)} />}
    </>
  );
}

function RunDialog({ run, onClose }: { run: RemediationRun; onClose: () => void }) {
  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="run-title" onClick={(e) => e.target === e.currentTarget && onClose()}>
      <div className="modal">
        <div className="modal-h"><h2 id="run-title" className="mono">{run.number}</h2><Pill tone={RUN_STATE[run.state][1]}>{RUN_STATE[run.state][0]}</Pill><span style={{ flex: 1 }} /><button className="btn sm" onClick={onClose}>Close</button></div>
        <div className="modal-b">
          <p style={{ marginTop: 0 }}><b>{run.action}</b></p>
          <dl className="kv-grid">
            <div><dt>Route</dt><dd>{routeText(run.route)}{run.urgent ? ' (urgent: testing skipped)' : ''}</dd></div>
            <div><dt>Started</dt><dd>{fmt.date(run.createdAt)}{run.createdBy ? ` by ${run.createdBy}` : ''}</dd></div>
            <div><dt>Devices</dt><dd>{run.devices} · {run.installed} installed · {run.failed} failed · {run.pending} waiting</dd></div>
            <div><dt>Updates</dt><dd>{run.updates}</dd></div>
            <div><dt>Findings fixed</dt><dd>{run.fixedFindings} of {run.findings}</dd></div>
            {run.note && <div><dt>Note</dt><dd>{run.note}</dd></div>}
          </dl>
          {run.message && <Callout tone="info" icon="info">{run.message}</Callout>}
          {run.skippedDevices.length > 0 && <>
            <h4 className="rem-h">Left out ({run.skippedDevices.length})</h4>
            <div className="tbl-wrap"><table className="t"><thead><tr><th>Device</th><th>Why</th></tr></thead>
              <tbody>{run.skippedDevices.map((s) => <tr key={s.assetId}><td><Link to={`/assets/${s.assetId}`}>{s.name}</Link></td><td className="wrap">{s.reason}</td></tr>)}</tbody></table></div>
          </>}
        </div>
      </div>
    </div>
  );
}
