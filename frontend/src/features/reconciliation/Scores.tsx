import type { Score, ScoreSet } from './types';

const TONE: Record<Score['level'], string> = { high: 'var(--ok, #1a7f37)', medium: 'var(--warn, #b26a00)', low: 'var(--crit, #c62828)', 'n/a': 'var(--muted, #8a8f98)' };

export const SCORE_LABEL: Record<keyof ScoreSet, string> = {
  identification: 'Identification confidence',
  completeness: 'Inventory completeness',
  freshness: 'Discovery freshness',
  agentHealth: 'Agent health',
};

/** A compact score value; hover shows its reasons. */
export function ScoreChip({ score, label }: { score: Score | null | undefined; label?: string }) {
  if (!score) return <span className="faint">—</span>;
  return (
    <span title={(label ? label + ': ' : '') + score.reasons.join('\n')} style={{ display: 'inline-flex', alignItems: 'center', gap: 4, fontVariantNumeric: 'tabular-nums' }}>
      <span style={{ width: 8, height: 8, borderRadius: 4, background: TONE[score.level], display: 'inline-block' }} />
      {score.value ?? 'n/a'}
    </span>
  );
}

/** All four scores, each with the facts that produced it. */
export function ScoreCards({ scores }: { scores: ScoreSet | null }) {
  if (!scores) return null;
  return (
    <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: 12, marginBottom: 14 }}>
      {(Object.keys(SCORE_LABEL) as (keyof ScoreSet)[]).map((k) => {
        const s = scores[k];
        return (
          <div key={k} className="panel" style={{ padding: 12, margin: 0 }}>
            <div className="faint" style={{ fontSize: 12 }}>{SCORE_LABEL[k]}</div>
            <div style={{ fontSize: 26, fontWeight: 600, color: TONE[s.level], fontVariantNumeric: 'tabular-nums' }}>
              {s.value ?? 'n/a'}{s.value != null && <span style={{ fontSize: 13, fontWeight: 400 }} className="faint"> / 100 · {s.level}</span>}
            </div>
            <ul style={{ margin: '6px 0 0', paddingLeft: 16, fontSize: 12 }}>{s.reasons.map((r, i) => <li key={i}>{r}</li>)}</ul>
          </div>
        );
      })}
    </div>
  );
}
