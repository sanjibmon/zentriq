import { useState, type FormEvent } from 'react';
import { api, ApiError } from '../../api/client';
import { useAuth } from '../../app/auth';
import { useApi } from '../../app/useApi';
import { useConfirm } from '../../components/Confirm';
import { Callout, DataTable, ErrorBox, fmt, Loading, Panel, Pill } from '../../components/ui';
import { DEVICE_TYPES, deviceTypeLabel } from '../assets/deviceTypes';
import type { CustomVendorProfile, VendorMatch, VendorProfiles } from './types';

/**
 * SNMP vendor profiles: what Zentriq reads from each vendor's devices besides the standard MIBs (built-in), the
 * administrator's own profiles for other vendors, and a test that shows which profile a device would use.
 */
export function VendorProfilesTab() {
  const { can } = useAuth();
  const manage = can('scans.profiles');
  const confirm = useConfirm();
  const data = useApi(() => api.get<VendorProfiles>('/network/vendor-profiles'), []);
  const [edit, setEdit] = useState<CustomVendorProfile | 'new' | null>(null);
  if (data.error) return <ErrorBox error={data.error} />;
  if (!data.data) return <Loading />;
  const d = data.data;

  async function remove(p: CustomVendorProfile) {
    if (!(await confirm({ title: `Delete profile "${p.name}"?`, danger: true, message: 'Devices keep what was collected; the next scan reads them with the built-in profiles only.' }))) return;
    await api.del(`/network/vendor-profiles/${p.id}`);
    data.reload();
  }

  return (
    <>
      <MatchTester />
      <Panel title="Your profiles" sub="For vendors the built-in profiles do not cover: the sysObjectID subtree, the device type and the objects that hold model, serial number and firmware."
        right={manage ? <button className="btn primary sm" onClick={() => setEdit('new')}>Add profile</button> : undefined} flush>
        <DataTable rows={d.custom} empty="No custom profiles." columns={[
          { key: 'n', label: 'Name', render: (p) => <><b>{p.name}</b>{!p.enabled && <Pill tone="warn">Off</Pill>}{p.vendor && <div className="faint" style={{ fontSize: 11.5 }}>{p.vendor}</div>}</> },
          { key: 'p', label: 'sysObjectID', render: (p) => <span className="mono">{p.sysObjectPrefix}</span> },
          { key: 't', label: 'Type', render: (p) => deviceTypeLabel(p.deviceType) ?? '—' },
          { key: 'o', label: 'Objects', className: 'wrap', render: (p) => [p.modelOid && `model ${p.modelOid}`, p.serialOid && `serial ${p.serialOid}`, p.firmwareOid && `firmware ${p.firmwareOid}`, p.firmwareRegex && 'firmware from sysDescr'].filter(Boolean).join(' · ') || '—' },
          { key: 'u', label: 'Changed', render: (p) => fmt.date(p.updatedAt) },
          { key: 'x', label: '', render: (p) => manage ? <span className="row-actions"><button className="btn sm" onClick={() => setEdit(p)}>Edit</button><button className="btn sm" onClick={() => void remove(p)}>Delete</button></span> : null },
        ]} />
      </Panel>
      <Panel title="Built-in profiles" sub="Read on top of the standard MIBs (SNMPv2-MIB, IF-MIB, ENTITY-MIB, BRIDGE / Q-BRIDGE, LLDP, IP-MIB). A device is matched by its sysObjectID, else by its sysDescr." flush>
        <DataTable rows={d.builtin.map((p) => ({ ...p, id: p.key }))} columns={[
          { key: 'n', label: 'Profile', className: 'wrap', render: (p) => <b>{p.name}</b> },
          { key: 'p', label: 'sysObjectID', className: 'wrap', render: (p) => <span className="mono" style={{ fontSize: 11.5 }}>{p.objectIdPrefixes.join(', ')}</span> },
          { key: 't', label: 'Types', className: 'wrap', render: (p) => p.types.map((t) => deviceTypeLabel(t) ?? t).join(', ') || 'from the standard MIBs' },
          { key: 'o', label: 'Vendor objects', className: 'wrap', render: (p) => <>
            {p.objects.map((o) => o.label).join(', ') || '—'}
            {(p.firmwareFromDescr || p.modelFromDescr) && <div className="faint" style={{ fontSize: 11.5 }}>{[p.modelFromDescr && 'model', p.firmwareFromDescr && 'firmware'].filter(Boolean).join(' and ')} from sysDescr</div>}
            {p.tables && <div className="faint" style={{ fontSize: 11.5 }}>{p.tables}</div>}
          </> },
        ]} />
      </Panel>
      {edit && <ProfileDialog existing={edit === 'new' ? null : edit} onClose={() => setEdit(null)} onSaved={() => { setEdit(null); data.reload(); }} />}
    </>
  );
}

