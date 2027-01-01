// What GET /auth/me reports for each kind of licence (Zentriq.Domain Editions and ProductSections, LicenseEvaluator).
// app/access.test.ts checks these tables against the C# source.
import type { LicenseSummary, Me } from '../../api/types';

export const SECTION_MODULES: Record<string, string[]> = {
  overview: ['dashboards'], discover: ['inventory', 'discovery'], remote: ['remote'], infrastructure: ['cloud', 'lifecycle'],
  secure: ['patch', 'vulnerability', 'configuration', 'deployment', 'licenses', 'webapps'], securitypack: ['securitypack'], insight: ['reports', 'integrations'],
};
export const SECTION_TITLES: Record<string, string> = {
  overview: 'Overview', discover: 'Discovery & Inventory', remote: 'Remote Support', infrastructure: 'Infrastructure', secure: 'Secure & Remediate', securitypack: 'Security Pack', insight: 'Insight & Admin',
};
export const STANDARD = ['overview', 'discover', 'securitypack', 'insight'];
const ALL = Object.keys(SECTION_MODULES);
const modulesFor = (s: string[]) => s.flatMap((x) => SECTION_MODULES[x]!);
const advanced = ALL.filter((s) => s !== 'remote');

export function licence(modules: string[], opt: { installed?: string[]; enabled?: boolean; edition?: string | null; mode?: string } = {}): LicenseSummary {
  const installed = opt.installed ?? ALL;
  const features = opt.enabled ?? true;
  const mods = modules.includes('*') ? (installed.length === ALL.length ? ['*'] : modulesFor(installed)) : modules.filter((m) => modulesFor(installed).includes(m));
  const on = (m: string) => features && (mods.includes('*') || mods.includes(m));
  return {
    mode: opt.mode ?? 'Licensed', summary: 'Licence summary.', expiresAt: null, daysRemaining: 30, featuresEnabled: features, modules: mods, edition: opt.edition ?? null,
    sections: ALL.map((id) => ({ id, title: SECTION_TITLES[id]!, installed: installed.includes(id), enabled: installed.includes(id) && SECTION_MODULES[id]!.some(on), standard: STANDARD.includes(id), offer: id === 'remote' ? 'addon' : STANDARD.includes(id) ? 'standard' : 'advanced' })),
  };
}

export const LICENCES: Record<string, LicenseSummary> = {
  'Trial': licence(['*'], { mode: 'Trial', edition: 'trial' }),
  'Trial on a Standard installation': licence(['*'], { mode: 'Trial', edition: 'trial', installed: STANDARD }),
  'Free': licence(modulesFor(['overview', 'discover', 'infrastructure', 'insight']), { mode: 'Free', edition: 'free' }),
  'Standard': licence(modulesFor(STANDARD), { edition: 'standard' }),
  'Standard on a Standard installation': licence(modulesFor(STANDARD), { edition: 'standard', installed: STANDARD }),
  'Standard + Remote Support': licence([...modulesFor(STANDARD), 'remote'], { edition: 'standard' }),
  'Standard issued before build 142': licence([...modulesFor(STANDARD), 'cloud', 'lifecycle'], { edition: 'standard' }),
  'Advanced': licence(modulesFor(advanced), { edition: 'advanced' }),
  'Advanced + Remote Support': licence([...modulesFor(advanced), 'remote'], { edition: 'advanced' }),
  'All modules (*)': licence(['*']),
  'Expired': licence(modulesFor(advanced), { enabled: false, mode: 'LicenseExpired', edition: 'advanced' }),
};
/** A licence with its own module list: Secure & Remediate only in part. */
export const PATCH_ONLY = licence([...modulesFor(STANDARD), 'patch']);

export const PERMISSIONS = ['dashboard.view', 'assets.view', 'nonit.view', 'accessories.view', 'activity.view', 'remote.start', 'cloud.view', 'lifecycle.view', 'patch.view', 'scripts.view', 'vuln.view',
  'security.view', 'deploy.view', 'licenses.view', 'webapps.view', 'privilege.view', 'bitlocker.view', 'devicecontrol.view', 'reports.view', 'integrations.manage', 'licensing.manage', 'audit.view', 'users.manage', 'backup.run', 'settings.manage'];

export const user = (license: LicenseSummary, permissions = PERMISSIONS): Me => ({
  id: 'u1', email: 'ana@example.com', displayName: 'Ana Example', mfaEnabled: false, idleSignoutMinutes: 0, roles: [{ id: 'admin', name: 'Administrator' }], permissions, license,
});
