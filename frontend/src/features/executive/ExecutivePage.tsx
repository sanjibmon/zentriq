import { useState, type MouseEvent, type ReactNode } from 'react';
import { useSticky } from '../../app/sticky';
import { api } from '../../api/client';
import { useAuth } from '../../app/auth';
import { useRouter } from '../../app/router';
import { useApi } from '../../app/useApi';
import { useConfirm } from '../../components/Confirm';
import { Check, Field, Fields } from '../../components/Form';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { Callout, ErrorBox, fmt, Loading, PageHead, Pill, type Tone } from '../../components/ui';
import { errText } from '../deployment/types';

type Unit = '%' | 'count' | 'days' | 'money' | 'score';
type Status = 'met' | 'close' | 'behind' | 'none';
interface Goal { target: number; dueDate: string | null; owner: string | null; note: string | null; updatedAt: string; updatedBy: string | null }
export interface Kpi {
  key: string; label: string; area: string; unit: Unit; higherIsBetter: boolean; description: string; link: string; value: number | null; detail: string | null;
  currency: string | null; goal: Goal | null; status: Status; overdue: boolean; trend: { month: string; value: number | null }[]; monthAgo: number | null;
}
interface LayoutItem { key: string; wide: boolean; chart: ChartStyle }
type ChartStyle = 'line' | 'bar' | 'number';
interface Layout { groupByArea: boolean; months: 3 | 6 | 12; items: LayoutItem[]; seen: string[] }
interface ExecData {
  asOf: string; scoped: boolean; areas: string[]; kpis: Kpi[]; hidden: number; layout: Layout; customized: boolean;
  settings: { monthlyEmail: boolean; recipients: string[]; lastSent: string | null } | null;
}

const STATUS: Record<Status, [string, Tone]> = { met: ['Met', 'ok'], close: ['Close', 'warn'], behind: ['Behind', 'crit'], none: ['No Goal', ''] };

export function formatKpi(v: number | null | undefined, unit: Unit, currency?: string | null): string {
  if (v == null) return '—';
  switch (unit) {
    case '%': return `${(Math.round(v * 10) / 10).toLocaleString()} %`;
    case 'score': return Math.round(v).toLocaleString();
    case 'days': return `${(Math.round(v * 10) / 10).toLocaleString()} d`;
    case 'money': return `${currency ? `${currency} ` : ''}${Math.round(v).toLocaleString()}`;
    default: return Math.round(v).toLocaleString();
  }
}

const monthLabel = (m: string) => { const [y, mo] = m.split('-').map(Number); return new Date(y!, (mo ?? 1) - 1, 1).toLocaleDateString(undefined, { month: 'short', year: '2-digit' }); };

/** The points of a figure's trend: the last value of each of the last <months> months, then today's. */
function points(k: Kpi, months: number): { label: string; value: number }[] {
  const pts = k.trend.slice(-months).filter((p) => p.value != null).map((p) => ({ label: monthLabel(p.month), value: p.value as number }));
  if (k.value != null) pts.push({ label: 'Today', value: k.value });
  return pts;
}

