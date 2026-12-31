import { describe, expect, it } from 'vitest';
import css from '../styles/tokens.css?raw';
import { contrast, failures, readTokens, themes } from './contrast';

const { light, dark } = themes(css);

describe('design tokens', () => {
  it('uses the approved brand palette', () => {
    expect(light['--zq-navy-800']).toBe('#17334B');
    expect(light['--zq-primary']).toBe('#2879C7');
    expect(light['--zq-accent']).toBe('#159B94');
    expect(light['--zq-bg']).toBe('#F1F5F9');
  });

  it.each([['light', light], ['dark', dark]] as const)('meets WCAG 2.2 AA contrast in the %s theme', (_name, t) => {
    expect(failures(t)).toEqual([]);
  });

  it('defines the same dark values in the OS-preference block and the data-theme block', () => {
    const media = css.slice(css.indexOf('@media (prefers-color-scheme: dark)'), css.indexOf('} }', css.indexOf('@media (prefers-color-scheme: dark)')));
    const attr = css.slice(css.indexOf(':root[data-theme="dark"] {'), css.indexOf('\n}', css.indexOf(':root[data-theme="dark"] {')));
    expect(readTokens(media)).toEqual(readTokens(attr));
  });

  it('keeps the dark theme distinct from the light theme (not an inversion)', () => {
    expect(dark['--zq-bg']).not.toBe(light['--zq-bg']);
    expect(contrast(dark['--zq-surface-1']!, dark['--zq-bg']!)).toBeGreaterThan(1.05);
  });

  it('loads Inter from self-hosted files only', () => {
    const faces = [...css.matchAll(/@font-face\s*{[^}]*}/g)].map((m) => m[0]);
    expect(faces).toHaveLength(4);
    for (const f of faces) {
      expect(f).toMatch(/font-display:\s*swap/);
      expect(f).toMatch(/url\("\.\.\/assets\/fonts\/Inter-[A-Za-z]+\.woff"\)/);
      expect(f).not.toMatch(/https?:/);
    }
    expect(light['--zq-font-sans']).toMatch(/^"Inter",.*"Segoe UI"/);
  });

  it('maps the older variables used by existing pages onto tokens', () => {
    for (const v of ['--bg', '--surface', '--fg', '--muted', '--accent', '--line', '--rail', '--ok', '--crit', '--font'])
      expect(css).toMatch(new RegExp(`${v}: var\\(--zq-`));
  });
});
