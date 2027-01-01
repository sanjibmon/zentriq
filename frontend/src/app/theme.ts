// Light, dark or system theme. The choice is kept in this browser only (localStorage "zq.theme"); without one the
// operating system decides. The result is written to <html data-theme>, which the design tokens follow. public/theme-init.js
// does the same before the first paint so that the wrong theme never flashes: keep the two in step.
import { useSyncExternalStore } from 'react';

export type ThemeChoice = 'light' | 'dark' | 'system';
export const THEME_KEY = 'zq.theme';
export const THEMES: [ThemeChoice, string][] = [['light', 'Light'], ['dark', 'Dark'], ['system', 'System']];

const listeners = new Set<() => void>();
const osDark = () => typeof window.matchMedia === 'function' && window.matchMedia('(prefers-color-scheme: dark)').matches;

let fallback: ThemeChoice = 'system';   // when the browser blocks storage, the choice lasts until the page is closed

export function themeChoice(): ThemeChoice {
  try {
    const v = localStorage.getItem(THEME_KEY);
    return v === 'light' || v === 'dark' ? v : v === null ? fallback : 'system';
  } catch { return fallback; }
}

export const resolveTheme = (c: ThemeChoice): 'light' | 'dark' => (c === 'system' ? (osDark() ? 'dark' : 'light') : c);

function apply() {
  document.documentElement.dataset.theme = resolveTheme(themeChoice());
  listeners.forEach((f) => f());
}

export function setTheme(c: ThemeChoice) {
  fallback = c;
  try { if (c === 'system') localStorage.removeItem(THEME_KEY); else localStorage.setItem(THEME_KEY, c); } catch { /* storage unavailable */ }
  apply();
}

/** Applies the theme and keeps it applied: OS changes, a change in another tab. Paper is always light. */
export function initTheme(): () => void {
  apply();
  const media = typeof window.matchMedia === 'function' ? window.matchMedia('(prefers-color-scheme: dark)') : null;
  const onStorage = (e: StorageEvent) => { if (e.key === THEME_KEY || e.key === null) { fallback = 'system'; apply(); } };
  const before = () => { document.documentElement.dataset.theme = 'light'; };
  media?.addEventListener('change', apply);
  window.addEventListener('storage', onStorage);
  window.addEventListener('beforeprint', before);
  window.addEventListener('afterprint', apply);
  return () => {
    media?.removeEventListener('change', apply);
    window.removeEventListener('storage', onStorage);
    window.removeEventListener('beforeprint', before);
    window.removeEventListener('afterprint', apply);
  };
}

export function useThemeChoice(): ThemeChoice {
  return useSyncExternalStore((f) => { listeners.add(f); return () => { listeners.delete(f); }; }, themeChoice);
}
