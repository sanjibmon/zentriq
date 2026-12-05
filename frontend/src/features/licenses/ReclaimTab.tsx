import { useState } from 'react';
import { api } from '../../api/client';
import { useAuth } from '../../app/auth';
import { Link } from '../../app/router';
import { useSticky } from '../../app/sticky';
import { useApi } from '../../app/useApi';
import { useConfirm } from '../../components/Confirm';
import { Field, Fields, Section } from '../../components/Form';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { Callout, DataTable, ErrorBox, fmt, Kpis, Panel, Pill, type Tone } from '../../components/ui';
import { errText } from '../deployment/types';
import type { Ctx } from './LicensesPage';
import { money } from './types';

export type ReclaimState = 'preview' | 'candidate' | 'notified' | 'reclaiming' | 'reclaimed' | 'kept' | 'excluded' | 'failed' | 'cancelled';
export const RECLAIM_STATE: Record<ReclaimState, [string, Tone]> = {
  preview: ['Preview', ''], candidate: ['Waiting for Approval', 'warn'], notified: ['User Told', 'info'], reclaiming: ['Being Removed', 'info'],
  reclaimed: ['Reclaimed', 'ok'], kept: ['Kept (Used Again)', ''], excluded: ['Excluded', ''], failed: ['Failed', 'crit'], cancelled: ['Cancelled', ''],
};
const MODE_LABEL = { preview: 'Preview Only', approve: 'Approve First', automatic: 'Automatic' } as const;

export interface ReclaimRule {
  id: string; name: string; enabled: boolean; mode: keyof typeof MODE_LABEL; source: 'installed' | 'm365'; productId: string; product: string; unusedDays: number;
  m365Condition: 'inactive' | 'disabled' | 'either'; noticeDays: number; includeServers: boolean; excludeDepartments: string[]; excludeAssets: string[]; excludeUsers: string[];
  maxPerRun: number; lastRunAt: string | null; lastFound: number | null; metered: boolean; open: number; reclaimed: number;
}
export interface ReclaimItem {
  id: number; state: ReclaimState; source: 'installed' | 'm365'; ruleId: string | null; rule: string | null; productId: string; product: string; assetId: string | null;
  hostname: string | null; software: string | null; version: string | null; connection: string | null; sku: string | null; user: string | null; email: string | null;
  lastUsed: string | null; reason: string; notice: string | null; dueAt: string | null; notifiedAt: string | null; detail: string | null; unitCost: number | null;
  currency: string | null; decidedBy: string | null; createdAt: string; updatedAt: string; reclaimedAt: string | null;
}
interface ReclaimSummary {
  reclaimed12m: number; value12m: { currency: string; value: number }[]; withoutCost: number; preview: number; waiting: number; notified: number; reclaiming: number;
  failed: number; kept90: number; rules: number;
}

