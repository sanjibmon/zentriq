// Where the dashboards get their figures: the existing module APIs, each with the page whose permission and licence apply.
// Nothing is calculated on the server for the dashboards, and no area is asked that the user may not open: the server
// refuses it anyway and records a request for an unlicensed module as a blocked attempt.
// Definitions: docs/modernization/phase3a-dashboard-data-audit.md.
import { api } from '../../api/client';
import type { AiSummary, LicenseSummary, Overview, Paged, Scan, SoftwareRow } from '../../api/types';
import { navState, type Can } from '../../app/access';
import { navItem } from '../../app/nav';
import type { Kpi } from '../executive/ExecutivePage';
import type { Compliance, Summary as SamSummary } from '../licenses/types';
import type { LcSummary } from '../lifecycle/types';
import type { SecOverview } from '../security/types';
import type { VulnOverview } from '../vulnerabilities/types';

export interface AgentsSummary {
  registered: number; online: number; offline: number; neverConnected: number; healthy: number; warning: number; unhealthy: number; outdated: number; offlineOver7Days: number;
  sync: Record<string, number>; versions: { version: string; agents: number; latest: boolean }[]; platforms: Record<string, number>; latest: Record<string, string | null>;
  problems: { problem: string; agents: number }[];
}
export interface PatchSummary { devices: number; scanned: number; upToDate: number; urgentDevices: number; rebootPending: number; scanFailed: number; notScanned: number; missingPatches: number; urgentPatches: number; failed: number; installing: number; installed30d: number }
export interface Policy { groupId: string | null; groupName: string | null; settings: { mode?: string } }
export interface BitLockerSummary { policies: Policy[]; kpis: { devices: number; reporting: number; protected: number; encrypting: number; unprotected: number; noTpm: number; errors: number; withoutKey: number } }
export interface PrivilegeSummary { policies: Policy[]; kpis: { devices: number; reporting: number; toRemove: number; devicesWithExtraAdmins: number; elevations: number; refused: number; pending: number; grants: number; rules: number } }
export interface UsbSummary { policies: Policy[]; kpis: { devices: number; usbDevices: number; blocked: number; readonly: number; files: number; allowed: number } }
export interface WarrantyExpiry { expired: number; d30: number; d90: number; d365: number; later: number; unknown: number; total: number; next: { id: string; name: string; warrantyEnd: string; days: number }[] }
export interface WebAppsSummary {
  apps: number; byStatus: Record<string, number>; byCategory: { name: string; count: number }[]; inUse30d: number; unsanctionedInUse: number; usersSeen30d: number; accounts: number; orphaned: number; inactive: number;
  discovery: boolean; inactiveDays: number; top: { id: string; name: string; status: string; users: number; devices: number }[];
}
interface Dist { high: number; medium: number; low: number; notApplicable: number }
export interface ReconSummary { days: number; staleDays: number; counts: Record<'new' | 'updated' | 'duplicates' | 'unknown' | 'ip_changes' | 'hardware_changes' | 'stale' | 'total', number>; scores: { identification: Dist; completeness: Dist; freshness: Dist } }
export interface ChangesSummary { days: number; kpi: { hardware: number; hardwareDevices: number; software: number; softwareDevices: number; installed: number; uninstalled: number; updated: number; windowsUpdates: number }; trend: { day: string; hardware: number; software: number }[] }
export interface ChangeRow { id: number; assetId: string; hostname: string | null; detectedAt: string; kind: string; change: string; component: string; item: string; oldValue: string | null; newValue: string | null }
export interface ActivityRow { id: string; assetId: string; hostname: string | null; kind: string; target: string; operation: string; status: string; requestedAt: string; requestedBy: string | null }
export interface NewDevice { asset: { id: string; name: string | null; ip: string | null; firstSeen: string; source: string | null } }
export interface DeploySummary { deploymentsOpen: number; deploymentsFailed7d: number; pendingRequests: number; packages: number }
export interface DeployJob { id: string; createdAt: string; operation: string; package: string; version: string | null; devices: number; waiting: number; running: number; succeeded: number; failed: number }
export interface ScriptsSummary { runs7d: number; running: number; succeeded7d: number; failed7d: number }
export interface ExperienceSummary { devices: number; score: number | null; good: number; fair: number; poor: number; crashes: number; hangs: number; bugchecks: number }
export interface SoftwareCategory { category: string; label: string; products: number; devices: number }
export interface AuditRow { id: number; occurredAt: string; actorName: string; action: string; target: string | null; outcome: string }
export interface ExecutiveData { asOf: string; scoped: boolean; kpis: Kpi[] }
interface RunResult { columns: { key: string }[]; rows: unknown[][]; total: number }

/** Parameters of the sources that have filters in their API. */
export interface Params { days?: number; department?: string; location?: string; os?: string }

