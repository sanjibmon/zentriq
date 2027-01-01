import { fmt } from '../../components/ui';
import { TrendArea } from '../../components/charts';
import { Icon } from '../../components/Icon';
import type { IconName } from '../../components/icons';
import { Link } from '../../app/router';
import './dashboards.css';
import { ActivityFeed } from './ActivityFeed';
import { DashboardPageFrame, facet, Facts, KpiGrid, KpisOf, LinkedChart, num, Nothing, Part, pct, pctText, plural, Widget } from './parts';
import { categoryLabel, DepartmentCard, encryption, execCard, execKpi, healthSlices, LocationCard, OsCard, PatchCard, SeverityCard, slices, StagesCard, count } from './shared';
import { useSource } from './store';
import type { SourceId } from './sources';

const SOURCES: SourceId[] = ['overview', 'agents', 'executive', 'vuln', 'security', 'patch', 'sam', 'lifecycle', 'newDevices', 'changeRows', 'activity', 'scans', 'audit'];

/** Executive Dashboard: the state of the IT environment on one page. Goals and trends are on the Executive Summary. */
export function ExecutiveDashboardPage() {
  return (
    <DashboardPageFrame title="Executive Dashboard" icon="target" path="/dashboards/executive" sources={SOURCES} desc="Assets, endpoints, security, updates and licences of the organisation at a glance.">
      <Content />
    </DashboardPageFrame>
  );
}

