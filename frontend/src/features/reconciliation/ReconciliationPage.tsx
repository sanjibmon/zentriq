import { useState } from 'react';
import { api } from '../../api/client';
import { useAuth } from '../../app/auth';
import { Link, useRouter } from '../../app/router';
import { useApi } from '../../app/useApi';
import { Modal } from '../../components/Modal';
import { Callout, DataTable, ErrorBox, fmt, Kpis, Loading, PageHead, Panel, Pill } from '../../components/ui';
import { SCORE_LABEL, ScoreChip } from './Scores';
import { REVIEW_KIND, type ReconRow, type ReconSummary, type Review, type ReviewAsset } from './types';

type List = 'reviews' | 'new' | 'updated' | 'unknown' | 'ip_changes' | 'hardware_changes' | 'stale';
const LISTS: [List, string][] = [
  ['reviews', 'Duplicate candidates & reviews'], ['new', 'New assets'], ['updated', 'Updated assets'], ['unknown', 'Unknown devices'],
  ['ip_changes', 'Changed IP addresses'], ['hardware_changes', 'Changed hardware'], ['stale', 'Stale inventory'],
];

/** Asset reconciliation (build 181): what changed, what is unclear, and the review of ambiguous matches. */
export function ReconciliationPage() {
  const { query, navigate } = useRouter();
  const [days, setDays] = useState(7);
  const [staleDays, setStaleDays] = useState(14);
  const list = (LISTS.find(([k]) => k === query.get('list'))?.[0] ?? 'reviews') as List;
  const summary = useApi(() => api.get<ReconSummary>(`/reconciliation/summary?days=${days}&staleDays=${staleDays}`), [days, staleDays]);
  const s = summary.data;
  const go = (l: List) => navigate(`/reconciliation?list=${l}`);
  return (
    <>
      <PageHead title="Asset Reconciliation" icon="link"
        desc="One record per device: new and changed assets, duplicate candidates, devices that could not be identified, and the matches that need an administrator's decision. Nothing is merged automatically when the evidence is unclear." />
      {summary.error && <ErrorBox error={summary.error} />}
      <Kpis items={[
        { label: 'New assets', value: s?.counts.new ?? '—', sub: `first seen in ${days} days`, to: '/reconciliation?list=new' },
        { label: 'Updated assets', value: s?.counts.updated ?? '—', sub: `changed in ${days} days`, to: '/reconciliation?list=updated' },
        { label: 'Duplicate candidates', value: s?.counts.duplicates ?? '—', sub: 'open reviews', to: '/reconciliation?list=reviews' },
        { label: 'Unknown devices', value: s?.counts.unknown ?? '—', sub: 'type or identity not known', to: '/reconciliation?list=unknown' },
        { label: 'Changed IP addresses', value: s?.counts.ip_changes ?? '—', sub: `in ${days} days`, to: '/reconciliation?list=ip_changes' },
        { label: 'Changed hardware', value: s?.counts.hardware_changes ?? '—', sub: `in ${days} days`, to: '/reconciliation?list=hardware_changes' },
        { label: 'Stale inventory', value: s?.counts.stale ?? '—', sub: `not seen or inventoried for ${staleDays} days`, to: '/reconciliation?list=stale' },
      ]} />
      {s && (
        <div className="faint" style={{ fontSize: 12.5, margin: '-4px 0 10px' }}>
          {s.counts.total} active assets ·{' '}
          {(Object.keys(SCORE_LABEL) as (keyof typeof s.scores)[]).map((k, i) => (
            <span key={k}>{i > 0 && ' · '}{SCORE_LABEL[k]}: {s.scores[k].high} high, {s.scores[k].medium} medium, {s.scores[k].low} low{s.scores[k].notApplicable ? `, ${s.scores[k].notApplicable} n/a` : ''}</span>
          ))}
        </div>
      )}
      <div className="toolbar-row" style={{ display: 'flex', gap: 8, alignItems: 'center', marginBottom: 8, flexWrap: 'wrap' }}>
        <div className="tabs" role="tablist" style={{ marginBottom: 0 }}>
          {LISTS.map(([k, label]) => <button key={k} className={list === k ? 'on' : ''} onClick={() => go(k)}>{label}{s && <span className="cnt">{k === 'reviews' ? s.counts.duplicates : s.counts[k]}</span>}</button>)}
        </div>
        <span style={{ flex: 1 }} />
        <label className="faint" style={{ fontSize: 12 }}>Period <select className="in" value={days} onChange={(e) => setDays(Number(e.target.value))}>{[1, 7, 14, 30, 90].map((d) => <option key={d} value={d}>{d} day{d > 1 ? 's' : ''}</option>)}</select></label>
        <label className="faint" style={{ fontSize: 12 }}>Stale after <select className="in" value={staleDays} onChange={(e) => setStaleDays(Number(e.target.value))}>{[3, 7, 14, 30, 60, 90].map((d) => <option key={d} value={d}>{d} days</option>)}</select></label>
      </div>
      {list === 'reviews' ? <Reviews onChanged={() => summary.reload()} /> : <AssetList list={list} days={days} staleDays={staleDays} />}
    </>
  );
}

