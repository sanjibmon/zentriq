// Response shapes of the Zentriq API (camelCase JSON).

export interface Paged<T> {
  items: T[];
  total: number;
  page: number;
  pageSize: number;
}

export interface LicenseSummary {
  mode: string;
  summary: string;
  expiresAt: string | null;
  daysRemaining: number | null;
  featuresEnabled: boolean;
  modules: string[];
  /** 'trial', 'standard', 'advanced' or null (custom module list). */
  edition?: string | null;
  /** Product sections: installed on this server (Standard / Advanced setup) and enabled by the trial or license. */
  sections?: SectionInfo[];
}

export interface SectionInfo { id: string; title: string; installed: boolean; enabled: boolean; standard: boolean; /** 'standard', 'advanced' or 'addon'. */ offer?: string }

export interface Me {
  id: string;
  email: string;
  displayName: string;
  mfaEnabled: boolean;
  /** MFA is mandatory and not set up yet: the session has no permissions until enrollment is confirmed. */
  mfaEnrollmentRequired?: boolean;
  /** Sign out after this many minutes without activity; 0 = never. */
  idleSignoutMinutes?: number;
  roles: { id: string; name: string }[];
  permissions: string[];
  license: LicenseSummary;
}

export interface MfaEnrollment {
  secret: string;
  otpauthUri: string;
  qrSvg: string;
}

export interface SmtpConfig {
  enabled: boolean;
  host: string | null;
  port: number;
  security: 'starttls' | 'none';
  username: string | null;
  hasPassword: boolean;
  fromAddress: string | null;
  fromName: string | null;
  consoleUrl: string | null;
  defaultConsoleUrl: string;
}

export interface SetupStatus {
  installed: boolean;
  initialized: boolean;
  productVersion: string | null;
  licenseMode: string;
  trialExpiresAt: string | null;
}

export interface LoginResult {
  ok?: boolean;
  mfaRequired?: boolean;
  mfaEnrollmentRequired?: boolean;
}

export interface Asset {
  id: string;
  departmentId?: string | null;
  department?: string | null;
  locationId?: string | null;
  location?: string | null;
  hostname: string | null;
  fqdn: string | null;
  ip: string | null;
  serialNumber: string | null;
  category: string;
  workload: string;
  osFamily: string | null;
  osName: string | null;
  status: string;
  criticality: string;
  ownerName: string | null;
  source: string;
  inventoryStatus: string;
  firstSeenAt: string;
  lastSeenAt: string;
  lastInventoryAt: string | null;
  rowVersion?: number;
  /** IPv4 addresses from the latest inventory (primary first). */
  ipv4?: string[] | null;
  /** Only present when System Settings › Display › Show IPv6 is on. */
  ipv6?: string[] | null;
  loggedOnUser?: string | null;
  chassis?: string | null;
  isVirtual?: boolean | null;
  agentId?: string | null;
  agentHealth?: 'online' | 'stale' | 'offline' | 'never' | null;
  inventorySource?: string | null;
  agentLastCheckinAt?: string | null;
  lastContactAt?: string | null;
  offlineDays?: number | null;
  online?: boolean | null;
  agentCheckinMinutes?: number | null;
  /** Version of the Zentriq Agent and when it enrolled (build 172). */
  agentVersion?: string | null;
  agentEnrolledAt?: string | null;
  /** Device type key (see features/assets/deviceTypes.ts); deviceTypeManual when an administrator chose it. */
  deviceType?: string | null;
  deviceTypeManual?: boolean;
  manufacturer?: string | null;
  model?: string | null;
  /** How the device was recognised without credentials (web interface, SNMP, ports). */
  identifiedBy?: string[] | null;
  /** Hardware details typed in by an administrator; used where the device does not report a value. */
  manualManufacturer?: string | null;
  manualModel?: string | null;
  manualSerial?: string | null;
  /** Which of manufacturer / model / serialNumber come from the manually entered values. */
  enteredManually?: ('manufacturer' | 'model' | 'serialNumber')[] | null;
}

