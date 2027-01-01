import type { IconName } from '../components/icons';

/** Product sections of the licence (Zentriq.Domain ProductSections). Fixed identifiers: never rename. */
export type LicenceSection = 'overview' | 'discover' | 'remote' | 'infrastructure' | 'secure' | 'securitypack' | 'insight';

export interface NavItem {
  id: string;
  /** Display label only; ids, paths, permissions, sections and modules are the stable identifiers. */
  label: string;
  icon: IconName;
  path: string;
  /** Implemented in this release; others show the module status page. */
  ready: boolean;
  permission?: string;
  /** Needs one of these as well: pages that only put together figures of other areas. */
  anyPermission?: string[];
  /** Administration pages (licensing, users, settings, audit): always available, whatever is installed or licensed. */
  admin?: boolean;
  /**
   * The licence section that sells this page. It belongs to the page, not to the menu group it is shown in: a group can
   * mix pages of several sections (Phase 2). Decides whether the page opens or shows what is needed.
   */
  section: LicenceSection;
  /**
   * The licence module the server checks (RequireModule) on the page's API. Left out where the server checks only the
   * permission (agents, hardware and software lists, administration). Only adds a lock in the menu; the server decides.
   */
  module?: string;
  /** Former or other names, for the search. */
  keywords?: string;
}

