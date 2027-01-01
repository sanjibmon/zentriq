import { useRef, useState, type ReactNode } from 'react';

export interface Slice { key: string; label: string; value: number; color?: string }

const SLOTS = ['var(--s1)', 'var(--s2)', 'var(--s3)', 'var(--s4)', 'var(--s5)', 'var(--s6)', 'var(--s7)', 'var(--s8)'];
/** Colour follows the entity: the same key always gets the same slot (by first appearance in a stable order). */
export function slotColor(index: number, key?: string) {
  if (key && /^other$/i.test(key)) return 'var(--s-other)';
  // Beyond the 8 palette colours every further category still gets its own hue (golden-angle spacing).
  return index < SLOTS.length ? SLOTS[index]! : `hsl(${Math.round((index * 137.508 + 20) % 360)} 58% 48%)`;
}

function useTip() {
  const [tip, setTip] = useState<{ x: number; y: number; body: ReactNode } | null>(null);
  const ref = useRef<HTMLDivElement>(null);
  const show = (e: { clientX: number; clientY: number }, body: ReactNode) => {
    const r = ref.current?.getBoundingClientRect();
    if (r) setTip({ x: e.clientX - r.left, y: e.clientY - r.top, body });
  };
  const el = tip && <div className="chart-tip" style={{ left: tip.x, top: tip.y }}>{tip.body}</div>;
  return { ref, show, hide: () => setTip(null), el };
}

const fmtN = (n: number) => n.toLocaleString();
const pct = (v: number, t: number) => (t ? `${Math.round((v / t) * 100)}%` : '0%');

/** Pie (and the legacy donut renderer) with the total in the centre and a clickable legend (identity never by colour alone). */
export function Donut({ data, onSelect, centerLabel = 'total', size = 150, pie = false }: { data: Slice[]; onSelect?: (s: Slice) => void; centerLabel?: string; size?: number; pie?: boolean }) {
  const { ref, show, hide, el } = useTip();
  const [hover, setHover] = useState<string | null>(null);
  const total = data.reduce((a, d) => a + d.value, 0);
  if (total === 0) return <div className="chart-empty">No data yet.</div>;
  const r = size / 2, inner = pie ? 0.001 : r * 0.62, gap = data.length > 1 ? 0.012 : 0;
  let a0 = -Math.PI / 2;
  const arcs = data.map((d, i) => {
    const sweep = (d.value / total) * Math.PI * 2;
    const s = a0 + gap, e = a0 + sweep - gap;
    a0 += sweep;
    const big = e - s > Math.PI ? 1 : 0;
    const p = (ang: number, rad: number) => `${r + rad * Math.cos(ang)},${r + rad * Math.sin(ang)}`;
    const path = sweep >= Math.PI * 2 - 0.001
      ? `M${r},0A${r},${r} 0 1 1 ${r - 0.01},0ZM${r},${r - inner}A${inner},${inner} 0 1 0 ${r - 0.01},${r - inner}Z`
      : `M${p(s, r)}A${r},${r} 0 ${big} 1 ${p(e, r)}L${p(e, inner)}A${inner},${inner} 0 ${big} 0 ${p(s, inner)}Z`;
    return { d, path, color: d.color ?? slotColor(i, d.key) };
  });
  const focus = hover ? data.find((d) => d.key === hover) : null;
  return (
    <div className="donut-wrap">
      <div className="chart" ref={ref} onMouseLeave={() => { hide(); setHover(null); }}>
        <svg width={size} height={size} viewBox={`0 0 ${size} ${size}`} role="img" aria-label={data.map((d) => `${d.label} ${d.value}`).join(', ')}>
          {arcs.map(({ d, path, color }) => (
            <path key={d.key} d={path} fill={color} fillRule="evenodd" className={onSelect ? 'hit' : ''} opacity={hover && hover !== d.key ? 0.35 : 1}
              tabIndex={onSelect ? 0 : -1} onClick={() => onSelect?.(d)} onKeyDown={(e) => e.key === 'Enter' && onSelect?.(d)}
              onMouseMove={(e) => { setHover(d.key); show(e, <><b>{d.label}</b> · {fmtN(d.value)} ({pct(d.value, total)})</>); }} />
          ))}
          {!pie && <text x={r} y={r - 2} textAnchor="middle" style={{ fontSize: 24, fontWeight: 700, fill: 'var(--fg)' }}>{fmtN(focus ? focus.value : total)}</text>}
          {!pie && <text x={r} y={r + 16} textAnchor="middle" style={{ fontSize: 11.5, fill: 'var(--muted)' }}>{focus ? pct(focus.value, total) : centerLabel}</text>}
        </svg>
        {el}
      </div>
      <div className="legend">
        {arcs.map(({ d, color }) => (
          <button key={d.key} type="button" className={hover === d.key ? 'on' : ''} onMouseEnter={() => setHover(d.key)} onMouseLeave={() => setHover(null)}
            onClick={() => onSelect?.(d)} disabled={!onSelect} title={onSelect ? `Show ${d.label}` : undefined}>
            <span className="sw" style={{ background: color }} /><span>{d.label}</span><span className="v">{fmtN(d.value)} · {pct(d.value, total)}</span>
          </button>
        ))}
      </div>
    </div>
  );
}