export interface KeyCount {
  key: string;
  count: number;
}

export interface AssetSummary {
  total: number;
  retired: number;
  stale: number;
  byCategory: KeyCount[];
  byOs: KeyCount[];
  byInventory: KeyCount[];
  byCriticality: KeyCount[];
}

export interface Scan {
  id: string;
  number: number;
  name: string;
  scanType: string;
  status: string;
  totalTargets: number;
  processed: number;
  assetsCreated: number;
  assetsUpdated: number;
  createdAt: string;
  startedAt: string | null;
  finishedAt: string | null;
  error: string | null;
  counts: Record<string, number>;
  /** Build 173: what the running scan is doing, results by reachability, devices present and errors. */
  phase?: string | null;
  reachability?: Record<string, number>;
  discovered?: number;
  errors?: number;
}

/** A service seen on an address (build 173). */
export interface ServiceSeen { port: number; protocol: 'tcp' | 'udp'; name: string; category: string; detail: string | null }

export interface DiscoveredAddress {
  id: string;
  ip: string;
  assetId: string | null;
  hostname: string | null;
  mac: string | null;
  reachability: string;
  methods: string[];
  openPorts: number[];
  udpServices: string[];
  services: ServiceSeen[];
  responseMs: number | null;
  firstSeenAt: string | null;
  lastSeenAt: string | null;
  lastCheckedAt: string;
  lastScanId: string | null;
  timesSeen: number;
  deviceType: string | null;
}

export interface PortProfile { id: string; name: string; description: string; tcpPorts: number[]; udpProbes: string[]; icmp: boolean; builtin: boolean; isDefault: boolean }

export interface DiscoveryNetwork {
  id: string; name: string; targets: string; exclusions: string; locationId: string | null; location: string | null;
  vlan: number | null; segment: string | null; description: string; updatedAt: string;
}

export interface DiscoverySchedule { kind: 'hourly' | 'daily' | 'weekly'; time?: string | null; days?: number[] | null; everyHours?: number | null; timeZone?: string | null }

export interface DiscoveryProfile {
  id: string; name: string; description: string; scanType: string; config: Record<string, unknown>; enabled: boolean; shared: boolean; ownerId: string | null;
  schedule: DiscoverySchedule | null; scheduleText: string | null; nextRunAt: string | null; lastRunAt: string | null; lastScanId: string | null; updatedAt: string;
}

export interface Job {
  id: string;
  jobType: string;
  status: string;
  attempts: number;
  maxAttempts: number;
  progressPct: number | null;
  progressText: string | null;
  lastError: string | null;
  createdAt: string;
  startedAt: string | null;
  finishedAt: string | null;
}

export interface WorkloadUsage {
  workload: string;
  billable: number;
  limit: number | null;
  title?: string;
  /** Licensed metric (devices, nonit_assets, cloud_instances, technicians); false for the per-type breakdown of IT devices. */
  metric?: boolean;
}

export interface LicensingStatus extends LicenseSummary {
  limits: Record<string, number>;
  usage: WorkloadUsage[];
  installationId: string | null;
  trial: { startedAt: string; expiresAt: string } | null;
  license: {
    licenseId: string;
    customerName: string;
    keyId: string;
    issuedAt: string;
    expiresAt: string;
    graceDays: number;
    modules: string[];
  } | null;
  licensee: Licensee | null;
  warning?: string | null;
  editionTitle?: string;
  /** 'subscription' or 'perpetual' (licenses from the license server); null for trial, free tier and older licenses. */
  licenseType?: string | null;
  supportUntil?: string | null;
  /** 'online' (license key, check-ins) or 'offline' (imported license file). */
  activation?: string | null;
  leaseUntil?: string | null;
  revoked?: { licenseId: string; customerName: string } | null;
  online?: {
    serverUrl: string;
    active: boolean;
    keyHint: string | null;
    licenseId: string | null;
    activatedAt: string | null;
    activatedBy: string | null;
    lastAttemptAt: string | null;
    lastCheckinAt: string | null;
    lastStatus: string | null;
    lastMessage: string | null;
  };
  plans?: { trial: Record<string, number>; free: Record<string, number>; nonItPacks: number[]; subscriptionYears: number[] };
  releaseDate?: string;
}

