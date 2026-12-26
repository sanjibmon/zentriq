import { useEffect } from 'react';
import { api } from '../../api/client';
import type { Credential, DirectoryConnection, DiscoveryNetwork, PortProfile } from '../../api/types';
import { useAuth } from '../../app/auth';
import { useApi } from '../../app/useApi';
import { Callout } from '../../components/ui';
import { KINDS } from './CredentialsPanel';
import { UDP_PROBES } from './reach';

/** Everything a scan needs, as the New scan dialog and the profile dialog edit it (build 173). */
export interface ScanDraft {
  scanType: 'list' | 'ad';
  targetsText: string;
  excludeText: string;
  networkIds: string[];
  credentialIds: string[];
  portProfileId: string;
  /** null: the port profile's own UDP probes and ping setting. */
  udpProbes: string[] | null;
  icmp: boolean | null;
  snmpPublic: boolean;
  followNeighbors: boolean;
  connectionId: string;
  inactiveDays: number | null;
}

export const emptyDraft = (adConnection?: string | null): ScanDraft => ({
  scanType: adConnection ? 'ad' : 'list', targetsText: '', excludeText: '', networkIds: [], credentialIds: [], portProfileId: '', udpProbes: null, icmp: null,
  snmpPublic: true, followNeighbors: true, connectionId: adConnection ?? '', inactiveDays: null,
});

export function draftToRequest(d: ScanDraft, conns: DirectoryConnection[]) {
  const conn = conns.find((c) => c.id === d.connectionId);
  return {
    scanType: d.scanType, targetsText: d.scanType === 'list' ? d.targetsText : null, excludeText: d.excludeText, credentialIds: d.credentialIds,
    networkIds: d.scanType === 'list' ? d.networkIds : [], portProfileId: d.portProfileId || null, udpProbes: d.udpProbes, icmp: d.icmp,
    snmpPublic: d.snmpPublic, followNeighbors: d.followNeighbors,
    directory: d.scanType === 'ad' ? { connectionId: d.connectionId, ldaps: conn?.ldaps ?? true, inactiveDays: d.inactiveDays ?? conn?.inactiveDays ?? null } : null,
  };
}

/** A saved profile's stored request back into the form. */
export function draftFromConfig(c: Record<string, unknown>): ScanDraft {
  const s = (k: string) => (typeof c[k] === 'string' ? (c[k] as string) : '');
  const arr = (k: string) => (Array.isArray(c[k]) ? (c[k] as string[]) : []);
  const dir = (c.directory ?? null) as { connectionId?: string | null; inactiveDays?: number | null } | null;
  return {
    scanType: c.scanType === 'ad' ? 'ad' : 'list', targetsText: s('targetsText'), excludeText: s('excludeText'), networkIds: arr('networkIds'), credentialIds: arr('credentialIds'),
    portProfileId: s('portProfileId'), udpProbes: Array.isArray(c.udpProbes) ? (c.udpProbes as string[]) : null, icmp: typeof c.icmp === 'boolean' ? c.icmp : null,
    snmpPublic: c.snmpPublic !== false, followNeighbors: c.followNeighbors !== false, connectionId: dir?.connectionId ?? '', inactiveDays: dir?.inactiveDays ?? null,
  };
}

export function draftReady(d: ScanDraft) {
  return d.scanType === 'list' ? d.targetsText.trim() !== '' || d.networkIds.length > 0 : d.connectionId !== '';
}

