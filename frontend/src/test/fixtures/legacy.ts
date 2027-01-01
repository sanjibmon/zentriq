// The console's navigation, routing and licence rules as they were in build 185 (commit 5005446: app/nav.ts, app/App.tsx,
// components/Shell.tsx), frozen for the regression tests of Phase 2. Do not change: this is what "before" means.
import type { LicenseSummary } from '../../api/types';

export interface LegacyItem { id: string; path: string; permission?: string; admin?: boolean; module?: string }

export const LEGACY_NAV: [group: string, section: string, LegacyItem[]][] = [
  ['Overview', 'overview', [
    { id: 'dashboard', path: '/', permission: 'dashboard.view' }, { id: 'executive', path: '/executive', permission: 'dashboard.view' }]],
  ['Discovery & Inventory', 'discover', [
    { id: 'discovery', path: '/discovery', permission: 'assets.view' }, { id: 'assets', path: '/assets', permission: 'assets.view' },
    { id: 'reconciliation', path: '/reconciliation', permission: 'assets.view' }, { id: 'nonit', path: '/non-it', permission: 'nonit.view' },
    { id: 'hardware', path: '/hardware', permission: 'assets.view' }, { id: 'accessories', path: '/accessories', permission: 'accessories.view' },
    { id: 'software', path: '/software', permission: 'assets.view' }, { id: 'aitools', path: '/ai-tools', permission: 'assets.view' },
    { id: 'network', path: '/network', permission: 'assets.view' }, { id: 'experience', path: '/experience', permission: 'assets.view' },
    { id: 'agents', path: '/agents', permission: 'assets.view' }, { id: 'activity', path: '/activity', permission: 'activity.view' }]],
  ['Remote Support', 'remote', [{ id: 'remote', path: '/remote', permission: 'remote.start' }]],
  ['Infrastructure', 'infrastructure', [{ id: 'cloud', path: '/cloud', permission: 'cloud.view' }, { id: 'lifecycle', path: '/lifecycle', permission: 'lifecycle.view' }]],
  ['Secure & Remediate', 'secure', [
    { id: 'patch', path: '/modules/patch', permission: 'patch.view' }, { id: 'scripts', path: '/modules/scripts', permission: 'scripts.view' },
    { id: 'vuln', path: '/vulnerabilities', permission: 'vuln.view' }, { id: 'config', path: '/security', permission: 'security.view' },
    { id: 'deploy', path: '/modules/deploy', permission: 'deploy.view' }, { id: 'licenses', path: '/modules/licenses', permission: 'licenses.view' },
    { id: 'webapps', path: '/modules/webapps', permission: 'webapps.view' }]],
  ['Security Pack', 'securitypack', [
    { id: 'privilege', path: '/security-pack/privilege', permission: 'privilege.view', module: 'securitypack' },
    { id: 'bitlocker', path: '/security-pack/bitlocker', permission: 'bitlocker.view', module: 'securitypack' },
    { id: 'usb', path: '/security-pack/usb', permission: 'devicecontrol.view', module: 'securitypack' }]],
  ['Insight & Admin', 'insight', [
    { id: 'reports', path: '/reports', permission: 'reports.view' }, { id: 'integrations', path: '/integrations', permission: 'integrations.manage' },
    { id: 'licensing', path: '/licensing', permission: 'licensing.manage', admin: true }, { id: 'audit', path: '/audit', permission: 'audit.view', admin: true },
    { id: 'users', path: '/users', permission: 'users.manage', admin: true }, { id: 'backup', path: '/backup', permission: 'backup.run', admin: true },
    { id: 'settings', path: '/settings', permission: 'settings.manage', admin: true }]],
];
export const LEGACY_ITEMS = LEGACY_NAV.flatMap(([, section, items]) => items.map((i) => ({ ...i, section })));

/** Routes(): the section check of a page opened by its menu address. */
export function legacyClosed(lic: LicenseSummary, i: LegacyItem & { section: string }): boolean {
  const sec = !i.admin ? lic.sections?.find((x) => x.id === i.section) : undefined;
  return !!sec && (!sec.installed || (lic.featuresEnabled && !sec.enabled));
}