export interface UserRow {
  id: string;
  /** local | ldap (Active Directory) | entra (Microsoft Entra ID) */
  authSource?: 'local' | 'ldap' | 'entra';
  /** Roles from mapped directory groups. */
  directoryRoles?: string[];
  email: string;
  displayName: string;
  status: string;
  mfaEnabled: boolean;
  lastLoginAt: string | null;
  createdAt: string;
  locked: boolean;
  roles: { id: string; name: string }[];
  /** Groups the user is in, with the names of the roles each gives. */
  groups?: { id: string; name: string; roles: string[] }[];
  /** Access rules (build 136): expiry, sign-in hours (server time, 0 = Sunday), allowed networks. */
  access?: { expiresAt: string | null; hours: { days: number[]; from: string; to: string } | null; networks: string[]; expired?: boolean };
}

export interface Role {
  id: string;
  name: string;
  description: string;
  builtIn: boolean;
  permissions: string[];
}

export interface AuditEvent {
  id: number;
  occurredAt: string;
  actorName: string;
  sourceIp: string | null;
  action: string;
  target: string | null;
  outcome: string;
  detail: unknown;
}

export interface SystemInfo {
  productVersion: string;
  installationId: string | null;
  initializedAt: string | null;
  schemaVersion: number;
  expectedSchemaVersion: number;
  postgresVersion: string | null;
  database: { host: string; port: number; database: string };
  https: { port: number; hostName: string };
  paths: { root: string; logs: string; backups: string };
  workers: { workerId: string; hostName: string; version: string; startedAt: string; lastBeatAt: string; healthy: boolean }[];
  history: { occurredAt: string; action: string; fromVersion: string | null; toVersion: string | null; outcome: string }[];
}

export interface BackupFile {
  name: string;
  sizeBytes: number;
  createdAt: string;
}

export interface Licensee {
  company: string;
  contactName: string | null;
  contactEmail: string | null;
  contactPhone: string | null;
  address: string | null;
  country: string | null;
  taxId: string | null;
}

export interface OrganizationProfile {
  id: string;
  name: string;
  legalName: string | null;
  addressLine1: string | null;
  addressLine2: string | null;
  city: string | null;
  stateRegion: string | null;
  postalCode: string | null;
  country: string | null;
  taxId: string | null;
  website: string | null;
  contactName: string | null;
  contactEmail: string | null;
  contactPhone: string | null;
  updatedAt: string;
}

export interface OrganizationResponse {
  profile: OrganizationProfile | null;
  licensee: Licensee | null;
}

export interface Credential {
  id: string;
  name: string;
  kind: string;
  username: string | null;
  description: string | null;
  allowedScope: string | null;
  options: Record<string, unknown>;
  createdAt: string;
  rotatedAt: string;
  lastUsedAt: string | null;
}

export interface SshHostKey {
  host: string;
  keyType: string;
  fingerprint: string;
  firstSeenAt: string;
  lastSeenAt: string;
}

