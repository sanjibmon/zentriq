import type { ReactNode } from 'react';
import type { AgentHealthStatus, AgentRow, AgentSyncStatus } from '../../api/types';
import { Modal } from '../../components/Modal';
import { fmt, Pill, type Tone } from '../../components/ui';

const HEALTH: Record<AgentHealthStatus, [string, Tone]> = {
  healthy: ['Healthy', 'ok'], warning: ['Warning', 'warn'], unhealthy: ['Unhealthy', 'crit'], offline: ['Offline', ''], never: ['Never connected', ''], revoked: ['Revoked', ''],
};
const SYNC: Record<AgentSyncStatus, [string, Tone]> = {
  synced: ['In sync', 'ok'], due: ['Due', 'warn'], stale: ['Stale', 'crit'], failed: ['Failed', 'crit'], queued: ['Buffered on device', 'info'], never: ['Never', ''],
};

export function HealthPill({ s }: { s: AgentHealthStatus }) {
  const [label, tone] = HEALTH[s] ?? [s, ''];
  return <Pill tone={tone}>{label}</Pill>;
}

export function SyncPill({ s }: { s: AgentSyncStatus }) {
  const [label, tone] = SYNC[s] ?? [s, ''];
  return <Pill tone={tone}>{label}</Pill>;
}

const mb = (v: number | null | undefined) => (v == null ? '—' : v >= 1024 ? `${(v / 1024).toFixed(1)} GB` : `${v} MB`);

/** Health, synchronisation, the agent's own report and the endpoint's identity (build 177). */
export function AgentHealthDialog({ agent: a, onClose }: { agent: AgentRow; onClose: () => void }) {
  const r = a.report;
  const id = a.identity;
  const rows: [string, ReactNode][] = [
    ['Health', a.healthStatus ? <HealthPill s={a.healthStatus} /> : '—'],
    ['Inventory synchronisation', a.sync ? <><SyncPill s={a.sync} /> <span className="faint">last inventory {fmt.ago(a.lastInventoryAt)}{a.lastInventoryResult && a.lastInventoryResult !== 'ok' ? ` · server: ${a.lastInventoryError ?? a.lastInventoryResult}` : ''}</span></> : '—'],
    ['Last check-in', `${fmt.date(a.lastCheckinAt)}${a.online ? ' (online now)' : ''}`],
    ['Agent version', `${a.version}${a.updateAvailable && a.latestVersion ? ` · ${a.latestVersion} available` : ''}`],
    ['Agent ID', <span className="mono" key="id">{id?.agentId ?? a.id}</span>],
    ['Certificate', <span className="mono" key="c" style={{ fontSize: 12 }}>{id?.certificateThumbprint ?? '—'}{a.certificateExpires ? ` · expires ${fmt.day(a.certificateExpires)}` : ''}</span>],
    ['Enrolled', id ? fmt.date(id.enrolledAt) : fmt.date(a.enrolledAt)],
    ['Device', `${a.hostname ?? '—'}${id?.assetHostname && id.assetHostname !== a.hostname ? ` (asset ${id.assetHostname})` : ''}`],
    ['Serial number', id?.serialNumber ?? '—'],
    ['SMBIOS UUID', <span className="mono" key="u" style={{ fontSize: 12 }}>{id?.smbiosUuid ?? '—'}</span>],
  ];
  const rep: [string, ReactNode][] = r ? [
    ['Reported', fmt.ago(a.reportAt)],
    ['Last inventory run', r.lastCollectedUtc ? `${fmt.date(r.lastCollectedUtc)} · ${((r.lastCollectMs ?? 0) / 1000).toFixed(1)} s · ${Math.round((r.lastInventoryBytes ?? 0) / 1024)} KB · ${r.collectorErrors} section error(s)` : '—'],
    ['Section errors', r.collectorErrorSamples?.length ? r.collectorErrorSamples.join('; ') : 'none'],
    ['Last upload problem', r.lastUploadError ? `${r.lastUploadError} (${fmt.ago(r.lastUploadErrorUtc)})` : 'none'],
    ['Offline buffer', r.queuedInventoryBytes ? `${Math.round(r.queuedInventoryBytes / 1024)} KB since ${fmt.date(r.queuedSinceUtc)}` : 'empty'],
    ['Agent running since', fmt.date(r.startedUtc)],
    ['Memory / free space', `${mb(r.workingSetMb)} / ${mb(r.dataFreeMb)}`],
    ['Log (24 h)', `${r.logWarnings24h ?? 0} warning(s), ${r.logErrors24h ?? 0} error(s)`],
    ['Update refused', r.lastUpdateRefusal ?? 'none'],
  ] : [];
  return (
    <Modal title={`Agent health: ${a.hostname ?? a.id}`} wide onClose={onClose} footer={<button className="btn" onClick={onClose}>Close</button>}>
      {(a.problems?.length ?? 0) > 0 && <div style={{ marginBottom: 8 }}><b>Problems</b><ul>{a.problems!.map((p, i) => <li key={i}>{p}</li>)}</ul></div>}
      {(a.warnings?.length ?? 0) > 0 && <div style={{ marginBottom: 8 }}><b>Warnings</b><ul>{a.warnings!.map((p, i) => <li key={i}>{p}</li>)}</ul></div>}
      <table style={{ width: '100%', fontSize: 13 }}><tbody>{rows.map(([k, v]) => <tr key={k}><th style={{ textAlign: 'left', fontWeight: 500, padding: '3px 12px 3px 0', whiteSpace: 'nowrap', verticalAlign: 'top' }} className="faint">{k}</th><td style={{ padding: '3px 0' }}>{v}</td></tr>)}</tbody></table>
      <h4>Reported by the agent</h4>
      {r ? <table style={{ width: '100%', fontSize: 13 }}><tbody>{rep.map(([k, v]) => <tr key={k}><th style={{ textAlign: 'left', fontWeight: 500, padding: '3px 12px 3px 0', whiteSpace: 'nowrap', verticalAlign: 'top' }} className="faint">{k}</th><td style={{ padding: '3px 0' }}>{v}</td></tr>)}</tbody></table>
        : <p className="faint">This agent does not report its health (versions before 1.1.1.177). Update it from this page.</p>}
    </Modal>
  );
}
