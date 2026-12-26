import { useState } from 'react';
import { api } from '../../api/client';
import type { AssetAi } from '../../api/types';
import { useApi } from '../../app/useApi';
import { DataTable, ErrorBox, fmt, Loading, Panel, Pill } from '../../components/ui';
import { CATEGORY_LABEL, Confidence, STATUS_LABEL, StatusFlags } from './aiLabels';
import { EvidenceDialog } from './AiToolsPage';

/** The AI tools of one device (device page › AI Tools). */
export function AssetAiTools({ assetId }: { assetId: string }) {
  const data = useApi(() => api.get<AssetAi>(`/assets/${assetId}/ai`), [assetId]);
  const [open, setOpen] = useState<number | null>(null);
  const [sdk, setSdk] = useState(false);
  if (data.error) return <ErrorBox error={data.error} />;
  if (!data.data) return <Loading />;
  const x = data.data;
  const rows = x.detections.filter((d) => sdk || d.category !== 'ai_sdk');
  const sdkCount = x.detections.length - x.detections.filter((d) => d.category !== 'ai_sdk').length;
  return (
    <>
      <Panel flush title={`${rows.length} AI tool(s)`}
        sub={<>Packages read from this device: {x.packages.pypi} Python, {x.packages.npm} Node.js, {x.packages.appx} Store apps, {x.packages.vscode} editor extensions.
          {sdkCount > 0 && <> · <label style={{ display: 'inline-flex', gap: 4, alignItems: 'center' }}><input type="checkbox" checked={sdk} onChange={(e) => setSdk(e.target.checked)} /> Show {sdkCount} AI SDK librar{sdkCount === 1 ? 'y' : 'ies'}</label></>}</>}>
        <DataTable rows={rows} empty="No AI tools found on this device." onRow={(d) => setOpen(d.id)} rowTitle="Show the evidence" columns={[
          { key: 'n', label: 'AI tool', className: 'wrap', render: (d) => <><b>{d.name}</b>{d.version && <span className="faint"> {d.version}</span>}<div className="faint" style={{ fontSize: 11 }}>{d.vendor ?? ''} · {CATEGORY_LABEL[d.category] ?? d.category}{d.source === 'network' ? ' · network scan' : ''}</div></> },
          { key: 's', label: 'Observed', className: 'wrap', render: (d) => <StatusFlags d={d} /> },
          { key: 'e', label: 'Strongest evidence', className: 'wrap', render: (d) => <span style={{ fontSize: 12 }}>{d.evidence[0]?.detail ?? '—'}</span> },
          { key: 'm', label: 'Models / endpoints', className: 'wrap', render: (d) => <span className="faint" style={{ fontSize: 11 }}>{[...d.models.slice(0, 4), ...d.endpoints.slice(0, 2)].join(', ') || '—'}</span> },
          { key: 'c', label: 'Confidence', render: (d) => <Confidence value={d.confidence} /> },
          { key: 'f', label: 'First seen', render: (d) => fmt.day(d.firstSeen) },
          { key: 'l', label: 'Last detection', render: (d) => fmt.ago(d.lastSeen) },
        ]} />
      </Panel>
      <Panel flush title="AI tool changes on this device">
        <DataTable rows={x.history.map((h, i) => ({ ...h, id: i }))} empty="No changes recorded." columns={[
          { key: 'a', label: 'When', render: (h) => fmt.date(h.at) },
          { key: 'n', label: 'AI tool', render: (h) => h.name ?? '—' },
          { key: 'e', label: 'Event', render: (h) => <Pill tone={h.event === 'removed' ? 'warn' : h.event === 'detected' ? 'ok' : 'info'}>{h.event === 'detected' ? 'New' : h.event === 'removed' ? 'Gone' : 'Changed'}</Pill> },
          { key: 's', label: 'Status', render: (h) => STATUS_LABEL[h.status ?? ''] ?? '—' },
          { key: 'd', label: 'Detail', className: 'wrap', render: (h) => <span style={{ fontSize: 12 }}>{h.detail ?? ''}</span> },
        ]} />
      </Panel>
      {open !== null && <EvidenceDialog id={open} onClose={() => setOpen(null)} />}
    </>
  );
}