export interface AgentRow {
  id: string;
  /** windows-x64 | linux-x64 | linux-arm64 | macos-x64 | macos-arm64 */
  platform?: string;
  checkinMinutes: number;
  inventoryMinutes: number;
  online: boolean;
  lastOutage: { from: string; to: string | null } | null;
  uninstallProtected: boolean;
  /** The agent keeps a live connection (online/offline within seconds). */
  live?: boolean;
  /** The live connection is open right now. */
  connected?: boolean;
  status: string;
  health: 'online' | 'stale' | 'offline' | 'never' | 'revoked' | 'replaced';
  version: string;
  hostname: string | null;
  osName: string | null;
  lastIp: string | null;
  enrolledAt: string;
  lastCheckinAt: string | null;
  lastInventoryAt: string | null;
  certificateExpires: string | null;
  assetId: string | null;
  revokedAt: string | null;
  enrollmentCode: string | null;
  canSelfUpdate?: boolean;
  updateAvailable?: boolean;
  latestVersion?: string | null;
  update?: { status: string; target: string; detail: string | null; requestedAt: string; completedAt: string | null; automatic?: boolean } | null;
  /** Tamper protection on the device (state reported by the agent) and the last change it undid or refused. */
  tamper?: { state: 'on' | 'pending' | 'paused' | 'off' | null; until: string | null; lastAt: string | null; last: string | null };
  /** The agent can be paused, restarted or disabled from the console. */
  canControl?: boolean;
  /** Build 177: evaluated health, inventory synchronisation, the agent's own report and endpoint identity. */
  healthStatus?: AgentHealthStatus | null;
  sync?: AgentSyncStatus | null;
  problems?: string[] | null;
  warnings?: string[] | null;
  report?: AgentHealthReport | null;
  reportAt?: string | null;
  lastInventoryResult?: string | null;
  lastInventoryError?: string | null;
  identity?: { agentId: string; certificateThumbprint: string | null; enrolledAt: string; serialNumber: string | null; assetHostname: string | null; smbiosUuid: string | null } | null;
}

export type AgentHealthStatus = 'healthy' | 'warning' | 'unhealthy' | 'offline' | 'never' | 'revoked';
export type AgentSyncStatus = 'synced' | 'due' | 'stale' | 'failed' | 'queued' | 'never';

export interface AgentHealthReport {
  collectorErrors: number; collectorErrorSamples: string[] | null; lastCollectedUtc: string | null; lastCollectMs: number | null; lastInventoryBytes: number | null;
  lastUploadError: string | null; lastUploadErrorUtc: string | null; queuedInventoryBytes: number | null; queuedSinceUtc: string | null;
  startedUtc: string | null; workingSetMb: number | null; dataFreeMb: number | null; logWarnings24h: number | null; logErrors24h: number | null;
  clockUtc: string | null; lastUpdateRefusal: string | null;
}

export interface AgentSummary {
  registered: number; online: number; offline: number; neverConnected: number; healthy: number; warning: number; unhealthy: number; outdated: number;
  offlineOver7Days: number; sync: Record<string, number>; versions: { version: string; agents: number; latest: boolean }[];
  platforms: Record<string, number>; latest: Record<string, string | null>; lastCheckin: string | null; problems: { problem: string; agents: number }[];
}

export interface EnrollmentToken {
  id: string;
  name: string;
  serverUrl: string;
  maxUses: number | null;
  uses: number;
  expiresAt: string;
  revokedAt: string | null;
  createdAt: string;
  createdBy: string | null;
  state: string;
}

export interface LinuxPackages {
  version: string | null;
  files: { platform: string; format: string; url: string; size: number; sha256: string }[];
  installScript: boolean;
}

export interface AgentPackage {
  package: { url: string; size: number; version: string | null } | null;
  linuxPackages?: LinuxPackages | null;
  macPackages?: LinuxPackages | null;
  agentPort: number;
  defaultServerUrl: string;
  enrollmentAvailable: boolean;
}

export interface NewEnrollmentToken {
  id: string;
  checkinMinutes: number;
  inventoryMinutes: number;
  name: string;
  serverUrl: string;
  expiresAt: string;
  maxUses: number | null;
  code: string;
  installCommand: string;
  /** One line for Linux devices (null when this server has no Linux agent packages). */
  linuxInstallCommand?: string | null;
  linuxPackages?: LinuxPackages | null;
  /** One line for Macs (null when this server has no macOS agent packages). */
  macInstallCommand?: string | null;
  macPackages?: LinuxPackages | null;
}

