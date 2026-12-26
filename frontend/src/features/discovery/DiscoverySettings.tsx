import { useState, type FormEvent } from 'react';
import { api } from '../../api/client';
import type { DirectoryConnection, DiscoveredAddress, DiscoveryNetwork, DiscoveryProfile, DiscoverySchedule, PortProfile } from '../../api/types';
import { useAuth } from '../../app/auth';
import { Link } from '../../app/router';
import { useSticky } from '../../app/sticky';
import { useApi } from '../../app/useApi';
import { Callout, DataTable, ErrorBox, fmt, Pager, Panel, Pill } from '../../components/ui';
import { useConfirm } from '../../components/Confirm';
import { useLocations } from '../locations/Locations';
import { errorText } from './DirectoryPanel';
import { methodText, REACH_HELP, REACH_LABEL, REACH_ORDER, ReachPill, ServicesText, UDP_PROBES } from './reach';
import { draftFromConfig, draftReady, draftToRequest, emptyDraft, ScanFields, type ScanDraft } from './ScanFields';

// ---- Addresses ---------------------------------------------------------------------------------------------------

/** The latest evidence for every address any scan has probed (build 173). */
export function AddressesPanel() {
  const [reach, setReach] = useSticky('Discovery.Addresses.reach', '');
  const [q, setQ] = useSticky('Discovery.Addresses.q', '');
  const [page, setPage] = useState(1);
  const list = useApi(() => api.get<{ items: DiscoveredAddress[]; total: number; counts: Record<string, number> }>('/discovery/addresses', { reachability: reach, q, page, pageSize: 50 }), [reach, q, page]);
  const counts = list.data?.counts ?? {};
  return (
    <>
      <Callout>Every address a scan has probed, with its latest reachability and evidence. An address is evidence, not the identity of a device: devices are matched by MAC address, serial number and name.</Callout>
      <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
        <div className="seg" role="radiogroup" aria-label="Reachability">
          <button type="button" className={reach === '' ? 'on' : ''} onClick={() => { setReach(''); setPage(1); }}>All ({Object.values(counts).reduce((a, b) => a + b, 0)})</button>
          {REACH_ORDER.filter((r) => counts[r]).map((r) => (
            <button key={r} type="button" title={REACH_HELP[r]} className={reach === r ? 'on' : ''} onClick={() => { setReach(r); setPage(1); }}>{REACH_LABEL[r]} ({counts[r]})</button>
          ))}
        </div>
        <input className="in" style={{ maxWidth: 300 }} placeholder="Address, network (10.1.2.0/24), name, MAC or service…" value={q} onChange={(e) => { setQ(e.target.value); setPage(1); }} />
      </div>
      <ErrorBox error={list.error} />
      <Panel flush>
        {list.data && <Pager top page={page} pageSize={50} total={list.data.total} onPage={setPage} />}
        <DataTable rows={list.data?.items ?? []} empty={list.loading ? 'Loading…' : 'No addresses yet. Run a scan.'} columns={[
          { key: 'ip', label: 'Address', render: (r) => <><b className="mono">{r.ip}</b><div className="faint" style={{ fontSize: 11.5 }}>{r.hostname ?? ''}</div></> },
          { key: 'r', label: 'Reachability', render: (r) => <ReachPill value={r.reachability} /> },
          { key: 'mac', label: 'MAC address', render: (r) => <span className="mono">{r.mac ?? '—'}</span> },
          { key: 'm', label: 'Found by', render: (r) => methodText(r.methods) },
          { key: 's', label: 'Services', className: 'wrap', render: (r) => <ServicesText services={r.services} ports={r.openPorts} /> },
          { key: 'ms', label: 'Response', render: (r) => (r.responseMs != null ? `${r.responseMs} ms` : '—') },
          { key: 'f', label: 'First seen', render: (r) => fmt.date(r.firstSeenAt) },
          { key: 'l', label: 'Last seen', render: (r) => <>{fmt.date(r.lastSeenAt)}<div className="faint" style={{ fontSize: 11.5 }}>checked {fmt.date(r.lastCheckedAt)}</div></> },
          { key: 'a', label: 'Device', render: (r) => (r.assetId ? <Link to={`/assets/${r.assetId}`}>{r.deviceType ? fmt.label(r.deviceType) : 'Open'}</Link> : '—') },
        ]} />
        {list.data && <Pager page={page} pageSize={50} total={list.data.total} onPage={setPage} />}
      </Panel>
    </>
  );
}

