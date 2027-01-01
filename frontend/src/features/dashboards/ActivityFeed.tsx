import { Link } from '../../app/router';
import { ErrorState, Skeleton } from '../../components/ds';
import { Icon } from '../../components/Icon';
import type { IconName } from '../../components/icons';
import { fmt } from '../../components/ui';
import { Nothing } from './parts';
import { useSource, type Used } from './store';

interface Item { key: string; at: string; icon: IconName; title: string; detail: string; to: string }
const ACTION: Record<string, string> = { service: 'Service', uninstall: 'Uninstall', 'agent-update': 'Agent update', 'remote-support': 'Remote support', 'agent-control': 'Agent control', deploy: 'Software deployment', patch: 'Update installation', script: 'Script', notice: 'Message' };

/** Newest events of the areas the user may see: new devices, inventory changes, actions from the console, scans. Each opens its record. */
export function ActivityFeed({ wide, limit = 12 }: { wide?: boolean | 'full'; limit?: number }) {
  const dev = useSource('newDevices'), chg = useSource('changeRows'), act = useSource('activity'), scn = useSource('scans');
  const all: Used<never>[] = [dev, chg, act, scn] as never;
  const asked = all.filter((s) => s.access === 'ok');
  if (asked.length === 0) return null;
  const items: Item[] = [
    ...(dev.data ?? []).map(({ asset: a }) => ({ key: `n${a.id}`, at: a.firstSeen, icon: 'plus' as const, title: `New device: ${a.name ?? a.ip ?? 'unnamed'}`, detail: a.source ? `Found by ${fmt.label(a.source)}` : 'First seen', to: `/assets/${a.id}` })),
    ...(chg.data?.items ?? []).map((c) => ({ key: `c${c.id}`, at: c.detectedAt, icon: (c.kind === 'hardware' ? 'cpu' : 'apps') as IconName, title: `${c.hostname ?? 'Device'}: ${c.item} ${c.change}`, detail: [c.component, c.oldValue && c.newValue ? `${c.oldValue} → ${c.newValue}` : c.newValue ?? c.oldValue].filter(Boolean).join(' · '), to: `/assets/${c.assetId}` })),
    ...(act.data?.items ?? []).map((a) => ({ key: `a${a.id}`, at: a.requestedAt, icon: 'activity' as const, title: `${ACTION[a.kind] ?? fmt.label(a.kind)}: ${a.target}`, detail: [a.hostname, fmt.label(a.status), a.requestedBy].filter(Boolean).join(' · '), to: `/activity?assetId=${a.assetId}` })),
    ...(scn.data?.items ?? []).slice(0, 10).map((s) => ({ key: `s${s.id}`, at: s.startedAt ?? s.createdAt, icon: 'radar' as const, title: `Scan: ${s.name || `#${s.number}`}`, detail: `${fmt.label(s.status)} · ${s.assetsCreated} new, ${s.assetsUpdated} updated`, to: '/discovery' })),
  ].sort((a, b) => b.at.localeCompare(a.at)).slice(0, limit);
  const failed = asked.filter((s) => s.error && !s.loading);
  const loading = asked.some((s) => s.loading && s.data == null);
  return (
    <section className={`zqd-card${wide ? (wide === 'full' ? ' full' : ' wide') : ''}`} aria-labelledby="zqd-feed">
      <header><div><h3 id="zqd-feed">Recent activity</h3><p>New devices and inventory changes of 7 days, actions and scans; newest first</p></div></header>
      <div className="zqd-body">
        {loading && items.length === 0 ? <Skeleton lines={6} /> : items.length === 0 ? (failed.length === asked.length ? <ErrorState error={failed[0]!.error} onRetry={() => failed.forEach((f) => f.retry())} compact /> : <Nothing>Nothing happened yet.</Nothing>)
          : <ul className="zqd-feed">{items.map((i) => <li key={i.key}><Icon name={i.icon} size={15} /><span><Link to={i.to}>{i.title}</Link><small>{i.detail}</small></span><time dateTime={i.at} title={fmt.date(i.at)}>{fmt.ago(i.at)}</time></li>)}</ul>}
      </div>
      {failed.length > 0 && items.length > 0 && <footer>Part of the activity could not be loaded. <button type="button" className="link" onClick={() => failed.forEach((f) => f.retry())}>Try again</button></footer>}
    </section>
  );
}