/** Ranked magnitudes: horizontal bars, one hue, clickable rows. */
export function HBars({ data, onSelect, color, max }: { data: Slice[]; onSelect?: (s: Slice) => void; color?: string; max?: number }) {
  const { ref, show, hide, el } = useTip();
  if (data.length === 0) return <div className="chart-empty">No data yet.</div>;
  const m = max ?? Math.max(1, ...data.map((d) => d.value));
  return (
    <div className="chart hbars" ref={ref} onMouseLeave={hide}>
      {data.map((d, i) => (
        <button key={d.key} type="button" onClick={() => onSelect?.(d)} disabled={!onSelect} onMouseMove={(e) => show(e, <><b>{d.label}</b> · {fmtN(d.value)}</>)}>
          <span className="lbl" title={d.label}>{d.label}</span>
          <span className="bar"><i style={{ width: `${Math.max(2, (d.value / m) * 100)}%`, background: d.color ?? color ?? slotColor(i, d.key) }} /></span>
          <span className="n">{fmtN(d.value)}</span>
        </button>
      ))}
      {el}
    </div>
  );
}

/** Column chart: vertical bars with the value on top and the label underneath; clickable columns. */
export function VBars({ data, onSelect, color, max, height = 170 }: { data: Slice[]; onSelect?: (s: Slice) => void; color?: string; max?: number; height?: number }) {
  const { ref, show, hide, el } = useTip();
  if (data.length === 0) return <div className="chart-empty">No data yet.</div>;
  const m = max ?? Math.max(1, ...data.map((d) => d.value));
  return (
    <div className="chart vbars" ref={ref} onMouseLeave={hide} style={{ height }}>
      {data.map((d, i) => (
        // A div, not a button: some browser versions gave a button's bar area no width (an empty chart).
        <div key={d.key} className={`vcol${onSelect ? ' hit' : ''}`} role={onSelect ? 'button' : undefined} tabIndex={onSelect ? 0 : undefined} title={d.label}
          onClick={() => onSelect?.(d)} onKeyDown={(e) => { if (onSelect && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); onSelect(d); } }}
          onMouseMove={(e) => show(e, <><b>{d.label}</b> · {fmtN(d.value)}</>)}>
          <span className="n">{fmtN(d.value)}</span>
          <span className="col"><i style={{ height: `${Math.max(2, (d.value / m) * 100)}%`, background: d.color ?? color ?? slotColor(i, d.key) }} /></span>
          <span className="lbl">{d.label}</span>
        </div>
      ))}
      {el}
    </div>
  );
}

/** Part-to-whole without a donut: the total, one stacked bar and a clickable legend. */
export function ShareBar({ data, onSelect, centerLabel = 'total' }: { data: Slice[]; onSelect?: (s: Slice) => void; centerLabel?: string }) {
  const { ref, show, hide, el } = useTip();
  const [hover, setHover] = useState<string | null>(null);
  const rows = data.filter((d) => d.value > 0);
  const total = rows.reduce((a, d) => a + d.value, 0);
  if (total === 0) return <div className="chart-empty">No data yet.</div>;
  const items = rows.map((d, i) => ({ d, color: d.color ?? slotColor(i, d.key) }));
  return (
    <div className="pw">
      <div className="pw-total"><b>{fmtN(total)}</b><span>{centerLabel}</span></div>
      <div className="chart" ref={ref} onMouseLeave={() => { hide(); setHover(null); }}>
        <div className="pw-bar" role="img" aria-label={rows.map((d) => `${d.label} ${d.value}`).join(', ')}>
          {items.map(({ d, color }) => (
            <span key={d.key} className={onSelect ? 'hit' : ''} style={{ flexGrow: d.value, background: color, opacity: hover && hover !== d.key ? 0.35 : 1 }}
              onClick={() => onSelect?.(d)} onMouseMove={(e) => { setHover(d.key); show(e, <><b>{d.label}</b> · {fmtN(d.value)} ({pct(d.value, total)})</>); }} />
          ))}
        </div>
        {el}
      </div>
      <div className="pw-legend">
        {items.map(({ d, color }) => (
          <button key={d.key} type="button" className={hover === d.key ? 'on' : ''} onMouseEnter={() => setHover(d.key)} onMouseLeave={() => setHover(null)}
            onClick={() => onSelect?.(d)} disabled={!onSelect} title={onSelect ? `Show ${d.label}` : undefined}>
            <span className="sw" style={{ background: color }} /><span>{d.label}</span><span className="v">{fmtN(d.value)} · {pct(d.value, total)}</span>
          </button>
        ))}
      </div>
    </div>
  );
}