/** Executive Summary (build 164; customizable and interactive from build 167): key figures with goals and trends. */
export function ExecutivePage() {
  const { can } = useAuth();
  const { navigate } = useRouter();
  const [tick, setTick] = useState(0);
  const [msg, setMsg] = useState<string | null>(null);
  const [goalFor, setGoalFor] = useState<Kpi | null>(null);
  const [detail, setDetail] = useState<Kpi | null>(null);
  const [mail, setMail] = useState(false);
  const [customize, setCustomize] = useState(false);
  const [status, setStatus] = useSticky<Status | ''>('ExecutivePage.status', '');
  const [area, setArea] = useSticky('ExecutivePage.area', '');
  const data = useApi(() => api.get<ExecData>('/executive'), [tick]);
  const d = data.data;
  const canGoal = can('settings.manage') && !d?.scoped;
  const done = (t: string) => { setMsg(t); setGoalFor(null); setMail(false); setCustomize(false); setDetail(null); setTick((x) => x + 1); };

  const layout = d?.layout;
  const byKey = new Map((d?.kpis ?? []).map((k) => [k.key, k]));
  // Figures in the user's order (only those the user may see), then the visible subset after the filters.
  const shown = (layout?.items ?? []).filter((i) => byKey.has(i.key)).map((i) => ({ item: i, k: byKey.get(i.key)! }));
  const counts = { met: 0, close: 0, behind: 0, none: 0 } as Record<Status, number>;
  for (const x of shown) counts[x.k.status]++;
  const visible = shown.filter((x) => (!status || x.k.status === status) && (!area || x.k.area === area));
  const groups = layout?.groupByArea ? (d?.areas ?? []).map((a) => ({ title: a, list: visible.filter((x) => x.k.area === a) })) : [{ title: '', list: visible }];

  const chip = (on: boolean, label: ReactNode, onClick: () => void, dot?: string) =>
    <button className={`ex-chip ${on ? 'on' : ''}`} aria-pressed={on} onClick={onClick}>{dot && <span className={`ex-dot ${dot}`} />}{label}</button>;

  return (
    <>
      <PageHead title="Executive Summary" icon="target"
        actions={<>
          {d && <button className="btn" onClick={() => setCustomize(true)}><Icon name="sliders" size={13} /> Customize</button>}
          {canGoal && <button className="btn" onClick={() => setMail(true)}><Icon name="mail" size={13} /> E-mail</button>}
          <button className="btn" onClick={() => window.print()}><Icon name="report" size={13} /> Print / PDF</button>
        </>} />
      <div className="ex-print-head">
        <h1>Executive Summary</h1>
        <div>{new Date().toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: 'numeric' })}</div>
      </div>
      <ErrorBox error={data.error} />
      {msg && <Callout tone="info" icon="info">{msg}</Callout>}
      {d?.scoped && <Callout tone="info" icon="info">Your access is limited to part of the devices, so these figures are for your devices only. Goals and trends are for the whole organisation and are not shown.</Callout>}
      {!d ? <Loading /> : d.kpis.length === 0 ? <Callout tone="info" icon="info">No figure is available: they come from modules your licence includes and that you may view.</Callout> : <>
        <div className="ex-toolbar no-print">
          <div className="ex-chips" role="group" aria-label="Goal status">
            {chip(!status, <><b>{shown.length}</b> All</>, () => setStatus(''))}
            {chip(status === 'met', <><b>{counts.met}</b> Met</>, () => setStatus(status === 'met' ? '' : 'met'), 'ok')}
            {chip(status === 'close', <><b>{counts.close}</b> Close</>, () => setStatus(status === 'close' ? '' : 'close'), 'warn')}
            {chip(status === 'behind', <><b>{counts.behind}</b> Behind</>, () => setStatus(status === 'behind' ? '' : 'behind'), 'crit')}
            {chip(status === 'none', <><b>{counts.none}</b> No Goal</>, () => setStatus(status === 'none' ? '' : 'none'))}
          </div>
          <select className="in sm" aria-label="Area" value={area} onChange={(e) => setArea(e.target.value)}>
            <option value="">All areas</option>
            {d.areas.map((a) => <option key={a} value={a}>{a}</option>)}
          </select>
          <span className="faint" style={{ marginLeft: 'auto', fontSize: 12 }}>As of {fmt.ago(d.asOf)} · trend of {layout!.months} months</span>
        </div>
        {visible.length === 0 && <Callout tone="info" icon="info">No figure matches the filter. <button className="link" onClick={() => { setStatus(''); setArea(''); }}>Show all</button></Callout>}
        {groups.map((g) => g.list.length === 0 ? null : (
          <section key={g.title || 'all'} className="ex-area">
            {g.title && <h2>{g.title}</h2>}
            <div className="ex-grid">
              {g.list.map(({ item, k }) => <KpiCard key={k.key} k={k} item={item} months={layout!.months} canGoal={canGoal}
                onGoal={() => setGoalFor(k)} onOpen={() => navigate(k.link)} onDetail={() => setDetail(k)} />)}
            </div>
          </section>
        ))}
        {d.hidden > 0 && <small className="faint no-print">{d.hidden} more figure(s) belong to modules that are not licensed or that you may not view.</small>}
      </>}
      {detail && <DetailDialog k={detail} canGoal={canGoal} onClose={() => setDetail(null)} onGoal={() => { setGoalFor(detail); setDetail(null); }} onOpen={() => navigate(detail.link)} />}
      {goalFor && <GoalDialog k={goalFor} onClose={() => setGoalFor(null)} onDone={done} />}
      {mail && d?.settings && <MailDialog settings={d.settings} onClose={() => setMail(false)} onDone={done} />}
      {customize && d && <CustomizeDialog data={d} onClose={() => setCustomize(false)} onDone={done} />}
    </>
  );
}

