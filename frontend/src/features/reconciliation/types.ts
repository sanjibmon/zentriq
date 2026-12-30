/** Build 181 (Phase 7): asset identity, scores, history, relationships and reconciliation. */

export interface Score { value: number | null; level: 'high' | 'medium' | 'low' | 'n/a'; reasons: string[] }
export interface ScoreSet { identification: Score; completeness: Score; freshness: Score; agentHealth: Score }

export interface IdentityDecision {
  outcome: 'matched' | 'new' | 'ambiguous'; confidence: number; reasons: string[]; source: string; at: string;
  evidence: { agentId?: string | null; smbiosUuid?: string | null; serial?: string | null; manufacturer?: string | null; model?: string | null; macs?: string[]; hostname?: string | null; fqdn?: string | null; ip?: string | null };
}

export interface AssetIdentityInfo {
  identity: {
    decision: IdentityDecision | null; replacedBy: string | null; mergedInto: string | null; status: string;
    firstDiscovered: string; lastDiscovered: string; lastInventory: string | null;
    identifiers: { kind: string; value: string; firstSeen: string; lastSeen: string; source: string | null }[];
    addresses: { ip: string; mac: string | null; interface: string | null; source: string; firstSeen: string; lastSeen: string; sightings: number; current: boolean }[];
    reviews: { id: number; kind: string; status: string; reason: string; otherAssetId: string | null; createdAt: string; decidedAt: string | null; decidedBy: string | null }[];
    mergedRecords: { id: string; name: string | null; firstSeen: string }[];
  };
  scores: ScoreSet | null;
}

export interface TimelineEntry { at: string; kind: string; change: string; component: string; item: string; old: string | null; new: string | null; source: string | null }

export interface Relationships {
  hostedOn: { assetId: string; name: string; hypervisor: string; vmName: string; state: string | null; lastSeen: string }[];
  virtualMachines: { assetId: string | null; name: string; guestName: string | null; state: string | null; hypervisor: string; biosUuid: string | null; lastSeen: string }[];
  network: { assetId: string | null; name: string | null; port: string | null; peerPort: string | null; kind: string; confidence: string; vlans: number[]; lastSeen: string }[];
  interfaces: { interface: string; mac: string | null; ips: string[]; lastSeen: string }[];
  software: { count: number; sample: string[] };
  aiApplications: { name: string; category: string; status: string; version: string | null; confidence: number; firstSeen: string; lastSeen: string }[];
  agents: { id: string; version: string | null; status: string; enrolledAt: string | null; lastCheckin: string | null; health: string | null }[];
  replacedBy: { assetId: string; name: string } | null;
  replaces: { assetId: string; name: string; retiredAt: string | null }[];
  mergedRecords: number;
}

export interface ReviewAsset {
  id: string; name: string | null; hostname: string | null; fqdn: string | null; ip: string | null; status: string; deviceType: string | null; source: string;
  inventoryStatus: string; manufacturer: string | null; model: string | null; serial: string | null; smbiosUuid: string | null; os: string | null;
  macs: string[]; ips: string[]; agents: { id: string; version: string | null; status: string; lastCheckin: string | null }[];
  firstSeen: string; lastSeen: string; lastInventory: string | null; software: number; identity: IdentityDecision | null;
}

export interface Review {
  id: number; kind: string; status: string; reason: string; evidence: IdentityDecision['evidence'] | null; source: string | null; occurrences: number;
  createdAt: string; lastSeenAt: string; decidedAt: string | null; decidedBy: string | null; note: string | null;
  asset: ReviewAsset | null; other: ReviewAsset | null;
}

export interface ReconSummary {
  days: number; staleDays: number;
  counts: Record<'new' | 'updated' | 'duplicates' | 'unknown' | 'ip_changes' | 'hardware_changes' | 'stale' | 'total', number>;
  scores: Record<'identification' | 'completeness' | 'freshness' | 'agentHealth', { high: number; medium: number; low: number; notApplicable: number; average: number }>;
}

export interface ReconRow {
  asset: {
    id: string; name: string | null; ip: string | null; deviceType: string | null; category: string; source: string; inventoryStatus: string;
    firstSeen: string; lastSeen: string; lastInventory: string | null; manufacturer: string | null; model: string | null; serial: string | null; mac: string | null;
    identity: IdentityDecision | null; changes: { at: string; kind: string; change: string; component: string; item: string; old: string | null; new: string | null }[];
  };
  scores: ScoreSet | null;
}

export const REVIEW_KIND: Record<string, string> = {
  ambiguous_match: 'Ambiguous match',
  possible_match: 'Possible match',
  duplicate: 'Possible duplicate',
  duplicate_candidate: 'Duplicate candidate',
  same_name_different_hardware: 'Same name, other hardware',
  possible_clone: 'Possible cloned machine',
  agent_identity_reused: 'Agent identity reused',
  hardware_identity_changed: 'Hardware identity changed',
};