/** Chart types offered for a tile. "donut" is no longer offered; layouts saved with it are drawn as a share bar. */
export type ChartKind = 'share' | 'bar' | 'column' | 'pie' | 'donut';
export const CHART_KINDS: [ChartKind, string][] = [['share', 'Share bar'], ['bar', 'Bar'], ['column', 'Column'], ['pie', 'Pie']];

/** One categorical dataset drawn as the chart type chosen for the widget. */
export function CategoryChart({ kind, data, onSelect, centerLabel, color, max }: { kind: ChartKind; data: Slice[]; onSelect?: (s: Slice) => void; centerLabel?: string; color?: string; max?: number }) {
  if (kind === 'share' || kind === 'donut') return <ShareBar data={data} onSelect={onSelect} centerLabel={centerLabel} />;
  if (kind === 'pie') return <Donut data={data.filter((d) => d.value > 0)} onSelect={onSelect} centerLabel={centerLabel} pie />;
  if (kind === 'column') return <VBars data={data} onSelect={onSelect} color={color} max={max} />;
  return <HBars data={data} onSelect={onSelect} color={color} max={max} />;
}

/** Change over time: area + line with a crosshair tooltip. */
export function TrendArea({ points, height = 170, unit = 'assets', addedLabel = 'new' }: { points: { label: string; total: number; added: number }[]; height?: number; unit?: string; addedLabel?: string }) {
  const { ref, show, hide, el } = useTip();
  const [idx, setIdx] = useState<number | null>(null);
  const [w, setW] = useState(600);
  if (points.length === 0) return <div className="chart-empty">No data yet.</div>;
  const padL = 34, padB = 22, padT = 8, W = w, H = height;
  const max = Math.max(1, ...points.map((p) => p.total));
  const nice = Math.ceil(max / 4) * 4 || 4;
  const x = (i: number) => padL + (i / Math.max(1, points.length - 1)) * (W - padL - 6);
  const y = (v: number) => padT + (1 - v / nice) * (H - padT - padB);
  const line = points.map((p, i) => `${i ? 'L' : 'M'}${x(i)},${y(p.total)}`).join('');
  const area = `${line}L${x(points.length - 1)},${y(0)}L${x(0)},${y(0)}Z`;
  const ticks = [0, nice / 2, nice];
  return (
    <div className="chart" ref={(el2) => { (ref as { current: HTMLDivElement | null }).current = el2; if (el2 && Math.abs(el2.clientWidth - w) > 4) setW(el2.clientWidth); }}
      onMouseLeave={() => { hide(); setIdx(null); }}>
      <svg width="100%" height={H} viewBox={`0 0 ${W} ${H}`} preserveAspectRatio="none" role="img" aria-label={`${unit} over the last 30 days`}
        onMouseMove={(e) => {
          const r = (e.currentTarget as SVGSVGElement).getBoundingClientRect();
          const rel = ((e.clientX - r.left) / r.width) * W;
          const i = Math.max(0, Math.min(points.length - 1, Math.round(((rel - padL) / (W - padL - 6)) * (points.length - 1))));
          setIdx(i);
          const p = points[i]!;
          show(e, <><b>{p.label}</b><br />{fmtN(p.total)} {unit}{p.added ? ` · +${fmtN(p.added)} ${addedLabel}` : ''}</>);
        }}>
        {ticks.map((t) => <g key={t}><line x1={padL} x2={W} y1={y(t)} y2={y(t)} stroke="var(--line)" strokeDasharray={t ? '3 4' : undefined} /><text x={padL - 6} y={y(t) + 4} textAnchor="end" style={{ fontSize: 10.5, fill: 'var(--muted)' }}>{fmtN(t)}</text></g>)}
        <path d={area} fill="var(--s1)" opacity={0.14} />
        <path d={line} fill="none" stroke="var(--s1)" strokeWidth={2} vectorEffect="non-scaling-stroke" />
        {points.map((p, i) => p.added > 0 && <rect key={i} x={x(i) - 3} y={y(0) - Math.max(3, (p.added / nice) * (H - padT - padB))} width={6} height={Math.max(3, (p.added / nice) * (H - padT - padB))} rx={2} fill="var(--s3)" />)}
        {idx != null && <><line x1={x(idx)} x2={x(idx)} y1={padT} y2={y(0)} stroke="var(--line-strong)" /><circle cx={x(idx)} cy={y(points[idx]!.total)} r={4.5} fill="var(--s1)" stroke="var(--surface)" strokeWidth={2} /></>}
        {[0, Math.floor((points.length - 1) / 2), points.length - 1].map((i) => <text key={i} x={x(i)} y={H - 6} textAnchor={i === 0 ? 'start' : i === points.length - 1 ? 'end' : 'middle'} style={{ fontSize: 10.5, fill: 'var(--muted)' }}>{points[i]!.label}</text>)}
      </svg>
      {el}
    </div>
  );
}