function Change({ k }: { k: Kpi }) {
  const change = k.value != null && k.monthAgo != null ? k.value - k.monthAgo : null;
  const better = change == null || change === 0 ? null : (change > 0) === k.higherIsBetter;
  return <span className={better == null ? 'faint' : better ? 'ex-good' : 'ex-bad'}>
    {change == null ? 'No value 30 days ago yet' : change === 0 ? 'Same as 30 days ago'
      : `${change > 0 ? '▲' : '▼'} ${formatKpi(Math.abs(change), k.unit === '%' ? '%' : k.unit, k.currency).replace(' %', ' pts')} in 30 days`}
  </span>;
}

function KpiCard({ k, item, months, canGoal, onGoal, onOpen, onDetail }: {
  k: Kpi; item: LayoutItem; months: number; canGoal: boolean; onGoal: () => void; onOpen: () => void; onDetail: () => void;
}) {
  const [label, tone] = STATUS[k.status];
  return (
    <div className={`ex-card st-${k.status} ${item.wide ? 'wide' : ''}`}>
      <div className="ex-card-top">
        <button className="ex-name" onClick={onOpen} title={`Open the list: ${k.description}`}>{k.label}</button>
        <span style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
          {k.goal && <Pill tone={tone}>{k.overdue ? 'Overdue' : label}</Pill>}
          <button className="ex-icon no-print" onClick={onDetail} aria-label={`Details of ${k.label}`} title="Details and the full trend"><Icon name="eye" size={13} /></button>
        </span>
      </div>
      <button className="ex-value-btn" onClick={onDetail} title="Details and the full trend">
        <span className="ex-value">{formatKpi(k.value, k.unit, k.currency)}</span>
      </button>
      <div className="ex-detail">{k.detail ?? ' '}</div>
      {item.chart !== 'number' && <KpiChart k={k} months={months} style={item.chart} height={item.wide ? 70 : 44} />}
      <div className="ex-foot"><Change k={k} /></div>
      <div className="ex-goal">
        {k.goal
          ? <span>Goal {k.higherIsBetter ? '≥' : '≤'} <b>{formatKpi(k.goal.target, k.unit, k.currency)}</b>{k.goal.dueDate ? ` by ${fmt.date(k.goal.dueDate)}` : ''}{k.goal.owner ? <> · {k.goal.owner}</> : null}</span>
          : <span className="faint">No goal</span>}
        {canGoal && <button className="btn sm ghost no-print" onClick={onGoal}><Icon name="edit" size={12} /> {k.goal ? 'Edit' : 'Set Goal'}</button>}
      </div>
    </div>
  );
}