/** Licence reclamation: rules that take back unused licences, and every licence they found. */
export function ReclaimTab({ tick, canManage, changed, failed }: Ctx) {
  const { can } = useAuth();
  const confirm = useConfirm();
  const [state, setState] = useSticky('ReclaimTab.state', 'open');
  const [q, setQ] = useState('');
  const [sel, setSel] = useState<Set<number>>(new Set());
  const [edit, setEdit] = useState<ReclaimRule | 'new' | null>(null);
  const [busy, setBusy] = useState(false);
  const summary = useApi(() => api.get<ReclaimSummary>('/sam/reclaim/summary'), [tick]);
  const rules = useApi(() => api.get<ReclaimRule[]>('/sam/reclaim/rules'), [tick]);
  const items = useApi(() => api.get<ReclaimItem[]>('/sam/reclaim/items', { state: state || null, q: q || null }), [tick, state, q]);
  const s = summary.data;
  const rows = items.data ?? [];
  const chosen = rows.filter((r) => sel.has(r.id));
  const can2 = (st: ReclaimState[]) => chosen.some((r) => st.includes(r.state));

  async function decide(action: 'approve' | 'retry' | 'exclude' | 'include' | 'cancel') {
    const n = chosen.length;
    if (action === 'approve' && !(await confirm({
      title: `Approve ${n} Licence(s)?`, confirmLabel: 'Approve',
      message: 'The users are told now. Each licence is taken back when its notice period ends, unless the software is used (or the user signs in) before then.',
    }))) return;
    setBusy(true);
    try {
      const r = await api.post<{ message: string }>('/sam/reclaim/items/decide', { action, ids: chosen.map((c) => c.id) });
      setSel(new Set()); changed(r.message);
    } catch (e) { failed(e); } finally { setBusy(false); }
  }
  async function runNow() {
    setBusy(true);
    try {
      const r = await api.post<{ found: number; notified: number; kept: number; started: number; reclaimed: number; failed: number }>('/sam/reclaim/run');
      changed(`Rules run: ${r.found} found, ${r.notified} user(s) told, ${r.started} removal(s) started, ${r.reclaimed} reclaimed, ${r.kept} kept, ${r.failed} failed.`);
    } catch (e) { failed(e); } finally { setBusy(false); }
  }
  async function remove(r: ReclaimRule) {
    if (!(await confirm({ title: `Delete Rule "${r.name}"?`, confirmLabel: 'Delete', danger: true, message: 'Licences it found that are still waiting are cancelled. What was reclaimed stays in the history.' }))) return;
    try { await api.del(`/sam/reclaim/rules/${r.id}`); changed('Rule deleted.'); } catch (e) { failed(e); }
  }
  const toggle = (id: number) => setSel((p) => { const n = new Set(p); if (n.has(id)) n.delete(id); else n.add(id); return n; });
  const value = (s?.value12m ?? []).map((v) => money(v.value, v.currency)).join(' + ');

  return (
    <>
      <Kpis items={[
        { label: 'Reclaimed (12 Months)', value: (s?.reclaimed12m ?? 0).toLocaleString(), sub: value ? `${value} saved` : s?.withoutCost ? 'Add unit costs to licences to see the value' : 'Licences taken back' },
        { label: 'Waiting for Approval', value: (s?.waiting ?? 0).toLocaleString(), sub: s?.preview ? `${s.preview} more in preview rules` : 'Found by rules in approve-first mode' },
        { label: 'Users Told', value: ((s?.notified ?? 0) + (s?.reclaiming ?? 0)).toLocaleString(), sub: 'In the notice period, or being removed' },
        { label: 'Kept / Failed', value: `${s?.kept90 ?? 0} / ${s?.failed ?? 0}`, sub: 'Used again in the notice period (90 days) / removal failed' },
      ]} />
      <Panel flush title="Reclamation Rules" sub="Each rule looks for licences of one product that nobody uses; it runs every 15 minutes."
        right={canManage && <div style={{ display: 'flex', gap: 8 }}>
          <button className="btn" disabled={busy} onClick={() => void runNow()}><Icon name="retry" size={14} /> Run Now</button>
          <button className="btn primary" onClick={() => setEdit('new')}><Icon name="plus" size={14} /> Add Rule</button>
        </div>}>
        <ErrorBox error={rules.error} />
        <DataTable rows={rules.data ?? []} onRow={canManage ? (r) => setEdit(r) : undefined} rowTitle="Edit the rule"
          empty={rules.loading ? 'Loading…' : 'No rules yet. Add one, for example "Visio not used for 90 days" in preview mode, to see what it would reclaim.'}
          columns={[
            { key: 'n', label: 'Rule', className: 'wrap', render: (r) => <><b>{r.name}</b>{!r.enabled && <Pill>Off</Pill>}<div className="faint" style={{ fontSize: 11.5 }}>{r.product}</div></> },
            { key: 'w', label: 'Finds', className: 'wrap', render: (r) => (r.source === 'installed'
              ? `Installed, not used for ${r.unusedDays} days${r.includeServers ? ' (servers too)' : ''}`
              : `Microsoft 365: ${r.m365Condition === 'disabled' ? 'disabled users' : r.m365Condition === 'inactive' ? `no sign-in for ${r.unusedDays} days` : `disabled, or no sign-in for ${r.unusedDays} days`}`) },
            { key: 'm', label: 'Mode', render: (r) => <Pill tone={r.mode === 'automatic' ? 'warn' : r.mode === 'approve' ? 'info' : ''}>{MODE_LABEL[r.mode]}</Pill> },
            { key: 'd', label: 'Notice', render: (r) => (r.noticeDays === 0 ? 'None' : `${r.noticeDays} days`) },
            { key: 'o', label: 'Open', render: (r) => r.open.toLocaleString() },
            { key: 'c', label: 'Reclaimed', render: (r) => r.reclaimed.toLocaleString() },
            { key: 'l', label: 'Last Run', render: (r) => (r.lastRunAt ? `${fmt.ago(r.lastRunAt)} · ${r.lastFound ?? 0} found` : '—') },
            ...(canManage ? [{ key: 'x', label: '', render: (r: ReclaimRule) => <button className="btn sm ghost" title="Delete" onClick={(e) => { e.stopPropagation(); void remove(r); }}><Icon name="trash" size={13} /></button> }] : []),
          ]} />
      </Panel>
      <div className="toolbar-row">
        <select className="in" value={state} onChange={(e) => { setState(e.target.value); setSel(new Set()); }} aria-label="Show">
          <option value="open">Open (waiting, told, being removed)</option>
          <option value="candidate">Waiting for approval</option>
          <option value="preview">Preview (what rules would find)</option>
          <option value="reclaimed">Reclaimed</option>
          <option value="failed">Failed</option>
          <option value="kept">Kept</option>
          <option value="excluded">Excluded</option>
          <option value="done">Finished</option>
          <option value="all">All</option>
        </select>
        <input className="in grow" placeholder="Search product, device, user…" value={q} onChange={(e) => setQ(e.target.value)} aria-label="Search" />
        {canManage && chosen.length > 0 && <>
          {can2(['candidate']) && <button className="btn primary" disabled={busy || (!can('software.uninstall') && chosen.some((c) => c.source === 'installed'))} onClick={() => void decide('approve')}>Approve {chosen.length}</button>}
          {can2(['failed']) && <button className="btn" disabled={busy} onClick={() => void decide('retry')}>Retry</button>}
          {can2(['preview', 'candidate', 'notified', 'failed']) && <button className="btn" disabled={busy} onClick={() => void decide('exclude')}>Exclude</button>}
          {can2(['candidate', 'notified', 'failed']) && <button className="btn" disabled={busy} onClick={() => void decide('cancel')}>Cancel</button>}
          {can2(['excluded']) && <button className="btn" disabled={busy} onClick={() => void decide('include')}>Remove Exclusion</button>}
        </>}
      </div>
      <ErrorBox error={items.error} />
      <Panel flush title="Licences Found" sub="Excluded licences are never found again for that device or user. A user who opens the software (or signs in) during the notice period keeps it.">
        <DataTable rows={rows} empty={items.loading ? 'Loading…' : 'Nothing here.'} columns={[
          ...(canManage ? [{ key: 's', label: <input type="checkbox" aria-label="Select all" checked={rows.length > 0 && rows.every((r) => sel.has(r.id))}
              onChange={(e) => setSel(e.target.checked ? new Set(rows.map((r) => r.id)) : new Set())} />,
            render: (r: ReclaimItem) => <input type="checkbox" aria-label="Select" checked={sel.has(r.id)} onChange={() => toggle(r.id)} /> }] : []),
          { key: 'p', label: 'Licence', className: 'wrap', render: (r) => <><Link to={`/modules/licenses/products/${r.productId}`}><b>{r.product}</b></Link>
            <div className="faint" style={{ fontSize: 11.5 }}>{r.source === 'installed' ? `${r.software ?? ''}${r.version ? ` ${r.version}` : ''}` : `${r.sku ?? ''} · ${r.connection ?? ''}`}</div></> },
          { key: 'w', label: 'Where', className: 'wrap', render: (r) => <>{r.assetId ? <Link to={`/assets/${r.assetId}`}>{r.hostname}</Link> : null}{r.user && <div className="faint" style={{ fontSize: 11.5 }}>{r.user}</div>}</> },
          { key: 'r', label: 'Why', className: 'wrap', render: (r) => <>{r.reason}{r.rule && <div className="faint" style={{ fontSize: 11.5 }}>Rule: {r.rule}</div>}</> },
          { key: 't', label: 'State', className: 'wrap', render: (r) => <><Pill tone={RECLAIM_STATE[r.state][1]}>{RECLAIM_STATE[r.state][0]}</Pill>
            {r.state === 'notified' && r.dueAt && <div className="faint" style={{ fontSize: 11.5 }}>Removed {fmt.date(r.dueAt)}</div>}
            {r.detail && r.state !== 'notified' && <div className="faint" style={{ fontSize: 11.5 }}>{r.detail}</div>}</> },
          { key: 'n', label: 'User Told', className: 'wrap', render: (r) => (r.notifiedAt ? <>{fmt.ago(r.notifiedAt)}<div className="faint" style={{ fontSize: 11.5 }}>{r.notice}</div></> : '—') },
          { key: 'v', label: 'Saved', render: (r) => (r.state === 'reclaimed' ? (r.unitCost != null ? money(r.unitCost, r.currency) : <span className="faint">no cost</span>) : '—') },
        ]} />
      </Panel>
      {edit && <RuleDialog rule={edit === 'new' ? null : edit} canUninstall={can('software.uninstall')} onClose={() => setEdit(null)} onSaved={(t) => { setEdit(null); changed(t); }} />}
    </>
  );
}