/** Targets, port profile and probes, credentials and options of a scan. */
export function ScanFields({ value, onChange, onAddCredential, credentialsReload }: {
  value: ScanDraft; onChange: (d: ScanDraft) => void; onAddCredential?: () => void; credentialsReload?: number;
}) {
  const { can } = useAuth();
  const creds = useApi(() => api.get<Credential[]>('/credentials'), [credentialsReload]);
  const conns = useApi(() => api.get<DirectoryConnection[]>('/directory/connections'), []);
  const nets = useApi(() => api.get<DiscoveryNetwork[]>('/discovery/networks'), []);
  const profiles = useApi(() => api.get<PortProfile[]>('/discovery/port-profiles'), []);
  const set = (p: Partial<ScanDraft>) => onChange({ ...value, ...p });
  const collectCreds = (creds.data ?? []).filter((c) => c.kind !== 'ldap_bind');
  const conn = (conns.data ?? []).find((c) => c.id === value.connectionId) ?? null;
  const profile = (profiles.data ?? []).find((p) => p.id === value.portProfileId) ?? (profiles.data ?? []).find((p) => p.isDefault) ?? null;
  const udp = value.udpProbes ?? profile?.udpProbes ?? [];
  const icmp = value.icmp ?? profile?.icmp ?? true;

  useEffect(() => {
    if (value.scanType === 'ad' && !value.connectionId && conns.data?.length === 1) onChange({ ...value, connectionId: conns.data[0]!.id });
  }, [conns.data, value, onChange]);

  return (
    <>
      <div className="seg" role="radiogroup" aria-label="Target source">
        <button type="button" className={value.scanType === 'list' ? 'on' : ''} onClick={() => set({ scanType: 'list' })}>IP addresses &amp; networks</button>
        <button type="button" className={value.scanType === 'ad' ? 'on' : ''} onClick={() => set({ scanType: 'ad' })}>Active Directory computers</button>
      </div>
      {value.scanType === 'list' ? (
        <>
          {(nets.data?.length ?? 0) > 0 && (
            <div>
              <div style={{ fontSize: 13, fontWeight: 600, marginBottom: 5 }}>Saved network ranges</div>
              <div className="check-list" style={{ maxHeight: 150, overflow: 'auto' }}>
                {(nets.data ?? []).map((n) => (
                  <label key={n.id}>
                    <input type="checkbox" checked={value.networkIds.includes(n.id)} onChange={(e) => set({ networkIds: e.target.checked ? [...value.networkIds, n.id] : value.networkIds.filter((x) => x !== n.id) })} />
                    <span><b>{n.name}</b> <span className="muted">· <span className="mono">{n.targets.split(/\s+/).slice(0, 3).join(', ')}{n.targets.split(/\s+/).length > 3 ? ' …' : ''}</span>
                      {n.location ? ` · ${n.location}` : ''}{n.vlan ? ` · VLAN ${n.vlan}` : ''}{n.segment ? ` · ${n.segment}` : ''}</span></span>
                  </label>
                ))}
              </div>
            </div>
          )}
          <label>{(nets.data?.length ?? 0) > 0 ? 'More targets (optional)' : 'Targets'}
            <textarea className="in" rows={4} value={value.targetsText} onChange={(e) => set({ targetsText: e.target.value })} required={value.networkIds.length === 0}
              placeholder={'192.168.1.0/24\n192.168.10.0/24\n10.10.0.0/16\n10.20.1.10-10.20.1.50\nsrv-app01.corp.example.com'} />
            <small className="muted">IPv4 addresses, CIDR networks, ranges or host names — one per line or separated by commas. Several subnets, VLANs and sites can be scanned at once.</small>
          </label>
        </>
      ) : (conns.data?.length ?? 0) === 0 && !conns.loading ? (
        <Callout tone="warn" icon="alert">No Active Directory connection yet. Add one on the <b>Active Directory</b> tab (domain controller IP/name, user ID and password, domain or OU), then come back.</Callout>
      ) : (
        <div className="form-grid">
          <label>Active Directory connection
            <select className="in" value={value.connectionId} onChange={(e) => set({ connectionId: e.target.value })} required>
              <option value="">Select…</option>
              {(conns.data ?? []).map((c) => <option key={c.id} value={c.id}>{c.name} — {c.serverHost}</option>)}
            </select>
          </label>
          <label>Skip computers with no logon for (days) <input className="in" type="number" min={0} max={3650} value={value.inactiveDays ?? conn?.inactiveDays ?? 90} onChange={(e) => set({ inactiveDays: Number(e.target.value) })} /></label>
          {conn && <small className="muted full">Enabled computer accounts under <span className="mono">{conn.baseDn}</span> are read from {conn.serverHost} and each is then scanned. Directory presence alone does not prove a computer is online.</small>}
        </div>
      )}
      <label>Exclusions (optional)
        <textarea className="in" rows={2} value={value.excludeText} onChange={(e) => set({ excludeText: e.target.value })} placeholder="10.20.0.1" />
      </label>

      <div>
        <div style={{ fontSize: 13, fontWeight: 600, marginBottom: 5 }}>Port profile and discovery methods</div>
        <div className="form-grid">
          <label>Port profile
            <select className="in" value={value.portProfileId} onChange={(e) => set({ portProfileId: e.target.value, udpProbes: null, icmp: null })}>
              <option value="">{profiles.data?.find((p) => p.isDefault)?.name ?? 'Default'} (default)</option>
              {(profiles.data ?? []).filter((p) => !p.isDefault).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
            </select>
          </label>
          {profile && <small className="muted" style={{ alignSelf: 'end' }}>{profile.tcpPorts.length} TCP port{profile.tcpPorts.length === 1 ? '' : 's'}: <span className="mono">{profile.tcpPorts.slice(0, 14).join(', ')}{profile.tcpPorts.length > 14 ? ' …' : ''}</span></small>}
        </div>
        <div className="check-list" style={{ marginTop: 6 }}>
          <label title="ICMP echo. A device that does not answer ping is still found by its ports, UDP services and ARP.">
            <input type="checkbox" checked={icmp} onChange={(e) => set({ icmp: e.target.checked })} /><span>ICMP ping <span className="muted">· never the only test: blocked ping does not make a device offline</span></span>
          </label>
          {UDP_PROBES.map((u) => (
            <label key={u.id} title={u.help}>
              <input type="checkbox" checked={udp.includes(u.id)} onChange={(e) => set({ udpProbes: e.target.checked ? [...udp, u.id] : udp.filter((x) => x !== u.id) })} />
              <span>{u.label} <span className="muted">· {u.help}</span></span>
            </label>
          ))}
        </div>
        <small className="muted">TCP connection probes, DNS and reverse DNS, HTTP/HTTPS identification and the ARP table (on directly connected subnets) are always used.</small>
      </div>

      <div>
        <div style={{ display: 'flex', alignItems: 'center', marginBottom: 5 }}>
          <div style={{ fontSize: 13, fontWeight: 600, flex: 1 }}>Credentials to collect hardware, software and network inventory</div>
          {can('credentials.manage') && onAddCredential && <button type="button" className="btn sm" onClick={onAddCredential}>Add credential</button>}
        </div>
        {collectCreds.length === 0 ? (
          <small className="muted">No credentials yet. Add a Windows domain/local admin account (WinRM/WMI), an SSH account or an SNMP community.</small>
        ) : (
          <div className="check-list">
            {collectCreds.map((c) => (
              <label key={c.id}>
                <input type="checkbox" checked={value.credentialIds.includes(c.id)} onChange={(e) => set({ credentialIds: e.target.checked ? [...value.credentialIds, c.id] : value.credentialIds.filter((x) => x !== c.id) })} />
                <span><b>{c.name}</b> <span className="muted">· {KINDS[c.kind] ?? c.kind}{c.allowedScope ? ` · ${c.allowedScope}` : ''}</span></span>
              </label>
            ))}
          </div>
        )}
        <label className="row-check" style={{ marginTop: 8 }}>
          <input type="checkbox" checked={value.snmpPublic} onChange={(e) => set({ snmpPublic: e.target.checked })} />
          <span>Identify printers, switches, routers, firewalls and other devices without an agent: try the read-only SNMP community <span className="mono">public</span> and read their web interface (title only, no sign-in)</span>
        </label>
        {value.scanType !== 'ad' && (
          <label className="row-check" style={{ marginTop: 4 }}>
            <input type="checkbox" checked={value.followNeighbors} onChange={(e) => set({ followNeighbors: e.target.checked })} />
            <span>Follow network neighbours: also scan switches, routers and access points that the devices found report over LLDP / CDP (inside the approved scopes, up to 2 hops)</span>
          </label>
        )}
      </div>
    </>
  );
}