// ---- Saved scan profiles and schedules -------------------------------------------------------------------------------

const DAYS = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];

export function ProfilesPanel({ onStarted }: { onStarted: () => void }) {
  const { can } = useAuth();
  const confirm = useConfirm();
  const list = useApi(() => api.get<DiscoveryProfile[]>('/discovery/profiles'), []);
  const [edit, setEdit] = useState<DiscoveryProfile | 'new' | null>(null);
  const [note, setNote] = useState<{ tone: 'ok' | 'crit'; text: string } | null>(null);
  async function run(p: DiscoveryProfile) {
    try { await api.post(`/discovery/profiles/${p.id}/run`); setNote({ tone: 'ok', text: `Scan "${p.name}" started.` }); onStarted(); }
    catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    list.reload();
  }
  async function remove(p: DiscoveryProfile) {
    if (!(await confirm({ title: `Delete profile "${p.name}"?`, danger: true, message: 'The profile and its schedule are deleted. Scans it started and the devices they found are kept.' }))) return;
    try { await api.del(`/discovery/profiles/${p.id}`); setNote({ tone: 'ok', text: 'Profile deleted.' }); } catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    list.reload();
  }
  return (
    <>
      <Callout>A profile saves the targets, network ranges, port profile, methods and credentials of a scan. Run it whenever you need, or give it a schedule (hourly, daily or weekly); a scheduled run is skipped while the previous one is still running.</Callout>
      {note && <Callout tone={note.tone} icon={note.tone === 'crit' ? 'alert' : 'info'}>{note.text}</Callout>}
      <ErrorBox error={list.error} />
      <Panel flush title="Scan profiles" right={can('scans.profiles') && <button className="btn sm primary" onClick={() => setEdit('new')}>New profile</button>}>
        <DataTable rows={list.data ?? []} empty={list.loading ? 'Loading…' : 'No profiles yet.'} columns={[
          { key: 'n', label: 'Profile', render: (r) => <><b>{r.name}</b><div className="faint" style={{ fontSize: 11.5 }}>{r.description || fmt.label(r.scanType)}{r.shared ? ' · shared' : ''}</div></> },
          { key: 'st', label: 'Status', render: (r) => <Pill tone={r.enabled ? 'ok' : 'warn'}>{r.enabled ? 'Enabled' : 'Disabled'}</Pill> },
          { key: 's', label: 'Schedule', render: (r) => r.scheduleText ?? <span className="faint">On demand</span> },
          { key: 'nx', label: 'Next run', render: (r) => (r.enabled && r.nextRunAt ? fmt.date(r.nextRunAt) : '—') },
          { key: 'l', label: 'Last run', render: (r) => fmt.date(r.lastRunAt) },
          { key: 'x', label: '', render: (r) => <div style={{ display: 'flex', gap: 6 }}>
            {can('scans.run') && r.enabled && <button className="btn sm" onClick={() => void run(r)}>Run now</button>}
            {can('scans.profiles') && <button className="btn sm" onClick={() => setEdit(r)}>Edit</button>}
            {can('scans.profiles') && <button className="btn sm" onClick={() => void remove(r)}>Delete</button>}
          </div> },
        ]} />
      </Panel>
      {edit && <ProfileDialog existing={edit === 'new' ? null : edit} onClose={() => setEdit(null)} onSaved={() => { setEdit(null); list.reload(); }} />}
    </>
  );
}

