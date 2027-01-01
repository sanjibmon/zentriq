// The route table: every address of the console in one place, with its page, title and navigation item. The navigation
// item carries the permission, licence section and licence module (nav.ts). This organizes the console only: what a user
// may read or change is decided by the server on every request.
import type { ReactNode } from 'react';
import { lazyPage } from './lazyPage';
import { StartPage } from './StartPage';
import { groupOf, navItem, navOfPath, type NavItem } from './nav';

const DashboardPage = lazyPage(() => import('../features/dashboard/DashboardPage'), 'DashboardPage');
const ExecutivePage = lazyPage(() => import('../features/executive/ExecutivePage'), 'ExecutivePage');
const DashboardsStart = lazyPage(() => import('../features/dashboards/DashboardsStart'), 'DashboardsStart');
const ExecutiveDashboardPage = lazyPage(() => import('../features/dashboards/ExecutiveDashboardPage'), 'ExecutiveDashboardPage');
const OperationsDashboardPage = lazyPage(() => import('../features/dashboards/OperationsDashboardPage'), 'OperationsDashboardPage');
const SecurityDashboardPage = lazyPage(() => import('../features/dashboards/SecurityDashboardPage'), 'SecurityDashboardPage');
const AssetDashboardPage = lazyPage(() => import('../features/dashboards/AssetDashboardPage'), 'AssetDashboardPage');
const DiscoveryPage = lazyPage(() => import('../features/discovery/DiscoveryPage'), 'DiscoveryPage');
const NetworkPage = lazyPage(() => import('../features/network/NetworkPage'), 'NetworkPage');
const AssetsPage = lazyPage(() => import('../features/assets/AssetsPage'), 'AssetsPage');
const AssetDetailPage = lazyPage(() => import('../features/inventory/AssetDetailPage'), 'AssetDetailPage');
const ReconciliationPage = lazyPage(() => import('../features/reconciliation/ReconciliationPage'), 'ReconciliationPage');
const NonItPage = lazyPage(() => import('../features/nonit/NonItPage'), 'NonItPage');
const HardwarePage = lazyPage(() => import('../features/inventory/HardwarePage'), 'HardwarePage');
const AccessoriesPage = lazyPage(() => import('../features/accessories/AccessoriesPage'), 'AccessoriesPage');
const SoftwarePage = lazyPage(() => import('../features/inventory/SoftwarePage'), 'SoftwarePage');
const AiToolsPage = lazyPage(() => import('../features/aitools/AiToolsPage'), 'AiToolsPage');
const LifecyclePage = lazyPage(() => import('../features/lifecycle/LifecyclePage'), 'LifecyclePage');
const LifecycleAssetPage = lazyPage(() => import('../features/lifecycle/LifecyclePage'), 'LifecycleAssetPage');
const LabelsPage = lazyPage(() => import('../features/lifecycle/PrintPages'), 'LabelsPage');
const HandoverPage = lazyPage(() => import('../features/lifecycle/PrintPages'), 'HandoverPage');
const LicensesPage = lazyPage(() => import('../features/licenses/LicensesPage'), 'LicensesPage');
const ProductPage = lazyPage(() => import('../features/licenses/ProductPage'), 'ProductPage');
const WebAppsPage = lazyPage(() => import('../features/webapps/WebAppsPage'), 'WebAppsPage');
const WebAppPage = lazyPage(() => import('../features/webapps/WebAppPage'), 'WebAppPage');
const CloudPage = lazyPage(() => import('../features/cloud/CloudPage'), 'CloudPage');
const CloudResourcePage = lazyPage(() => import('../features/cloud/CloudResourcePage'), 'CloudResourcePage');
const ExperiencePage = lazyPage(() => import('../features/experience/ExperiencePage'), 'ExperiencePage');
const AgentsPage = lazyPage(() => import('../features/agents/AgentsPage'), 'AgentsPage');
const PatchPage = lazyPage(() => import('../features/patch/PatchPage'), 'PatchPage');
const ScriptsPage = lazyPage(() => import('../features/scripts/ScriptsPage'), 'ScriptsPage');
const DeploymentPage = lazyPage(() => import('../features/deployment/DeploymentPage'), 'DeploymentPage');
const VulnerabilitiesPage = lazyPage(() => import('../features/vulnerabilities/VulnerabilitiesPage'), 'VulnerabilitiesPage');
const SecurityPage = lazyPage(() => import('../features/security/SecurityPage'), 'SecurityPage');
const PrivilegePage = lazyPage(() => import('../features/securitypack/PrivilegePage'), 'PrivilegePage');
const BitLockerPage = lazyPage(() => import('../features/securitypack/BitLockerPage'), 'BitLockerPage');
const UsbPage = lazyPage(() => import('../features/securitypack/UsbPage'), 'UsbPage');
const RemotePage = lazyPage(() => import('../features/remote/RemotePage'), 'RemotePage');
const ActivityPage = lazyPage(() => import('../features/activity/ActivityPage'), 'ActivityPage');
const ReportsPage = lazyPage(() => import('../features/reports/ReportsPage'), 'ReportsPage');
const ReportBuilder = lazyPage(() => import('../features/reports/ReportBuilder'), 'ReportBuilder');
const IntegrationsPage = lazyPage(() => import('../features/integrations/IntegrationsPage'), 'IntegrationsPage');
const LicensingPage = lazyPage(() => import('../features/licensing/LicensingPage'), 'LicensingPage');
const AuditPage = lazyPage(() => import('../features/audit/AuditPage'), 'AuditPage');
const UsersPage = lazyPage(() => import('../features/users/UsersPage'), 'UsersPage');
const BackupPage = lazyPage(() => import('../features/backup/BackupPage'), 'BackupPage');
const SettingsPage = lazyPage(() => import('../features/settings/SettingsPage'), 'SettingsPage');
const AccountPage = lazyPage(() => import('../features/account/AccountPage'), 'AccountPage');

