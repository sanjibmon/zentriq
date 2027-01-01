import { useState } from 'react';
import { Link } from '../../app/router';
import { fmt, Pill, statusTone } from '../../components/ui';
import { HBars, type Slice } from '../../components/charts';
import './dashboards.css';
import { ActivityFeed } from './ActivityFeed';
import { DashboardPageFrame, facet, Facts, KpiGrid, KpisOf, LinkedChart, Nothing, num, Part, pct, pctText, plural, Widget } from './parts';
import { bySize, FacetCard, OsCard, RecentSoftware, typeLabel } from './shared';
import { SCAN_ROWS, type SourceId } from './sources';
import { useSource } from './store';

const SOURCES: SourceId[] = ['overview', 'agents', 'recon', 'changes', 'installedRows', 'scans', 'deploy', 'scripts', 'experience', 'lifecycle', 'activity'];
const PERIODS = [7, 30, 90];
const COVERAGE: Record<string, [string, string]> = { agent: ['Zentriq Agent', 'var(--ok)'], agentless: ['Without an agent', 'var(--info)'], 'discovered only': ['Discovered only, no inventory', 'var(--warn)'] };
const SYNC: [string, string, string][] = [['synced', 'Up to date', 'var(--ok)'], ['due', 'Overdue', 'var(--warn)'], ['stale', 'Stale', 'var(--crit)'], ['queued', 'Waiting on the device', 'var(--info)'], ['failed', 'Refused by the server', 'var(--crit)'], ['never', 'Never received', 'var(--line-strong)']];
const RESULT: Record<string, [string, string?]> = { success: ['Inventoried', 'var(--ok)'], reachable_unauthenticated: ['Reachable, no credential', 'var(--warn)'], inventory_unavailable: ['Up, ports blocked', 'var(--info)'], auth_failed: ['Credential rejected', 'var(--crit)'], inventory_failed: ['Collection failed', 'var(--crit)'] };
const FREE: [string, string][] = [['Critical (< 10% free)', 'var(--crit)'], ['Low (10–25% free)', 'var(--warn)'], ['OK (25–50% free)', 'var(--info)'], ['Plenty (> 50% free)', 'var(--ok)']];

/** "windows-x64" and "linux-arm64" as "253 Windows", "38 Linux". */
const platforms = (p: Record<string, number>) => {
  const by = new Map<string, number>();
  for (const [k, n] of Object.entries(p)) { const os = k.startsWith('macos') ? 'macOS' : fmt.label(k.split('-')[0]); by.set(os, (by.get(os) ?? 0) + n); }
  return [...by].map(([os, n]) => `${num(n)} ${os}`);
};

/** IT Operations Dashboard: agents, hardware, software and discovery for the people who run them. */
export function OperationsDashboardPage() {
  const [days, setDays] = useState(30);
  return (
    <DashboardPageFrame title="IT Operations Dashboard" icon="host" path="/dashboards/operations" sources={SOURCES} desc="Agents, hardware, software and discovery."
      filters={<div className="zqd-filters no-print"><label>Changes and new devices of
        <select className="in sm" value={days} onChange={(e) => setDays(Number(e.target.value))}>{PERIODS.map((d) => <option key={d} value={d}>{d} days</option>)}</select></label></div>}>
      <Content days={days} />
    </DashboardPageFrame>
  );
}