function ProfileDialog({ existing, onClose, onSaved }: { existing: DiscoveryProfile | null; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(existing?.name ?? '');
  const [description, setDescription] = useState(existing?.description ?? '');
  const [shared, setShared] = useState(existing?.shared ?? true);
  const [enabled, setEnabled] = useState(existing?.enabled ?? true);
  const [draft, setDraft] = useState<ScanDraft>(existing ? draftFromConfig(existing.config) : emptyDraft());
  const [kind, setKind] = useState<'none' | DiscoverySchedule['kind']>(existing?.schedule?.kind ?? 'none');
  const [time, setTime] = useState(existing?.schedule?.time ?? '02:00');
  const [days, setDays] = useState<number[]>(existing?.schedule?.days ?? [1]);
  const [hours, setHours] = useState(existing?.schedule?.everyHours ?? 6);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const conns = useApi(() => api.get<DirectoryConnection[]>('/directory/connections'), []);
  const zone = existing?.schedule?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    const schedule = kind === 'none' ? null : { kind, time: kind === 'hourly' ? null : time, days: kind === 'weekly' ? days : null, everyHours: kind === 'hourly' ? hours : null, timeZone: zone };
    const body = { name: name.trim(), description, shared, enabled, schedule, config: draftToRequest(draft, conns.data ?? []) };
    try {
      if (existing) await api.put(`/discovery/profiles/${existing.id}`, body);
      else await api.post('/discovery/profiles', body);
      onSaved();
    } catch (err) { setError(errorText(err)); } finally { setBusy(false); }
  }
  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="pd-title">
      <form className="modal-card" onSubmit={save} style={{ width: 'min(720px, 100%)' }}>
        <header><h2 id="pd-title">{existing ? `Edit profile "${existing.name}"` : 'New scan profile'}</h2></header>
        <div className="body form-v">
          {error && <Callout tone="crit" icon="alert">{error}</Callout>}
          <div className="form-grid">
            <label>Name <input className="in" value={name} onChange={(e) => setName(e.target.value)} required maxLength={120} placeholder="e.g. Pune office – weekly" /></label>
            <label>Description <input className="in" value={description} onChange={(e) => setDescription(e.target.value)} maxLength={500} /></label>
          </div>
          <ScanFields value={draft} onChange={setDraft} />
          <div>
            <div style={{ fontSize: 13, fontWeight: 600, marginBottom: 5 }}>Schedule</div>
            <div className="seg" role="radiogroup" aria-label="Schedule">
              {(['none', 'hourly', 'daily', 'weekly'] as const).map((k) => (
                <button key={k} type="button" className={kind === k ? 'on' : ''} onClick={() => setKind(k)}>{k === 'none' ? 'On demand' : fmt.label(k)}</button>
              ))}
            </div>
            {kind === 'hourly' && <label style={{ marginTop: 8 }}>Every (hours) <input className="in" type="number" min={1} max={24} value={hours} onChange={(e) => setHours(Number(e.target.value))} style={{ maxWidth: 120 }} /></label>}
            {(kind === 'daily' || kind === 'weekly') && <label style={{ marginTop: 8 }}>At <input className="in" type="time" value={time} onChange={(e) => setTime(e.target.value)} style={{ maxWidth: 140 }} required /> <small className="muted">{zone}</small></label>}
            {kind === 'weekly' && (
              <div className="check-list" style={{ flexDirection: 'row', flexWrap: 'wrap', gap: 10, marginTop: 6 }}>
                {DAYS.map((d, i) => (
                  <label key={d}><input type="checkbox" checked={days.includes(i)} onChange={(e) => setDays(e.target.checked ? [...days, i] : days.filter((x) => x !== i))} /><span>{d}</span></label>
                ))}
              </div>
            )}
          </div>
          <label className="row-check"><input type="checkbox" checked={shared} onChange={(e) => setShared(e.target.checked)} /><span>Shared with other administrators</span></label>
          <label className="row-check"><input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} /><span>Enabled (a disabled profile neither runs on its schedule nor by hand)</span></label>
        </div>
        <footer>
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="submit" className="btn primary" disabled={busy || !draftReady(draft) || name.trim() === ''}>{busy ? 'Saving…' : 'Save profile'}</button>
        </footer>
      </form>
    </div>
  );
}

// ---- Port profiles ---------------------------------------------------------------------------------------------------