export interface RouteDef {
  /** `:id` stands for a record id (GUID). */
  path: string;
  /** Other addresses of the same page (older links, bookmarks, links in notifications and e-mails). */
  aliases?: string[];
  title: string;
  /** Navigation item: gives the page its group, permission and licence mapping. Without one the page is open to every signed-in user. */
  nav?: string;
  /** A page below its navigation item (a device, a report…): gets a breadcrumb of its own, with the record's name when the page shows it. */
  detail?: boolean;
  /** Users without the permission are taken to their first page instead of "No access" (the start pages). */
  landing?: boolean;
  render: (id: string, query: URLSearchParams) => ReactNode;
}

export const ROUTES: RouteDef[] = [
  // Overview
  // The start page chooses a dashboard. Without a navigation item: it opens for every signed-in user and checks the rights itself.
  { path: '/', title: 'Start page', render: () => <StartPage /> },
  { path: '/dashboard', title: 'Dashboard', nav: 'dashboard', landing: true, render: () => <DashboardPage /> },
  { path: '/executive', title: 'Executive Summary', nav: 'executive', landing: true, render: () => <ExecutivePage /> },
  { path: '/dashboards', title: 'Dashboards', render: () => <DashboardsStart /> },
  { path: '/dashboards/executive', title: 'Executive Dashboard', nav: 'dash-executive', render: () => <ExecutiveDashboardPage /> },
  { path: '/dashboards/operations', title: 'IT Operations Dashboard', nav: 'dash-operations', render: () => <OperationsDashboardPage /> },
  { path: '/dashboards/security', title: 'Security & Compliance Dashboard', nav: 'dash-security', render: () => <SecurityDashboardPage /> },
  { path: '/dashboards/assets', title: 'Asset Intelligence Dashboard', nav: 'dash-assets', render: () => <AssetDashboardPage /> },
  // Discovery & Intelligence
  { path: '/discovery', title: 'Discovery & Scans', nav: 'discovery', render: () => <DiscoveryPage /> },
  { path: '/network', title: 'Network Inventory', nav: 'network', render: () => <NetworkPage /> },
  { path: '/network/devices/:id', title: 'Network device', nav: 'network', detail: true, render: (id) => <AssetDetailPage key={id} id={id} section={{ path: '/network', label: 'All network devices', tab: 'network' }} /> },
  // Asset Management. Devices opened from Hardware, Software, Network or AI pages stay in that section.
  { path: '/assets', title: 'IT Asset Inventory', nav: 'assets', render: () => <AssetsPage /> },
  { path: '/assets/:id', title: 'Device', nav: 'assets', detail: true, render: (id) => <AssetDetailPage key={id} id={id} /> },
  { path: '/reconciliation', title: 'Asset Reconciliation', nav: 'reconciliation', render: () => <ReconciliationPage /> },
  { path: '/non-it', title: 'Non-IT Asset Inventory', nav: 'nonit', render: () => <NonItPage /> },
  { path: '/hardware', title: 'Hardware Inventory', nav: 'hardware', render: () => <HardwarePage /> },
  { path: '/hardware/:id', title: 'Device', nav: 'hardware', detail: true, render: (id) => <AssetDetailPage id={id} section={{ path: '/hardware', label: 'All hardware', tab: 'hardware' }} /> },
  { path: '/accessories', title: 'IT Accessories', nav: 'accessories', render: () => <AccessoriesPage /> },
  // The search text in the address is read when the page opens, so another search opens it again.
  { path: '/software', title: 'Software Inventory', nav: 'software', render: (_id, query) => <SoftwarePage key={query.get('q') ?? ''} /> },
  { path: '/software/devices/:id', title: 'Device', nav: 'software', detail: true, render: (id) => <AssetDetailPage id={id} section={{ path: '/software', label: 'All software', tab: 'software' }} /> },
  { path: '/ai-tools', title: 'AI Asset Intelligence', nav: 'aitools', render: () => <AiToolsPage /> },
  { path: '/ai-tools/devices/:id', title: 'Device', nav: 'aitools', detail: true, render: (id) => <AssetDetailPage key={id} id={id} section={{ path: '/ai-tools', label: 'AI Asset Intelligence', tab: 'ai' }} /> },
  { path: '/lifecycle', aliases: ['/modules/lifecycle'], title: 'Asset Lifecycle', nav: 'lifecycle', render: () => <LifecyclePage /> },
  { path: '/lifecycle/labels', title: 'Asset labels', nav: 'lifecycle', detail: true, render: () => <LabelsPage /> },
  { path: '/lifecycle/handover', title: 'Handover form', nav: 'lifecycle', detail: true, render: () => <HandoverPage /> },
  { path: '/lifecycle/assets/:id', title: 'Asset', nav: 'lifecycle', detail: true, render: (id) => <LifecycleAssetPage id={id} /> },
  { path: '/modules/licenses', aliases: ['/licenses'], title: 'Software License Management', nav: 'licenses', render: () => <LicensesPage /> },
  // One licence opens in the list (the page reads the id from the address).
  { path: '/modules/licenses/licenses/:id', title: 'Licence', nav: 'licenses', detail: true, render: () => <LicensesPage /> },
  { path: '/modules/licenses/products/:id', title: 'Software product', nav: 'licenses', detail: true, render: (id) => <ProductPage key={id} id={id} /> },
  { path: '/modules/webapps', aliases: ['/webapps'], title: 'SaaS & Application Inventory', nav: 'webapps', render: () => <WebAppsPage /> },
  { path: '/modules/webapps/:id', title: 'Web app', nav: 'webapps', detail: true, render: (id) => <WebAppPage key={id} id={id} /> },
  // Infrastructure Management
  { path: '/cloud', aliases: ['/modules/cloud'], title: 'Cloud & Infrastructure', nav: 'cloud', render: () => <CloudPage /> },
  { path: '/cloud/resources/:id', title: 'Cloud resource', nav: 'cloud', detail: true, render: (id) => <CloudResourcePage key={id} id={id} /> },
  // Endpoint Management
  { path: '/experience', title: 'Device Experience', nav: 'experience', render: () => <ExperiencePage /> },
  { path: '/agents', title: 'Endpoint Agents', nav: 'agents', render: () => <AgentsPage /> },
  { path: '/modules/patch', aliases: ['/patch'], title: 'Patch Management', nav: 'patch', render: () => <PatchPage /> },
  { path: '/modules/scripts', aliases: ['/scripts'], title: 'Scripts & Remediation', nav: 'scripts', render: () => <ScriptsPage /> },
  { path: '/modules/deploy', aliases: ['/deployment'], title: 'Software Deployment', nav: 'deploy', render: () => <DeploymentPage /> },
  // Security & Compliance
  { path: '/vulnerabilities', aliases: ['/modules/vuln'], title: 'Vulnerability Management', nav: 'vuln', render: () => <VulnerabilitiesPage /> },
  { path: '/security', aliases: ['/modules/config'], title: 'Security Configuration', nav: 'config', render: () => <SecurityPage /> },
  { path: '/security-pack/privilege', title: 'Endpoint Privilege', nav: 'privilege', render: () => <PrivilegePage /> },
  { path: '/security-pack/bitlocker', title: 'BitLocker & Encryption', nav: 'bitlocker', render: () => <BitLockerPage /> },
  { path: '/security-pack/usb', title: 'USB Device Control', nav: 'usb', render: () => <UsbPage /> },
  // Remote Support
  { path: '/remote', aliases: ['/modules/remote'], title: 'Remote Support', nav: 'remote', render: () => <RemotePage /> },
  // Insights & Automation
  { path: '/activity', title: 'Activity & Events', nav: 'activity', render: () => <ActivityPage /> },
  { path: '/reports', aliases: ['/modules/reports'], title: 'Reports & Analytics', nav: 'reports', render: () => <ReportsPage /> },
  { path: '/reports/new', title: 'New report', nav: 'reports', detail: true, render: () => <ReportBuilder id={null} /> },
  { path: '/reports/:id', title: 'Report', nav: 'reports', detail: true, render: (id) => <ReportBuilder key={id} id={id} /> },
  { path: '/integrations', aliases: ['/modules/integrations'], title: 'Integrations & Automation', nav: 'integrations', render: () => <IntegrationsPage /> },
  // Administration
  { path: '/licensing', title: 'Licensing', nav: 'licensing', render: () => <LicensingPage /> },
  { path: '/audit', title: 'Audit Logs', nav: 'audit', render: () => <AuditPage /> },
  { path: '/users', title: 'Users, Roles & Groups', nav: 'users', render: () => <UsersPage /> },
  { path: '/backup', title: 'Backup & Restore', nav: 'backup', render: () => <BackupPage /> },
  { path: '/settings', title: 'System Settings', nav: 'settings', render: () => <SettingsPage /> },
  // Every signed-in user
  { path: '/account', title: 'My account', render: () => <AccountPage /> },
];