export interface SoftwareRow {
  name: string;
  publisher: string | null;
  installs: number;
  versions: number;
  latestVersions: string[];
  /** desktop | server | development | database | security | backup | virtualization | container | ai | system | other (build 176). */
  category?: string;
}

export interface SoftwareInstall {
  department?: string | null;
  location?: string | null;
  publisher?: string | null;
  assetId: string;
  hostname: string | null;
  ip: string | null;
  osName: string | null;
  version: string | null;
  installedOn: string | null;
  source: string;
  /** ready = agent can uninstall; old = agent too old; none = no agent. */
  agent?: 'ready' | 'old' | 'none';
  lastUninstall?: { status: string; detail: string | null } | null;
}

export interface HardwareRow {
  assetId: string;
  departmentId?: string | null;
  department?: string | null;
  locationId?: string | null;
  location?: string | null;
  ip?: string | null;
  hostname: string | null;
  category: string;
  osName: string | null;
  vendor: string | null;
  model: string | null;
  serialNumber: string | null;
  /** Which of manufacturer (vendor) / model / serialNumber were entered manually. */
  enteredManually?: string[];
  cpu: string | null;
  cpuCores: number | null;
  ramGb: number | null;
  chassis: string | null;
  diskGb: number;
  source: string | null;
  collectedAt: string;
}

/** A running process (no command line: those can hold secrets). */
export interface InventoryProcess { name: string; pid: number; parentPid: number | null; path: string | null; user: string | null; memoryBytes: number | null; startedAt: string | null }

/** A Windows scheduled task, systemd timer or cron.d entry. */
export interface InventoryScheduledTask { name: string; path: string | null; kind: 'task' | 'timer' | 'cron'; state: string | null; author: string | null; nextRun: string | null; lastRun: string | null; builtIn: boolean }

/** GET /assets/{id}/virtualization */
export interface AssetVirtualization {
  platform: string | null; isVirtual: boolean | null; hypervisor: string | null; hypervisorVersion: string | null;
  vms: { vmId: string; name: string; biosUuid: string | null; state: string | null; generation: string | null; guestAssetId: string | null; guestName: string | null; lastSeen: string }[];
  runsOn: { source: string; hostAssetId: string | null; hostName: string | null; hypervisor: string | null; vmName: string | null; state: string | null }[];
}

/** Normalized inventory document (see backend Zentriq.Inventory.InventoryDocument). */
export interface InventoryDocument {
  source: string;
  collectedAt: string;
  collectorVersion: string | null;
  device: Record<string, string | null>;
  os: Record<string, string | boolean | null>;
  hardware: {
    cpuName: string | null; cpuCores: number | null; cpuThreads: number | null; memoryBytes: number | null;
    biosVendor: string | null; biosVersion: string | null; biosDate: string | null; tpmPresent: boolean | null; tpmVersion: string | null; isVirtual: boolean | null;
    virtualPlatform?: string | null; hypervisor?: string | null; hypervisorVersion?: string | null;
    disks: { model: string | null; serial: string | null; sizeBytes: number | null; mediaType: string | null; interface: string | null }[];
    volumes: { name: string | null; fileSystem: string | null; sizeBytes: number | null; freeBytes: number | null; encrypted: boolean | null }[];
  };
  network: { name: string | null; mac: string | null; ipv4: string[]; ipv6: string[]; gateway: string | null; dhcp: boolean | null; speedMbps: number | null; alias?: string | null; status?: string | null }[];
  printer?: { pageCount: number | null; status: string | null; supplies: { name: string; levelPercent: number | null }[] } | null;
  ports?: { physical: number; up: number; routing: boolean | null; switching: boolean | null } | null;
  patches: { id: string; description: string | null; installedOn: string | null }[];
  services: { name: string; displayName: string | null; state: string | null; startMode: string | null; account?: string | null; path?: string | null; pid?: number | null }[];
  processes?: InventoryProcess[] | null;
  scheduledTasks?: InventoryScheduledTask[] | null;
  virtualMachines?: { name: string; id: string | null; biosUuid: string | null; state: string | null; generation: string | null }[] | null;
  security: { antivirus: { name: string; enabled: boolean | null; upToDate: boolean | null }[]; firewallEnabled: boolean | null; diskEncryption: boolean | null; secureBoot: boolean | null };
  users: { loggedOn: string | null; localAdmins: string[] };
  errors: string[];
}

