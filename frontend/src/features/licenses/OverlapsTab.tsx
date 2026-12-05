import { useState } from 'react';
import { api } from '../../api/client';
import { useAuth } from '../../app/auth';
import { Link } from '../../app/router';
import { useApi } from '../../app/useApi';
import { useConfirm } from '../../components/Confirm';
import { Modal } from '../../components/Modal';
import { Callout, DataTable, ErrorBox, fmt, Kpis, Panel, Pill } from '../../components/ui';
import type { Ctx } from './LicensesPage';
import { money } from './types';

type Decision = 'standard' | 'allowed' | 'retire';
interface AppStats {
  devices: number; used: number; metered: number; seenAs: string | null; productId: string | null; product: string | null; unitCost: number | null; currency: string | null;
  decision: Decision | null; note: string | null; decidedBy: string | null; decidedAt: string | null; blocked: boolean; removing: number; removed: number;
}
interface OverlapApp { key: string; name: string; publisher: string | null; inCatalog: boolean; stats: AppStats | null }
interface OverlapFunction { key: string; name: string; description: string; enabled: boolean; installed: number; overlap: boolean; devicesWithSeveral: number; apps: OverlapApp[] }
interface DeviceRow { assetId: string; hostname: string; software: string; version: string | null; user: string | null; department: string | null; lastUsed: string | null; metered: boolean }

const DECISION: Record<Decision, [string, 'ok' | 'info' | 'warn']> = { standard: ['Standard', 'ok'], allowed: ['Also Allowed', 'info'], retire: ['Retire', 'warn'] };