function Content() {
  const ov = useSource('overview'), ag = useSource('agents'), ex = useSource('executive');
  const vu = useSource('vuln'), se = useSource('security'), pa = useSource('patch'), sam = useSource('sam'), lc = useSource('lifecycle'), audit = useSource('audit');
  return (
    <>
      {ex.data?.scoped && <p className="zqd-note">Your access is limited to part of the devices: figures about devices cover your devices only.</p>}
      <KpiGrid label="Assets and endpoints">
        <KpisOf from={ov} labels={['IT assets', 'Managed assets', 'Hardware inventory', 'Software titles', 'Endpoints online', 'Offline 7+ days']}>
          {(o) => {
            const k = o.kpi; const managed = pct(k.withAgent, k.assets), inventoried = pct(k.inventoried, k.assets);
            const health = healthSlices(o).reduce((a, s) => a + s.value, 0);
            return [
              { label: 'IT assets', value: num(k.assets), sub: `${num(k.newLast7)} new in 7 days · ${num(k.retired)} retired`, to: '/assets', info: 'Devices with the status active. Retired devices are not included.' },
              { label: 'Managed assets', value: managed == null ? null : pctText(managed), sub: `${num(k.withAgent)} with an agent · ${num(k.assets - k.withAgent)} without`, to: '/assets?agent=without', info: 'Share of the active devices that have an active Zentriq Agent. Network devices and printers cannot have an agent and count as unmanaged here.' },
              { label: 'Hardware inventory', value: inventoried == null ? null : pctText(inventoried), sub: `${num(k.inventoried)} of ${plural(k.assets, 'device')}`, to: '/assets?inventory=missing', info: 'Share of the active devices whose last inventory succeeded, by agent or without.' },
              { label: 'Software titles', value: num(k.softwareTitles), sub: plural(k.softwareInstalls, 'installation'), to: '/software', info: 'Different application names on active devices. This says nothing about licences.' },
              { label: 'Endpoints online', value: health === 0 ? null : num(count(o.agentHealth, 'online')), sub: `of ${plural(health, 'device')} with an agent`, none: 'No agent yet', to: facet('health', 'online', 'Agent: Online'), info: 'Devices whose agent is inside its online window: the server extends it at every contact of the agent.' },
              { label: 'Offline 7+ days', value: health === 0 ? null : num(count(o.agentHealth, 'offline')), sub: `${num(count(o.agentHealth, 'stale'))} more not online, seen in the last 7 days`, none: 'No agent yet', to: facet('health', 'offline', 'Agent: Offline'), tone: count(o.agentHealth, 'offline') > 0 ? 'warn' : undefined, info: 'Devices whose agent is not online and has not checked in for 7 days or more.' },
            ];
          }}
        </KpisOf>
        <KpisOf from={ag} labels={['Unhealthy agents']}>
          {(a) => [{ label: 'Unhealthy agents', value: a.registered === 0 ? null : num(a.unhealthy), none: 'No agent yet', sub: `${num(a.warning)} more with a warning`, to: '/agents', tone: a.unhealthy > 0 ? 'warn' : undefined,
            info: 'Agents that are online but whose inventory does not reach the server, whose certificate is about to end, or whose clock is wrong.' }]}
        </KpisOf>
      </KpiGrid>
      <KpiGrid label="Security, updates and licences">
        <KpisOf from={vu} labels={['Critical vulnerabilities', 'High vulnerabilities', 'Devices with vulnerabilities']}>
          {(v) => {
            const before = ex.data ? execKpi(ex.data, 'critical_vulns')?.change : undefined;
            return [
              { label: 'Critical vulnerabilities', value: num(v.kpi.critical), sub: `${num(v.kpi.exploited)} open findings are known to be exploited`, to: '/vulnerabilities?tab=findings&severity=critical', tone: v.kpi.critical > 0 ? 'crit' : undefined, change: before, info: 'Open findings of critical severity on active devices. A finding is one vulnerability on one device.' },
              { label: 'High vulnerabilities', value: num(v.kpi.high), sub: 'Open findings', to: '/vulnerabilities?tab=findings&severity=high', tone: v.kpi.high > 0 ? 'warn' : undefined, info: 'Open findings of high severity on active devices. A finding is one vulnerability on one device.' },
              { label: 'Devices with vulnerabilities', value: num(v.kpi.affectedAssets), sub: `of ${plural(v.kpi.assets, 'device')}`, to: '/vulnerabilities', info: 'Different active devices with at least one open finding of any severity.' },
            ];
          }}
        </KpisOf>
        {se.access === 'ok' && <KpisOf from={ex} labels={['Security score']}>{(d) => execCard(d, 'security_score', 'Security score', 'Average score of the assessed devices against the default security baseline, from 0 to 100.', '/security')}</KpisOf>}
        <KpisOf from={ov} labels={['Disk encryption']}>
          {(o) => { const e = encryption(o); return [{ label: 'Disk encryption', value: pctText(e.percent), sub: `${num(e.no)} not encrypted · ${num(e.unknown)} unknown`, none: 'No Windows inventory yet', to: facet('encryption', 'no', 'Disk encryption: off'), info: 'Share of the Windows devices with an inventory that report disk encryption. Devices that do not report it are unknown and count in the total.' }]; }}
        </KpisOf>
        {pa.access === 'ok' && <KpisOf from={ex} labels={['Patch compliance']}>{(d) => execCard(d, 'patch_compliance', 'Patch compliance', 'Share of the scanned devices that miss no critical or security update. Devices without a successful scan are not in the figure.', '/modules/patch?tab=devices')}</KpisOf>}
        <KpisOf from={pa} labels={['Devices needing urgent updates', 'Failed updates']}>
          {(p) => [
            { label: 'Devices needing urgent updates', value: p.devices === 0 ? null : num(p.urgentDevices), sub: `${plural(p.urgentPatches, 'critical or security update')} missing`, to: '/modules/patch?tab=devices', tone: p.urgentDevices > 0 ? 'warn' : undefined, none: 'No device can be patched yet', info: 'Devices that miss at least one critical or security update.' },
            { label: 'Failed updates', value: p.devices === 0 ? null : num(p.failed), sub: `${num(p.installed30d)} installed in 30 days`, to: '/modules/patch?tab=deployments', none: 'No device can be patched yet', info: 'Updates whose last installation failed, counted for each device.' },
          ]}
        </KpisOf>
        {sam.access === 'ok' && <KpisOf from={ex} labels={['Products with enough licences']}>{(d) => execCard(d, 'license_compliance', 'Products with enough licences', 'Products that need a licence and have enough of them for their use, of the products that can be measured. Products without a measured use are left out.', '/modules/licenses?tab=products')}</KpisOf>}
        <KpisOf from={sam} labels={['Licences ending soon']}>
          {(s) => [{ label: 'Licences ending soon', value: s.detail.licenses === 0 ? null : num(s.detail.expiring30), sub: `in ${s.expiryDays} days · ${num(s.detail.expired)} already ended`, none: 'No licences entered yet', to: '/modules/licenses?tab=licenses&filter=expiring', tone: s.detail.expiring30 + s.detail.expired > 0 ? 'warn' : undefined, info: 'Active licence records whose end date is within the number of days set in the licence settings.' }]}
        </KpisOf>
      </KpiGrid>

      <Part title="The environment">
        <Widget title="Assets by category" from={ov} to="/assets" info="Active devices per category.">
          {(o) => <LinkedChart kind="share" unit="assets" data={slices(o.byCategory, categoryLabel)} empty="No assets yet." link={(s) => `/assets?category=${encodeURIComponent(s.key)}`} />}
        </Widget>
        <OsCard from={ov} />
        <Widget title="Endpoint status" from={ov} to="/agents" more="Agents" info="Active devices with an agent. Each device is in one group.">
          {(o) => <LinkedChart kind="bar" unit="devices" data={healthSlices(o)} empty="No agent yet." link={(s) => facet('health', s.key, `Agent: ${s.label}`)} />}
        </Widget>
        <DepartmentCard from={ov} />
        <LocationCard from={ov} />
        <StagesCard from={lc} />
        <Widget title="Asset growth" from={ov} wide="full" sub="Active devices per day, last 30 days" info="Rebuilt from the dates on which each device was first seen and retired. Deleted or merged devices are not in the past values. Bars show new devices.">
          {(o) => <TrendArea points={o.trend.map((t) => ({ label: new Date(`${t.day}T00:00:00`).toLocaleDateString(undefined, { day: 'numeric', month: 'short' }), total: t.total, added: t.new }))} />}
        </Widget>
      </Part>

      <Part title="Security, updates and licences">
        <SeverityCard from={vu} />
        <PatchCard from={pa} />
        <Widget title="Licence position" from={sam} to="/modules/licenses?tab=products" info="Products that need a licence, by their position.">
          {(s) => (s.tracked === 0 ? <Nothing>No product is tracked yet.</Nothing> : <Facts rows={[
            { label: 'Enough licences', value: num(s.compliant), to: '/modules/licenses?tab=products' },
            { label: 'Short of licences', value: num(s.shortfall), to: '/modules/licenses?tab=products&status=shortfall', tone: s.shortfall ? 'crit' : undefined },
            { label: 'In use without a licence', value: num(s.unlicensed), to: '/modules/licenses?tab=products&status=unlicensed', tone: s.unlicensed ? 'crit' : undefined },
            { label: 'Not measured', value: num(s.notMeasured), hint: 'Concurrent use cannot be measured' },
          ]} />)}
        </Widget>
      </Part>

      <Part title="What happened">
        <ActivityFeed wide />
        <Widget title="Administrative activity" from={audit} to="/audit" more="Audit log" info="The newest entries of the audit log.">
          {(a) => (a.items.length === 0 ? <Nothing>No entries yet.</Nothing> : <ul className="zqd-feed">{a.items.map((r) => (
            <li key={r.id}><Icon name={'log' as IconName} size={15} /><span>{fmt.label(r.action)}<small>{[r.actorName, r.target !== r.actorName ? r.target : null, r.outcome !== 'Success' ? r.outcome : null].filter(Boolean).join(' · ')}</small></span><time dateTime={r.occurredAt}>{fmt.ago(r.occurredAt)}</time></li>))}</ul>)}
        </Widget>
      </Part>
      <p className="zqd-note no-print">Goals and 12-month trends are on the <Link to="/executive">Executive Summary</Link>.</p>
    </>
  );
}