/** The trend as a line or columns, with the goal as a dashed line; hovering shows the month and value. */
function KpiChart({ k, months, style, height, axis }: { k: Kpi; months: number; style: 'line' | 'bar'; height: number; axis?: boolean }) {
  const [hover, setHover] = useState<number | null>(null);
  const pts = points(k, months);
  if (pts.length < 2) return <div className="ex-spark empty" style={{ height }}>Trend appears after a few days</div>;
  const goal = k.goal?.target;
  const vals = pts.map((p) => p.value);
  const all = goal != null ? [...vals, goal] : vals;
  let min = Math.min(...all), max = Math.max(...all);
  if (style === 'bar') min = Math.min(0, min);
  const span = max - min || 1;
  const W = 300, H = height, padL = axis ? 44 : 0, padB = axis ? 18 : 0, top = 6;
  const iw = W - padL, ih = H - padB - top;
  const step = iw / pts.length;
  const x = (i: number) => style === 'bar' ? padL + step * i + step / 2 : padL + (i / (pts.length - 1)) * iw;
  const y = (v: number) => top + ih - ((v - min) / span) * ih;
  const onMove = (e: MouseEvent<SVGSVGElement>) => {
    const r = e.currentTarget.getBoundingClientRect();
    const px = ((e.clientX - r.left) / r.width) * W;
    const i = style === 'bar' ? Math.floor((px - padL) / step) : Math.round(((px - padL) / iw) * (pts.length - 1));
    setHover(Math.max(0, Math.min(pts.length - 1, i)));
  };
  const h = hover != null ? pts[hover]! : null;
  return (
    <div className="ex-chart" style={{ height }}>
      <svg viewBox={`0 0 ${W} ${H}`} preserveAspectRatio="none" role="img" aria-label={`Trend of ${k.label}`} onMouseMove={onMove} onMouseLeave={() => setHover(null)}>
        {axis && [max, (max + min) / 2, min].map((v, i) => <g key={i}>
          <line x1={padL} x2={W} y1={y(v)} y2={y(v)} className="ex-grid-line" />
          <text x={padL - 4} y={y(v) + 3} textAnchor="end" className="ex-axis">{formatKpi(v, k.unit, null)}</text>
        </g>)}
        {axis && pts.map((p, i) => (pts.length <= 8 || i % 2 === 0 || i === pts.length - 1) && <text key={i} x={x(i)} y={H - 4} textAnchor="middle" className="ex-axis">{p.label}</text>)}
        {goal != null && <line x1={padL} x2={W} y1={y(goal)} y2={y(goal)} className="ex-spark-goal" />}
        {style === 'line'
          ? <><polyline points={pts.map((p, i) => `${x(i)},${y(p.value)}`).join(' ')} className="ex-spark-line" />
            <circle cx={x(pts.length - 1)} cy={y(vals[vals.length - 1]!)} r={2.8} className="ex-spark-dot" /></>
          : pts.map((p, i) => <rect key={i} x={x(i) - step * 0.34} width={step * 0.68} y={Math.min(y(p.value), y(Math.max(min, 0)))}
              height={Math.max(1, Math.abs(y(Math.max(min, 0)) - y(p.value)))} className={`ex-bar ${hover === i ? 'on' : ''} ${i === pts.length - 1 ? 'now' : ''}`} rx={1.5} />)}
        {h && style === 'line' && <><line x1={x(hover!)} x2={x(hover!)} y1={top} y2={top + ih} className="ex-hover-line" /><circle cx={x(hover!)} cy={y(h.value)} r={3.5} className="ex-spark-dot" /></>}
      </svg>
      {h && <div className="ex-tip" style={{ left: `${(x(hover!) / W) * 100}%` }}>
        <b>{formatKpi(h.value, k.unit, k.currency)}</b> <span>{h.label}</span>
        {goal != null && <span className="faint"> · goal {formatKpi(goal, k.unit, k.currency)}</span>}
      </div>}
    </div>
  );
}

