import { useState } from 'react';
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
interface ExecData {
  asOf: string; scoped: boolean; areas: string[]; kpis: Kpi[]; hidden: number;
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

/** Executive Summary (build 164): key figures across Zentriq with goals and trends; printable, e-mailed monthly. */
export function ExecutivePage() {
  const { can } = useAuth();
  const { navigate } = useRouter();
  const [tick, setTick] = useState(0);
  const [msg, setMsg] = useState<string | null>(null);
  const [goalFor, setGoalFor] = useState<Kpi | null>(null);
  const [mail, setMail] = useState(false);
  const data = useApi(() => api.get<ExecData>('/executive'), [tick]);
  const d = data.data;
  const canGoal = can('settings.manage') && !d?.scoped;
  const done = (t: string) => { setMsg(t); setGoalFor(null); setMail(false); setTick((x) => x + 1); };

  const counts = { met: 0, close: 0, behind: 0, none: 0 } as Record<Status, number>;
  for (const k of d?.kpis ?? []) counts[k.status]++;

  return (
    <>
      <PageHead title="Executive Summary" icon="target"
        desc={d ? <>Key figures across IT, with goals and trends — as of {fmt.ago(d.asOf)}.</> : undefined}
        actions={<>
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
        <div className="ex-strip">
          <span><b>{d.kpis.length}</b> figures</span>
          <span className="ex-dot ok" /> <span><b>{counts.met}</b> goals met</span>
          <span className="ex-dot warn" /> <span><b>{counts.close}</b> close</span>
          <span className="ex-dot crit" /> <span><b>{counts.behind}</b> behind</span>
          {counts.none > 0 && <span className="faint">{counts.none} without a goal{canGoal ? ' — set one on its card' : ''}</span>}
        </div>
        {d.areas.map((area) => {
          const list = d.kpis.filter((k) => k.area === area);
          if (list.length === 0) return null;
          return (
            <section key={area} className="ex-area">
              <h2>{area}</h2>
              <div className="ex-grid">
                {list.map((k) => <KpiCard key={k.key} k={k} canGoal={canGoal} onGoal={() => setGoalFor(k)} onOpen={() => navigate(k.link)} />)}
              </div>
            </section>
          );
        })}
        {d.hidden > 0 && <small className="faint no-print">{d.hidden} more figure(s) belong to modules that are not licensed or that you may not view.</small>}
      </>}
      {goalFor && <GoalDialog k={goalFor} onClose={() => setGoalFor(null)} onDone={done} />}
      {mail && d?.settings && <MailDialog settings={d.settings} onClose={() => setMail(false)} onDone={done} />}
    </>
  );
}

function KpiCard({ k, canGoal, onGoal, onOpen }: { k: Kpi; canGoal: boolean; onGoal: () => void; onOpen: () => void }) {
  const change = k.value != null && k.monthAgo != null ? k.value - k.monthAgo : null;
  const better = change == null || change === 0 ? null : (change > 0) === k.higherIsBetter;
  const [label, tone] = STATUS[k.status];
  return (
    <div className={`ex-card st-${k.status}`} title={k.description}>
      <div className="ex-card-top">
        <button className="ex-name" onClick={onOpen} title={`Open: ${k.description}`}>{k.label}</button>
        {k.goal && <Pill tone={tone}>{k.overdue ? 'Overdue' : label}</Pill>}
      </div>
      <div className="ex-value">{formatKpi(k.value, k.unit, k.currency)}</div>
      <div className="ex-detail">{k.detail ?? ' '}</div>
      <Spark k={k} />
      <div className="ex-foot">
        <span className={better == null ? 'faint' : better ? 'ex-good' : 'ex-bad'}>
          {change == null ? 'No value 30 days ago yet' : change === 0 ? 'Same as 30 days ago'
            : `${change > 0 ? '▲' : '▼'} ${formatKpi(Math.abs(change), k.unit === '%' ? '%' : k.unit, k.currency).replace(' %', ' pts')} in 30 days`}
        </span>
      </div>
      <div className="ex-goal">
        {k.goal
          ? <>Goal {k.higherIsBetter ? '≥' : '≤'} <b>{formatKpi(k.goal.target, k.unit, k.currency)}</b>{k.goal.dueDate ? ` by ${fmt.date(k.goal.dueDate)}` : ''}{k.goal.owner ? <> · {k.goal.owner}</> : null}</>
          : <span className="faint">No goal</span>}
        {canGoal && <button className="btn sm ghost no-print" onClick={onGoal}><Icon name="edit" size={12} /> {k.goal ? 'Edit' : 'Set Goal'}</button>}
      </div>
    </div>
  );
}

/** The last value of each month (12 months) and today's, as a small line with the goal as a dashed line. */
function Spark({ k }: { k: Kpi }) {
  const pts = [...k.trend.filter((p) => p.value != null).map((p) => p.value as number)];
  if (k.value != null && (pts.length === 0 || pts[pts.length - 1] !== k.value)) pts.push(k.value);
  if (pts.length < 2) return <div className="ex-spark empty">Trend appears after a few days</div>;
  const goal = k.goal?.target;
  const all = goal != null ? [...pts, goal] : pts;
  const min = Math.min(...all), max = Math.max(...all);
  const span = max - min || 1;
  const W = 240, H = 40;
  const x = (i: number) => (i / (pts.length - 1)) * W;
  const y = (v: number) => H - 4 - ((v - min) / span) * (H - 8);
  return (
    <svg className="ex-spark" viewBox={`0 0 ${W} ${H}`} preserveAspectRatio="none" role="img" aria-label={`Trend of ${k.label}`}>
      {goal != null && <line x1={0} x2={W} y1={y(goal)} y2={y(goal)} className="ex-spark-goal" />}
      <polyline points={pts.map((v, i) => `${x(i)},${y(v)}`).join(' ')} className="ex-spark-line" />
      <circle cx={x(pts.length - 1)} cy={y(pts[pts.length - 1])} r={2.8} className="ex-spark-dot" />
    </svg>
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
