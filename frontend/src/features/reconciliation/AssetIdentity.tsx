import { useState, type ReactNode } from 'react';
import { api } from '../../api/client';
import { Link } from '../../app/router';
import { useApi } from '../../app/useApi';
import { Callout, DataTable, ErrorBox, fmt, Loading, Panel, Pill } from '../../components/ui';
import { ReviewDialog } from './ReconciliationPage';
import { ScoreCards } from './Scores';
import { REVIEW_KIND, type AssetIdentityInfo, type Relationships, type Review, type TimelineEntry } from './types';

const KIND_LABEL: Record<string, string> = {
  agent_id: 'Endpoint agent', smbios_uuid: 'Hardware UUID', serial: 'Serial number', mac: 'Network adapter (MAC)', hostname_fqdn: 'Full name',
  ad_object_guid: 'Active Directory object', cloud_instance_id: 'Cloud instance',
};
const TIMELINE_KINDS: [string, string][] = [
  ['', 'Everything'], ['discovery', 'Discovery'], ['hardware', 'Hardware'], ['os', 'Operating system'], ['software', 'Software'], ['network', 'IP and MAC'],
  ['ai', 'AI applications'], ['agent', 'Agent'], ['identity', 'Identity'], ['status', 'Status'],
];

/** Device page › Identity & history (build 181): scores, identities, addresses, reviews, relationships and the timeline. */
export function AssetIdentity({ assetId }: { assetId: string }) {
  const info = useApi(() => api.get<AssetIdentityInfo>(`/assets/${assetId}/identity`), [assetId]);
  const rel = useApi(() => api.get<Relationships>(`/assets/${assetId}/relationships`), [assetId]);
  const [kind, setKind] = useState('');
  const timeline = useApi(() => api.get<TimelineEntry[]>(`/assets/${assetId}/timeline?limit=500${kind ? `&kind=${kind}` : ''}`), [assetId, kind]);
  const [review, setReview] = useState<Review | null>(null);
  if (info.error) return <ErrorBox error={info.error} />;
  if (!info.data) return <Loading />;
  const x = info.data.identity;
  const d = x.decision;
  const openReview = async (id: number) => setReview(await api.get<Review>(`/reconciliation/reviews/${id}`));
  return (
    <>
      <ScoreCards scores={info.data.scores} />
      {x.status === 'duplicate' && x.mergedInto && <Callout tone="warn">This record was merged into <Link to={`/assets/${x.mergedInto}?tab=identity`}>another device</Link>.</Callout>}
      {x.replacedBy && <Callout tone="info">This device was replaced by <Link to={`/assets/${x.replacedBy}?tab=identity`}>another device</Link> and retired.</Callout>}
      <Panel title="How this device is identified" sub={`first discovered ${fmt.date(x.firstDiscovered)} · last discovered ${fmt.ago(x.lastDiscovered)} · last inventory ${fmt.ago(x.lastInventory)}`}>
        {d ? (
          <p style={{ margin: 0 }}>
            Last observation ({fmt.label(d.source)}, {fmt.ago(d.at)}): <Pill tone={d.outcome === 'matched' ? 'ok' : d.outcome === 'ambiguous' ? 'warn' : 'info'}>{d.outcome === 'matched' ? `matched, ${d.confidence} %` : d.outcome === 'new' ? 'new device' : 'ambiguous: needs review'}</Pill>{' '}
            {d.reasons.join('; ')}
          </p>
        ) : <p className="faint" style={{ margin: 0 }}>No observation since the identity resolver was introduced (build 181).</p>}
      </Panel>
      {x.reviews.length > 0 && (
        <Panel flush title="Identity reviews">
          <DataTable rows={x.reviews} onRow={(r) => openReview(r.id)} rowTitle="Compare and decide" columns={[
            { key: 'k', label: 'Review', render: (r) => REVIEW_KIND[r.kind] ?? r.kind },
            { key: 'r', label: 'Why', className: 'wrap', render: (r) => <span style={{ fontSize: 12 }}>{r.reason}</span> },
            { key: 'o', label: 'Other record', render: (r) => (r.otherAssetId ? <Link to={`/assets/${r.otherAssetId}?tab=identity`}>open</Link> : '—') },
            { key: 's', label: 'Status', render: (r) => (r.status === 'open' ? <Pill tone="warn">Open</Pill> : <>{fmt.label(r.status)} <span className="faint">{r.decidedBy ?? ''} {fmt.day(r.decidedAt)}</span></>) },
            { key: 'c', label: 'Raised', render: (r) => fmt.day(r.createdAt) },
          ]} />
        </Panel>
      )}
      <Panel flush title="Identities" sub="never an IP address: addresses are history, below">
        <DataTable rows={x.identifiers.map((i, n) => ({ ...i, id: n }))} empty="No fixed identities yet (no inventory from an agent or a credentialed scan)." columns={[
          { key: 'k', label: 'Identity', render: (i) => KIND_LABEL[i.kind] ?? i.kind },
          { key: 'v', label: 'Value', className: 'wrap mono', render: (i) => i.value },
          { key: 's', label: 'Reported by', render: (i) => fmt.label(i.source ?? '—') },
          { key: 'f', label: 'First seen', render: (i) => fmt.date(i.firstSeen) },
          { key: 'l', label: 'Last seen', render: (i) => fmt.ago(i.lastSeen) },
        ]} />
      </Panel>
      <Panel flush title="IP and MAC address history">
        <DataTable rows={x.addresses.map((a, n) => ({ ...a, id: n }))} empty="No addresses recorded." columns={[
          { key: 'ip', label: 'IP address', render: (a) => <>{a.ip}{a.current && <> <Pill tone="ok">current</Pill></>}</> },
          { key: 'm', label: 'MAC address', className: 'mono', render: (a) => a.mac ?? '—' },
          { key: 'i', label: 'Interface', className: 'wrap', render: (a) => a.interface ?? '—' },
          { key: 's', label: 'Seen by', render: (a) => fmt.label(a.source) },
          { key: 'n', label: 'Times', render: (a) => a.sightings },
          { key: 'f', label: 'First seen', render: (a) => fmt.date(a.firstSeen) },
          { key: 'l', label: 'Last seen', render: (a) => fmt.ago(a.lastSeen) },
        ]} />
      </Panel>
      {rel.data && <RelationshipsPanel r={rel.data} merged={x.mergedRecords} />}
      <Panel flush title="History" right={<select className="in" value={kind} onChange={(e) => setKind(e.target.value)} aria-label="Show">{TIMELINE_KINDS.map(([k, l]) => <option key={k} value={k}>{l}</option>)}</select>}>
        {timeline.error && <ErrorBox error={timeline.error} />}
        {!timeline.data ? <Loading /> : (
          <DataTable rows={timeline.data.map((t, n) => ({ ...t, id: n }))} empty="No history recorded." columns={[
            { key: 'a', label: 'When', render: (t) => fmt.date(t.at) },
            { key: 'k', label: 'Area', render: (t) => TIMELINE_KINDS.find(([k]) => k === t.kind)?.[1] ?? fmt.label(t.kind) },
            { key: 'c', label: 'Change', render: (t) => <Pill tone={t.change === 'removed' || t.change === 'uninstalled' ? 'warn' : t.change === 'added' || t.change === 'installed' || t.change === 'detected' ? 'ok' : 'info'}>{fmt.label(t.change)}</Pill> },
            { key: 'w', label: 'What', className: 'wrap', render: (t) => <><b>{t.component}</b>: {t.item}</> },
            { key: 'v', label: 'From → to', className: 'wrap', render: (t) => (t.old || t.new ? <span style={{ fontSize: 12 }}>{t.old ?? '—'} → {t.new ?? '—'}</span> : '') },
            { key: 's', label: 'Source', render: (t) => fmt.label(t.source ?? '—') },
          ]} />
        )}
      </Panel>
      {review && <ReviewDialog review={review} onClose={() => setReview(null)} onDone={() => { setReview(null); info.reload(); }} />}
    </>
  );
}