/** Applications that do the same job installed side by side; the standard per function, and retiring the others. */
export function OverlapsTab({ tick, canManage, changed, failed }: Ctx) {
  const { can } = useAuth();
  const confirm = useConfirm();
  const [all, setAll] = useState(false);
  const [devices, setDevices] = useState<{ f: OverlapFunction; a: OverlapApp } | null>(null);
  const data = useApi(() => api.get<{ functions: OverlapFunction[] }>('/sam/overlaps'), [tick]);
  const fns = data.data?.functions ?? [];
  const shown = all ? fns : fns.filter((f) => f.overlap);
  const retire = fns.flatMap((f) => f.apps.filter((a) => a.stats?.decision === 'retire' && a.stats.devices > 0));
  const cost = (a: OverlapApp) => (a.stats?.unitCost ? a.stats.unitCost * a.stats.devices : 0);
  const saving = retire.reduce((s, a) => s + cost(a), 0);

  async function decide(f: OverlapFunction, a: OverlapApp, decision: Decision | null) {
    try { await api.put(`/sam/overlaps/${f.key}/apps/${a.key}`, { decision }); changed(decision ? `${a.name}: ${DECISION[decision][0]}.` : `${a.name}: no decision.`); }
    catch (e) { failed(e); }
  }
  async function toggle(f: OverlapFunction) {
    try { await api.put(`/sam/overlaps/${f.key}`, { enabled: !f.enabled }); changed(`${f.name} ${f.enabled ? 'is no longer checked' : 'is checked'} for overlaps.`); }
    catch (e) { failed(e); }
  }
  async function block(f: OverlapFunction, a: OverlapApp) {
    if (!(await confirm({ title: `Block New Installations of ${a.name}?`, confirmLabel: 'Block', danger: true,
      message: 'A block rule is added to application control (Software Deployment). Devices refuse new installations where application control is on; what is installed stays until it is removed.' }))) return;
    try { changed((await api.post<{ message: string }>(`/sam/overlaps/${f.key}/apps/${a.key}/block`, {})).message); } catch (e) { failed(e); }
  }
  async function remove(f: OverlapFunction, a: OverlapApp) {
    const std = f.apps.find((x) => x.stats?.decision === 'standard');
    const days = await confirm({ title: `Remove ${a.name} from ${a.stats?.devices ?? 0} Device(s)?`, confirmLabel: 'Remove', danger: true,
      message: `The signed-in users are told that ${std?.name ?? 'the standard'} is the standard and when ${a.name} will be removed; then the Zentriq Agent uninstalls it. Follow it under Reclamation.`,
      input: { label: 'Notice period (days, 0 = now)', defaultValue: '14', type: 'number', min: 0 } });
    if (days === null) return;
    const n = Number(days);
    try { changed((await api.post<{ message: string }>(`/sam/overlaps/${f.key}/apps/${a.key}/retire`, { noticeDays: Number.isFinite(n) ? n : 14 })).message); } catch (e) { failed(e); }
  }

  return (
    <>
      <Kpis items={[
        { label: 'Functions With Overlaps', value: fns.filter((f) => f.overlap).length.toLocaleString(), sub: `Of ${fns.filter((f) => f.enabled).length} checked` },
        { label: 'Devices With Several', value: fns.filter((f) => f.overlap).reduce((s, f) => s + f.devicesWithSeveral, 0).toLocaleString(), sub: 'Two or more applications for the same job' },
        { label: 'To Retire', value: retire.length.toLocaleString(), sub: `${retire.reduce((s, a) => s + (a.stats?.devices ?? 0), 0).toLocaleString()} installation(s)` },
        { label: 'Licence Cost to Retire', value: saving > 0 ? money(saving) : '—', sub: 'Installations of retired applications × their licence unit cost' },
      ]} />
      <Callout tone="info" icon="info">For each function, choose the <b>Standard</b>, keep others <b>Also Allowed</b> where there is a reason, and <b>Retire</b> the rest: block new installations, then remove them — the users are told which application to use instead.</Callout>
      <div className="toolbar-row">
        <label className="row-check"><input type="checkbox" checked={all} onChange={(e) => setAll(e.target.checked)} /> <span>Show every function (also without overlaps, and those not checked)</span></label>
      </div>
      <ErrorBox error={data.error} />
      {!data.loading && shown.length === 0 && <Panel title="No Overlaps"><p className="muted">No function has two or more of its applications installed. Show every function to see them all.</p></Panel>}
      {shown.map((f) => (
        <Panel flush key={f.key} title={<>{f.name} {f.overlap ? <Pill tone="warn">{f.installed} in use</Pill> : !f.enabled ? <Pill>Not checked</Pill> : null}</>}
          sub={`${f.description}${f.devicesWithSeveral > 0 ? ` · ${f.devicesWithSeveral} device(s) have two or more` : ''}`}
          right={canManage && <button className="btn sm ghost" onClick={() => void toggle(f)}>{f.enabled ? 'Do Not Check' : 'Check for Overlaps'}</button>}>
          <DataTable rows={f.apps.filter((a) => all || (a.stats?.devices ?? 0) > 0).map((a) => ({ ...a, id: a.key }))} empty="None of its applications is installed."
            columns={[
              { key: 'n', label: 'Application', className: 'wrap', render: (a) => <><b>{a.name}</b>{a.publisher && <span className="faint"> · {a.publisher}</span>}
                {a.stats?.seenAs && <div className="faint" style={{ fontSize: 11.5 }}>{a.stats.seenAs}</div>}</> },
              { key: 'd', label: 'Devices', render: (a) => ((a.stats?.devices ?? 0) > 0 ? <button className="link" onClick={() => setDevices({ f, a })}>{a.stats!.devices.toLocaleString()}</button> : '0') },
              { key: 'u', label: 'Used (90 Days)', render: (a) => (a.stats && a.stats.metered > 0 ? `${a.stats.used} of ${a.stats.metered} metered` : <span className="faint">not metered</span>) },
              { key: 'c', label: 'Licence Cost', render: (a) => (a.stats?.productId ? <Link to={`/modules/licenses/products/${a.stats.productId}`}>{a.stats.unitCost ? money(cost(a), a.stats.currency) : a.stats.product}</Link> : <span className="faint">—</span>) },
              { key: 's', label: 'Decision', render: (a) => (canManage
                ? <select className="in sm" value={a.stats?.decision ?? ''} onChange={(e) => void decide(f, a, (e.target.value || null) as Decision | null)} aria-label={`Decision for ${a.name}`}>
                    <option value="">—</option><option value="standard">Standard</option><option value="allowed">Also Allowed</option><option value="retire">Retire</option>
                  </select>
                : a.stats?.decision ? <Pill tone={DECISION[a.stats.decision][1]}>{DECISION[a.stats.decision][0]}</Pill> : '—') },
              { key: 'a', label: '', className: 'wrap', render: (a) => (a.stats?.decision === 'retire' ? <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap', alignItems: 'center' }}>
                {a.stats.blocked ? <Pill>Blocked</Pill> : canManage && can('deploy.manage') && <button className="btn sm" onClick={() => void block(f, a)}>Block New Installs</button>}
                {a.stats.removing > 0 ? <Link to="/modules/licenses?tab=reclaim">{a.stats.removing} being removed</Link>
                  : canManage && can('software.uninstall') && a.stats.devices > 0 && <button className="btn sm danger" onClick={() => void remove(f, a)}>Remove from {a.stats.devices}</button>}
                {a.stats.removed > 0 && <span className="faint">{a.stats.removed} removed</span>}
              </div> : null) },
            ]} />
        </Panel>
      ))}
      {devices && <DevicesDialog f={devices.f} a={devices.a} onClose={() => setDevices(null)} />}
    </>
  );
}

function DevicesDialog({ f, a, onClose }: { f: OverlapFunction; a: OverlapApp; onClose: () => void }) {
  const data = useApi(() => api.get<DeviceRow[]>(`/sam/overlaps/${f.key}/apps/${a.key}/devices`), [f.key, a.key]);
  const rows = (data.data ?? []).map((r) => ({ ...r, id: r.assetId }));
  return (
    <Modal wide title={`${a.name} — ${rows.length} device(s)`} onClose={onClose} footer={<button className="btn" onClick={onClose}>Close</button>}>
      <ErrorBox error={data.error} />
      <DataTable rows={rows} empty={data.loading ? 'Loading…' : 'Not installed.'} columns={[
        { key: 'h', label: 'Device', render: (r) => <Link to={`/assets/${r.assetId}?tab=software`}><b>{r.hostname}</b></Link> },
        { key: 's', label: 'Installed As', className: 'wrap', render: (r) => <>{r.software}{r.version && <span className="faint mono"> {r.version}</span>}</> },
        { key: 'u', label: 'User', render: (r) => r.user ?? '—' },
        { key: 'd', label: 'Department', render: (r) => r.department ?? '—' },
        { key: 'l', label: 'Last Used', render: (r) => (r.lastUsed ? fmt.day(r.lastUsed) : r.metered ? 'Not in 90 days' : <span className="faint">not metered</span>) },
      ]} />
    </Modal>
  );
}