export function PortProfilesPanel() {
  const { can } = useAuth();
  const confirm = useConfirm();
  const list = useApi(() => api.get<PortProfile[]>('/discovery/port-profiles'), []);
  const [edit, setEdit] = useState<{ base: PortProfile | null; copy: boolean } | null>(null);
  const [note, setNote] = useState<{ tone: 'ok' | 'crit'; text: string } | null>(null);
  async function makeDefault(p: PortProfile) {
    try { await api.put(`/discovery/port-profiles/${p.id}`, { name: p.name, description: p.description, tcpPorts: p.tcpPorts.join(','), udpProbes: p.udpProbes, icmp: p.icmp, isDefault: true }); setNote({ tone: 'ok', text: `"${p.name}" is now the default port profile.` }); }
    catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    list.reload();
  }
  async function remove(p: PortProfile) {
    if (!(await confirm({ title: `Delete port profile "${p.name}"?`, danger: true, message: 'Scans that used it keep their results; saved scan profiles that use it fall back to the default profile.' }))) return;
    try { await api.del(`/discovery/port-profiles/${p.id}`); setNote({ tone: 'ok', text: 'Port profile deleted.' }); } catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    list.reload();
  }
  return (
    <>
      <Callout>A port profile sets which TCP ports and UDP services a scan probes and whether it pings. Scans never probe every port: only the ports of the chosen profile (the default profile when none is chosen). Built-in profiles can be copied and changed.</Callout>
      {note && <Callout tone={note.tone} icon={note.tone === 'crit' ? 'alert' : 'info'}>{note.text}</Callout>}
      <ErrorBox error={list.error} />
      <Panel flush title="Port profiles" right={can('scans.profiles') && <button className="btn sm primary" onClick={() => setEdit({ base: null, copy: false })}>New port profile</button>}>
        <DataTable rows={list.data ?? []} empty={list.loading ? 'Loading…' : 'No port profiles.'} columns={[
          { key: 'n', label: 'Profile', className: 'wrap', render: (r) => <><b>{r.name}</b> {r.isDefault && <Pill tone="ok">Default</Pill>} {r.builtin && <Pill>Built-in</Pill>}<div className="faint" style={{ fontSize: 11.5 }}>{r.description}</div></> },
          { key: 't', label: 'TCP ports', className: 'wrap', render: (r) => <span className="mono" style={{ fontSize: 12 }}>{r.tcpPorts.length}: {r.tcpPorts.slice(0, 16).join(', ')}{r.tcpPorts.length > 16 ? ' …' : ''}</span> },
          { key: 'u', label: 'UDP', render: (r) => (r.udpProbes.length ? r.udpProbes.map((u) => UDP_PROBES.find((x) => x.id === u)?.label.split(' ')[0] ?? u).join(', ') : '—') },
          { key: 'i', label: 'Ping', render: (r) => (r.icmp ? 'Yes' : 'No') },
          { key: 'x', label: '', render: (r) => can('scans.profiles') ? <div style={{ display: 'flex', gap: 6 }}>
            {!r.isDefault && <button className="btn sm" onClick={() => void makeDefault(r)}>Make default</button>}
            <button className="btn sm" onClick={() => setEdit({ base: r, copy: r.builtin })}>{r.builtin ? 'Copy' : 'Edit'}</button>
            {!r.builtin && !r.isDefault && <button className="btn sm" onClick={() => void remove(r)}>Delete</button>}
          </div> : null },
        ]} />
      </Panel>
      {edit && <PortProfileDialog base={edit.base} copy={edit.copy} onClose={() => setEdit(null)} onSaved={() => { setEdit(null); list.reload(); }} />}
    </>
  );
}