function AssetList({ list, days, staleDays }: { list: Exclude<List, 'reviews'>; days: number; staleDays: number }) {
  const rows = useApi(() => api.get<ReconRow[]>(`/reconciliation/lists/${list}?days=${days}&staleDays=${staleDays}&limit=500`), [list, days, staleDays]);
  const { navigate } = useRouter();
  if (rows.error) return <ErrorBox error={rows.error} />;
  if (!rows.data) return <Loading />;
  const showChanges = list === 'ip_changes' || list === 'hardware_changes' || list === 'updated';
  return (
    <Panel flush title={`${rows.data.length} asset(s)`} sub={rows.data.length >= 500 ? 'first 500 shown' : undefined}>
      <DataTable rows={rows.data.map((r) => ({ ...r, id: r.asset.id }))} onRow={(r) => navigate(`/assets/${r.asset.id}?tab=identity`)} rowTitle="Open the device's identity and history"
        empty="Nothing in this list." columns={[
          { key: 'n', label: 'Device', className: 'wrap', render: (r) => <><b>{r.asset.name ?? '—'}</b><div className="faint" style={{ fontSize: 11 }}>{fmt.label(r.asset.deviceType ?? 'unknown')} · {[r.asset.manufacturer, r.asset.model].filter(Boolean).join(' ') || 'make / model not known'}</div></> },
          { key: 'ip', label: 'IP address', render: (r) => r.asset.ip ?? '—' },
          { key: 'src', label: 'Found by', render: (r) => fmt.label(r.asset.source) },
          ...(showChanges ? [{ key: 'c', label: 'What changed', className: 'wrap', render: (r: ReconRow & { id: string }) => (
            <span style={{ fontSize: 12 }}>{r.asset.changes.slice(0, 3).map((c, i) => <div key={i}>{c.component}: {c.item}{c.old || c.new ? ` (${c.old ?? '—'} → ${c.new ?? '—'})` : ''} <span className="faint">{fmt.ago(c.at)}</span></div>)}</span>) }] : []),
          { key: 'id', label: 'Identification', render: (r) => <ScoreChip score={r.scores?.identification} label={SCORE_LABEL.identification} /> },
          { key: 'cp', label: 'Completeness', render: (r) => <ScoreChip score={r.scores?.completeness} label={SCORE_LABEL.completeness} /> },
          { key: 'fr', label: 'Freshness', render: (r) => <ScoreChip score={r.scores?.freshness} label={SCORE_LABEL.freshness} /> },
          { key: 'ah', label: 'Agent health', render: (r) => <ScoreChip score={r.scores?.agentHealth} label={SCORE_LABEL.agentHealth} /> },
          { key: 'f', label: 'First seen', render: (r) => fmt.day(r.asset.firstSeen) },
          { key: 'l', label: 'Last seen', render: (r) => fmt.ago(r.asset.lastSeen) },
        ]} />
    </Panel>
  );
}