function Content({ days }: { days: number }) {
  const ov = useSource('overview'), ag = useSource('agents'), rc = useSource('recon', { days }), ch = useSource('changes', { days });
  const sc = useSource('scans'), de = useSource('deploy'), sr = useSource('scripts'), xp = useSource('experience'), lc = useSource('lifecycle');
  return (
    <>
      <KpiGrid label="Endpoints">
        <KpisOf from={ag} labels={['Registered agents', 'Online', 'Not online', 'Unhealthy', 'Outdated agents']}>
          {(a) => {
            const latest = Object.values(a.latest).some(Boolean);
            const none = 'No agent yet', on = pct(a.online, a.registered);
            const v = (n: number) => (a.registered === 0 ? null : num(n));
            return [
              { label: 'Registered agents', value: num(a.registered), sub: platforms(a.platforms).join(' · ') || 'No agent yet', to: '/agents', info: 'Active agent registrations. Revoked and replaced agents are not included.' },
              { label: 'Online', value: v(a.online), sub: `${pctText(on)} of the agents`, none, to: '/agents', info: 'Agents inside their online window: the server extends it at every contact.' },
              { label: 'Not online', value: v(a.offline), sub: `${num(a.offlineOver7Days)} for 7 days or more · ${num(a.neverConnected)} never connected`, none, to: '/agents', tone: a.offlineOver7Days > 0 ? 'warn' as const : undefined, info: 'Agents that are not online now, however short. Agents that never connected are counted separately.' },
              { label: 'Unhealthy', value: v(a.unhealthy), sub: `${num(a.warning)} with a warning · ${num(a.healthy)} healthy`, none, to: '/agents', tone: a.unhealthy > 0 ? 'warn' as const : undefined, info: 'Online agents whose inventory does not reach the server, whose certificate is about to end, or whose clock is wrong.' },
              { label: 'Outdated agents', value: latest ? v(a.outdated) : null, sub: 'older than the version on this server', none: latest ? none : 'No agent package on this server to compare with', to: '/agents', tone: a.outdated > 0 ? 'warn' as const : undefined, info: 'Active agents with an older version than the agent package on this server, per platform.' },
            ];
          }}
        </KpisOf>
        <KpisOf from={ov} labels={['Without hardware information', 'Low disk space']}>
          {(o) => [
            { label: 'Without hardware information', value: num(o.kpi.assets - o.kpi.inventoried), sub: `of ${plural(o.kpi.assets, 'device')}`, to: '/assets?inventory=missing', info: 'Active devices whose inventory was never collected or whose last collection failed.' },
            { label: 'Low disk space', value: o.kpi.inventoried === 0 ? null : num(o.kpi.lowDisk), sub: 'devices with a volume below 10% free', none: 'No inventory yet', to: facet('free', FREE[0]![0], 'Free disk: below 10%'), tone: o.kpi.lowDisk > 0 ? 'warn' : undefined, info: 'Devices with an inventory in which at least one volume has less than 10% free space.' },
          ]}
        </KpisOf>
        <KpisOf from={xp} labels={['Device experience']}>
          {(x) => [{ label: 'Device experience', value: x.devices === 0 || x.score == null ? null : <>{num(x.score)} <small>of 100</small></>, sub: `${num(x.poor)} poor · ${num(x.fair)} fair · ${num(x.good)} good`, none: 'No device measured in 14 days', to: '/experience', info: 'Average experience score of the devices measured in the last 14 days: start time, crashes, hangs, load and disk space.' }]}
        </KpisOf>
      </KpiGrid>

      <Part title="Agents and inventory">
        <Widget title="How assets are inventoried" from={ov} info="Active devices by the way their inventory arrives.">
          {(o) => <LinkedChart kind="share" unit="assets" data={o.coverage.map((c) => ({ key: c.key, label: COVERAGE[c.key]?.[0] ?? c.key, value: c.count, color: COVERAGE[c.key]?.[1] }))} link={(s) => facet('coverage', s.key, `Inventoried by: ${s.label}`)} />}
        </Widget>
        <Widget title="Agent versions" from={ag} to="/agents" sub="Newest version on this server marked" info="Active agents per version.">
          {(a) => (a.versions.length === 0 ? <Nothing>No agent yet.</Nothing> : <HBars data={a.versions.slice(0, 8).map((v) => ({ key: v.version, label: v.latest ? `${v.version} (newest)` : v.version, value: v.agents, color: v.latest ? 'var(--ok)' : 'var(--warn)' }))} />)}
        </Widget>
        <Widget title="Inventory from agents" from={ag} to="/agents" info="Measured against each agent's own inventory interval: overdue after one interval, stale after two.">
          {(a) => <LinkedChart kind="bar" unit="agents" empty="No agent yet." data={SYNC.map(([k, label, color]) => ({ key: k, label, value: a.sync[k] ?? 0, color }))} link={() => '/agents'} />}
        </Widget>
        <Widget title="Most frequent agent problems" from={ag} to="/agents" wide="full" info="Problems of the unhealthy agents, grouped.">
          {(a) => (a.problems.length === 0 ? <Nothing>{a.registered === 0 ? 'No agent yet.' : 'No agent has a problem.'}</Nothing> : <Facts rows={a.problems.map((p) => ({ label: p.problem.replace(/#\s*/g, '… '), value: num(p.agents), tone: 'crit' as const }))} />)}
        </Widget>
      </Part>

      <Part title="Hardware and systems">
        <FacetCard from={ov} title="Device types" prefix="Type" facetKey="type" rows={(o) => o.byType} label={typeLabel} info="Active devices per type, from discovery and inventory." />
        <OsCard from={ov} />
        <FacetCard from={ov} title="Manufacturers" prefix="Manufacturer" facetKey="vendor" rows={(o) => o.byManufacturer} empty="No hardware inventory yet." info="Devices with a hardware inventory. Manufacturers after the 7 most frequent are added up as All others." />
        <FacetCard from={ov} title="Processors" prefix="CPU" facetKey="cpu" rows={(o) => o.cpu.slice(0, 10)} empty="No hardware inventory yet." sub="10 most frequent models" info="Devices with a hardware inventory, per processor model." />
        <FacetCard from={ov} title="Memory" prefix="Memory" facetKey="ram" kind="column" rows={(o) => bySize(o.ram)} empty="No hardware inventory yet." info="Devices per installed memory, rounded to whole GB." />
        <FacetCard from={ov} title="Disk capacity" prefix="Disk capacity" facetKey="disk" kind="column" rows={(o) => bySize(o.disk)} empty="No hardware inventory yet." info="Devices per total size of their disks." />
        <Widget title="Free disk space" from={ov} info="Devices by the lowest free space on any of their volumes.">
          {(o) => <LinkedChart kind="bar" unit="devices" empty="No hardware inventory yet." data={FREE.map(([k, color]) => ({ key: k, label: k, value: o.free.find((f) => f.key === k)?.count ?? 0, color }))} link={(s) => facet('free', s.key, `Free disk: ${s.label}`)} />}
        </Widget>
        <Widget title="Hardware lifecycle" wide from={lc} to="/lifecycle?tab=refresh" more="Refresh planning" info="IT assets in use or in stock.">
          {(l) => (l.total === 0 ? <Nothing>No IT assets yet.</Nothing> : <Facts rows={[
            { label: 'Due for refresh', value: num(l.refreshDue), to: '/lifecycle?tab=refresh', tone: l.refreshDue ? 'warn' : undefined, hint: 'Past the refresh age, or the operating system is out of support' },
            { label: 'Warranty ended', value: num(l.warrantyExpired), to: '/lifecycle?tab=assets&warranty=expired', tone: l.warrantyExpired ? 'warn' : undefined },
            { label: 'Warranty ends in 90 days', value: num(l.warranty90), to: '/lifecycle?tab=assets&warranty=expiring' },
            { label: 'Warranty unknown', value: num(l.noWarranty), hint: 'In use or in stock; the list also has retired assets', to: '/lifecycle?tab=assets&warranty=none' },
          ]} />)}
        </Widget>
      </Part>

      <Part title="Software">
        <Widget title="Most installed software" from={ov} to="/software" info="Applications by the number of active devices that have them.">
          {(o) => <LinkedChart kind="bar" unit="devices" empty="No software inventory yet." data={o.topSoftware.map((s) => ({ key: s.key, label: s.key, value: s.count }))} link={(s) => `/software?q=${encodeURIComponent(s.key)}`} />}
        </Widget>
        <Widget title="Software changes" from={ch} to="/software?tab=changes" more="All changes" sub={`Last ${days} days`} info="Differences between two inventories of the same device. The first inventory of a device is not a change. Active devices only; the full list also has the changes of retired devices.">
          {(c) => <Facts rows={[
            { label: 'Installed', value: num(c.kpi.installed) }, { label: 'Removed', value: num(c.kpi.uninstalled) }, { label: 'Updated', value: num(c.kpi.updated) },
            { label: 'Windows updates', value: num(c.kpi.windowsUpdates) }, { label: 'Devices with a software change', value: num(c.kpi.softwareDevices) }, { label: 'Devices with a hardware change', value: num(c.kpi.hardwareDevices), to: '/hardware?tab=changes' },
          ]} />}
        </Widget>
        <RecentSoftware days={days} />
        <DeploymentCard deploy={de} />
        <Widget title="Scripts" from={sr} to="/modules/scripts?tab=runs" sub="Last 7 days" info="Script runs on devices in the last 7 days. Runs that expired count as failed.">
          {(s) => <Facts rows={[{ label: 'Succeeded', value: num(s.succeeded7d) }, { label: 'Failed or expired', value: num(s.failed7d), tone: s.failed7d ? 'crit' : undefined }, { label: 'Waiting or running', value: num(s.running) }]} />}
        </Widget>
      </Part>

      <Part title="Discovery">
        <ScanCard scans={sc} />
        <Widget title="Scan results" from={ov} unfiltered to="/discovery" sub="Addresses scanned in 30 days" info="Result of each address that answered, in the scans of the last 30 days. An address scanned twice counts twice.">
          {(o) => <LinkedChart kind="share" unit="results" empty="No scan results in 30 days." data={o.scanResults.map((r): Slice => ({ key: r.key, label: RESULT[r.key]?.[0] ?? fmt.label(r.key), value: r.count, color: RESULT[r.key]?.[1] }))} link={() => '/discovery'} />}
        </Widget>
        <Widget title="Found and changed" from={rc} to="/reconciliation" sub={`Last ${days} days`} info="Active devices from Asset Reconciliation.">
          {(r) => <Facts rows={[
            { label: 'New devices', value: num(r.counts.new) }, { label: 'Devices with changes', value: num(r.counts.updated) },
            { label: 'Devices with a new IP address', value: num(r.counts.ip_changes) }, { label: 'Devices with changed hardware', value: num(r.counts.hardware_changes) },
          ]} />}
        </Widget>
      </Part>

      <Part title="Recent operations"><ActivityFeed wide="full" /></Part>
    </>
  );
}

function DeploymentCard({ deploy }: { deploy: ReturnType<typeof useSource<'deploy'>> }) {
  const jobs = useSource('deployJobs');
  return (
    <Widget title="Software deployments" wide from={deploy} to="/modules/deploy?tab=deployments" info="Deployments from Software Deployment. Failed includes expired.">
      {(d) => <>
        <Facts rows={[{ label: 'Waiting or running on devices', value: num(d.deploymentsOpen) }, { label: 'Failed on devices in 7 days', value: num(d.deploymentsFailed7d), tone: d.deploymentsFailed7d ? 'crit' : undefined }, { label: 'Requests waiting for approval', value: num(d.pendingRequests), to: '/modules/deploy?tab=requests', tone: d.pendingRequests ? 'warn' : undefined }]} />
        {(jobs.data?.length ?? 0) > 0 && <div className="zqd-tbl" role="group" aria-label="Table" tabIndex={0}><table><thead><tr><th>Latest deployments{jobs.unfiltered && ' (not filtered)'}</th><th className="n">Done</th><th className="n">Failed</th></tr></thead><tbody>
          {jobs.data!.slice(0, 4).map((j) => <tr key={j.id}><td><Link to={`/modules/deploy?tab=deployments&job=${j.id}`}>{[j.package, j.version].filter(Boolean).join(' ')}</Link></td><td className="n">{num(j.succeeded)} of {num(j.devices)}</td><td className="n">{num(j.failed)}</td></tr>)}
        </tbody></table></div>}
      </>}
    </Widget>
  );
}

const MONTH = 30 * 86400_000;
function ScanCard({ scans }: { scans: ReturnType<typeof useSource<'scans'>> }) {
  return (
    <Widget title="Discovery runs" from={scans} to="/discovery" sub="Last 30 days" info={`Counted from the latest ${SCAN_ROWS} scans. When there were more in 30 days, the figures are marked "at least".`}>
      {(s) => {
        if (s.total === 0) return <Nothing>No scan yet.</Nothing>;
        const recent = s.items.filter((x) => Date.now() - new Date(x.createdAt).getTime() < MONTH);
        // The list is newest first: when even its oldest entry is within 30 days and there are more, older ones are missing here.
        const more = recent.length === s.items.length && s.total > s.items.length ? 'at least ' : '';
        const of = (...st: string[]) => recent.filter((x) => st.includes(x.status)).length;
        const ok = s.items.find((x) => x.status === 'completed' || x.status === 'completed_errors');
        return <Facts rows={[
          { label: 'Runs', value: `${more}${num(recent.length)}` }, { label: 'Completed', value: `${more}${num(of('completed'))}` },
          { label: 'Completed with errors', value: `${more}${num(of('completed_errors'))}`, tone: of('completed_errors') ? 'warn' : undefined }, { label: 'Failed', value: `${more}${num(of('failed'))}`, tone: of('failed') ? 'crit' : undefined },
          { label: 'Queued or running', value: num(of('queued', 'running', 'cancelling')) },
          { label: 'Last completed scan', value: ok ? fmt.ago(ok.finishedAt ?? ok.createdAt) : 'None' },
          { label: 'Last scan', value: <Pill tone={statusTone(s.items[0]!.status)}>{fmt.label(s.items[0]!.status)}</Pill> },
        ]} />;
      }}
    </Widget>
  );
}
