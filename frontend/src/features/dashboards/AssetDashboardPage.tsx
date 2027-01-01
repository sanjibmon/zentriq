import { useState, type Dispatch, type SetStateAction } from 'react';
import { Link } from '../../app/router';
import { fmt } from '../../components/ui';
import { useDepartments } from '../departments/Departments';
import { useLocations } from '../locations/Locations';
import './dashboards.css';
import { DashboardPageFrame, Facts, KpiGrid, KpisOf, LinkedChart, Nothing, num, Part, pct, pctText, plural, Widget } from './parts';
import { RecentSoftware, DepartmentCard, execCard, FacetCard, LocationCard, StagesCard, typeLabel } from './shared';
import type { Slice } from '../../components/charts';
import type { Params, SourceId, WebAppsSummary } from './sources';
import { useSource, type Used } from './store';

const SOURCES: SourceId[] = ['overview', 'lifecycle', 'warranty', 'recon', 'software', 'installedRows', 'softwareCategories', 'publishers', 'executive', 'sam', 'samProducts', 'webapps', 'ai'];
const NO_OWNER = '\u2026none', MORE_OWNERS = '\u2026more', OWNERS = 8;
/** The owners with the most applications, the others added up, and the applications without an owner: together all applications. */
const ownerSlices = (w: WebAppsSummary): Slice[] => [
  ...w.byOwner.slice(0, OWNERS).map((o) => ({ key: o.owner, label: o.owner, value: o.apps })),
  { key: MORE_OWNERS, label: `${num(Math.max(0, w.owners - OWNERS))} other owners`, value: w.byOwner.slice(OWNERS).reduce((n, o) => n + o.apps, 0) },
  { key: NO_OWNER, label: 'Without an owner', value: w.withoutOwner, color: 'var(--line-strong)' },
];
const QUALITY: Record<'high' | 'medium' | 'low', string> = { high: 'var(--ok)', medium: 'var(--warn)', low: 'var(--crit)' };

/** Asset Intelligence Dashboard: hardware life, software, licences, SaaS and the quality of the records. */
export function AssetDashboardPage() {
  return (
    <DashboardPageFrame title="Asset Intelligence Dashboard" icon="box" path="/dashboards/assets" sources={SOURCES} desc="Hardware life, software, licences, SaaS and the quality of the records.">
      <Content />
    </DashboardPageFrame>
  );
}

