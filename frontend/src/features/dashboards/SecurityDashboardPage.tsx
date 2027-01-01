import { Link, useRouter } from '../../app/router';
import { useAuth } from '../../app/auth';
import { fmt } from '../../components/ui';
import { TrendArea } from '../../components/charts';
import './dashboards.css';
import { DashboardPageFrame, Facts, KpiGrid, KpisOf, LinkedChart, Nothing, num, Part, pct, pctText, plural, Widget, type Fact } from './parts';
import { ControlsCard, execCard, PatchCard, ProblemsCard, ProblemsKpi, UsbCard, SeverityCard } from './shared';
import type { Policy, SourceId } from './sources';
import { useSource } from './store';

const SOURCES: SourceId[] = ['overview', 'executive', 'vuln', 'security', 'patch', 'bitlocker', 'privilege', 'usb', 'problems'];
const BAND: Record<string, string> = { '0–49': 'var(--crit)', '50–69': '#e8590c', '70–89': 'var(--warn)', '90–100': 'var(--ok)' };
const MODE: Record<string, string> = { off: 'Off', audit: 'Audit', readonly: 'Read-only', block: 'Block', report: 'Report', enforce: 'Enforce' };

/** Security & Compliance Dashboard: vulnerabilities, configuration, updates, encryption, privilege and USB. */
export function SecurityDashboardPage() {
  return (
    <DashboardPageFrame title="Security & Compliance Dashboard" icon="shield" path="/dashboards/security" sources={SOURCES} desc="Vulnerabilities, configuration, updates, encryption, administrator rights and USB devices.">
      <Content />
    </DashboardPageFrame>
  );
}

/** The policy for all devices and how many device groups have their own. The API does not say how many devices each one covers. */
const policyFacts = (policies: Policy[], to: string): Fact[] => {
  const all = policies.find((p) => p.groupId == null)?.settings.mode, groups = policies.filter((p) => p.groupId != null).length;
  return [{ label: 'Policy for all devices', value: all ? MODE[all] ?? fmt.label(all) : 'Not set', to }, { label: 'Device groups with their own policy', value: num(groups), to }];
};