function RuleDialog({ rule, canUninstall, onClose, onSaved }: { rule: ReclaimRule | null; canUninstall: boolean; onClose: () => void; onSaved: (t: string) => void }) {
  const [f, setF] = useState({
    name: rule?.name ?? '', enabled: rule?.enabled ?? true, mode: rule?.mode ?? 'preview', source: rule?.source ?? 'installed', productId: rule?.productId ?? '',
    unusedDays: rule?.unusedDays ?? 90, m365Condition: rule?.m365Condition ?? 'either', noticeDays: rule?.noticeDays ?? 7, includeServers: rule?.includeServers ?? false,
    excludeUsers: (rule?.excludeUsers ?? []).join('\n'), maxPerRun: rule?.maxPerRun ?? 50,
  });
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const products = useApi(() => api.get<{ id: string; name: string; kind: 'installed' | 'cloud'; metered: boolean; m365: boolean }[]>('/sam/reclaim/products'), []);
  const set = <K extends keyof typeof f>(k: K, v: (typeof f)[K]) => setF((p) => ({ ...p, [k]: v }));
  const choices = (products.data ?? []).filter((p) => (f.source === 'installed' ? p.kind === 'installed' : p.m365));
  const chosen = choices.find((p) => p.id === f.productId);
  async function save() {
    setBusy(true); setErr(null);
    const body = { ...rule, ...f, excludeUsers: f.excludeUsers.split(/[\n,;]/).map((x) => x.trim()).filter(Boolean), excludeDepartments: rule?.excludeDepartments ?? [], excludeAssets: rule?.excludeAssets ?? [] };
    try {
      if (rule) await api.put(`/sam/reclaim/rules/${rule.id}`, body); else await api.post('/sam/reclaim/rules', body);
      onSaved(f.mode === 'preview' ? 'Rule saved in preview mode: what it finds is listed under Preview within a few minutes (or use Run Now).' : 'Rule saved. It runs every 15 minutes (or use Run Now).');
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal wide title={rule ? 'Edit Reclamation Rule' : 'Add Reclamation Rule'} onClose={onClose}
      footer={<><button className="btn" onClick={onClose}>Cancel</button><button className="btn primary" disabled={busy || !f.name.trim() || !f.productId} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button></>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        <Section title="What to Reclaim">
          <Fields>
            <Field label="Name" required><input className="in" value={f.name} maxLength={120} autoFocus onChange={(e) => set('name', e.target.value)} placeholder="e.g. Visio not used for 90 days" /></Field>
            <Field label="Licences of">
              <select className="in" value={f.source} onChange={(e) => { set('source', e.target.value as 'installed' | 'm365'); set('productId', ''); }}>
                <option value="installed">Software installed on devices</option>
                <option value="m365">Microsoft 365 users</option>
              </select>
            </Field>
            <Field label="Product" required hint={f.source === 'installed' ? 'Only products with their programs set (software metering) can tell whether they are used.' : 'Products linked to Microsoft 365 licence types.'}>
              <select className="in" value={f.productId} onChange={(e) => set('productId', e.target.value)}>
                <option value="">Choose…</option>
                {choices.map((p) => <option key={p.id} value={p.id}>{p.name}{f.source === 'installed' && !p.metered ? ' (no programs set)' : ''}</option>)}
              </select>
            </Field>
            {f.source === 'm365' && <Field label="Users who are">
              <select className="in" value={f.m365Condition} onChange={(e) => set('m365Condition', e.target.value as typeof f.m365Condition)}>
                <option value="either">Disabled, or inactive</option><option value="disabled">Disabled (left the company)</option><option value="inactive">Inactive (no sign-in)</option>
              </select>
            </Field>}
            {(f.source === 'installed' || f.m365Condition !== 'disabled') && <Field label={f.source === 'installed' ? 'Not used for' : 'No sign-in for'} hint="Days; 14 to 730.">
              <input className="in" type="number" min={14} max={730} value={f.unusedDays} onChange={(e) => set('unusedDays', Number(e.target.value))} />
            </Field>}
            {f.source === 'installed' && <Field label="Servers"><label className="row-check"><input type="checkbox" checked={f.includeServers} onChange={(e) => set('includeServers', e.target.checked)} /> <span>Include servers (left out by default)</span></label></Field>}
          </Fields>
          {f.source === 'installed' && chosen && !chosen.metered && <Callout tone="warn" icon="alert">This product has no programs for software metering, so Zentriq cannot tell whether it is used. Edit the product and add its program files (e.g. visio.exe).</Callout>}
        </Section>
        <Section title="How">
          <Fields>
            <Field label="Mode" hint="Preview lists what the rule would take back, without doing anything.">
              <select className="in" value={f.mode} onChange={(e) => set('mode', e.target.value as typeof f.mode)}>
                <option value="preview">Preview only</option><option value="approve">Approve each licence first</option><option value="automatic">Automatic</option>
              </select>
            </Field>
            <Field label="Notice period" hint={f.source === 'installed' ? 'Days between telling the user (tray notification, e-mail to the custodian) and removing the software. Using it in between keeps it.' : 'Days before the licence is removed; a sign-in in between keeps it.'}>
              <input className="in" type="number" min={0} max={60} value={f.noticeDays} onChange={(e) => set('noticeDays', Number(e.target.value))} />
            </Field>
            <Field label="At most per run" hint="New licences a run may take on (every 15 minutes).">
              <input className="in" type="number" min={1} max={1000} value={f.maxPerRun} onChange={(e) => set('maxPerRun', Number(e.target.value))} />
            </Field>
            <Field label="Rule"><label className="row-check"><input type="checkbox" checked={f.enabled} onChange={(e) => set('enabled', e.target.checked)} /> <span>On</span></label></Field>
            <Field label="Never for these users" optional span hint="One per line: device user names (DOMAIN\name) or Microsoft 365 user names (name@company.com).">
              <textarea className="in mono" rows={3} value={f.excludeUsers} onChange={(e) => set('excludeUsers', e.target.value)} placeholder={'CONTOSO\\ceo\nboard@contoso.com'} />
            </Field>
          </Fields>
          {f.mode !== 'preview' && f.source === 'installed' && !canUninstall && <Callout tone="warn" icon="alert">Removing installed software needs the permission to uninstall software; you can save this rule in preview mode.</Callout>}
          {f.mode !== 'preview' && f.source === 'm365' && <Callout tone="info" icon="info">Removing Microsoft 365 licences needs "Allow Zentriq to remove licences" on the connection (Cloud Licences) and the permission LicenseAssignment.ReadWrite.All on its app registration.</Callout>}
          {f.mode === 'automatic' && <Callout tone="warn" icon="alert">Automatic: licences are taken back without anyone approving them. Try the rule in preview mode first.</Callout>}
        </Section>
      </div>
    </Modal>
  );
}

/** Product page: reclaim the unused installations (the users are told first). */
export function ReclaimDialog({ productId, assetIds, onClose, onDone }: { productId: string; assetIds: string[]; onClose: () => void; onDone: (t: string) => void }) {
  const [days, setDays] = useState(7);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  async function go() {
    setBusy(true); setErr(null);
    try { onDone((await api.post<{ message: string }>('/sam/reclaim/items', { productId, assetIds, noticeDays: days })).message); }
    catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal title={`Reclaim ${assetIds.length} Unused Installation(s)`} onClose={onClose}
      footer={<><button className="btn" onClick={onClose}>Cancel</button><button className="btn primary" disabled={busy} onClick={() => void go()}>{busy ? 'Sending…' : 'Reclaim'}</button></>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        <p>The signed-in users are told on their device (and the custodian by e-mail). The software is removed when the notice period ends — unless it is used before then.</p>
        <Field label="Notice period (days)" hint="0 removes it now."><input className="in" type="number" min={0} max={60} value={days} onChange={(e) => setDays(Number(e.target.value))} /></Field>
        <small className="faint">Follow it under Software Licenses › Reclamation.</small>
      </div>
    </Modal>
  );
}