/** Shell: whether the menu showed the page, and whether with a lock. */
export function legacyMenu(lic: LicenseSummary, i: LegacyItem & { section: string }, can: (p: string) => boolean): 'open' | 'locked' | 'hidden' {
  const sec = lic.sections?.find((x) => x.id === i.section);
  if (i.permission && !can(i.permission)) return 'hidden';
  if (!i.admin && sec && !sec.installed) return 'hidden';
  const locked = !!sec && lic.featuresEnabled && !sec.enabled;
  const addOn = !!i.module && lic.featuresEnabled && !lic.modules.includes('*') && !lic.modules.includes(i.module);
  return (locked && !i.admin) || addOn ? 'locked' : 'open';
}

/** FirstAllowed(): the start page of a user without the dashboard. */
export const legacyLanding = (can: (p: string) => boolean) => LEGACY_ITEMS.find((i) => i.path !== '/' && (!i.permission || can(i.permission)))?.path;

export const ID = '0f8fad5b-d9cb-469f-a165-70867728950e';
const dev = (path: string, label: string, tab: string) => ({ id: ID, section: { path, label, tab } });
/** Routes(): every address and the page (with its properties) it opened. */
export const LEGACY_ROUTES: [path: string, page: string, props?: object][] = [
  ['/', 'DashboardPage'], ['/dashboard', 'DashboardPage'], ['/executive', 'ExecutivePage'],
  ['/assets', 'AssetsPage'], [`/assets/${ID}`, 'AssetDetailPage', { id: ID }],
  ['/hardware', 'HardwarePage'], [`/hardware/${ID}`, 'AssetDetailPage', dev('/hardware', 'All hardware', 'hardware')],
  ['/software', 'SoftwarePage'], [`/software/devices/${ID}`, 'AssetDetailPage', dev('/software', 'All software', 'software')],
  ['/network', 'NetworkPage'], [`/network/devices/${ID}`, 'AssetDetailPage', dev('/network', 'All network devices', 'network')],
  ['/ai-tools', 'AiToolsPage'], [`/ai-tools/devices/${ID}`, 'AssetDetailPage', dev('/ai-tools', 'AI Tools', 'ai')],
  ['/reconciliation', 'ReconciliationPage'], ['/accessories', 'AccessoriesPage'],
  ['/lifecycle', 'LifecyclePage'], ['/modules/lifecycle', 'LifecyclePage'], ['/lifecycle/labels', 'LabelsPage'], ['/lifecycle/handover', 'HandoverPage'],
  [`/lifecycle/assets/${ID}`, 'LifecycleAssetPage', { id: ID }],
  ['/cloud', 'CloudPage'], ['/modules/cloud', 'CloudPage'], [`/cloud/resources/${ID}`, 'CloudResourcePage', { id: ID }],
  ['/experience', 'ExperiencePage'], ['/security-pack/privilege', 'PrivilegePage'], ['/security-pack/bitlocker', 'BitLockerPage'], ['/security-pack/usb', 'UsbPage'],
  ['/non-it', 'NonItPage'], ['/agents', 'AgentsPage'], ['/activity', 'ActivityPage'], ['/discovery', 'DiscoveryPage'], ['/licensing', 'LicensingPage'],
  ['/users', 'UsersPage'], ['/audit', 'AuditPage'], ['/settings', 'SettingsPage'], ['/backup', 'BackupPage'], ['/account', 'AccountPage'],
  ['/reports', 'ReportsPage'], ['/modules/reports', 'ReportsPage'], ['/reports/new', 'ReportBuilder', { id: null }], [`/reports/${ID}`, 'ReportBuilder', { id: ID }],
  ['/vulnerabilities', 'VulnerabilitiesPage'], ['/modules/vuln', 'VulnerabilitiesPage'], ['/security', 'SecurityPage'], ['/modules/config', 'SecurityPage'],
  ['/integrations', 'IntegrationsPage'], ['/modules/integrations', 'IntegrationsPage'], ['/remote', 'RemotePage'], ['/modules/remote', 'RemotePage'],
  ['/deployment', 'DeploymentPage'], ['/modules/deploy', 'DeploymentPage'], ['/patch', 'PatchPage'], ['/modules/patch', 'PatchPage'],
  ['/scripts', 'ScriptsPage'], ['/modules/scripts', 'ScriptsPage'],
  ['/licenses', 'LicensesPage'], ['/modules/licenses', 'LicensesPage'], [`/modules/licenses/licenses/${ID}`, 'LicensesPage'], [`/modules/licenses/products/${ID}`, 'ProductPage', { id: ID }],
  ['/webapps', 'WebAppsPage'], ['/modules/webapps', 'WebAppsPage'], [`/modules/webapps/${ID}`, 'WebAppPage', { id: ID }],
];