export interface AssetInventory {
  source: string | null;
  collectedAt: string | null;
  document: InventoryDocument | null;
  hardware: (Omit<HardwareRow, 'assetId' | 'hostname' | 'category' | 'osName' | 'diskGb'> & { cpuThreads: number | null; smbiosUuid: string | null }) | null;
  software: { name: string; publisher: string | null; version: string | null; installedOn: string | null; architecture: string | null; source: string; installLocation?: string | null }[];
  agent: { id: string; status: string; version: string; lastCheckinAt: string | null; lastInventoryAt: string | null } | null;
  identifiers: { kind: string; value: string }[];
}

export interface ScanResultRow {
  id: number;
  target: string;
  ip: string | null;
  hostname: string | null;
  status: string;
  openPorts: number[] | null;
  detail: string | null;
  assetId: string | null;
  assetCreated: boolean;
  durationMs: number | null;
  recordedAt: string;
  protocol: string | null;
  credentialId: string | null;
  /** Build 173 (null for results of earlier scans). */
  reachability?: string | null;
  methods?: string[];
  responseMs?: number | null;
  mac?: string | null;
  udpServices?: string[];
  services?: ServiceSeen[];
}

export interface DirectoryConnection {
  id: string;
  name: string;
  serverHost: string | null;
  dcName: string | null;
  port: number;
  ldaps: boolean;
  verifyCertificate: boolean;
  baseDn: string | null;
  username: string | null;
  inactiveDays: number;
  lastSyncAt: string | null;
  lastSyncStatus: string | null;
  lastError: string | null;
  counts: Record<string, number>;
  createdAt: string;
  lastValidatedAt: string | null;
  syncJobStatus: string | null;
}

export interface DirectoryTestResult {
  ok: boolean;
  message: string;
  defaultNamingContext: string | null;
  dnsHostName: string | null;
  sampleCount: number | null;
}

export interface DirectoryObject {
  id: string;
  objectClass: 'computer' | 'user' | 'group' | 'organizationalUnit' | string;
  name: string | null;
  samAccountName: string | null;
  displayName: string | null;
  mail: string | null;
  userPrincipalName: string | null;
  dnsHostName: string | null;
  operatingSystem: string | null;
  operatingSystemVersion: string | null;
  enabled: boolean | null;
  lastLogon: string | null;
  whenCreated: string | null;
  passwordLastSet: string | null;
  department: string | null;
  title: string | null;
  description: string | null;
  distinguishedName: string;
  parentDn: string | null;
  memberOf: string[];
  syncedAt: string;
  connectionId: string;
  assetId: string | null;
}

/** rest: the sum of the values after the largest ones (shown as Other), not a value of that name. */
export interface KC { key: string; count: number; rest?: boolean }
export interface Overview {
  kpi: Record<'assets' | 'servers' | 'endpoints' | 'networkDevices' | 'inventoried' | 'withAgent' | 'agentsOnline' | 'agents' | 'virtual' | 'stale' | 'newLast7' | 'retired' | 'softwareTitles' | 'softwareInstalls' | 'scans30' | 'lowDisk', number> & { offline7?: number; offline15?: number; offline30?: number; offline60?: number; offline90?: number };
  byCategory: KC[]; byOs: KC[]; byInventory: KC[]; byCriticality: KC[]; byType: KC[]; byManufacturer: KC[]; coverage: KC[]; agentHealth: KC[];
  ram: KC[]; topSoftware: KC[]; scanResults: KC[]; seen: KC[]; offline?: { days: number; count: number }[]; cores: KC[]; cpu: KC[]; disk: KC[]; free: KC[]; byDepartment?: KC[]; byLocation?: KC[];
  posture: { key: string; yes: number; no: number; unknown: number }[];
  trend: { day: string; new: number; total: number }[];
  generatedAt: string;
}

