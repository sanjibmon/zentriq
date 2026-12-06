import { useState } from 'react';
import { api } from '../../api/client';
import { useAuth } from '../../app/auth';
import { Link } from '../../app/router';
import { useSticky } from '../../app/sticky';
import { useApi } from '../../app/useApi';
import { useConfirm } from '../../components/Confirm';
import { Check, Combo, Field, Fields, Section } from '../../components/Form';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { Callout, DataTable, ErrorBox, fmt, Kpis, Panel, Pill, type Tone } from '../../components/ui';
import { errText } from '../deployment/types';
import { useLocations } from '../locations/Locations';
import type { LcMeta } from './types';

export type ReqState = 'submitted' | 'waiting_stock' | 'reserved' | 'fulfilled' | 'denied' | 'cancelled';
export const REQ_STATE: Record<ReqState, [string, Tone]> = {
  submitted: ['Waiting for Approval', 'warn'], waiting_stock: ['Waiting for Stock', 'info'], reserved: ['Ready to Hand Over', 'ok'],
  fulfilled: ['Handed Over', ''], denied: ['Declined', 'crit'], cancelled: ['Cancelled', ''],
};

export interface CatalogItem {
  id: string; name: string; description: string | null; category: string | null; kind: 'asset' | 'accessory'; assetClass: string | null; modelPattern: string | null;
  accessoryId: string | null; accessory: string | null; serialTracked: boolean; approval: boolean; maxQuantity: number; active: boolean; sort: number;
  available: number; onOrder: number | null; open: number; fulfilled: number;
}
export interface EqRequest {
  id: string; number: number; ref: string; catalogId: string | null; item: string; kind: 'asset' | 'accessory'; quantity: number; state: ReqState; source: 'tray' | 'console';
  assetId: string | null; fromDevice: string | null; user: string | null; person: string; email: string | null; department: string | null; location: string | null;
  reason: string | null; neededBy: string | null; reservedAssetId: string | null; reservedAsset: string | null; reservedLocation: string | null;
  fulfilledAssetId: string | null; fulfilledAsset: string | null; waitedForStock: boolean; note: string | null; notice: string | null; decidedBy: string | null;
  createdBy: string | null; createdAt: string; updatedAt: string; approvedAt: string | null; reservedAt: string | null; fulfilledAt: string | null;
  closedAt: string | null; fulfilledBy: string | null; serialTracked: boolean;
}
interface ReqSummary {
  submitted: number; waitingStock: number; reserved: number; fulfilled30: number; avgDays90: number | null; fromStock90: number | null; catalogue: number;
  shortage: { id: string; name: string; kind: string; waiting: number; available: number; onOrder: number; toOrder: number }[];
}

interface AccItem { id: string; name: string; category: string; quantity: number; serialTracked: boolean }
interface Candidate { id: string; name: string; assetTag: string | null; serial: string | null; model: string; status: string; location: string | null; reservedHere: boolean }

const classLabel = (meta: LcMeta, cls: string | null) => meta.policies.find((p) => p.class === cls)?.label ?? cls ?? '';