function PortProfileDialog({ base, copy, onClose, onSaved }: { base: PortProfile | null; copy: boolean; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(base ? (copy ? `${base.name} (copy)` : base.name) : '');
  const [description, setDescription] = useState(base?.description ?? '');
  const [ports, setPorts] = useState(base?.tcpPorts.join(', ') ?? '22, 80, 443, 445, 3389, 5985, 9100');
  const [udp, setUdp] = useState<string[]>(base?.udpProbes ?? ['netbios', 'mdns', 'ssdp']);
  const [icmp, setIcmp] = useState(base?.icmp ?? true);
  const [isDefault, setIsDefault] = useState(!copy && (base?.isDefault ?? false));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const catalog = useApi(() => api.get<{ tcp: { port: number; name: string; category: string }[] }>('/discovery/service-catalog'), []);
  const current = new Set(ports.split(/[\s,;]+/).map((x) => Number(x)).filter((x) => Number.isInteger(x) && x > 0));
  const categories = [...new Set((catalog.data?.tcp ?? []).map((c) => c.category))];
  function toggle(port: number, on: boolean) {
    const next = new Set(current);
    if (on) next.add(port); else next.delete(port);
    setPorts([...next].sort((a, b) => a - b).join(', '));
  }
  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    const body = { name: name.trim(), description, tcpPorts: ports, udpProbes: udp, icmp, isDefault };
    try {
      if (base && !copy) await api.put(`/discovery/port-profiles/${base.id}`, body);
      else await api.post('/discovery/port-profiles', body);
      onSaved();
    } catch (err) { setError(errorText(err)); } finally { setBusy(false); }
  }
  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="pp-title">
      <form className="modal-card" onSubmit={save} style={{ width: 'min(760px, 100%)' }}>
        <header><h2 id="pp-title">{base && !copy ? `Edit "${base.name}"` : 'New port profile'}</h2></header>
        <div className="body form-v">
          {error && <Callout tone="crit" icon="alert">{error}</Callout>}
          <div className="form-grid">
            <label>Name <input className="in" value={name} onChange={(e) => setName(e.target.value)} required maxLength={120} /></label>
            <label>Description <input className="in" value={description} onChange={(e) => setDescription(e.target.value)} maxLength={500} /></label>
          </div>
          <label>TCP ports
            <textarea className="in mono" rows={3} value={ports} onChange={(e) => setPorts(e.target.value)} placeholder="22, 80, 443, 8000-8010" />
            <small className="muted">{current.size} port{current.size === 1 ? '' : 's'}. Single ports and small ranges (8000-8010), separated by commas. Keep profiles conservative: every port is a connection attempt to every address.</small>
          </label>
          <div>
            <div style={{ fontSize: 13, fontWeight: 600, marginBottom: 5 }}>Common services</div>
            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(220px, 1fr))', gap: 10 }}>
              {categories.map((cat) => (
                <div key={cat}>
                  <div className="faint" style={{ fontSize: 11.5, fontWeight: 600, marginBottom: 3 }}>{cat}</div>
                  {(catalog.data?.tcp ?? []).filter((c) => c.category === cat).map((c) => (
                    <label key={c.port} className="row-check" style={{ fontSize: 12.5 }}>
                      <input type="checkbox" checked={current.has(c.port)} onChange={(e) => toggle(c.port, e.target.checked)} /><span>{c.name} <span className="faint mono">{c.port}</span></span>
                    </label>
                  ))}
                </div>
              ))}
            </div>
          </div>
          <div>
            <div style={{ fontSize: 13, fontWeight: 600, marginBottom: 5 }}>UDP probes and ping</div>
            <div className="check-list">
              <label><input type="checkbox" checked={icmp} onChange={(e) => setIcmp(e.target.checked)} /><span>ICMP ping</span></label>
              {UDP_PROBES.map((u) => (
                <label key={u.id} title={u.help}><input type="checkbox" checked={udp.includes(u.id)} onChange={(e) => setUdp(e.target.checked ? [...udp, u.id] : udp.filter((x) => x !== u.id))} /><span>{u.label} <span className="muted">· {u.help}</span></span></label>
              ))}
            </div>
          </div>
          <label className="row-check"><input type="checkbox" checked={isDefault} onChange={(e) => setIsDefault(e.target.checked)} /><span>Default port profile (used by scans that do not choose one)</span></label>
        </div>
        <footer>
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="submit" className="btn primary" disabled={busy || name.trim() === ''}>{busy ? 'Saving…' : 'Save'}</button>
        </footer>
      </form>
    </div>
  );
}

// ---- Network ranges --------------------------------------------------------------------------------------------------