function MatchTester() {
  const [oid, setOid] = useState('');
  const [descr, setDescr] = useState('');
  const [res, setRes] = useState<VendorMatch | null>(null);
  const [err, setErr] = useState<Error | null>(null);
  async function test(e: FormEvent) {
    e.preventDefault();
    setErr(null);
    try { setRes(await api.post<VendorMatch>('/network/vendor-profiles/match', { sysObjectId: oid || null, sysDescr: descr || null })); }
    catch (x) { setErr(x instanceof Error ? x : new Error(String(x))); }
  }
  return (
    <Panel title="Which profile reads a device?" sub="Paste the device's sysObjectID and sysDescr (for example from snmpget) to see the profile, type, model and firmware Zentriq would use.">
      <form className="form-grid" onSubmit={test}>
        <label>sysObjectID <input className="in mono" value={oid} onChange={(e) => setOid(e.target.value)} placeholder="1.3.6.1.4.1.12356.101.1.1003" /></label>
        <label>sysDescr <input className="in" value={descr} onChange={(e) => setDescr(e.target.value)} placeholder="FortiGate-100F" /></label>
        <div><button className="btn" type="submit" disabled={!oid && !descr}>Test</button></div>
      </form>
      <ErrorBox error={err} />
      {res && (
        <Callout tone={res.profile ? 'ok' : 'info'}>
          {res.profile ? <><b>{res.name}</b>{res.builtin === false && ' (your profile)'}</> : 'No vendor profile: the standard MIBs only.'}
          {' '}Vendor: {res.vendor ?? '—'} · type: {deviceTypeLabel(res.deviceType) ?? 'from the standard MIBs'} · model: {res.model ?? '—'} · firmware: {res.firmware ?? '—'}
        </Callout>
      )}
    </Panel>
  );
}

function ProfileDialog({ existing, onClose, onSaved }: { existing: CustomVendorProfile | null; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(existing?.name ?? '');
  const [vendor, setVendor] = useState(existing?.vendor ?? '');
  const [prefix, setPrefix] = useState(existing?.sysObjectPrefix ?? '1.3.6.1.4.1.');
  const [type, setType] = useState(existing?.deviceType ?? '');
  const [modelOid, setModelOid] = useState(existing?.modelOid ?? '');
  const [serialOid, setSerialOid] = useState(existing?.serialOid ?? '');
  const [firmwareOid, setFirmwareOid] = useState(existing?.firmwareOid ?? '');
  const [regex, setRegex] = useState(existing?.firmwareRegex ?? '');
  const [enabled, setEnabled] = useState(existing?.enabled ?? true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setError(null);
    const body = { name, vendor: vendor || null, sysObjectPrefix: prefix, deviceType: type || null, modelOid: modelOid || null, serialOid: serialOid || null,
      firmwareOid: firmwareOid || null, firmwareRegex: regex || null, enabled };
    try {
      if (existing) await api.put(`/network/vendor-profiles/${existing.id}`, body);
      else await api.post('/network/vendor-profiles', body);
      onSaved();
    } catch (err) {
      const b = err instanceof ApiError ? (err.body as { errors?: Record<string, string[]> } | null) : null;
      setError(b?.errors ? Object.values(b.errors).flat().join(' ') : err instanceof Error ? err.message : String(err));
    } finally { setBusy(false); }
  }
  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby="vp-title">
      <form className="modal-card" onSubmit={save} autoComplete="off">
        <header><h2 id="vp-title">{existing ? 'Edit vendor profile' : 'Add vendor profile'}</h2></header>
        <div className="body form-v">
          {error && <Callout tone="crit" icon="alert">{error}</Callout>}
          <div className="form-grid">
            <label>Name <input className="in" value={name} onChange={(e) => setName(e.target.value)} required maxLength={100} /></label>
            <label>Vendor <input className="in" value={vendor} onChange={(e) => setVendor(e.target.value)} maxLength={100} /></label>
          </div>
          <label>sysObjectID prefix
            <input className="in mono" value={prefix} onChange={(e) => setPrefix(e.target.value)} required placeholder="1.3.6.1.4.1.12345" />
            <small className="muted">The vendor's enterprise subtree (1.3.6.1.4.1.<i>number</i>), or a product line under it. The longest matching prefix wins; yours wins over a built-in one of the same length.</small>
          </label>
          <label>Device type
            <select className="in" value={type} onChange={(e) => setType(e.target.value)}>
              <option value="">From the standard MIBs</option>
              {DEVICE_TYPES.filter((t) => t.group === 'Network' || t.key === 'storage' || t.key === 'san' || t.group === 'Printing' || t.key === 'ups').map((t) => <option key={t.key} value={t.key}>{t.label}</option>)}
            </select>
          </label>
          <div className="form-grid">
            <label>Model OID <input className="in mono" value={modelOid} onChange={(e) => setModelOid(e.target.value)} placeholder="1.3.6.1.4.1.12345.1.1.0" /></label>
            <label>Serial number OID <input className="in mono" value={serialOid} onChange={(e) => setSerialOid(e.target.value)} /></label>
            <label>Firmware OID <input className="in mono" value={firmwareOid} onChange={(e) => setFirmwareOid(e.target.value)} /></label>
            <label>Firmware from sysDescr <input className="in mono" value={regex} onChange={(e) => setRegex(e.target.value)} placeholder="Version ([0-9.]+)" maxLength={300} /></label>
          </div>
          <small className="muted">Objects are read with a single SNMP GET (scalars ending in .0). A pattern needs one group in parentheses around the version.</small>
          <label className="row-check"><input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} /> Use this profile in scans</label>
        </div>
        <footer>
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="submit" className="btn primary" disabled={busy || !name.trim()}>{busy ? 'Saving…' : 'Save'}</button>
        </footer>
      </form>
    </div>
  );
}