/** The nine navigation groups. Presentation only: no licence or permission rule may depend on a group. */
export const NAV: [string, NavItem[]][] = [
  ['Overview', [
    { id: 'dashboard', label: 'Dashboard', icon: 'dashboard', path: '/', ready: true, permission: 'dashboard.view', section: 'overview', module: 'dashboards', keywords: 'home' },
    { id: 'executive', label: 'Executive Summary', icon: 'target', path: '/executive', ready: true, permission: 'dashboard.view', section: 'overview', module: 'dashboards', keywords: 'kpi goals management' },
    // Phase 3: read-only dashboards. Each card follows the permission and the licence of its own area as well.
    { id: 'dash-executive', label: 'Executive Dashboard', icon: 'dashboard', path: '/dashboards/executive', ready: true, permission: 'dashboard.view', anyPermission: ['assets.view', 'vuln.view', 'security.view', 'patch.view', 'licenses.view', 'lifecycle.view'], section: 'overview', module: 'dashboards', keywords: 'kpi management overview' },
    { id: 'dash-operations', label: 'IT Operations Dashboard', icon: 'host', path: '/dashboards/operations', ready: true, permission: 'dashboard.view', anyPermission: ['assets.view', 'deploy.view', 'scripts.view', 'lifecycle.view'], section: 'overview', module: 'dashboards', keywords: 'agents hardware software discovery' },
    { id: 'dash-security', label: 'Security & Compliance Dashboard', icon: 'shield', path: '/dashboards/security', ready: true, permission: 'dashboard.view', anyPermission: ['vuln.view', 'security.view', 'patch.view', 'bitlocker.view', 'privilege.view', 'devicecontrol.view', 'assets.view'], section: 'overview', module: 'dashboards', keywords: 'vulnerabilities encryption bitlocker usb patch' },
    { id: 'dash-assets', label: 'Asset Intelligence Dashboard', icon: 'box', path: '/dashboards/assets', ready: true, permission: 'dashboard.view', anyPermission: ['assets.view', 'lifecycle.view', 'licenses.view', 'webapps.view'], section: 'overview', module: 'dashboards', keywords: 'lifecycle warranty software licences saas' },
  ]],
  ['Discovery & Intelligence', [
    { id: 'discovery', label: 'Discovery & Scans', icon: 'radar', path: '/discovery', ready: true, permission: 'assets.view', section: 'discover', module: 'discovery', keywords: 'scan network range credentials' },
    { id: 'network', label: 'Network Inventory', icon: 'network', path: '/network', ready: true, permission: 'assets.view', section: 'discover', module: 'inventory', keywords: 'snmp switch port topology ipam vlan' },
  ]],
  ['Asset Management', [
    { id: 'assets', label: 'IT Asset Inventory', icon: 'box', path: '/assets', ready: true, permission: 'assets.view', section: 'discover', module: 'inventory', keywords: 'devices computers endpoints' },
    { id: 'reconciliation', label: 'Asset Reconciliation', icon: 'link', path: '/reconciliation', ready: true, permission: 'assets.view', section: 'discover', module: 'inventory', keywords: 'duplicates identity merge' },
    { id: 'nonit', label: 'Non-IT Asset Inventory', icon: 'chair', path: '/non-it', ready: true, permission: 'nonit.view', section: 'discover', module: 'inventory', keywords: 'furniture vehicles barcode' },
    { id: 'hardware', label: 'Hardware Inventory', icon: 'cpu', path: '/hardware', ready: true, permission: 'assets.view', section: 'discover', keywords: 'cpu memory disk' },
    { id: 'accessories', label: 'IT Accessories', icon: 'headset', path: '/accessories', ready: true, permission: 'accessories.view', section: 'discover', module: 'inventory', keywords: 'stock keyboards mice' },
    { id: 'software', label: 'Software Inventory', icon: 'apps', path: '/software', ready: true, permission: 'assets.view', section: 'discover', keywords: 'applications programs installed uninstall' },
    { id: 'aitools', label: 'AI Asset Intelligence', icon: 'sparkle', path: '/ai-tools', ready: true, permission: 'assets.view', section: 'discover', module: 'inventory', keywords: 'ai tools llm agents models' },
    { id: 'lifecycle', label: 'Asset Lifecycle', icon: 'cycle', path: '/lifecycle', ready: true, permission: 'lifecycle.view', section: 'infrastructure', module: 'lifecycle', keywords: 'warranty stages handover labels requests contracts' },
    { id: 'licenses', label: 'Software License Management', icon: 'key', path: '/modules/licenses', ready: true, permission: 'licenses.view', section: 'secure', module: 'licenses', keywords: 'software licenses sam product keys compliance' },
    { id: 'webapps', label: 'SaaS & Application Inventory', icon: 'globe', path: '/modules/webapps', ready: true, permission: 'webapps.view', section: 'secure', module: 'webapps', keywords: 'web apps accounts' },
  ]],
  ['Infrastructure Management', [
    { id: 'cloud', label: 'Cloud & Infrastructure', icon: 'cloud', path: '/cloud', ready: true, permission: 'cloud.view', section: 'infrastructure', module: 'cloud', keywords: 'azure aws gcp vmware vsphere hyper-v proxmox nutanix virtual' },
  ]],
  ['Endpoint Management', [
    { id: 'experience', label: 'Device Experience', icon: 'gauge', path: '/experience', ready: true, permission: 'assets.view', section: 'discover', module: 'inventory', keywords: 'score boot crashes performance' },
    { id: 'agents', label: 'Endpoint Agents', icon: 'host', path: '/agents', ready: true, permission: 'assets.view', section: 'discover', keywords: 'agents enrollment deploy agent' },
    { id: 'patch', label: 'Patch Management', icon: 'patch', path: '/modules/patch', ready: true, permission: 'patch.view', section: 'secure', module: 'patch', keywords: 'updates wsus kb' },
    { id: 'scripts', label: 'Scripts & Remediation', icon: 'terminal', path: '/modules/scripts', ready: true, permission: 'scripts.view', section: 'secure', module: 'patch', keywords: 'powershell bash run' },
    { id: 'deploy', label: 'Software Deployment', icon: 'package', path: '/modules/deploy', ready: true, permission: 'deploy.view', section: 'secure', module: 'deployment', keywords: 'packages install self-service software center' },
  ]],
  ['Security & Compliance', [
    { id: 'vuln', label: 'Vulnerability Management', icon: 'bug', path: '/vulnerabilities', ready: true, permission: 'vuln.view', section: 'secure', module: 'vulnerability', keywords: 'cve cvss findings' },
    { id: 'config', label: 'Security Configuration', icon: 'sliders', path: '/security', ready: true, permission: 'security.view', section: 'secure', module: 'configuration', keywords: 'baseline hardening cis' },
    { id: 'privilege', label: 'Endpoint Privilege', icon: 'elevate', path: '/security-pack/privilege', ready: true, permission: 'privilege.view', section: 'securitypack', module: 'securitypack', keywords: 'admin rights elevation epm' },
    { id: 'bitlocker', label: 'BitLocker & Encryption', icon: 'disklock', path: '/security-pack/bitlocker', ready: true, permission: 'bitlocker.view', section: 'securitypack', module: 'securitypack', keywords: 'bitlocker management recovery key' },
    { id: 'usb', label: 'USB Device Control', icon: 'usb', path: '/security-pack/usb', ready: true, permission: 'devicecontrol.view', section: 'securitypack', module: 'securitypack', keywords: 'removable storage' },
  ]],
  ['Remote Support', [
    { id: 'remote', label: 'Remote Support', icon: 'remote', path: '/remote', ready: true, permission: 'remote.start', section: 'remote', module: 'remote', keywords: 'remote desktop session unattended' },
  ]],
  ['Insights & Automation', [
    { id: 'activity', label: 'Activity & Events', icon: 'activity', path: '/activity', ready: true, permission: 'activity.view', section: 'discover', module: 'inventory', keywords: 'activity log actions' },
    { id: 'reports', label: 'Reports & Analytics', icon: 'report', path: '/reports', ready: true, permission: 'reports.view', section: 'insight', module: 'reports', keywords: 'export schedule' },
    { id: 'integrations', label: 'Integrations & Automation', icon: 'plug', path: '/integrations', ready: true, permission: 'integrations.manage', section: 'insight', module: 'integrations', keywords: 'webhook api token rules' },
  ]],
  ['Administration', [
    { id: 'licensing', label: 'Licensing', icon: 'key', path: '/licensing', ready: true, permission: 'licensing.manage', admin: true, section: 'insight', keywords: 'licence edition activation upgrade' },
    { id: 'audit', label: 'Audit Logs', icon: 'log', path: '/audit', ready: true, permission: 'audit.view', admin: true, section: 'insight', keywords: 'log retention' },
    { id: 'users', label: 'Users, Roles & Groups', icon: 'users', path: '/users', ready: true, permission: 'users.manage', admin: true, section: 'insight', keywords: 'permissions sign-in directory' },
    { id: 'backup', label: 'Backup & Restore', icon: 'archive', path: '/backup', ready: true, permission: 'backup.run', admin: true, section: 'insight' },
    { id: 'settings', label: 'System Settings', icon: 'gear', path: '/settings', ready: true, permission: 'settings.manage', admin: true, section: 'insight', keywords: 'smtp company profile certificate' },
  ]],
];