export function NetworksPanel() {
  const { can } = useAuth();
  const confirm = useConfirm();
  const list = useApi(() => api.get<DiscoveryNetwork[]>('/discovery/networks'), []);
  const [edit, setEdit] = useState<DiscoveryNetwork | 'new' | null>(null);
  const [note, setNote] = useState<{ tone: 'ok' | 'crit'; text: string } | null>(null);
  async function remove(n: DiscoveryNetwork) {
    if (!(await confirm({ title: `Delete network range "${n.name}"?`, danger: true, message: 'Profiles that use it no longer scan these addresses. Scan results and devices are kept.' }))) return;
    try { await api.del(`/discovery/networks/${n.id}`); setNote({ tone: 'ok', text: 'Network range deleted.' }); } catch (e) { setNote({ tone: 'crit', text: errorText(e) }); }
    list.reload();
  }
  return (
    <>
      <Callout>Name the subnets, VLANs and segments of each location once, then pick them when you start a scan or save a profile. Every range must be inside the approved scan scopes.</Callout>
      {note && <Callout tone={note.tone} icon={note.tone === 'crit' ? 'alert' : 'info'}>{note.text}</Callout>}
      <ErrorBox error={list.error} />
      <Panel flush title="Network ranges" right={can('scans.profiles') && <button className="btn sm primary" onClick={() => setEdit('new')}>New network range</button>}>
        <DataTable rows={list.data ?? []} empty={list.loading ? 'Loading…' : 'No network ranges yet.'} columns={[
          { key: 'n', label: 'Name', render: (r) => <><b>{r.name}</b><div className="faint" style={{ fontSize: 11.5 }}>{r.description}</div></> },
          { key: 't', label: 'Targets', className: 'wrap', render: (r) => <span className="mono" style={{ fontSize: 12 }}>{r.targets.split(/\s+/).join(', ')}</span> },
          { key: 'e', label: 'Exclusions', className: 'wrap', render: (r) => <span className="mono" style={{ fontSize: 12 }}>{r.exclusions ? r.exclusions.split(/\s+/).join(', ') : '—'}</span> },
          { key: 'l', label: 'Location', render: (r) => r.location ?? '—' },
          { key: 'v', label: 'VLAN', render: (r) => r.vlan ?? '—' },
          { key: 's', label: 'Segment', render: (r) => r.segment ?? '—' },
          { key: 'x', label: '', render: (r) => can('scans.profiles') ? <div style={{ display: 'flex', gap: 6 }}>
            <button className="btn sm" onClick={() => setEdit(r)}>Edit</button>
            <button className="btn sm" onClick={() => void remove(r)}>Delete</button>
          </div> : null },
        ]} />
      </Panel>
      {edit && <NetworkDialog existing={edit === 'new' ? null : edit} onClose={() => setEdit(null)} onSaved={() => { setEdit(null); list.reload(); }} />}
    </>
  );
}

function NetworkDialog({ existing, onClose, onSaved }: { existing: DiscoveryNetwork | null; onClose: () => void; onSaved: () => void }) {
  const locations = useLocations();
  const [name, setName] = useState(existing?.name ?? '');
  const [targets, setTargets] = useState(existing?.targets ?? '');
  const [exclusions, setExclusions] = useState(existing?.exclusions ?? '');
  const [locationId, setLocationId] = useState(existing?.locationId ?? '');
  const [vlan, setVlan] = useState(existing?.vlan?.toString() ?? '');
  const [segment, setSegment] = useState(existing?.segment ?? '');
  const [description, setDescription] = useState(existing?.description ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    const body = { name: name.trim(), targets, exclusions, locationId: locationId || null, vlan: vlan.trim() ? Number(vlan) : null, segment: segment.trim() || null, description };
    try {
      if (existing) await api.put(`/discovery/networks/${existing.id}`, body);
      else await api.post('/discovery/networks', body);
      onSaved();
    } catch (err) { setError(errorText(err)); } finally { setBusy(false); }
  }
  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="nw-title">
      <form className="modal-card" onSubmit={save} style={{ width: 'min(640px, 100%)' }}>
        <header><h2 id="nw-title">{existing ? `Edit "${existing.name}"` : 'New network range'}</h2></header>
        <div className="body form-v">
          {error && <Callout tone="crit" icon="alert">{error}</Callout>}
          <label>Name <input className="in" value={name} onChange={(e) => setName(e.target.value)} required maxLength={120} placeholder="e.g. Pune – office LAN" /></label>
          <label>Targets <textarea className="in mono" rows={3} value={targets} onChange={(e) => setTargets(e.target.value)} required placeholder={'192.168.10.0/24\n192.168.11.0/24'} /></label>
          <label>Exclusions (optional) <textarea className="in mono" rows={2} value={exclusions} onChange={(e) => setExclusions(e.target.value)} placeholder="192.168.10.1" /></label>
          <div className="form-grid">
            <label>Location
              <select className="in" value={locationId} onChange={(e) => setLocationId(e.target.value)}>
                <option value="">—</option>
                {(locations.data?.items ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
              </select>
            </label>
            <label>VLAN <input className="in" type="number" min={1} max={4094} value={vlan} onChange={(e) => setVlan(e.target.value)} /></label>
            <label>Segment <input className="in" value={segment} onChange={(e) => setSegment(e.target.value)} maxLength={120} placeholder="e.g. Servers, Wi-Fi guests" /></label>
            <label>Description <input className="in" value={description} onChange={(e) => setDescription(e.target.value)} maxLength={500} /></label>
          </div>
        </div>
        <footer>
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="submit" className="btn primary" disabled={busy || !name.trim() || !targets.trim()}>{busy ? 'Saving…' : 'Save'}</button>
        </footer>
      </form>
    </div>
  );
}