export interface SourceMap {
  overview: Overview; executive: ExecutiveData; agents: AgentsSummary; recon: ReconSummary; changes: ChangesSummary; experience: ExperienceSummary; ai: AiSummary;
  newDevices: NewDevice[]; changeRows: Paged<ChangeRow>; installedRows: Paged<ChangeRow>; activity: Paged<ActivityRow>; scans: Paged<Scan>; audit: Paged<AuditRow>;
  vuln: VulnOverview; security: SecOverview; patch: PatchSummary; scripts: ScriptsSummary; bitlocker: BitLockerSummary; privilege: PrivilegeSummary; usb: UsbSummary;
  deploy: DeploySummary; deployJobs: DeployJob[]; sam: SamSummary; samProducts: Compliance[]; webapps: WebAppsSummary; lifecycle: LcSummary; warranty: WarrantyExpiry;
  software: Paged<SoftwareRow>; softwareCategories: SoftwareCategory[]; publishers: RunResult;
}
export type SourceId = keyof SourceMap;

interface SourceDef<T> { /** Navigation items whose permission and licence apply (all of them). */ nav: string[]; load: (p: Params) => Promise<T> }
const list = (path: string, query?: Record<string, string | number | undefined>) => <T,>() => api.get<T>(path, query);

/** Scans read for the run figures. The API has no totals by status; more runs than this are marked "at least". */
export const SCAN_ROWS = 100;
const WEEK = 7;

export const SOURCES: { [K in SourceId]: SourceDef<SourceMap[K]> } = {
  overview: { nav: ['dashboard', 'assets'], load: list('/dashboard/overview') },
  executive: { nav: ['executive'], load: list('/executive') },
  agents: { nav: ['agents'], load: list('/agents/summary') },
  recon: { nav: ['reconciliation'], load: (p) => api.get('/reconciliation/summary', { days: p.days ?? WEEK }) },
  changes: { nav: ['software'], load: (p) => api.get('/inventory/changes/summary', { days: p.days ?? 30 }) },
  experience: { nav: ['experience'], load: list('/experience/summary') },
  ai: { nav: ['aitools'], load: list('/ai/summary') },
  newDevices: { nav: ['reconciliation'], load: list('/reconciliation/lists/new', { days: WEEK, limit: 10 }) },
  changeRows: { nav: ['software'], load: list('/inventory/changes', { days: WEEK, pageSize: 10 }) },
  installedRows: { nav: ['software'], load: (p) => api.get('/inventory/changes', { kind: 'software', change: 'installed', days: p.days ?? 30, pageSize: 8 }) },
  activity: { nav: ['activity'], load: list('/activity', { pageSize: 10 }) },
  scans: { nav: ['discovery'], load: list('/discovery/scans', { pageSize: SCAN_ROWS }) },
  audit: { nav: ['audit'], load: list('/audit', { pageSize: 8 }) },
  vuln: { nav: ['vuln'], load: list('/vulnerabilities/overview') },
  security: { nav: ['config'], load: list('/security/overview') },
  patch: { nav: ['patch'], load: list('/patches/summary') },
  scripts: { nav: ['scripts'], load: list('/scripts/summary') },
  bitlocker: { nav: ['bitlocker'], load: list('/security-pack/bitlocker') },
  privilege: { nav: ['privilege'], load: list('/security-pack/privilege') },
  usb: { nav: ['usb'], load: list('/security-pack/usb') },
  deploy: { nav: ['deploy'], load: list('/deployment/summary') },
  deployJobs: { nav: ['deploy'], load: list('/deployment/jobs') },
  sam: { nav: ['licenses'], load: list('/sam/summary') },
  samProducts: { nav: ['licenses'], load: list('/sam/products') },
  webapps: { nav: ['webapps'], load: list('/webapps/summary') },
  lifecycle: { nav: ['lifecycle'], load: list('/lifecycle/summary') },
  warranty: { nav: ['lifecycle'], load: list('/lifecycle/warranty/expiry') },
  software: { nav: ['software'], load: (p) => api.get('/inventory/software', { pageSize: 10, department: p.department, location: p.location, os: p.os }) },
  softwareCategories: { nav: ['software'], load: list('/inventory/software/categories') },
  // The report engine groups in the database, with the caller's permissions. It only reads; the query is in the body.
  publishers: { nav: ['reports', 'software'], load: () => api.post('/reports/run', { dataset: 'software_titles', limit: 10,
    definition: { columns: [], filters: [{ column: 'publisher', op: 'not_empty' }], groupBy: ['publisher'], aggregates: [{ column: 'devices', fn: 'sum' }], sort: [{ column: 'count', dir: 'desc' }] } }) },
};

/** ok: may be asked. locked: the licence does not include it. hidden: no permission, or not installed on this server. */
export type Access = 'ok' | 'locked' | 'hidden';
export function access(id: SourceId, lic: LicenseSummary, can: Can): Access {
  const states = SOURCES[id].nav.map((n) => navState(lic, navItem(n)!, can).state);
  if (states.includes('hidden')) return 'hidden';
  return states.includes('locked') || !lic.featuresEnabled ? 'locked' : 'ok';
}