function RelationshipsPanel({ r, merged }: { r: Relationships; merged: AssetIdentityInfo['identity']['mergedRecords'] }) {
  const items: { rel: string; target: ReactNode; detail: string }[] = [];
  const dev = (id: string | null | undefined, name: string | null | undefined) => (id ? <Link to={`/assets/${id}?tab=identity`}>{name ?? 'device'}</Link> : <span>{name ?? '—'}</span>);
  for (const h of r.hostedOn) items.push({ rel: 'Runs on host', target: dev(h.assetId, h.name), detail: `${h.hypervisor} VM ${h.vmName}${h.state ? ` (${h.state})` : ''}` });
  for (const v of r.virtualMachines) items.push({ rel: 'Hosts virtual machine', target: dev(v.assetId, v.guestName ?? v.name), detail: `${v.hypervisor}${v.state ? `, ${v.state}` : ''}${v.biosUuid ? `, UUID ${v.biosUuid}` : ''}` });
  for (const n of r.network) items.push({ rel: 'Network link', target: dev(n.assetId, n.name), detail: `${n.port ?? '?'} ↔ ${n.peerPort ?? '?'} · ${fmt.label(n.kind)} · ${n.confidence}${n.vlans.length ? ` · VLAN ${n.vlans.slice(0, 6).join(', ')}` : ''}` });
  for (const i of r.interfaces) items.push({ rel: 'Interface', target: <span className="mono">{i.interface || i.mac || 'adapter'}</span>, detail: `${i.mac ?? 'MAC not known'} → ${i.ips.join(', ')}` });
  if (r.software.count > 0) items.push({ rel: 'Installed software', target: <span>{r.software.count} applications</span>, detail: r.software.sample.join(', ') + (r.software.count > r.software.sample.length ? ', …' : '') });
  for (const a of r.aiApplications) items.push({ rel: 'AI application', target: <span>{a.name}{a.version ? ` ${a.version}` : ''}</span>, detail: `${fmt.label(a.category)} · ${fmt.label(a.status)} · ${a.confidence} % · since ${fmt.day(a.firstSeen)}` });
  for (const g of r.agents) items.push({ rel: 'Endpoint agent', target: <span>{g.version ?? 'agent'}</span>, detail: `${fmt.label(g.status)}${g.health ? `, ${g.health}` : ''} · enrolled ${fmt.day(g.enrolledAt)} · last check-in ${fmt.ago(g.lastCheckin)}` });
  if (r.replacedBy) items.push({ rel: 'Replaced by', target: dev(r.replacedBy.assetId, r.replacedBy.name), detail: '' });
  for (const o of r.replaces) items.push({ rel: 'Replaces', target: dev(o.assetId, o.name), detail: `retired ${fmt.day(o.retiredAt)}` });
  for (const m of merged) items.push({ rel: 'Merged duplicate record', target: dev(m.id, m.name), detail: `first seen ${fmt.day(m.firstSeen)}` });
  return (
    <Panel flush title="Relationships">
      <DataTable rows={items.map((x, i) => ({ ...x, id: i }))} filters={false} empty="No relationships recorded." columns={[
        { key: 'r', label: 'Relationship', render: (x) => x.rel },
        { key: 't', label: 'With', className: 'wrap', render: (x) => x.target },
        { key: 'd', label: 'Detail', className: 'wrap', render: (x) => <span style={{ fontSize: 12 }}>{x.detail}</span> },
      ]} />
    </Panel>
  );
}