function Reviews({ onChanged }: { onChanged: () => void }) {
  const [status, setStatus] = useState('open');
  const data = useApi(() => api.get<Review[]>(`/reconciliation/reviews?status=${status}&limit=500`), [status]);
  const [open, setOpen] = useState<Review | null>(null);
  if (data.error) return <ErrorBox error={data.error} />;
  if (!data.data) return <Loading />;
  return (
    <>
      <Panel flush title={`${data.data.length} review(s)`}
        right={<select className="in" value={status} onChange={(e) => setStatus(e.target.value)} aria-label="Status">
          <option value="open">Open</option><option value="all">All</option><option value="merged">Merged</option><option value="distinct">Different devices</option>
          <option value="replacement">Replacements</option><option value="dismissed">Dismissed</option><option value="resolved">Settled by a merge</option>
        </select>}>
        <DataTable rows={data.data} onRow={setOpen} rowTitle="Compare the two records and decide" empty={status === 'open' ? 'Nothing to review: every observation matched one device.' : 'No reviews.'} columns={[
          { key: 'k', label: 'Review', render: (r) => <Pill tone={r.kind === 'duplicate' || r.kind === 'duplicate_candidate' ? 'warn' : r.kind === 'possible_clone' || r.kind === 'agent_identity_reused' ? 'crit' : 'info'}>{REVIEW_KIND[r.kind] ?? r.kind}</Pill> },
          { key: 'a', label: 'Record', className: 'wrap', render: (r) => <AssetCell a={r.asset} /> },
          { key: 'o', label: 'Other record', className: 'wrap', render: (r) => (r.other ? <AssetCell a={r.other} /> : <span className="faint">—</span>) },
          { key: 'r', label: 'Why', className: 'wrap', render: (r) => <span style={{ fontSize: 12 }}>{r.reason}</span> },
          { key: 'n', label: 'Seen', render: (r) => <>{r.occurrences}×<div className="faint" style={{ fontSize: 11 }}>{fmt.ago(r.lastSeenAt)}</div></> },
          { key: 's', label: 'Status', render: (r) => r.status === 'open' ? <Pill tone="warn">Open</Pill> : <>{fmt.label(r.status)}<div className="faint" style={{ fontSize: 11 }}>{r.decidedBy ?? ''} {fmt.day(r.decidedAt)}</div></> },
        ]} />
      </Panel>
      {open && <ReviewDialog review={open} onClose={() => setOpen(null)} onDone={() => { setOpen(null); data.reload(); onChanged(); }} />}
    </>
  );
}

function AssetCell({ a }: { a: ReviewAsset | null }) {
  if (!a) return <span className="faint">—</span>;
  return <><Link to={`/assets/${a.id}?tab=identity`}><b>{a.name ?? a.id.slice(0, 8)}</b></Link>{a.status !== 'active' && <span className="faint"> ({a.status})</span>}<div className="faint" style={{ fontSize: 11 }}>{[a.ip, a.serial && `SN ${a.serial}`, fmt.label(a.source)].filter(Boolean).join(' · ')}</div></>;
}