function Content() {
  const ov = useSource('overview'), lc = useSource('lifecycle'), wx = useSource('warranty'), rc = useSource('recon'), ex = useSource('executive');
  const cat = useSource('softwareCategories'), pub = useSource('publishers'), sam = useSource('sam'), prod = useSource('samProducts'), wa = useSource('webapps'), ai = useSource('ai');
  return (
    <>
      <KpiGrid label="Asset key figures">
        <KpisOf from={ov} labels={['IT assets', 'Software titles']}>
          {(o) => [
            { label: 'IT assets', value: num(o.kpi.assets), sub: `${num(o.kpi.servers)} servers · ${num(o.kpi.endpoints)} endpoints · ${num(o.kpi.virtual)} virtual`, to: '/assets', info: 'Devices with the status active. Virtual machines are also counted as servers or endpoints.' },
            { label: 'Software titles', value: num(o.kpi.softwareTitles), sub: plural(o.kpi.softwareInstalls, 'installation'), to: '/software', info: 'Different application names on active devices. This says nothing about licences.' },
          ]}
        </KpisOf>
        <KpisOf from={lc} labels={['Without an assigned person', 'Due for refresh']}>
          {(l) => [
            { label: 'Without an assigned person', value: l.total === 0 ? null : num(l.unassigned), sub: 'laptops, desktops and mobiles in use', none: 'No IT assets yet', to: '/lifecycle?tab=assets&stage=in_use', tone: l.unassigned ? 'warn' : undefined, info: 'Laptops, desktops and mobiles in the stage In use that nobody is assigned to. Shared devices can be marked as such in Asset Lifecycle and are then not counted.' },
            { label: 'Due for refresh', value: l.total === 0 ? null : num(l.refreshDue), sub: 'in use or in stock', none: 'No IT assets yet', to: '/lifecycle?tab=refresh', tone: l.refreshDue ? 'warn' : undefined, info: 'IT assets past their refresh age, or with an operating system that is out of support.' },
          ]}
        </KpisOf>
        {lc.access === 'ok' && <KpisOf from={ex} labels={['Under warranty']}>{(d) => execCard(d, 'warranty_coverage', 'Under warranty', 'Share of the IT assets in use or in stock whose warranty has not ended. Assets without warranty dates count as not covered.', '/lifecycle?tab=assets&warranty=active')}</KpisOf>}
        <KpisOf from={rc} labels={['Records to review']}>
          {(r) => [{ label: 'Records to review', value: num(r.counts.duplicates), sub: `${num(r.counts.unknown)} unidentified · ${num(r.counts.stale)} stale`, to: '/reconciliation', tone: r.counts.duplicates ? 'warn' : undefined, info: 'Possible duplicates and identity conflicts that wait for a decision. Conclusive duplicates are merged automatically and are not in this figure.' }]}
        </KpisOf>
        {sam.access === 'ok' && <KpisOf from={ex} labels={['Products with enough licences']}>{(d) => execCard(d, 'license_compliance', 'Products with enough licences', 'Products that need a licence and have enough of them for their use, of the products that can be measured. Products without a measured use are left out.', '/modules/licenses?tab=products', true)}</KpisOf>}
        <KpisOf from={sam} labels={['Unused licences']}>
          {(s) => [{ label: 'Unused licences', value: s.detail.licenses === 0 ? null : num(s.unusedUnits), sub: `${num(s.overLicensed)} over-licensed products`, none: 'No licences entered yet', to: '/modules/licenses?tab=products', info: 'Licences owned above the measured use, added over the products. Units can be devices, users or cores.' }]}
        </KpisOf>
        <KpisOf from={wa} labels={['SaaS applications']}>
          {(w) => [{ label: 'SaaS applications', value: num(w.apps), sub: w.discovery ? `${num(w.inUse30d)} in use in 30 days` : 'Web discovery is off: use is not measured', to: '/modules/webapps?tab=apps', info: 'Applications in the SaaS inventory. Use comes from web discovery on the devices, when it is on.' }]}
        </KpisOf>
        <KpisOf from={ai} labels={['AI applications']}>
          {(a) => [{ label: 'AI applications', value: num(a.applications), sub: `on ${plural(a.endpoints, 'device')} · ${num(a.running)} running`, to: '/ai-tools', info: 'Different AI applications found by inventory or on the network. Software development kits are not counted.' }]}
        </KpisOf>
      </KpiGrid>

      <Part title="Hardware">
        <FacetCard from={ov} title="Device types" prefix="Type" facetKey="type" rows={(o) => o.byType} label={typeLabel} info="Active devices per type, from discovery and inventory." />
        <StagesCard from={lc} />
        <Widget title="Warranty" from={wx} to="/lifecycle?tab=contracts" sub="IT assets in use or in stock" info="By the end date of the warranty. Unknown means that no warranty date is recorded.">
          {(w) => <LinkedChart kind="bar" unit="devices" empty="No IT assets in use or in stock." data={[
            { key: 'expired', label: 'Ended', value: w.expired, color: 'var(--crit)' }, { key: 'd30', label: 'Within 30 days', value: w.d30, color: '#e8590c' }, { key: 'd90', label: '31–90 days', value: w.d90, color: 'var(--warn)' },
            { key: 'd365', label: '3–12 months', value: w.d365, color: 'var(--ok)' }, { key: 'later', label: 'More than a year', value: w.later, color: '#2b8a3e' }, { key: 'none', label: 'Unknown', value: w.unknown, color: 'var(--line-strong)' },
          ]} link={(s) => `/lifecycle?tab=assets&warranty=${s.key === 'd30' || s.key === 'd90' ? 'expiring' : s.key === 'd365' || s.key === 'later' ? 'active' : s.key}`} />}
        </Widget>
        <DepartmentCard from={ov} />
        <LocationCard from={ov} />
        <Widget title="Value" from={lc} to="/lifecycle" info="Purchase and book value of the IT assets that are not disposed. Only assets with a purchase price are included.">
          {(l) => (l.withCost === 0 ? <Nothing>No purchase prices recorded yet.</Nothing> : <Facts rows={[
            { label: 'Purchase value', value: `${l.currency} ${num(Math.round(l.purchaseValue))}` }, { label: 'Book value today', value: `${l.currency} ${num(Math.round(l.bookValue))}` },
            { label: 'Assets with a price', value: `${num(l.withCost)} of ${num(l.total)}` }, { label: 'Without an asset tag', value: num(l.untagged) },
          ]} />)}
        </Widget>
      </Part>

      <Part title="Quality of the records">
        <Widget title="Waiting for a decision" from={rc} to="/reconciliation" info="Active devices from Asset Reconciliation.">
          {(r) => <Facts rows={[
            { label: 'Possible duplicates and conflicts', value: num(r.counts.duplicates), to: '/reconciliation', tone: r.counts.duplicates ? 'warn' : undefined },
            { label: 'Unidentified devices', value: num(r.counts.unknown), to: '/reconciliation?list=unknown', hint: 'Unknown type, or no name and no inventory' },
            { label: 'Stale records', value: num(r.counts.stale), to: '/reconciliation?list=stale', hint: `Not seen, or no inventory, for ${r.staleDays} days` },
          ]} />}
        </Widget>
        <Widget title="Record quality" from={rc} wide to="/reconciliation" info="Scores of Asset Reconciliation. Identification: how surely the device is known. Completeness: how much of the record is filled. Freshness: how recent the data is.">
          {(r) => <div className="zqd-tbl" role="group" aria-label="Table" tabIndex={0}><table><thead><tr><th>Score</th><th className="n">High</th><th className="n">Medium</th><th className="n">Low</th><th className="n">High share</th></tr></thead><tbody>
            {(['identification', 'completeness', 'freshness'] as const).map((k) => { const d = r.scores[k]; const share = pct(d.high, d.high + d.medium + d.low); return (
              <tr key={k}><td>{fmt.label(k)}</td>{(['high', 'medium', 'low'] as const).map((l) => <td key={l} className="n">{num(d[l])}</td>)}<td className="n"><span className="zqd-use" aria-hidden="true"><i style={{ width: `${share ?? 0}%`, background: QUALITY.high }} /></span>{pctText(share) ?? 'No data'}</td></tr>); })}
          </tbody></table></div>}
        </Widget>
      </Part>

      <Part title="Software">
        <SoftwareCard />
        <RecentSoftware />
        <Widget title="Publishers" from={pub} to="/reports/new?dataset=software_titles" more="Report" sub="10 with the most titles" info="Different applications per publisher, grouped by the report engine with your permissions. Applications without a publisher are left out.">
          {(p) => { const at = p.columns.findIndex((c) => c.key === 'count'); return <LinkedChart kind="bar" unit="titles" empty="No software inventory yet." data={p.rows.map((r) => ({ key: String(r[0]), label: String(r[0]), value: Number(r[at] ?? 0) }))} link={(s) => `/software?q=${encodeURIComponent(s.key)}`} />; }}
        </Widget>
        <Widget title="Software categories" wide from={cat} to="/software" info="Different applications per category. Zentriq assigns the category.">
          {(c) => <LinkedChart kind="bar" unit="titles" empty="No software inventory yet." data={[...c].sort((a, b) => b.products - a.products).slice(0, 10).map((x) => ({ key: x.category, label: x.label, value: x.products }))} />}
        </Widget>
      </Part>

      <Part title="Licences and SaaS">
        <Widget title="Licence position" from={sam} to="/modules/licenses?tab=products" info="Products that need a licence and are in use or owned. Not measured: concurrent use cannot be measured, so Zentriq does not judge it.">
          {(s) => <LinkedChart kind="share" unit="products" empty="No product is tracked yet." data={[
            { key: 'compliant', label: 'Enough licences', value: s.compliant - s.overLicensed, color: 'var(--ok)' }, { key: 'over_licensed', label: 'More than needed', value: s.overLicensed, color: 'var(--info)' },
            { key: 'shortfall', label: 'Short of licences', value: s.shortfall, color: 'var(--warn)' }, { key: 'unlicensed', label: 'Without a licence', value: s.unlicensed, color: 'var(--crit)' }, { key: 'not_measured', label: 'Not measured', value: s.notMeasured, color: 'var(--line-strong)' },
          ]} link={(x) => `/modules/licenses?tab=products&status=${x.key}`} />}
        </Widget>
        <Widget title="Licence use by product" from={prod} wide to="/modules/licenses?tab=products" sub="Highest use first" info="Measured use against the licences owned. There is no total, because products count devices, users or cores. Products without a limit, without licences or without a measured use are left out.">
          {(list) => {
            const rows = list.filter((p) => p.needsLicense && !p.unlimited && p.entitled > 0 && p.consumed != null).map((p) => ({ p, use: (p.consumed! / p.entitled) * 100 })).sort((a, b) => b.use - a.use);
            return rows.length === 0 ? <Nothing>No product with both licences and a measured use.</Nothing> : <><div className="zqd-tbl" role="group" aria-label="Table" tabIndex={0}><table><thead><tr><th>Product</th><th className="n">Used</th><th className="n">Owned</th><th className="n">Free</th><th className="n">Use</th></tr></thead><tbody>
              {rows.slice(0, 8).map(({ p, use }) => <tr key={p.id}><td><Link to={`/modules/licenses/products/${p.id}`}>{p.name}</Link></td><td className="n">{num(p.consumed!)}</td><td className="n">{num(p.entitled)} {UNIT[p.metric] ?? ''}</td><td className="n">{num(Math.max(0, p.entitled - p.consumed!))}</td>
                <td className="n"><span className={`zqd-use${use > 100 ? ' over' : ''}`} aria-hidden="true"><i style={{ width: `${Math.min(100, use)}%` }} /></span>{Math.round(use)}%</td></tr>)}
            </tbody></table></div>{rows.length > 8 && <p className="zqd-note">{num(rows.length - 8)} more products.</p>}</>;
          }}
        </Widget>
        <Widget title="Licence records" from={sam} to="/modules/licenses?tab=licenses" info="Active licence records, and Microsoft 365 licences when a connection is set up.">
          {(s) => <Facts rows={[
            { label: 'Active records', value: num(s.detail.licenses), hint: `${num(s.detail.subscriptions)} subscriptions · ${num(s.detail.perpetual)} perpetual`, to: '/modules/licenses?tab=licenses' },
            { label: `Ending in ${s.expiryDays} days`, value: num(s.detail.expiring30), to: '/modules/licenses?tab=licenses&filter=expiring', tone: s.detail.expiring30 ? 'warn' : undefined },
            { label: 'Ended', value: num(s.detail.expired), to: '/modules/licenses?tab=licenses&filter=expired', tone: s.detail.expired ? 'crit' : undefined },
            { label: 'Microsoft 365 licences', value: s.detail.cloudConnections === 0 ? 'Not connected' : `${num(s.detail.cloudAssigned)} of ${num(s.detail.cloudAvailable)} assigned`, to: '/modules/licenses?tab=cloud' },
          ]} />}
        </Widget>
        <Widget title="SaaS accounts and risks" from={wa} to="/modules/webapps?tab=accounts" info="From the SaaS inventory and the accounts imported or detected there.">
          {(w) => <Facts rows={[
            { label: 'Accounts', value: num(w.accounts), hint: 'Active or invited; the list also has the others', to: '/modules/webapps?tab=accounts' }, { label: 'Accounts of people who left', value: num(w.orphaned), to: '/modules/webapps?tab=accounts&filter=orphaned', tone: w.orphaned ? 'crit' : undefined },
            { label: 'Inactive accounts', value: num(w.inactive), hint: `No sign-in for ${w.inactiveDays} days`, to: '/modules/webapps?tab=accounts&filter=inactive', tone: w.inactive ? 'warn' : undefined },
            { label: 'Not approved but in use', value: w.discovery ? num(w.unsanctionedInUse) : 'Not measured', hint: 'In 7 days; the list also has applications to review', to: '/modules/webapps?tab=apps&filter=shadow', tone: w.discovery && w.unsanctionedInUse ? 'warn' : undefined }, { label: 'New, to review', value: num(w.byStatus.review ?? 0), to: '/modules/webapps?tab=apps' },
          ]} />}
        </Widget>
        <Widget title="SaaS applications by owner" from={wa} to="/modules/webapps?tab=apps" sub={wa.data ? `${plural(wa.data.owners, 'owner')} · ${num(wa.data.withoutOwner)} without an owner` : undefined} info="Every application in the SaaS inventory counts once, under the owner entered there. Names that differ only in capitals or spaces count as one owner. Applications that only have a department count as without an owner.">
          {(w) => <LinkedChart kind="bar" unit="applications" empty="No SaaS applications yet." data={ownerSlices(w)} link={(s) => (s.key === NO_OWNER ? '/modules/webapps?tab=apps&filter=noowner' : s.key === MORE_OWNERS ? null : `/modules/webapps?tab=apps&owner=${encodeURIComponent(s.key)}`)} />}
        </Widget>
        <Widget title="Most used SaaS applications" wide="full" from={wa} to="/modules/webapps?tab=apps" sub="People in 30 days" info="People whose devices opened the application in the last 30 days, from web discovery.">
          {(w) => (!w.discovery ? <Nothing>Web discovery is off, so use is not measured.</Nothing> : <LinkedChart kind="bar" unit="people" empty="No use seen in 30 days." data={w.top.map((t) => ({ key: t.id, label: t.name, value: t.users }))} link={(s) => `/modules/webapps/${s.key}`} />)}
        </Widget>
      </Part>
    </>
  );
}
const UNIT: Record<string, string> = { device: 'devices', user: 'users', core: 'cores', site: 'sites', account: 'accounts' };