export const ALL_NAV = NAV.flatMap(([, items]) => items);

/** Icon of each navigation group. */
export const GROUP_ICON: Record<string, IconName> = {
  'Overview': 'dashboard', 'Discovery & Intelligence': 'search', 'Asset Management': 'box', 'Infrastructure Management': 'cloud',
  'Endpoint Management': 'monitor', 'Security & Compliance': 'shield', 'Remote Support': 'remote', 'Insights & Automation': 'report', 'Administration': 'gear',
};

/**
 * The start page for users without the dashboard is the first page of this list they may open. It is the menu order from
 * before the nine groups, kept so that nobody starts somewhere else because the menu was rearranged.
 */
export const LANDING_ORDER = ['executive', 'discovery', 'assets', 'reconciliation', 'nonit', 'hardware', 'accessories', 'software', 'aitools', 'network',
  'experience', 'agents', 'activity', 'remote', 'cloud', 'lifecycle', 'patch', 'scripts', 'vuln', 'config', 'deploy', 'licenses', 'webapps', 'privilege',
  'bitlocker', 'usb', 'reports', 'integrations', 'licensing', 'audit', 'users', 'backup', 'settings'];

export const navItem = (id: string): NavItem | undefined => ALL_NAV.find((i) => i.id === id);

/** The navigation group a page is shown in. */
export const groupOf = (id: string): string | null => NAV.find(([, items]) => items.some((i) => i.id === id))?.[0] ?? null;

/** The navigation item a path belongs to (longest matching path wins). Addresses in the route table name their item; this covers the rest. */
export function navOfPath(path: string): NavItem | null {
  let best: NavItem | null = null;
  for (const item of ALL_NAV) {
    const hit = item.path === '/' ? path === '/' : path === item.path || path.startsWith(item.path + '/');
    if (hit && (!best || item.path.length > best.path.length)) best = item;
  }
  return best;
}