function DetailDialog({ k, canGoal, onClose, onGoal, onOpen }: { k: Kpi; canGoal: boolean; onClose: () => void; onGoal: () => void; onOpen: () => void }) {
  const [style, setStyle] = useState<'line' | 'bar'>('line');
  const [label, tone] = STATUS[k.status];
  const pts = points(k, 12);
  const best = pts.length ? pts.reduce((a, p) => ((k.higherIsBetter ? p.value > a.value : p.value < a.value) ? p : a), pts[0]!) : null;
  return (
    <Modal title={k.label} wide onClose={onClose}
      footer={<>
        {canGoal && <button className="btn" style={{ marginRight: 'auto' }} onClick={onGoal}><Icon name="edit" size={13} /> {k.goal ? 'Edit Goal' : 'Set Goal'}</button>}
        <button className="btn" onClick={onClose}>Close</button>
        <button className="btn primary" onClick={onOpen}>Open the List</button>
      </>}>
      <div className="form-v">
        <p className="faint" style={{ margin: 0 }}>{k.description} {k.higherIsBetter ? 'Higher is better.' : 'Lower is better.'}</p>
        <div className="ex-detail-kpis">
          <div><small>Now</small><b>{formatKpi(k.value, k.unit, k.currency)}</b><span className="faint">{k.detail}</span></div>
          <div><small>Goal</small><b>{k.goal ? `${k.higherIsBetter ? '≥' : '≤'} ${formatKpi(k.goal.target, k.unit, k.currency)}` : '—'}</b>
            <span>{k.goal ? <Pill tone={tone}>{k.overdue ? 'Overdue' : label}</Pill> : <span className="faint">No goal</span>}{k.goal?.dueDate ? <span className="faint"> by {fmt.date(k.goal.dueDate)}</span> : null}</span></div>
          <div><small>30 days</small><b><Change k={k} /></b><span className="faint">{k.monthAgo != null ? `was ${formatKpi(k.monthAgo, k.unit, k.currency)}` : ''}</span></div>
          <div><small>Best in 12 months</small><b>{best ? formatKpi(best.value, k.unit, k.currency) : '—'}</b><span className="faint">{best?.label}</span></div>
        </div>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
          <b style={{ fontSize: 13 }}>Trend, 12 months</b>
          <span className="seg" role="group" aria-label="Chart style">
            <button className={style === 'line' ? 'on' : ''} onClick={() => setStyle('line')}>Line</button>
            <button className={style === 'bar' ? 'on' : ''} onClick={() => setStyle('bar')}>Columns</button>
          </span>
        </div>
        <KpiChart k={k} months={12} style={style} height={200} axis />
        {k.goal?.owner || k.goal?.note ? <small className="faint">{k.goal.owner ? `Owner: ${k.goal.owner}. ` : ''}{k.goal.note ?? ''}</small> : null}
      </div>
    </Modal>
  );
}