const GUID = '([0-9a-f-]{36})';
const COMPILED = ROUTES.flatMap((route) => [route.path, ...(route.aliases ?? [])].map((p) => ({
  route,
  // Fixed addresses match exactly; addresses with a record id also match in capitals, as before the route table.
  test: p.includes(':id') ? new RegExp(`^${p.replace(':id', GUID)}$`, 'i') : p,
})));

export interface RouteMatch { route: RouteDef; id: string; item: NavItem | null }

export function matchRoute(path: string): RouteMatch | null {
  for (const { route, test } of COMPILED) {
    if (typeof test === 'string') { if (test === path) return { route, id: '', item: route.nav ? navItem(route.nav) ?? null : null }; continue; }
    const m = test.exec(path);
    if (m) return { route, id: m[1]!, item: route.nav ? navItem(route.nav) ?? null : null };
  }
  return null;
}

/** The navigation item of an address: from the route table (aliases included), otherwise from the closest menu path. */
export function itemOfPath(path: string): NavItem | null {
  const m = matchRoute(path);
  return m ? m.item : navOfPath(path);
}

export interface Crumb { label: string; to?: string }

/**
 * Breadcrumbs from the route table and the navigation: group › page › record. `pageTitle` is the title the open page
 * shows (a device name, a report name); until it is known the route's own title stands in.
 */
export function crumbsOf(path: string, pageTitle?: string | null): Crumb[] {
  const m = matchRoute(path);
  const item = itemOfPath(path);
  const out: Crumb[] = [];
  const group = item && groupOf(item.id);
  if (group) out.push({ label: group });
  if (!m) {
    if (item) out.push({ label: item.label, to: item.path });
    out.push({ label: 'Page not found' });
    return out;
  }
  if (!item) return [{ label: m.route.title }];
  if (!m.route.detail) { out.push({ label: item.label }); return out; }
  out.push({ label: item.label, to: item.path }, { label: pageTitle || m.route.title });
  return out;
}

/** Browser tab title. */
export function documentTitle(path: string, pageTitle?: string | null): string {
  const last = crumbsOf(path, pageTitle).at(-1);
  return last ? `${last.label} · Zentriq` : 'Zentriq';
}