/** The software list with the filters that its API has. The limits are applied by the server, in the database. */
function SoftwareCard() {
  const [f, setF] = useState<Params>({});
  const from = useSource('software', f);
  // The filter lists need a request each: only when the card is shown.
  return from.access === 'ok' ? <FilteredSoftware f={f} setF={setF} from={from} /> : null;
}

function FilteredSoftware({ f, setF, from }: { f: Params; setF: Dispatch<SetStateAction<Params>>; from: Used<'software'> }) {
  const deps = useDepartments(), locs = useLocations();
  const set = (k: 'department' | 'location' | 'os') => (e: { target: { value: string } }) => setF((x) => ({ ...x, [k]: e.target.value || undefined }));
  const filtered = f.department || f.location || f.os;
  return (
    <Widget title="Installed software" from={from} wide to="/software" sub="By number of devices" info="Applications on active devices and the number of versions in use. The filters are applied by the server."
      top={<div className="zqd-filters no-print">
        <label>Department <select className="in sm" value={f.department ?? ''} onChange={set('department')}><option value="">All</option><option value="none">Unassigned</option>{deps.data?.items.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}</select></label>
        <label>Location <select className="in sm" value={f.location ?? ''} onChange={set('location')}><option value="">All</option><option value="none">Unassigned</option>{locs.data?.items.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}</select></label>
        <label>Platform <select className="in sm" value={f.os ?? ''} onChange={set('os')}><option value="">All</option><option value="windows">Windows</option><option value="linux">Linux</option><option value="macos">macOS</option></select></label>
      </div>}>
      {(s) => (s.items.length === 0
        ? <Nothing>{filtered ? <>No software matches these filters. <button type="button" className="link" onClick={() => setF({})}>Show all</button></> : 'No software inventory yet.'}</Nothing>
        : <><div className="zqd-tbl" role="group" aria-label="Table" tabIndex={0}><table><thead><tr><th>Application</th><th>Publisher</th><th className="n">Devices</th><th className="n">Versions</th></tr></thead><tbody>
          {s.items.map((r) => <tr key={r.name}><td><Link to={`/software?q=${encodeURIComponent(r.name)}`}>{r.name}</Link></td><td>{r.publisher ?? '—'}</td><td className="n">{num(r.installs)}</td><td className="n">{num(r.versions)}</td></tr>)}
        </tbody></table></div><p className="zqd-note">{plural(s.total, 'application')}{filtered ? ` ${s.total === 1 ? 'matches' : 'match'} these filters` : ''}.</p></>)}
    </Widget>
  );
}