/** Which figures, in which order, how wide and drawn how; grouped by area or one grid; months of trend. Saved for the user. */
function CustomizeDialog({ data, onClose, onDone }: { data: ExecData; onClose: () => void; onDone: (t: string) => void }) {
  const byKey = new Map(data.kpis.map((k) => [k.key, k]));
  const visible = new Set(data.layout.items.map((i) => i.key));
  const initial = [
    ...data.layout.items.filter((i) => byKey.has(i.key)).map((i) => ({ ...i, on: true })),
    ...data.kpis.filter((k) => !visible.has(k.key)).map((k) => ({ key: k.key, wide: false, chart: 'line' as ChartStyle, on: false })),
  ];
  const [items, setItems] = useState(initial);
  const [group, setGroup] = useState(data.layout.groupByArea);
  const [months, setMonths] = useState<3 | 6 | 12>(data.layout.months);
  const [drag, setDrag] = useState<number | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const move = (from: number, to: number) => setItems((xs) => {
    if (to < 0 || to >= xs.length) return xs;
    const c = [...xs]; const [x] = c.splice(from, 1); c.splice(to, 0, x!); return c;
  });
  const set = (i: number, p: Partial<(typeof items)[number]>) => setItems((xs) => xs.map((x, j) => (j === i ? { ...x, ...p } : x)));
  // Figures of modules the user cannot see keep their place in the saved layout.
  const others = data.layout.items.filter((i) => !byKey.has(i.key));
  async function save() {
    setBusy(true); setErr(null);
    try {
      const r = await api.put<{ message: string }>('/executive/layout', {
        groupByArea: group, months, seen: data.layout.seen,
        items: [...items.filter((x) => x.on).map(({ key, wide, chart }) => ({ key, wide, chart })), ...others],
      });
      onDone(r.message);
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  async function reset() {
    setBusy(true); setErr(null);
    try { onDone((await api.del<{ message: string }>('/executive/layout')).message); } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal title="Customize the Executive Summary" wide onClose={onClose}
      footer={<>
        <button className="btn" style={{ marginRight: 'auto' }} disabled={busy || !data.customized} onClick={() => void reset()}>Reset to Default</button>
        <button className="btn" onClick={onClose}>Cancel</button>
        <button className="btn primary" disabled={busy || !items.some((x) => x.on)} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
      </>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        <small className="muted">Tick the figures you want, drag them (or use the arrows) to change the order, make important ones wide and choose how each trend is drawn. Saved for your account only.</small>
        <div style={{ display: 'flex', gap: 16, flexWrap: 'wrap', alignItems: 'center' }}>
          <Check checked={group} onChange={setGroup}>Group by area</Check>
          <label className="check-inline">Trend of
            <select className="in sm" value={months} onChange={(e) => setMonths(Number(e.target.value) as 3 | 6 | 12)} style={{ marginLeft: 6 }}>
              <option value={3}>3 months</option><option value={6}>6 months</option><option value={12}>12 months</option>
            </select>
          </label>
        </div>
        <ul className="cz-list">
          {items.map((it, i) => {
            const k = byKey.get(it.key)!;
            return (
              <li key={it.key} draggable onDragStart={() => setDrag(i)} onDragOver={(e) => e.preventDefault()} onDrop={() => { if (drag != null) move(drag, i); setDrag(null); }} className={it.on ? '' : 'off'}>
                <span className="grip" aria-hidden="true">⋮⋮</span>
                <label className="row-check" style={{ flex: 1 }}>
                  <input type="checkbox" checked={it.on} onChange={(e) => set(i, { on: e.target.checked })} />
                  <span><b>{k.label}</b> <small className="faint">· {k.area}</small><br /><small className="muted">{k.description}</small></span>
                </label>
                <select className="in sm" aria-label={`Chart for ${k.label}`} value={it.chart} disabled={!it.on} onChange={(e) => set(i, { chart: e.target.value as ChartStyle })}>
                  <option value="line">Line</option><option value="bar">Columns</option><option value="number">Number only</option>
                </select>
                <label className="row-check" title="Wide: spans two columns with a taller chart"><input type="checkbox" checked={it.wide} disabled={!it.on} onChange={(e) => set(i, { wide: e.target.checked })} /> Wide</label>
                <button type="button" className="btn sm" aria-label={`Move ${k.label} up`} disabled={i === 0} onClick={() => move(i, i - 1)}>↑</button>
                <button type="button" className="btn sm" aria-label={`Move ${k.label} down`} disabled={i === items.length - 1} onClick={() => move(i, i + 1)}>↓</button>
              </li>
            );
          })}
        </ul>
      </div>
    </Modal>
  );
}

function GoalDialog({ k, onClose, onDone }: { k: Kpi; onClose: () => void; onDone: (t: string) => void }) {
  const confirm = useConfirm();
  const [f, setF] = useState({ target: k.goal?.target != null ? String(k.goal.target) : '', dueDate: k.goal?.dueDate ?? '', owner: k.goal?.owner ?? '', note: k.goal?.note ?? '' });
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = <K extends keyof typeof f>(key: K, v: (typeof f)[K]) => setF((p) => ({ ...p, [key]: v }));
  const unitHint = k.unit === '%' ? 'A percentage, 0–100.' : k.unit === 'score' ? 'A score, 0–100.' : k.unit === 'days' ? 'Days.' : k.unit === 'money' ? `Amount${k.currency ? ` in ${k.currency}` : ''}.` : 'A number.';
  async function save() {
    setBusy(true); setErr(null);
    try {
      onDone((await api.put<{ message: string }>(`/executive/goals/${k.key}`, { target: Number(f.target), dueDate: f.dueDate || null, owner: f.owner || null, note: f.note || null })).message);
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  async function remove() {
    if (!(await confirm({ title: 'Remove the Goal?', confirmLabel: 'Remove', danger: true, message: `${k.label} keeps being measured, without a goal.` }))) return;
    try { await api.del(`/executive/goals/${k.key}`); onDone('Goal removed.'); } catch (e) { setErr(errText(e)); }
  }
  return (
    <Modal title={`Goal: ${k.label}`} onClose={onClose}
      footer={<>
        {k.goal && <button className="btn" style={{ marginRight: 'auto' }} onClick={() => void remove()}>Remove Goal</button>}
        <button className="btn" onClick={onClose}>Cancel</button>
        <button className="btn primary" disabled={busy || f.target.trim() === '' || Number.isNaN(Number(f.target))} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
      </>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        <p className="faint">{k.description} Now: <b>{formatKpi(k.value, k.unit, k.currency)}</b>. {k.higherIsBetter ? 'Higher is better.' : 'Lower is better.'}</p>
        <Fields>
          <Field label={k.higherIsBetter ? 'At least' : 'At most'} required hint={unitHint}>
            <input className="in" type="number" step="any" min={0} max={k.unit === '%' || k.unit === 'score' ? 100 : undefined} autoFocus value={f.target} onChange={(e) => set('target', e.target.value)} />
          </Field>
          <Field label="By" optional><input className="in" type="date" value={f.dueDate} onChange={(e) => set('dueDate', e.target.value)} /></Field>
          <Field label="Owner" optional hint="Who is accountable."><input className="in" value={f.owner} maxLength={120} onChange={(e) => set('owner', e.target.value)} placeholder="e.g. Head of IT Operations" /></Field>
          <Field label="Note" optional><input className="in" value={f.note} maxLength={500} onChange={(e) => set('note', e.target.value)} placeholder="e.g. Board objective FY27" /></Field>
        </Fields>
        <small className="faint">Status: Met when the goal is reached; Close within 5 points (percentages and scores) or 10 % of the goal; Behind otherwise.</small>
      </div>
    </Modal>
  );
}

function MailDialog({ settings, onClose, onDone }: { settings: NonNullable<ExecData['settings']>; onClose: () => void; onDone: (t: string) => void }) {
  const [monthly, setMonthly] = useState(settings.monthlyEmail);
  const [to, setTo] = useState(settings.recipients.join('\n'));
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const list = to.split(/[\n,;]/).map((x) => x.trim()).filter(Boolean);
  const dirty = monthly !== settings.monthlyEmail || list.join('\n') !== settings.recipients.join('\n');
  async function save(send: boolean) {
    setBusy(true); setErr(null);
    try {
      let text = '';
      if (dirty || !send) text = (await api.put<{ message: string }>('/executive/settings', { monthlyEmail: monthly, recipients: list })).message;
      if (send) text = (await api.post<{ message: string }>('/executive/email')).message;
      onDone(text);
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  return (
    <Modal title="E-mail the Executive Summary" onClose={onClose}
      footer={<>
        <button className="btn" style={{ marginRight: 'auto' }} disabled={busy || list.length === 0} onClick={() => void save(true)}><Icon name="mail" size={13} /> Send Now</button>
        <button className="btn" onClick={onClose}>Cancel</button>
        <button className="btn primary" disabled={busy || !dirty} onClick={() => void save(false)}>Save</button>
      </>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        <Check checked={monthly} onChange={setMonthly} hint="On the first day of each month: every figure with its goal, status and the value 30 days before.">E-mail it every month</Check>
        <Field label="Recipients" hint="One e-mail address per line, up to 20. They get all figures of the licensed modules, whatever their own permissions in Zentriq.">
          <textarea className="in mono" rows={4} value={to} onChange={(e) => setTo(e.target.value)} placeholder={'cio@contoso.com\ncfo@contoso.com'} />
        </Field>
        {settings.lastSent && <small className="faint">Last monthly e-mail: {settings.lastSent}.</small>}
        <small className="faint">Uses the e-mail settings of System Settings › E-mail.</small>
      </div>
    </Modal>
  );
}
