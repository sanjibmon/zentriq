// WCAG 2.2 contrast helpers and the token pairs that must stay readable. Used by tokens.test.ts and scripts/ds-check.mjs.

/** Relative luminance of a #RRGGBB colour (WCAG 2.2). */
export function luminance(hex: string): number {
  const h = hex.replace('#', '');
  const [r, g, b] = [0, 2, 4].map((i) => parseInt(h.slice(i, i + 2), 16) / 255).map((c) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r! + 0.7152 * g! + 0.0722 * b!;
}

/** Contrast ratio of two #RRGGBB colours, 1 to 21. */
export function contrast(a: string, b: string): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi! + 0.05) / (lo! + 0.05);
}

/** Token values of one theme block (`--zq-x: #abc` declarations; var() references resolved within the map). */
export function readTokens(css: string): Record<string, string> {
  const out: Record<string, string> = {};
  for (const m of css.matchAll(/(--zq-[a-z0-9-]+)\s*:\s*([^;]+);/g)) out[m[1]!] = m[2]!.trim();
  const resolve = (v: string, depth = 0): string => {
    const ref = /^var\((--zq-[a-z0-9-]+)\)$/.exec(v);
    return ref && depth < 8 && out[ref[1]!] ? resolve(out[ref[1]!]!, depth + 1) : v;
  };
  for (const k of Object.keys(out)) out[k] = resolve(out[k]!);
  return out;
}

/** The light block (`:root {`) and the dark block (`:root[data-theme="dark"] {`) of tokens.css, light values inherited by dark. */
export function themes(css: string): { light: Record<string, string>; dark: Record<string, string> } {
  const block = (start: string) => { const i = css.indexOf(start); return i < 0 ? '' : css.slice(i, css.indexOf('\n}', i)); };
  const light = readTokens(block(':root {'));
  const darkOwn = readTokens(block(':root[data-theme="dark"] {'));
  return { light, dark: readTokens(Object.entries({ ...light, ...darkOwn }).map(([k, v]) => `${k}: ${v};`).join('\n')) };
}

/** [foreground, background, minimum ratio, what it is]. 4.5:1 for text, 3:1 for large text and non-text indicators. */
export const PAIRS: [string, string, number, string][] = [
  ['--zq-text', '--zq-surface-1', 4.5, 'body text on cards'], ['--zq-text', '--zq-bg', 4.5, 'body text on the page'],
  ['--zq-text-muted', '--zq-surface-1', 4.5, 'muted text on cards'], ['--zq-text-muted', '--zq-surface-2', 4.5, 'muted text on table headers'],
  ['--zq-text-muted', '--zq-bg', 4.5, 'muted text on the page'], ['--zq-text-faint', '--zq-surface-1', 4.5, 'helper text on cards'],
  ['--zq-text-faint', '--zq-bg', 4.5, 'helper text on the page'], ['--zq-text-link', '--zq-surface-1', 4.5, 'links on cards'],
  ['--zq-text-link', '--zq-bg', 4.5, 'links on the page'], ['--zq-interactive', '--zq-surface-1', 4.5, 'active tab, outline button'],
  ['--zq-text-on-primary', '--zq-primary', 4.5, 'primary button label'], ['--zq-text-on-primary', '--zq-primary-hover', 4.5, 'primary button label (hover)'],
  ['--zq-success', '--zq-success-soft', 4.5, 'success badge'], ['--zq-warning', '--zq-warning-soft', 4.5, 'warning badge'],
  ['--zq-critical', '--zq-critical-soft', 4.5, 'critical badge'], ['--zq-info', '--zq-info-soft', 4.5, 'information badge'],
  ['--zq-pending', '--zq-pending-soft', 4.5, 'pending badge'], ['--zq-neutral', '--zq-neutral-soft', 4.5, 'neutral badge'],
  ['--zq-critical', '--zq-surface-1', 4.5, 'validation message'], ['--zq-text-on-primary', '--zq-critical-solid', 4.5, 'destructive button label'],
  ['--zq-text-muted', '--zq-disabled-bg', 4.5, 'disabled status label'], ['--zq-text', '--zq-selected', 4.5, 'text on a selected row'],
  ['--zq-rail-text', '--zq-rail-bg', 4.5, 'navigation text'], ['--zq-rail-muted', '--zq-rail-bg', 4.5, 'navigation group labels'],
  ['--zq-control-border', '--zq-surface-1', 3, 'input and checkbox borders'], ['--zq-control-border', '--zq-surface-2', 3, 'input borders on insets'], ['--zq-focus', '--zq-surface-1', 3, 'focus ring'],
  ['--zq-accent', '--zq-surface-1', 3, 'teal indicators (non-text)'],
];

/** Every pair below its minimum, for one theme. */
export function failures(t: Record<string, string>) {
  return PAIRS.flatMap(([fg, bg, min, what]) => {
    const a = t[fg], b = t[bg];
    if (!a?.startsWith('#') || !b?.startsWith('#')) return [{ fg, bg, what, ratio: 0, min, reason: 'not a #RRGGBB colour' }];
    const ratio = contrast(a, b);
    return ratio + 1e-9 < min ? [{ fg, bg, what, ratio, min, reason: 'too low' }] : [];
  });
}
