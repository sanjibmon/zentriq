import type { ServiceSeen } from '../../api/types';
import { Pill, type Tone } from '../../components/ui';

/** Reachability of an address (build 173). Filtered and unresponsive addresses are not offline. */
export const REACH_ORDER = ['online', 'partial', 'filtered', 'unresponsive', 'offline', 'error'] as const;

export const REACH_LABEL: Record<string, string> = {
  online: 'Online', partial: 'Partially identified', filtered: 'Filtered', unresponsive: 'Unresponsive', offline: 'Offline', error: 'Discovery error',
};

export const REACH_HELP: Record<string, string> = {
  online: 'Answered on a service (TCP port, UDP service, mDNS, SSDP or NetBIOS) and is identified by a name, MAC address, recognised type or inventory.',
  partial: 'Answered, but nothing identifies the device yet (no name, MAC address, recognised type or inventory), or only refused connections answered.',
  filtered: 'Present (answered ARP or ping) but every probed port is blocked by a firewall.',
  unresponsive: 'Nothing answered. The device may be off, or a firewall may drop every probe. This does not prove it is offline.',
  offline: 'No device has this address now: no ARP answer on a directly connected subnet, or a router answered "host unreachable".',
  error: 'The address could not be probed (for example a host name that does not resolve).',
};

const TONE: Record<string, Tone> = { online: 'ok', partial: 'info', filtered: 'warn', unresponsive: '', offline: '', error: 'crit' };

export function ReachPill({ value }: { value: string | null | undefined }) {
  if (!value) return <span className="faint">—</span>;
  return <span title={REACH_HELP[value]}><Pill tone={TONE[value] ?? ''}>{REACH_LABEL[value] ?? value}</Pill></span>;
}

export const METHOD_LABEL: Record<string, string> = {
  icmp: 'ICMP', arp: 'ARP', tcp: 'TCP', udp: 'UDP', dns: 'DNS', rdns: 'Reverse DNS', http: 'HTTP(S)', mdns: 'mDNS', ssdp: 'SSDP', netbios: 'NetBIOS', snmp: 'SNMP', inventory: 'Inventory',
};

export const methodText = (m: string[] | undefined | null) => (m && m.length ? m.map((x) => METHOD_LABEL[x] ?? x).join(', ') : '—');

export const UDP_PROBES: { id: string; label: string; help: string }[] = [
  { id: 'snmp', label: 'SNMP (161)', help: 'Read-only GET of the system description with the scan’s communities (and "public" when allowed); SNMPv3 agents answer an unauthenticated engine discovery.' },
  { id: 'netbios', label: 'NetBIOS (137)', help: 'Windows and Samba computers report their name, workgroup and MAC address.' },
  { id: 'mdns', label: 'mDNS (5353)', help: 'Printers, Apple devices, NAS, cameras and media devices report their .local name and services.' },
  { id: 'ssdp', label: 'SSDP (1900)', help: 'UPnP devices (routers, NAS, TVs, media players) report their server software.' },
  { id: 'dns', label: 'DNS server (53)', help: 'Finds DNS servers: any answer to a query for the root name servers.' },
  { id: 'ntp', label: 'NTP (123)', help: 'Finds time servers and reports their stratum.' },
];

export function ServicesText({ services, ports }: { services?: ServiceSeen[] | null; ports?: number[] | null }) {
  const list = services ?? [];
  if (list.length === 0) return <span className="mono">{ports?.length ? ports.join(', ') : '—'}</span>;
  return (
    <span style={{ fontSize: 12.5 }}>
      {list.slice(0, 8).map((s, i) => (
        <span key={`${s.protocol}${s.port}${i}`} title={[s.category, s.detail].filter(Boolean).join(' · ')}>
          {i > 0 ? ', ' : ''}{s.name}<span className="faint"> {s.protocol}/{s.port}</span>
        </span>
      ))}
      {list.length > 8 && <span className="faint"> +{list.length - 8}</span>}
    </span>
  );
}