function Content() {
  const { navigate } = useRouter();
  const { can } = useAuth();
  const ov = useSource('overview'), ex = useSource('executive'), vu = useSource('vuln'), se = useSource('security'), pa = useSource('patch');
  const bl = useSource('bitlocker'), pr = useSource('privilege'), us = useSource('usb'), sp = useSource('problems');
  const noAgents = 'No device with a Security Pack agent yet';
  return (
    <>
      {ex.data?.scoped && <p className="zqd-note">Your access is limited to part of the devices: figures about devices cover your devices only.</p>}
      <KpiGrid label="Security key figures">
        <ProblemsKpi from={sp} />
        <KpisOf from={vu} labels={['Open findings', 'Critical findings', 'High findings', 'Affected devices', 'Known exploited', 'Overdue findings']}>
          {(v) => [
            { label: 'Open findings', value: num(v.kpi.open), sub: `${num(v.kpi.cves)} different vulnerabilities · ${num(v.kpi.inProgress)} in progress`, to: '/vulnerabilities?tab=findings', info: 'Findings that are open or in progress on active devices. A finding is one vulnerability on one device.' },
            { label: 'Critical findings', value: num(v.kpi.critical), sub: 'open or in progress', to: '/vulnerabilities?tab=findings&severity=critical', tone: v.kpi.critical > 0 ? 'crit' : undefined, info: 'Open findings whose vulnerability is rated critical.' },
            { label: 'High findings', value: num(v.kpi.high), sub: 'open or in progress', to: '/vulnerabilities?tab=findings&severity=high', tone: v.kpi.high > 0 ? 'warn' : undefined, info: 'Open findings whose vulnerability is rated high.' },
            { label: 'Affected devices', value: num(v.kpi.affectedAssets), sub: `of ${plural(v.kpi.assets, 'device')}`, to: '/vulnerabilities', info: 'Different active devices with at least one open finding. This counts devices, not findings.' },
            { label: 'Known exploited', value: num(v.kpi.exploited), sub: 'open findings', to: '/vulnerabilities?tab=findings&kev=true', tone: v.kpi.exploited > 0 ? 'crit' : undefined, info: 'Open findings whose vulnerability is in the CISA list of exploited vulnerabilities, or that Microsoft reports as exploited.' },
            { label: 'Overdue findings', value: num(v.kpi.overdue), sub: `${num(v.kpi.unassigned)} open findings have no owner`, to: '/vulnerabilities?tab=findings&overdue=true', tone: v.kpi.overdue > 0 ? 'warn' : undefined, info: 'Open findings past their due date. The due date follows from the severity and the remediation times in the settings.' },
          ]}
        </KpisOf>
        {vu.access === 'ok' && <KpisOf from={ex} labels={['Fixed on time']}>{(d) => execCard(d, 'vuln_sla', 'Fixed on time', 'Of the findings fixed in the last 90 days: the share that was fixed before its due date.', '/vulnerabilities')}</KpisOf>}
        <KpisOf from={se} labels={['Compliant devices', 'Non-compliant devices']}>
          {(s) => {
            const assessed = s.kpi.devices - s.kpi.notAssessed, none = 'No device assessed yet';
            return [
              { label: 'Compliant devices', value: assessed > 0 ? num(s.kpi.compliant) : null, sub: `${pctText(pct(s.kpi.compliant, assessed))} of ${num(assessed)} assessed`, none, to: '/security?tab=devices', info: 'Assessed devices that fail no check of high severity in the default baseline.' },
              { label: 'Non-compliant devices', value: assessed > 0 ? num(assessed - s.kpi.compliant) : null, sub: `${num(s.kpi.failedHigh)} failed checks of high severity`, none, to: '/security?tab=devices', tone: assessed > s.kpi.compliant ? 'warn' : undefined, info: 'Assessed devices that fail at least one check of high severity in the default baseline. Devices without an assessment are not included.' },
            ];
          }}
        </KpisOf>
        {pa.access === 'ok' && <KpisOf from={ex} labels={['Patch compliance']}>{(d) => execCard(d, 'patch_compliance', 'Patch compliance', 'Share of the scanned devices that miss no critical or security update. Devices without a successful scan are not in the figure.', '/modules/patch?tab=devices')}</KpisOf>}
        <KpisOf from={bl} labels={['System drives protected']}>
          {(b) => [{ label: 'System drives protected', value: b.kpis.reporting > 0 ? pctText(pct(b.kpis.protected, b.kpis.reporting)) : null, sub: `${num(b.kpis.protected)} of ${num(b.kpis.reporting)} that report`, none: b.kpis.devices === 0 ? noAgents : 'No device has reported yet', to: '/security-pack/bitlocker', info: 'Share of the devices that report BitLocker whose system drive is protected. Devices that do not report are shown in the encryption card.' }]}
        </KpisOf>
      </KpiGrid>

      <Part title="Devices with security problems"><ProblemsCard from={sp} wide="full" /></Part>

      <Part title="Vulnerabilities">
        <SeverityCard from={vu} />
        <Widget title="Findings over time" from={vu} wide sub="Open findings per day, last 30 days; bars show new findings" info="Calculated from the dates on which each finding was first seen and fixed. False positives are left out.">
          {(v) => (v.trend.every((t) => t.open === 0 && t.opened === 0) ? <Nothing>No findings in 30 days.</Nothing> : <TrendArea unit="open findings" points={v.trend.map((t) => ({ label: new Date(`${t.day}T00:00:00`).toLocaleDateString(undefined, { day: 'numeric', month: 'short' }), total: t.open, added: t.opened }))} />)}
        </Widget>
        <Widget title="Age of open findings" from={vu} sub="Days since first seen" info="Time since the finding was first seen.">
          {(v) => <LinkedChart kind="column" unit="open findings" empty="No open findings." data={v.aging.map((a) => ({ key: a.bucket, label: a.bucket.replace(/ days?$/, '').replace(/^Over /, '> '), value: a.critical + a.high + a.medium + a.low }))} link={() => '/vulnerabilities?tab=findings&sort=age'} />}
        </Widget>
        <Widget title="Remediation" from={vu} to="/vulnerabilities" info="Work on the findings.">
          {(v) => <Facts rows={[
            { label: 'In progress', value: num(v.kpi.inProgress), to: '/vulnerabilities?tab=findings&status=in_progress' }, { label: 'Without an owner', value: num(v.kpi.unassigned), to: '/vulnerabilities?tab=findings&assignee=none' },
            { label: 'Fixed in 30 days', value: num(v.kpi.fixed30), hint: 'Also on devices retired since; the list has active devices, any date', to: '/vulnerabilities?tab=findings&status=fixed', tone: v.kpi.fixed30 ? 'ok' : undefined }, { label: 'Risk accepted', value: num(v.kpi.accepted), hint: 'Also on retired devices; the list has active devices', to: '/vulnerabilities?tab=findings&status=accepted' },
            { label: 'Average time to fix', value: v.kpi.fixed30 || v.kpi.mttrDays ? plural(v.kpi.mttrDays, 'day') : 'No data', hint: 'Findings fixed in the last 90 days' },
          ]} />}
        </Widget>
        <Widget title="Most affected devices" from={vu} to="/vulnerabilities" info="The ten devices with the highest risk score of a single finding.">
          {(v) => (v.topAssets.length === 0 ? <Nothing>No open findings.</Nothing> : <Facts rows={v.topAssets.slice(0, 7).map((a) => ({ label: a.hostname ?? 'Unnamed device', value: plural(a.open, 'finding'), to: can('assets.view') ? `/assets/${a.assetId}` : undefined }))} />)}
        </Widget>
      </Part>

      <Part title="Configuration, updates and controls">
        <Widget title="Security configuration" from={se} to="/security" sub={se.data?.lastEvaluation ? `Checked ${fmt.ago(se.data.lastEvaluation)}` : undefined} info="Devices per score against the default security baseline, from 0 to 100.">
          {(s) => <><LinkedChart kind="column" unit="devices" empty="No device assessed yet." data={s.distribution.map((b) => ({ key: b.bucket, label: b.bucket, value: b.count, color: BAND[b.bucket] }))} link={() => '/security?tab=devices'} />
            {s.kpi.devices > 0 && <p className="zqd-note">Average score {s.kpi.avgScore ?? 'not available'}. {num(s.kpi.notAssessed)} devices not assessed. {plural(s.exceptions, 'exception')} in force.</p>}</>}
        </Widget>
        <Widget title="Most failed checks" from={se} to="/security?tab=checks" wide sub="Devices that fail, checks of high severity first" info="Checks of the default baseline that fail on the most devices, high severity first.">
          {(s) => <LinkedChart kind="bar" unit="devices" empty="No failing checks." data={s.topFailing.slice(0, 8).map((r) => ({ key: r.rule, label: r.title, value: r.failing }))} link={(x) => `/security?tab=checks&rule=${encodeURIComponent(x.key)}`} />}
        </Widget>
        <PatchCard from={pa} />
        <ControlsCard from={ov} go={navigate} />
      </Part>

      <Part title="Encryption, administrator rights and USB">
        <Widget title="BitLocker" from={bl} to="/security-pack/bitlocker" sub="System drives" info="From devices with a Security Pack agent. Not reported means that the agent has sent no state of a system drive.">
          {(b) => (b.kpis.devices === 0 ? <Nothing>{noAgents}.</Nothing> : <>
            <LinkedChart kind="share" unit="devices" data={[
              { key: 'on', label: 'Protected', value: b.kpis.protected, color: 'var(--ok)' }, { key: 'enc', label: 'Encrypting', value: b.kpis.encrypting, color: 'var(--info)' },
              { key: 'off', label: 'Not protected', value: b.kpis.unprotected, color: 'var(--crit)' }, { key: 'none', label: 'Not reported', value: Math.max(0, b.kpis.devices - b.kpis.reporting), color: 'var(--line-strong)' },
            ]} link={() => '/security-pack/bitlocker'} />
            <Facts rows={[{ label: 'Protected without a stored recovery key', value: num(b.kpis.withoutKey), tone: b.kpis.withoutKey ? 'crit' : undefined }, { label: 'Without a ready TPM', value: num(b.kpis.noTpm), tone: b.kpis.noTpm ? 'warn' : undefined }, { label: 'With an error', value: num(b.kpis.errors), tone: b.kpis.errors ? 'crit' : undefined }, ...policyFacts(b.policies, '/security-pack/bitlocker?tab=policy')]} /></>)}
        </Widget>
        <UsbCard from={us} />
        <Widget title="USB activity" from={us} to="/security-pack/usb" info="USB storage seen on devices with a Security Pack agent.">
          {(u) => (u.kpis.devices === 0 ? <Nothing>{noAgents}.</Nothing> : <Facts rows={[
            { label: 'USB devices seen in 30 days', value: num(u.kpis.usbDevices), to: '/security-pack/usb?tab=devices' },
            { label: 'Blocked in 7 days', value: num(u.kpis.blocked), to: '/security-pack/usb?tab=activity' },
            { label: 'Files written in 7 days', value: num(u.kpis.files), to: '/security-pack/usb?tab=activity' },
            { label: 'Allowed devices (exceptions)', value: num(u.kpis.allowed), to: '/security-pack/usb?tab=allowed' },
          ]} />)}
        </Widget>
        <Widget title="Endpoint privilege" wide from={pr} to="/security-pack/privilege" info="Local administrator rights and elevations. There is no risk score: none has been defined.">
          {(p) => (p.kpis.devices === 0 ? <Nothing>{noAgents}.</Nothing> : <Facts rows={[
            { label: 'Administrators to remove', value: num(p.kpis.toRemove), hint: `on ${plural(p.kpis.devicesWithExtraAdmins, 'device')}`, to: '/security-pack/privilege?tab=admins', tone: p.kpis.toRemove ? 'warn' : undefined },
            { label: 'Requests waiting for approval', value: num(p.kpis.pending), to: '/security-pack/privilege?tab=requests', tone: p.kpis.pending ? 'warn' : undefined },
            { label: 'Administrator rights given for a while', value: num(p.kpis.grants), to: '/security-pack/privilege?tab=grants' },
            { label: 'Elevations in 7 days', value: num(p.kpis.elevations), hint: `${num(p.kpis.refused)} refused`, to: '/security-pack/privilege?tab=activity' },
            ...policyFacts(p.policies, '/security-pack/privilege?tab=policy'),
          ]} />)}
        </Widget>
      </Part>
      {vu.access === 'ok' && <p className="zqd-note no-print">Findings in detail: <Link to="/vulnerabilities">Vulnerability Management</Link>.</p>}
    </>
  );
}