/** Asset Lifecycle › Requests: the request catalogue and equipment requests from stock (build 164). */
export function RequestsTab({ meta, tick, onMsg }: { meta: LcMeta; tick: number; onMsg: (t: string) => void }) {
  const { can } = useAuth();
  const canEdit = can('lifecycle.manage');
  const confirm = useConfirm();
  const [state, setState] = useSticky('RequestsTab.state', 'open');
  const [q, setQ] = useState('');
  const [local, setLocal] = useState(0);
  const [err, setErr] = useState<string | null>(null);
  const [editItem, setEditItem] = useState<CatalogItem | 'new' | null>(null);
  const [newReq, setNewReq] = useState(false);
  const [decide, setDecide] = useState<{ r: EqRequest; action: 'deny' | 'cancel' } | null>(null);
  const [handover, setHandover] = useState<EqRequest | null>(null);
  const [busy, setBusy] = useState(false);
  const t = tick + local;
  const summary = useApi(() => api.get<ReqSummary>('/lifecycle/requests/summary'), [t]);
  const items = useApi(() => api.get<CatalogItem[]>('/lifecycle/request-items'), [t]);
  const list = useApi(() => api.get<EqRequest[]>('/lifecycle/requests', { state, q: q || null }), [t, state, q]);
  const s = summary.data;
  const done = (text: string) => { setErr(null); setLocal((x) => x + 1); onMsg(text); };
  const fail = (e: unknown) => setErr(errText(e));

  async function approve(r: EqRequest) {
    if (!(await confirm({ title: `Approve ${r.ref}?`, confirmLabel: 'Approve', message: `${r.quantity > 1 ? `${r.quantity} × ` : ''}${r.item} for ${r.person}. Stock is reserved at once when there is some; otherwise as soon as it arrives. ${r.person} is told.` }))) return;
    setBusy(true);
    try { done((await api.post<{ message: string }>(`/lifecycle/requests/${r.id}/approve`, {})).message); } catch (e) { fail(e); } finally { setBusy(false); }
  }
  async function allocate() {
    setBusy(true);
    try { done((await api.post<{ message: string }>('/lifecycle/requests/allocate')).message); } catch (e) { fail(e); } finally { setBusy(false); }
  }
  async function removeItem(c: CatalogItem) {
    if (!(await confirm({ title: `Delete "${c.name}"?`, confirmLabel: 'Delete', danger: true, message: 'People can no longer ask for it. Earlier requests keep its name. To hide it for a while, edit it and turn it off instead.' }))) return;
    try { await api.del(`/lifecycle/request-items/${c.id}`); done('Item deleted.'); } catch (e) { fail(e); }
  }

  const rows = list.data ?? [];
  const shortage = (s?.shortage ?? []).filter((x) => x.waiting > 0);
  return (
    <>
      {err && <Callout tone="crit" icon="alert">{err}</Callout>}
      <Kpis items={[
        { label: 'Waiting for Approval', value: (s?.submitted ?? 0).toLocaleString(), sub: 'Asked from the tray or by IT' },
        { label: 'Waiting for Stock', value: (s?.waitingStock ?? 0).toLocaleString(), sub: shortage.length ? `${shortage.reduce((a, x) => a + x.toOrder, 0)} to order` : 'Approved; reserved when stock arrives' },
        { label: 'Ready to Hand Over', value: (s?.reserved ?? 0).toLocaleString(), sub: 'Reserved from stock' },
        { label: 'Handed Over (30 Days)', value: (s?.fulfilled30 ?? 0).toLocaleString(),
          sub: s?.avgDays90 != null ? `${s.avgDays90} days on average · ${s.fromStock90 ?? 0} % from stock (90 days)` : 'Days to fulfil appear after the first hand-over' },
      ]} />
      {shortage.length > 0 && (
        <Panel flush title="Stock Needed" sub="Items requests are waiting for. Add IT assets to stock (Add New Assets) or receive accessories, and they are reserved within 5 minutes.">
          <DataTable rows={shortage} columns={[
            { key: 'n', label: 'Item', render: (x) => <b>{x.name}</b> },
            { key: 'w', label: 'Waiting', render: (x) => x.waiting.toLocaleString() },
            { key: 'a', label: 'In Stock, Free', render: (x) => x.available.toLocaleString() },
            { key: 'o', label: 'Planned / On Order', render: (x) => (x.kind === 'asset' ? x.onOrder.toLocaleString() : '—') },
            { key: 't', label: 'To Order', render: (x) => (x.toOrder > 0 ? <Pill tone="warn">{x.toOrder}</Pill> : <Pill tone="ok">Covered</Pill>) },
          ]} />
        </Panel>
      )}
      <div className="toolbar-row">
        <select className="in" value={state} onChange={(e) => setState(e.target.value)} aria-label="Show">
          <option value="open">Open (waiting, ready)</option>
          <option value="submitted">Waiting for approval</option>
          <option value="waiting_stock">Waiting for stock</option>
          <option value="reserved">Ready to hand over</option>
          <option value="fulfilled">Handed over</option>
          <option value="done">Finished</option>
          <option value="all">All</option>
        </select>
        <input className="in grow" placeholder="Search number, item, person, device…" value={q} onChange={(e) => setQ(e.target.value)} aria-label="Search" />
        {canEdit && <>
          <button className="btn" disabled={busy} onClick={() => void allocate()} title="Reserve stock now for approved requests waiting for it"><Icon name="retry" size={13} /> Reserve Now</button>
          <button className="btn primary" disabled={(items.data ?? []).filter((c) => c.active).length === 0} onClick={() => setNewReq(true)}><Icon name="plus" size={13} /> New Request</button>
        </>}
      </div>
      <ErrorBox error={list.error} />
      <Panel flush title="Requests" sub="People ask from the Zentriq tray (Request Equipment) or IT enters a request for them. They are told at each step.">
        <DataTable rows={rows} empty={list.loading ? 'Loading…' : 'No requests here.'} columns={[
          { key: 'i', label: 'Request', className: 'wrap', render: (r) => <><b>{r.quantity > 1 ? `${r.quantity} × ` : ''}{r.item}</b><div className="faint mono" style={{ fontSize: 11.5 }}>{r.ref}</div></> },
          { key: 'p', label: 'For', className: 'wrap', render: (r) => <>{r.person}<div className="faint" style={{ fontSize: 11.5 }}>
            {r.source === 'tray' ? <>{r.user ?? ''}{r.fromDevice ? <> on {r.assetId ? <Link to={`/assets/${r.assetId}`}>{r.fromDevice}</Link> : r.fromDevice}</> : null}</> : `Entered by ${r.createdBy ?? 'IT'}`}
            {r.department ? ` · ${r.department}` : ''}</div></> },
          { key: 'r', label: 'Reason', className: 'wrap', render: (r) => <>{r.reason ?? <span className="faint">—</span>}{r.neededBy && <div className="faint" style={{ fontSize: 11.5 }}>Needed by {fmt.date(r.neededBy)}</div>}</> },
          { key: 's', label: 'State', className: 'wrap', render: (r) => <><Pill tone={REQ_STATE[r.state][1]}>{REQ_STATE[r.state][0]}</Pill>
            {r.state === 'reserved' && <div className="faint" style={{ fontSize: 11.5 }}>
              {r.reservedAssetId ? <Link to={`/lifecycle/assets/${r.reservedAssetId}`}>{r.reservedAsset}</Link> : null}{r.reservedLocation ? ` at ${r.reservedLocation}` : ''}</div>}
            {r.state === 'fulfilled' && <div className="faint" style={{ fontSize: 11.5 }}>{r.fulfilledAssetId ? <Link to={`/lifecycle/assets/${r.fulfilledAssetId}`}>{r.fulfilledAsset}</Link> : null} {r.fulfilledAt ? fmt.ago(r.fulfilledAt) : ''}</div>}
            {(r.state === 'denied' || r.state === 'cancelled') && r.note && <div className="faint" style={{ fontSize: 11.5 }}>{r.note}</div>}
            {r.notice && <div className="faint" style={{ fontSize: 11 }} title="How the person was told">{r.notice}</div>}</> },
          { key: 'a', label: 'Asked', render: (r) => fmt.ago(r.createdAt) },
          ...(canEdit ? [{ key: 'x', label: '', render: (r: EqRequest) => <div style={{ display: 'flex', gap: 6, justifyContent: 'flex-end' }}>
            {r.state === 'submitted' && <button className="btn sm primary" disabled={busy} onClick={() => void approve(r)}>Approve</button>}
            {(r.state === 'reserved' || (r.state === 'waiting_stock' && r.kind === 'asset')) && <button className="btn sm primary" onClick={() => setHandover(r)}>Hand Over</button>}
            {(r.state === 'submitted' || r.state === 'waiting_stock') && <button className="btn sm" onClick={() => setDecide({ r, action: 'deny' })}>Decline</button>}
            {['submitted', 'waiting_stock', 'reserved'].includes(r.state) && <button className="btn sm ghost" title="Cancel the request" onClick={() => setDecide({ r, action: 'cancel' })}><Icon name="x" size={13} /></button>}
          </div> }] : []),
        ]} />
      </Panel>
      <Panel flush title="Request Catalogue" sub="What people may ask for from the tray. A device is taken from IT assets in stock (In stock · New, Refurbished or Awaiting deployment); an accessory from IT Accessories stock."
        right={canEdit && <button className="btn primary" onClick={() => setEditItem('new')}><Icon name="plus" size={13} /> Add Item</button>}>
        <ErrorBox error={items.error} />
        <DataTable rows={items.data ?? []} onRow={canEdit ? (c) => setEditItem(c) : undefined} rowTitle="Edit the item"
          empty={items.loading ? 'Loading…' : 'Nothing yet. Add items such as "Standard laptop" (a laptop from stock) or "Headset" (an accessory); the Request Equipment menu of the tray appears once there is one.'}
          columns={[
            { key: 'n', label: 'Item', className: 'wrap', render: (c) => <><b>{c.name}</b>{!c.active && <> <Pill>Off</Pill></>}{c.category && <div className="faint" style={{ fontSize: 11.5 }}>{c.category}</div>}</> },
            { key: 'w', label: 'From Stock Of', className: 'wrap', render: (c) => (c.kind === 'asset'
              ? <>{classLabel(meta, c.assetClass)}{c.modelPattern ? <span className="faint"> · models like “{c.modelPattern}”</span> : null}</>
              : <>{c.accessory ?? 'Accessory'}{c.maxQuantity > 1 ? <span className="faint"> · up to {c.maxQuantity}</span> : null}</>) },
            { key: 'a', label: 'Approval', render: (c) => (c.approval ? 'IT approves first' : <Pill tone="info">Automatic</Pill>) },
            { key: 's', label: 'In Stock', render: (c) => (c.available > 0 ? c.available.toLocaleString() : <Pill tone="warn">None</Pill>) },
            { key: 'o', label: 'On Order', render: (c) => (c.onOrder == null ? '—' : c.onOrder.toLocaleString()) },
            { key: 'q', label: 'Open / Handed Over', render: (c) => `${c.open} / ${c.fulfilled}` },
            ...(canEdit ? [{ key: 'x', label: '', render: (c: CatalogItem) => <button className="btn sm ghost" title="Delete" onClick={(e) => { e.stopPropagation(); void removeItem(c); }}><Icon name="trash" size={13} /></button> }] : []),
          ]} />
      </Panel>
      {editItem && <CatalogDialog meta={meta} item={editItem === 'new' ? null : editItem} onClose={() => setEditItem(null)} onSaved={(m) => { setEditItem(null); done(m); }} />}
      {newReq && <NewRequestDialog items={(items.data ?? []).filter((c) => c.active)} onClose={() => setNewReq(false)} onDone={(m) => { setNewReq(false); done(m); }} />}
      {decide && <DecisionDialog r={decide.r} action={decide.action} onClose={() => setDecide(null)} onDone={(m) => { setDecide(null); done(m); }} />}
      {handover && <HandoverDialog r={handover} canIssue={can('accessories.manage')} onClose={() => setHandover(null)} onDone={(m) => { setHandover(null); done(m); }} />}
    </>
  );
}