/** Security controls: compliant / not compliant / unknown as a stacked bar per control. */
export function PostureBars({ rows, onSelect }: { rows: { key: string; yes: number; no: number; unknown: number }[]; onSelect?: (key: string, part: 'yes' | 'no' | 'unknown') => void }) {
  const { ref, show, hide, el } = useTip();
  if (rows.every((r) => r.yes + r.no + r.unknown === 0)) return <div className="chart-empty">No Windows inventory yet.</div>;
  const seg = (r: { key: string }, part: 'yes' | 'no' | 'unknown', n: number, t: number, color: string, label: string) => n > 0 && (
    <span key={part} className={onSelect ? 'hit' : ''} role={onSelect ? 'button' : undefined} tabIndex={onSelect ? 0 : undefined} aria-label={onSelect ? `${r.key}, ${label}: ${n.toLocaleString()} of ${t.toLocaleString()}` : undefined}
      style={{ width: `${(n / t) * 100}%`, background: color }} onClick={() => onSelect?.(r.key, part)} onKeyDown={(e) => e.key === 'Enter' && onSelect?.(r.key, part)}
      onMouseMove={(e) => show(e, <><b>{r.key}</b> · {label}: {n.toLocaleString()} ({pct(n, t)}){onSelect ? <><br /><span className="muted">Click to list these devices</span></> : null}</>)} />
  );
  return (
    <div className="chart posture" ref={ref} onMouseLeave={hide}>
      {rows.map((r) => {
        const t = r.yes + r.no + r.unknown || 1;
        return (
          <div className="row" key={r.key}>
            <span>{r.key}</span>
            <span className="stack" role="group" aria-label={`${r.key}: ${r.yes} yes, ${r.no} no, ${r.unknown} unknown`}>
              {seg(r, 'yes', r.yes, t, 'var(--ok)', 'Compliant')}
              {seg(r, 'no', r.no, t, 'var(--crit)', 'Not compliant')}
              {seg(r, 'unknown', r.unknown, t, 'var(--line-strong)', 'Unknown')}
            </span>
            <span className="pct" style={{ color: r.no > 0 ? 'var(--crit)' : 'var(--ok)' }}>{pct(r.yes, t)}</span>
          </div>
        );
      })}
      <div className="posture-legend">
        <span><i style={{ background: 'var(--ok)' }} />Compliant</span>
        <span><i style={{ background: 'var(--crit)' }} />Not compliant</span>
        <span><i style={{ background: 'var(--line-strong)' }} />Unknown</span>
      </div>
      {el}
    </div>
  );
}

/** The chart type a viewer picked for one tile, remembered in this browser. */
export function useChartKind(key: string, fallback: ChartKind): [ChartKind, (k: ChartKind) => void] {
  const read = (): ChartKind => {
    try { const v = localStorage.getItem(`zq.chart.${key}`); return CHART_KINDS.some(([k]) => k === v) ? (v as ChartKind) : fallback === 'donut' ? 'share' : fallback; } catch { return fallback === 'donut' ? 'share' : fallback; }
  };
  const [kind, setKind] = useState<ChartKind>(read);
  const set = (k: ChartKind) => { setKind(k); try { localStorage.setItem(`zq.chart.${key}`, k); } catch { /* storage unavailable */ } };
  return [kind, set];
}

/** Compact chart-type selector for a tile (share bar, bar, column, pie; optionally one extra view such as "Stacked"). */
export function ChartKindPicker({ value, onChange, extra }: { value: string; onChange: (k: ChartKind) => void; extra?: [string, string, () => void] }) {
  return (
    <select className="in sm chart-pick" value={value} aria-label="Chart type" title="Chart type"
      onChange={(e) => { const v = e.target.value; if (extra && v === extra[0]) extra[2](); else onChange(v as ChartKind); }}>
      {extra && <option value={extra[0]}>{extra[1]}</option>}
      {CHART_KINDS.map(([k, l]) => <option key={k} value={k}>{l}</option>)}
    </select>
  );
}
