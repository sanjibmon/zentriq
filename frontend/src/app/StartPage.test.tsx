import { render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Me } from '../api/types';
import { LICENCES, user } from '../test/fixtures/licences';
import { legacyLanding } from '../test/fixtures/legacy';
import { App } from './App';

let me: Me;
beforeEach(() => {
  localStorage.clear(); sessionStorage.clear(); window.scrollTo = vi.fn();
  window.matchMedia = (() => ({ matches: false, addEventListener: () => {}, removeEventListener: () => {} })) as never;
  vi.stubGlobal('fetch', vi.fn(async (url: string) => (String(url).includes('/auth/me') ? new Response(JSON.stringify(me)) : new Response('{}', { status: 500 }))));
});
afterEach(() => vi.unstubAllGlobals());

const landsOn = async (path: string) => {
  window.history.replaceState(null, '', '/');
  const v = render(<App />);
  await waitFor(() => expect(window.location.pathname).toBe(path), { timeout: 8000 });
  await screen.findByRole('navigation', { name: 'Breadcrumb' });
  v.unmount();
};

describe('start page', () => {
  it('is the Executive Dashboard', async () => { me = user(LICENCES['Trial']!); await landsOn('/dashboards/executive'); });

  it('is the Executive Dashboard for roles that see at least one of its areas', async () => {
    me = user(LICENCES['Trial']!, ['dashboard.view', 'vuln.view']); await landsOn('/dashboards/executive');
  });

  it('is the next dashboard the role allows', async () => {
    me = user(LICENCES['Trial']!, ['dashboard.view', 'scripts.view']); await landsOn('/dashboards/operations');
    me = user(LICENCES['Trial']!, ['dashboard.view', 'devicecontrol.view']); await landsOn('/dashboards/security');
  });

  it('falls back to the customizable Dashboard', async () => { me = user(LICENCES['Trial']!, ['dashboard.view']); await landsOn('/dashboard'); });

  it('is the customizable Dashboard while the licence pauses features', async () => { me = user(LICENCES['Expired']!); await landsOn('/dashboard'); });

  it('stays the first permitted page for roles without any dashboard', async () => {
    for (const p of ['patch.view', 'nonit.view', 'audit.view']) { me = user(LICENCES['Trial']!, [p]); await landsOn(legacyLanding((x) => x === p)!); }
  });
});

it('keeps the Dashboard at its address and in the menu', async () => {
  me = user(LICENCES['Trial']!);
  window.history.replaceState(null, '', '/dashboard');
  render(<App />);
  await screen.findByRole('navigation', { name: 'Breadcrumb' }, { timeout: 8000 });
  await new Promise((r) => setTimeout(r, 300));
  expect(window.location.pathname).toBe('/dashboard');
  expect(screen.getByRole('link', { name: 'Dashboard' })).toHaveAttribute('href', '/dashboard');
});