function CatalogDialog({ meta, item, onClose, onSaved }: { meta: LcMeta; item: CatalogItem | null; onClose: () => void; onSaved: (m: string) => void }) {
  const [f, setF] = useState({
    name: item?.name ?? '', description: item?.description ?? '', category: item?.category ?? '', kind: item?.kind ?? 'asset' as 'asset' | 'accessory',
    assetClass: item?.assetClass ?? 'laptop', modelPattern: item?.modelPattern ?? '', accessoryId: item?.accessoryId ?? '', approval: item?.approval ?? true,
    maxQuantity: item?.maxQuantity ?? 1, active: item?.active ?? true, sort: item?.sort ?? 0,
  });
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const accessories = useApi(() => api.get<AccItem[]>('/accessories/items').catch((): AccItem[] => []), []);
  const set = <K extends keyof typeof f>(k: K, v: (typeof f)[K]) => setF((p) => ({ ...p, [k]: v }));
  async function save() {
    setBusy(true); setErr(null);
    const body = { ...f, description: f.description || null, category: f.category || null, modelPattern: f.kind === 'asset' ? f.modelPattern || null : null,
      assetClass: f.kind === 'asset' ? f.assetClass : null, accessoryId: f.kind === 'accessory' ? f.accessoryId || null : null, maxQuantity: f.kind === 'asset' ? 1 : f.maxQuantity };
    try {
      if (item) await api.put(`/lifecycle/request-items/${item.id}`, body); else await api.post('/lifecycle/request-items', body);
      onSaved(item ? 'Item saved.' : 'Item added. People see it under Request Equipment in the tray within 10 minutes.');
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal wide title={item ? 'Edit Request Item' : 'Add Request Item'} onClose={onClose}
      footer={<><button className="btn" onClick={onClose}>Cancel</button><button className="btn primary" disabled={busy || !f.name.trim() || (f.kind === 'accessory' && !f.accessoryId)} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button></>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        <Section title="What People See">
          <Fields>
            <Field label="Name" required><input className="in" value={f.name} maxLength={120} autoFocus onChange={(e) => set('name', e.target.value)} placeholder="e.g. Standard laptop" /></Field>
            <Field label="Category" optional><input className="in" value={f.category} maxLength={60} onChange={(e) => set('category', e.target.value)} placeholder="e.g. Computers, Accessories" /></Field>
            <Field label="Description" optional span><textarea className="in" rows={2} maxLength={1000} value={f.description} onChange={(e) => set('description', e.target.value)} placeholder="e.g. 14-inch business laptop with docking station support. For new joiners and replacements." /></Field>
          </Fields>
        </Section>
        <Section title="Taken From">
          <Fields>
            <Field label="Kind">
              <select className="in" value={f.kind} onChange={(e) => set('kind', e.target.value as 'asset' | 'accessory')}>
                <option value="asset">An IT asset in stock (Asset Lifecycle)</option>
                <option value="accessory">An IT accessory (IT Accessories stock)</option>
              </select>
            </Field>
            {f.kind === 'asset' ? <>
              <Field label="Device class">
                <select className="in" value={f.assetClass} onChange={(e) => set('assetClass', e.target.value)}>
                  {meta.policies.map((p) => <option key={p.class} value={p.class}>{p.label}</option>)}
                </select>
              </Field>
              <Field label="Only models like" optional hint="Manufacturer and model, e.g. Latitude 54* or ThinkPad T14. Leave empty for any model of the class.">
                <input className="in" value={f.modelPattern} maxLength={120} onChange={(e) => set('modelPattern', e.target.value)} placeholder="e.g. Latitude 54*" />
              </Field>
            </> : <>
              <Field label="Accessory" required hint={accessories.data && accessories.data.length === 0 ? 'Add accessories under IT Accessories first.' : undefined}>
                <select className="in" value={f.accessoryId} onChange={(e) => set('accessoryId', e.target.value)}>
                  <option value="">Choose…</option>
                  {(accessories.data ?? []).map((a) => <option key={a.id} value={a.id}>{a.name} ({a.category}, {a.quantity} in stock)</option>)}
                </select>
              </Field>
              <Field label="At most per request"><input className="in" type="number" min={1} max={50} value={f.maxQuantity} onChange={(e) => set('maxQuantity', Number(e.target.value))} /></Field>
            </>}
          </Fields>
        </Section>
        <Section title="How">
          <Fields>
            <Field label="Approval"><Check checked={f.approval} onChange={(v) => set('approval', v)} hint="Off: a request is approved at once and stock reserved; IT only hands it over.">IT approves each request first</Check></Field>
            <Field label="Offered"><Check checked={f.active} onChange={(v) => set('active', v)}>People can ask for it</Check></Field>
            <Field label="Order in the list" optional><input className="in" type="number" value={f.sort} onChange={(e) => set('sort', Number(e.target.value))} /></Field>
          </Fields>
        </Section>
      </div>
    </Modal>
  );
}

function NewRequestDialog({ items, onClose, onDone }: { items: CatalogItem[]; onClose: () => void; onDone: (m: string) => void }) {
  const locations = useLocations();
  const [f, setF] = useState({ catalogId: items[0]?.id ?? '', quantity: 1, person: '', email: '', locationId: '', reason: '', neededBy: '' });
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const people = useApi(() => api.get<{ name: string; email: string | null; department: string | null }[]>('/lifecycle/people/suggest', { q: f.person || null }), [f.person]);
  const item = items.find((c) => c.id === f.catalogId);
  const set = <K extends keyof typeof f>(k: K, v: (typeof f)[K]) => setF((p) => ({ ...p, [k]: v }));
  async function go() {
    setBusy(true); setErr(null);
    try {
      onDone((await api.post<{ message: string }>('/lifecycle/requests', {
        catalogId: f.catalogId, quantity: f.quantity, person: f.person, email: f.email || null, locationId: f.locationId || null, reason: f.reason || null, neededBy: f.neededBy || null,
      })).message);
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal title="New Request" onClose={onClose}
      footer={<><button className="btn" onClick={onClose}>Cancel</button><button className="btn primary" disabled={busy || !f.catalogId || !f.person.trim()} onClick={() => void go()}>{busy ? 'Saving…' : 'Create and Reserve'}</button></>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        <Fields>
          <Field label="Item" required span>
            <select className="in" value={f.catalogId} onChange={(e) => set('catalogId', e.target.value)}>
              {items.map((c) => <option key={c.id} value={c.id}>{c.name}{c.available > 0 ? ` (${c.available} in stock)` : ' (none in stock)'}</option>)}
            </select>
          </Field>
          {item && item.maxQuantity > 1 && <Field label="Quantity"><input className="in" type="number" min={1} max={item.maxQuantity} value={f.quantity} onChange={(e) => set('quantity', Number(e.target.value))} /></Field>}
          <Field label="For" required>
            <Combo value={f.person} onChange={(v) => set('person', v)} onPick={(o) => setF((p) => ({ ...p, person: o.value, email: o.sub && o.sub.includes('@') ? o.sub : p.email }))}
              options={(people.data ?? []).map((p) => ({ value: p.name, sub: p.email ?? p.department }))} placeholder="Name (from People, or a new name)" maxLength={200} ariaLabel="For" />
          </Field>
          <Field label="E-mail" optional hint="The person is told by e-mail when it is ready."><input className="in" type="email" value={f.email} maxLength={254} onChange={(e) => set('email', e.target.value)} /></Field>
          <Field label="Location" optional hint="Stock at this location is used first.">
            <select className="in" value={f.locationId} onChange={(e) => set('locationId', e.target.value)}>
              <option value="">The person's location</option>
              {(locations.data?.items ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
            </select>
          </Field>
          <Field label="Needed by" optional><input className="in" type="date" value={f.neededBy} onChange={(e) => set('neededBy', e.target.value)} /></Field>
          <Field label="Reason" optional span><input className="in" value={f.reason} maxLength={1000} onChange={(e) => set('reason', e.target.value)} placeholder="e.g. New joiner on 12 January" /></Field>
        </Fields>
        <small className="faint">A request entered here is approved at once: stock is reserved now if there is some, otherwise as soon as it arrives.</small>
      </div>
    </Modal>
  );
}

function DecisionDialog({ r, action, onClose, onDone }: { r: EqRequest; action: 'deny' | 'cancel'; onClose: () => void; onDone: (m: string) => void }) {
  const [note, setNote] = useState('');
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function go() {
    setBusy(true); setErr(null);
    try { onDone((await api.post<{ message: string }>(`/lifecycle/requests/${r.id}/${action}`, { note: note || null })).message); }
    catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal title={`${action === 'deny' ? 'Decline' : 'Cancel'} ${r.ref}`} onClose={onClose}
      footer={<><button className="btn" onClick={onClose}>Back</button><button className="btn danger-solid" disabled={busy || (action === 'deny' && !note.trim())} onClick={() => void go()}>{action === 'deny' ? 'Decline' : 'Cancel Request'}</button></>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        <p>{r.quantity > 1 ? `${r.quantity} × ` : ''}{r.item} for {r.person}.{r.state === 'reserved' ? ' What is reserved for it goes back to stock.' : ''}</p>
        <Field label={action === 'deny' ? 'Why (the person sees this)' : 'Note (the person sees this)'} required={action === 'deny'} optional={action === 'cancel'}>
          <textarea className="in" rows={3} maxLength={1000} autoFocus value={note} onChange={(e) => setNote(e.target.value)} placeholder={action === 'deny' ? 'e.g. Your current laptop is less than two years old.' : ''} />
        </Field>
      </div>
    </Modal>
  );
}

function HandoverDialog({ r, canIssue, onClose, onDone }: { r: EqRequest; canIssue: boolean; onClose: () => void; onDone: (m: string) => void }) {
  const [f, setF] = useState({ person: r.person, email: r.email ?? '', assetId: r.reservedAssetId ?? '', serials: '', note: '' });
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const candidates = useApi((): Promise<Candidate[]> => (r.kind === 'asset' ? api.get<Candidate[]>(`/lifecycle/requests/${r.id}/candidates`) : Promise.resolve([])), [r.id]);
  const set = <K extends keyof typeof f>(k: K, v: (typeof f)[K]) => setF((p) => ({ ...p, [k]: v }));
  async function go() {
    setBusy(true); setErr(null);
    try {
      onDone((await api.post<{ message: string }>(`/lifecycle/requests/${r.id}/fulfil`, {
        person: f.person, email: f.email || null, assetId: r.kind === 'asset' ? f.assetId || null : null,
        serials: f.serials.split(/[\n,;]/).map((x) => x.trim()).filter(Boolean), note: f.note || null,
      })).message);
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  const blocked = r.kind === 'accessory' && !canIssue;
  return (
    <Modal title={`Hand Over ${r.ref}`} onClose={onClose}
      footer={<><button className="btn" onClick={onClose}>Cancel</button><button className="btn primary" disabled={busy || blocked || !f.person.trim() || (r.kind === 'asset' && !f.assetId)} onClick={() => void go()}>{busy ? 'Saving…' : 'Hand Over'}</button></>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        {blocked && <Callout tone="warn" icon="alert">Handing over an accessory issues it from stock, which needs the permission to manage IT accessories.</Callout>}
        <p>{r.quantity > 1 ? `${r.quantity} × ` : ''}<b>{r.item}</b>{r.kind === 'asset' ? ' is assigned to the person (Asset Lifecycle: In use · Assigned).' : ` is issued from stock${r.reservedLocation ? ` at ${r.reservedLocation}` : ''}.`}</p>
        <Fields>
          <Field label="To" required><input className="in" value={f.person} maxLength={200} onChange={(e) => set('person', e.target.value)} /></Field>
          <Field label="E-mail" optional><input className="in" type="email" value={f.email} maxLength={254} onChange={(e) => set('email', e.target.value)} /></Field>
          {r.kind === 'asset' && <Field label="IT asset" required span hint={r.reservedAssetId ? 'The reserved one is first; choosing another releases the reservation.' : 'Nothing is reserved yet: choose one in stock.'}>
            <select className="in" value={f.assetId} onChange={(e) => set('assetId', e.target.value)}>
              <option value="">Choose…</option>
              {(candidates.data ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}{c.model ? ` · ${c.model}` : ''}{c.serial && c.serial !== c.name ? ` · ${c.serial}` : ''}{c.location ? ` · ${c.location}` : ''}{c.reservedHere ? ' (reserved)' : ''}</option>)}
            </select>
          </Field>}
          {r.kind === 'accessory' && r.serialTracked && <Field label="Serial numbers" optional span hint="Leave empty to take the first ones in stock at that location.">
            <textarea className="in mono" rows={2} value={f.serials} onChange={(e) => set('serials', e.target.value)} />
          </Field>}
          <Field label="Note" optional span><input className="in" value={f.note} maxLength={1000} onChange={(e) => set('note', e.target.value)} /></Field>
        </Fields>
      </div>
    </Modal>
  );
}