/** Side-by-side comparison of the two records with the administrator's decision. */
export function ReviewDialog({ review: r, onClose, onDone }: { review: Review; onClose: () => void; onDone: () => void }) {
  const { can } = useAuth();
  const [keep, setKeep] = useState<string | undefined>(r.other && r.asset && r.other.lastSeen > r.asset.lastSeen ? r.other.id : r.asset?.id);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<Error | null>(null);
  const decide = async (decision: 'merge' | 'distinct' | 'replacement' | 'dismiss') => {
    setBusy(true); setErr(null);
    try { await api.post(`/reconciliation/reviews/${r.id}/decide`, { decision, keepId: decision === 'merge' ? keep : undefined, note: note || undefined }); onDone(); }
    catch (e) { setErr(e as Error); } finally { setBusy(false); }
  };
  const a = r.asset, o = r.other;
  const rows: [string, (x: ReviewAsset) => string][] = [
    ['Name', (x) => [x.hostname, x.fqdn && x.fqdn !== x.hostname ? x.fqdn : null].filter(Boolean).join(' · ') || '—'],
    ['Hardware UUID', (x) => x.smbiosUuid ?? '—'],
    ['Serial number', (x) => x.serial ?? '—'],
    ['Manufacturer / model', (x) => [x.manufacturer, x.model].filter(Boolean).join(' ') || '—'],
    ['Network adapters', (x) => x.macs.join(', ') || '—'],
    ['IP addresses (30 days)', (x) => x.ips.join(', ') || '—'],
    ['Endpoint agent', (x) => x.agents.map((g) => `${g.version ?? '?'} (${g.status}, ${fmt.ago(g.lastCheckin)})`).join('; ') || 'none'],
    ['Operating system', (x) => x.os ?? '—'],
    ['Found by / inventory', (x) => `${fmt.label(x.source)} · ${fmt.label(x.inventoryStatus)}`],
    ['Software', (x) => String(x.software)],
    ['First / last seen', (x) => `${fmt.day(x.firstSeen)} / ${fmt.ago(x.lastSeen)}`],
    ['Identified as', (x) => x.identity ? `${x.identity.outcome}, ${x.identity.confidence} %: ${x.identity.reasons.join('; ')}` : '—'],
  ];
  const differs = (f: (x: ReviewAsset) => string) => a && o && f(a) !== f(o) && f(a) !== '—' && f(o) !== '—';
  const manage = can('assets.manage') && r.status === 'open';
  return (
    <Modal title={REVIEW_KIND[r.kind] ?? r.kind} wide onClose={onClose} footer={
      manage ? <>
        {o && <button className="btn primary" disabled={busy || !keep} onClick={() => decide('merge')}>Same device: merge</button>}
        {o && <button className="btn" disabled={busy} onClick={() => decide('distinct')}>Different devices</button>}
        {o && <button className="btn" disabled={busy} onClick={() => decide('replacement')} title="The older record is retired and linked to the newer one">Replacement</button>}
        <button className="btn" disabled={busy} onClick={() => decide('dismiss')}>Dismiss</button>
        <button className="btn ghost" onClick={onClose}>Close</button>
      </> : <button className="btn" onClick={onClose}>Close</button>}>
      <Callout tone="info">{r.reason}</Callout>
      {r.evidence && <p className="faint" style={{ fontSize: 12 }}>Observation ({r.source ?? 'unknown source'}, {r.occurrences}×, last {fmt.ago(r.lastSeenAt)}): {[r.evidence.hostname, r.evidence.ip, r.evidence.macs?.join(', '), r.evidence.serial && `SN ${r.evidence.serial}`, r.evidence.smbiosUuid].filter(Boolean).join(' · ')}</p>}
      <table className="tbl" style={{ width: '100%', fontSize: 13 }}>
        <thead><tr><th /><th>{manage && o && <input type="radio" name="keep" checked={keep === a?.id} onChange={() => setKeep(a?.id)} aria-label="Keep this record" />} Record</th>{o && <th>{manage && <input type="radio" name="keep" checked={keep === o.id} onChange={() => setKeep(o.id)} aria-label="Keep this record" />} Other record</th>}</tr></thead>
        <tbody>
          {a && rows.map(([label, f]) => (
            <tr key={label} style={differs(f) ? { background: 'var(--warn-bg, rgba(255,170,0,.08))' } : undefined}>
              <th style={{ textAlign: 'left', fontWeight: 500, whiteSpace: 'nowrap' }} className="faint">{label}</th>
              <td className="wrap">{f(a)}</td>
              {o && <td className="wrap">{f(o)}</td>}
            </tr>
          ))}
        </tbody>
      </table>
      {manage && o && <p className="faint" style={{ fontSize: 12 }}>Merge keeps the selected record and moves the other's identities, history, agent and lifecycle data to it. Rows that disagree are highlighted.</p>}
      {manage && <label style={{ display: 'block', marginTop: 8 }}>Note (optional, in the audit log)<input className="in" style={{ width: '100%' }} value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} /></label>}
      {err && <ErrorBox error={err} />}
    </Modal>
  );
}