export interface AgentSettings { checkinMinutes: number; inventoryMinutes: number; uninstallProtection: boolean; autoUpdate: boolean; autoUpdateMax: number }
export interface AgentSettingsResponse { settings: AgentSettings; checkinChoices: number[]; inventoryChoices: number[] }

// ---- AI Tools (build 176) ------------------------------------------------------------------------------------------
export type AiCategory = 'desktop_assistant' | 'coding_assistant' | 'local_llm_runtime' | 'agent_framework' | 'agent_runtime' | 'orchestration' | 'ai_sdk';
export type AiStatusValue = 'unknown' | 'installed' | 'service_registered' | 'network_reachable' | 'running' | 'execution_observed';

export interface AiSummary {
  applications: number; endpoints: number; detections: number; runtimes: number; runtimesRunning: number; frameworks: number; frameworksInUse: number;
  services: number; servicesRunning: number; running: number; agentInstances: number; newLast7Days: number; averageConfidence: number | null;
  lastDetection: string | null; models: number; byCategory: Record<string, number>; byStatus: Record<string, number>; byOs: Record<string, number>;
  vendors: string[]; catalogVersion: string; signatures: number;
}

export interface AiDetectionRow {
  id: number; assetId: string; device: string | null; ip: string | null; os: string | null; deviceType: string | null; location: string | null; department: string | null;
  key: string; source: 'inventory' | 'network'; name: string; vendor: string | null; category: AiCategory; version: string | null; status: AiStatusValue;
  installed: boolean; running: boolean; serviceRegistered: boolean; networkReachable: boolean; executionObserved: boolean; agentInstance: boolean;
  confidence: number; models: string[]; endpoints: string[]; firstSeen: string; lastSeen: string; lastChanged: string;
}

export interface AiEvidenceRow { type: string; status: string; detail: string; confidence: number; observedAt?: string }
export interface AiHistoryRow { assetId?: string; device?: string | null; key?: string; name?: string; source?: string; event: 'detected' | 'changed' | 'removed'; status: string | null; version: string | null; confidence?: number | null; detail: string | null; at: string }

export interface AiApplicationRow {
  key: string; name: string; vendor: string | null; category: AiCategory; devices: number; installed: number; running: number; executing: number; network: number;
  agentInstances: number; versions: string[]; confidence: number; firstSeen: string; lastSeen: string;
}

export interface AiSignature {
  key: string; name: string; vendor?: string | null; category: AiCategory; os: string[]; description?: string | null; confidence: 'high' | 'medium' | 'low';
  signatureVersion?: string | null; software?: { name: string; publisher?: string | null }[]; registry?: string[]; packages?: { ecosystem: string; name: string }[];
  executables?: string[]; paths?: string[]; services?: string[]; containers?: string[]; ports?: number[];
  endpoints?: { port?: number | null; path: string; contains: string; versionPattern?: string | null; models?: string | null; loadedPattern?: string | null; network?: boolean; requiresOther?: boolean }[];
  versionPattern?: string | null;
}

export interface AiSignatureList {
  catalogVersion: string; categories: AiCategory[]; ecosystems: string[];
  builtin: { signature: AiSignature; builtin: true; overridden: boolean; enabled: boolean; devices: number }[];
  custom: { signature: AiSignature | null; builtin: false; enabled: boolean; devices: number; updatedAt: string }[];
}

export interface AssetAi {
  detections: (Omit<AiDetectionRow, 'device' | 'ip' | 'os' | 'deviceType' | 'location' | 'department'> & { signatureVersion: string | null; evidence: AiEvidenceRow[] })[];
  history: AiHistoryRow[];
  packages: { pypi: number; npm: number; appx: number; vscode: number };
}
