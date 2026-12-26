import { useMemo, useRef, useState, type PointerEvent as ReactPointerEvent, type WheelEvent as ReactWheelEvent } from 'react';
import { api } from '../../api/client';
import { Link } from '../../app/router';
import { useApi } from '../../app/useApi';
import { Callout, DataTable, ErrorBox, fmt, Loading, Panel, Pill } from '../../components/ui';
import { deviceTypeLabel } from '../assets/deviceTypes';
import { speedLabel, type TopoLink, type TopoNode, type Topology } from './types';

/** Role → colour (the design system's tokens where one fits). */
export const ROLE_COLOR: Record<string, string> = {
  firewall: 'var(--crit)', vpn_gateway: '#c2255c', load_balancer: '#e8590c', router: '#7048e8', wireless_controller: '#0c8599',
  switch: 'var(--accent)', access_point: 'var(--ok)', network: 'var(--line-strong)', endpoint: 'var(--info)',
};
const ROLE_LABEL: Record<string, string> = {
  firewall: 'Firewall', vpn_gateway: 'VPN appliance', load_balancer: 'Load balancer', router: 'Router', wireless_controller: 'Wireless controller',
  switch: 'Switch', access_point: 'Access point', network: 'Network device', endpoint: 'Endpoint',
};
const RANK: Record<string, number> = { firewall: 0, vpn_gateway: 0, load_balancer: 0, router: 1, wireless_controller: 2, switch: 3, network: 3, access_point: 6, endpoint: 7 };
const CONFIDENCE: Record<string, [string, 'ok' | 'info' | 'warn' | '']> = {
  confirmed: ['Confirmed', 'ok'], reported: ['Reported', 'info'], learned: ['Learned', ''],
};

/** Evidence codes in words: "lldp:a" = LLDP in device A's neighbour table. */
export function evidenceText(ev: string[], a: string, b: string): string {
  const side = (s: string) => (s === 'a' ? a : b);
  const parts: string[] = [];
  for (const e of ev) {
    const [kind, s] = e.split(':');
    if (kind === 'lldp') parts.push(`LLDP on ${side(s ?? 'a')}`);
    else if (kind === 'cdp') parts.push(`CDP on ${side(s ?? 'a')}`);
    else if (kind === 'wlc') parts.push(`access-point table of ${side(s ?? 'a')}`);
    else if (kind === 'mac') parts.push(`MAC address learned on ${side(s ?? 'a')}`);
    else if (kind === 'unmanaged') parts.push('behind an unmanaged switch');
    else if (kind === 'vlan_mismatch') parts.push('the two ports share no VLAN');
  }
  return parts.join(' · ');
}

export function vlanText(v: number[], native: number | null): string {
  if (v.length === 0) return native ? String(native) : '—';
  const list = v.length > 12 ? `${v.slice(0, 12).join(', ')} … (${v.length})` : v.join(', ');
  return native && v.length > 1 ? `${list} · native ${native}` : list;
}

interface Placed extends TopoNode { x: number; y: number; row: number }

/**
 * Layered layout: firewalls, VPN and load balancers on top, then routers, controllers, switches by their distance from
 * the core, access points, endpoints. Within a row devices are ordered by their neighbours above (fewer crossings).
 */
function layout(nodes: TopoNode[], links: TopoLink[]) {
  const adj = new Map<string, string[]>();
  for (const l of links) {
    adj.set(l.a, [...(adj.get(l.a) ?? []), l.b]);
    adj.set(l.b, [...(adj.get(l.b) ?? []), l.a]);
  }
  const byKey = new Map(nodes.map((n) => [n.key, n]));
  // Switch depth: hops from the nearest firewall / router / controller, or from the best connected switch.
  const depth = new Map<string, number>();
  let start = nodes.filter((n) => (RANK[n.role] ?? 3) <= 2).map((n) => n.key);
  if (start.length === 0) {
    const sw = nodes.filter((n) => n.role === 'switch' || n.role === 'network').sort((x, y) => (adj.get(y.key)?.length ?? 0) - (adj.get(x.key)?.length ?? 0));
    start = sw.slice(0, 1).map((n) => n.key);
  }
  const queue = [...start];
  for (const k of start) depth.set(k, 0);
  while (queue.length) {
    const k = queue.shift()!;
    for (const m of adj.get(k) ?? []) {
      if (depth.has(m)) continue;
      const nm = byKey.get(m);
      if (!nm || (nm.role !== 'switch' && nm.role !== 'network')) continue;
      depth.set(m, (depth.get(k) ?? 0) + 1);
      queue.push(m);
    }
  }
  const rowOf = (n: TopoNode) => {
    const r = RANK[n.role] ?? 3;
    if (r === 3) return 3 + Math.min(2, Math.max(0, (depth.get(n.key) ?? 1) - (start.includes(n.key) ? 0 : 1)));
    return r;
  };
  const rows = new Map<number, TopoNode[]>();
  for (const n of nodes) rows.set(rowOf(n), [...(rows.get(rowOf(n)) ?? []), n]);
  const keys = [...rows.keys()].sort((a, b) => a - b);
  const placed = new Map<string, Placed>();
  const colW = 96; const rowH = 118;
  // Wide rows (endpoints) wrap.
  const maxPerRow = 36;
  let y = 50; let width = 0;
  const lines: TopoNode[][] = [];
  for (const k of keys) {
    let row = rows.get(k)!;
    // Barycentre of the neighbours already placed.
    const bary = (n: TopoNode) => {
      const xs = (adj.get(n.key) ?? []).map((m) => placed.get(m)?.x).filter((v): v is number => v !== undefined);
      return xs.length ? xs.reduce((a, b) => a + b, 0) / xs.length : Number.MAX_SAFE_INTEGER;
    };
    row = [...row].sort((p, q) => bary(p) - bary(q) || p.name.localeCompare(q.name));
    for (let i = 0; i < row.length; i += maxPerRow) {
      const line = row.slice(i, i + maxPerRow);
      lines.push(line);
      line.forEach((n, j) => placed.set(n.key, { ...n, x: 60 + j * colW, y, row: k }));
      width = Math.max(width, 120 + (line.length - 1) * colW);
      y += rowH;
    }
  }
  // Centre each line.
  for (const line of lines) {
    const w = 120 + (line.length - 1) * colW;
    const off = (width - w) / 2;
    for (const n of line) { const p = placed.get(n.key)!; p.x += off; }
  }
  return { placed, width: Math.max(width, 600), height: Math.max(y + 10, 300) };
}

export function TopologyView() {
  const [endpoints, setEndpoints] = useState(false);
  const [vlan, setVlan] = useState('');
  const [subnet, setSubnet] = useState('');
  const [location, setLocation] = useState('');
  const [view, setView] = useState<'map' | 'links'>('map');
  const qs = new URLSearchParams();
  if (endpoints) qs.set('endpoints', 'true');
  if (vlan) qs.set('vlan', vlan);
  if (subnet) qs.set('subnet', subnet);
  if (location) qs.set('locationId', location);
  const q = qs.toString();
  const data = useApi(() => api.get<Topology>(`/network/topology${q ? `?${q}` : ''}`), [q]);
  const t = data.data;
  return (
    <>
      <div className="toolbar-row topo-tools">
        <div className="seg" role="group" aria-label="View">
          <button className={view === 'map' ? 'on' : ''} onClick={() => setView('map')}>Map</button>
          <button className={view === 'links' ? 'on' : ''} onClick={() => setView('links')}>Links</button>
        </div>
        <label className="row-check"><input type="checkbox" checked={endpoints} onChange={(e) => setEndpoints(e.target.checked)} /> Connected endpoints</label>
        <select className="in sm" value={vlan} onChange={(e) => setVlan(e.target.value)} aria-label="VLAN">
          <option value="">All VLANs</option>
          {t?.vlans.map((v) => <option key={v.id} value={v.id}>VLAN {v.id}{v.name ? ` · ${v.name}` : ''}</option>)}
        </select>
        <select className="in sm" value={subnet} onChange={(e) => setSubnet(e.target.value)} aria-label="Subnet">
          <option value="">All subnets</option>
          {t?.subnets.map((s) => <option key={s.cidr} value={s.cidr}>{s.cidr}</option>)}
        </select>
        {t && t.locations.length > 0 && (
          <select className="in sm" value={location} onChange={(e) => setLocation(e.target.value)} aria-label="Location">
            <option value="">All locations</option>
            {t.locations.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
          </select>
        )}
        {t && <span className="faint" style={{ fontSize: 12.5 }}>
          {t.counts.devices} device(s){t.counts.endpoints ? ` · ${t.counts.endpoints} endpoint(s)` : ''} · {t.counts.links} link(s): {t.counts.confirmed} confirmed, {t.counts.reported} reported{t.counts.learned ? `, ${t.counts.learned} learned` : ''}
        </span>}
      </div>
      <ErrorBox error={data.error} />
      {!t && !data.error && <Loading />}
      {t && t.nodes.length === 0 && (
        <Callout>No network devices match. Scan your switches, routers and firewalls with an SNMP credential and enable LLDP (or CDP) on them: links appear when a device reports its neighbours.</Callout>
      )}
      {t && t.nodes.length > 0 && (view === 'map' ? <TopologyCanvas key={q} topo={t} vlan={vlan ? Number(vlan) : null} /> : <LinksTable topo={t} />)}
    </>
  );
}

function TopologyCanvas({ topo, vlan }: { topo: Topology; vlan: number | null }) {
  const { placed, width, height } = useMemo(() => layout(topo.nodes, topo.links), [topo]);
  const [sel, setSel] = useState<{ kind: 'node'; key: string } | { kind: 'link'; id: number } | null>(null);
  const [hover, setHover] = useState<string | null>(null);
  const [find, setFind] = useState('');
  const [box, setBox] = useState({ x: 0, y: 0, w: width, h: height });
  const drag = useRef<{ x: number; y: number; bx: number; by: number } | null>(null);
  const svg = useRef<SVGSVGElement | null>(null);
  const fit = () => setBox({ x: 0, y: 0, w: width, h: height });
  const zoom = (f: number, cx = box.x + box.w / 2, cy = box.y + box.h / 2) => {
    const w = Math.min(width * 4, Math.max(220, box.w * f)); const h = (w / box.w) * box.h;
    setBox({ x: cx - ((cx - box.x) * w) / box.w, y: cy - ((cy - box.y) * h) / box.h, w, h });
  };
  const toSvg = (cx: number, cy: number) => {
    const r = svg.current?.getBoundingClientRect();
    if (!r) return { x: box.x, y: box.y };
    return { x: box.x + ((cx - r.left) / r.width) * box.w, y: box.y + ((cy - r.top) / r.height) * box.h };
  };
  const onWheel = (e: ReactWheelEvent<SVGSVGElement>) => { const p = toSvg(e.clientX, e.clientY); zoom(e.deltaY > 0 ? 1.15 : 0.87, p.x, p.y); };
  const onDown = (e: ReactPointerEvent<SVGSVGElement>) => { if ((e.target as Element).closest('.node, .edge-hit')) return; drag.current = { x: e.clientX, y: e.clientY, bx: box.x, by: box.y }; };
  const onMove = (e: ReactPointerEvent<SVGSVGElement>) => {
    const d = drag.current; const r = svg.current?.getBoundingClientRect();
    if (!d || !r) return;
    setBox((b) => ({ ...b, x: d.bx - ((e.clientX - d.x) / r.width) * b.w, y: d.by - ((e.clientY - d.y) / r.height) * b.h }));
  };
  const found = find.trim().toLowerCase();
  const match = (n: TopoNode) => !!found && (n.name.toLowerCase().includes(found) || (n.ip ?? '').includes(found));
  const selNode = sel?.kind === 'node' ? placed.get(sel.key) ?? null : null;
  const selLink = sel?.kind === 'link' ? topo.links.find((l) => l.id === sel.id) ?? null : null;
  const near = new Set(selNode ? topo.links.filter((l) => l.a === selNode.key || l.b === selNode.key).flatMap((l) => [l.a, l.b]) : []);
  const showPorts = box.w < width * 0.75;
  const name = (k: string) => placed.get(k)?.name ?? k;

  return (
    <div className="topo2">
      <Panel flush>
        <div className="topo-bar">
          <input className="in sm" placeholder="Find a device or IP" value={find} onChange={(e) => setFind(e.target.value)} aria-label="Find a device" />
          <button className="btn sm" onClick={() => zoom(0.8)} aria-label="Zoom in">+</button>
          <button className="btn sm" onClick={() => zoom(1.25)} aria-label="Zoom out">−</button>
          <button className="btn sm" onClick={fit}>Fit</button>
          <span className="faint" style={{ fontSize: 12 }}>Drag to move · wheel to zoom · click a device or link for details</span>
        </div>
        <svg ref={svg} viewBox={`${box.x} ${box.y} ${box.w} ${box.h}`} role="img" aria-label="Network topology" className="topo-svg"
          onWheel={onWheel} onPointerDown={onDown} onPointerMove={onMove} onPointerUp={() => { drag.current = null; }} onPointerLeave={() => { drag.current = null; }}>
          {topo.links.map((l) => {
            const a = placed.get(l.a); const b = placed.get(l.b);
            if (!a || !b) return null;
            const on = hover === l.a || hover === l.b || (selNode && (l.a === selNode.key || l.b === selNode.key)) || selLink?.id === l.id;
            const inVlan = vlan !== null && (l.vlans.includes(vlan) || l.nativeVlan === vlan);
            const cls = ['edge', l.confidence, on ? 'on' : '', inVlan ? 'vlan' : '', l.evidence.includes('vlan_mismatch') ? 'bad' : '', l.oper && l.oper !== 'up' ? 'down' : ''].join(' ');
            const mx = (a.x + b.x) / 2; const my = (a.y + b.y) / 2;
            return (
              <g key={l.id}>
                <line x1={a.x} y1={a.y} x2={b.x} y2={b.y} className={cls} />
                <line x1={a.x} y1={a.y} x2={b.x} y2={b.y} className="edge-hit" onClick={() => setSel({ kind: 'link', id: l.id })}>
                  <title>{`${a.name} ${l.aPort ?? ''} ↔ ${b.name} ${l.bPort ?? ''}\n${CONFIDENCE[l.confidence]?.[0] ?? l.confidence}: ${evidenceText(l.evidence, a.name, b.name)}\nVLANs: ${vlanText(l.vlans, l.nativeVlan)}`}</title>
                </line>
                {(on || showPorts) && l.aPort && <text x={a.x + (b.x - a.x) * 0.2} y={a.y + (b.y - a.y) * 0.2 - 3} className="port-label">{l.aPort}</text>}
                {(on || showPorts) && l.bPort && <text x={b.x + (a.x - b.x) * 0.2} y={b.y + (a.y - b.y) * 0.2 - 3} className="port-label">{l.bPort}</text>}
                {on && l.vlans.length > 0 && <text x={mx} y={my + 12} className="port-label vl">{vlanText(l.vlans, l.nativeVlan)}</text>}
              </g>
            );
          })}
          {[...placed.values()].map((n) => {
            const dim = (selNode && n.key !== selNode.key && !near.has(n.key)) || (vlan !== null && !n.vlans.includes(vlan) && !topo.links.some((l) => (l.a === n.key || l.b === n.key) && (l.vlans.includes(vlan) || l.nativeVlan === vlan)));
            const color = ROLE_COLOR[n.role] ?? ROLE_COLOR.network;
            const ep = n.role === 'endpoint';
            return (
              <g key={n.key} transform={`translate(${n.x},${n.y})`} className={`node${dim ? ' dim' : ''}${match(n) ? ' found' : ''}${selNode?.key === n.key ? ' sel' : ''}`}
                onMouseEnter={() => setHover(n.key)} onMouseLeave={() => setHover(null)} onClick={() => setSel({ kind: 'node', key: n.key })}>
                <title>{`${n.name}${n.ip ? ` · ${n.ip}` : ''} · ${ROLE_LABEL[n.role] ?? n.role}${n.inInventory ? '' : ' · not in inventory'}`}</title>
                {ep ? <circle r={8} fill={color} opacity={n.inInventory ? 1 : 0.45} />
                  : <rect x={-17} y={-12} width={34} height={24} rx={5} fill={color} opacity={n.inInventory ? 1 : 0.45} strokeDasharray={n.managed || !n.inInventory ? undefined : '3 2'} />}
                {!ep && <text y={4} className="node-glyph">{GLYPH[n.role] ?? '•'}</text>}
                <text y={ep ? 20 : 26} className="node-label">{n.name.length > 18 ? `${n.name.slice(0, 17)}…` : n.name}</text>
              </g>
            );
          })}
        </svg>
        <div className="topo-legend">
          {Object.entries(ROLE_LABEL).map(([k, l]) => <span key={k}><i style={{ background: ROLE_COLOR[k] }} />{l}</span>)}
          <span><svg width="26" height="8"><line x1="0" y1="4" x2="26" y2="4" className="edge confirmed" /></svg>Confirmed (both sides)</span>
          <span><svg width="26" height="8"><line x1="0" y1="4" x2="26" y2="4" className="edge reported" /></svg>Reported (one side)</span>
          <span><svg width="26" height="8"><line x1="0" y1="4" x2="26" y2="4" className="edge learned" /></svg>Learned (MAC table)</span>
          <span className="faint">Faded = not in inventory · dashed outline = not managed over SNMP{topo.counts.truncated ? ' · showing 3,000 devices' : ''}</span>
        </div>
      </Panel>
      {selNode && <NodePanel n={selNode} topo={topo} onClose={() => setSel(null)} onLink={(id) => setSel({ kind: 'link', id })} />}
      {selLink && <LinkPanel l={selLink} name={name} onClose={() => setSel(null)} onNode={(key) => setSel({ kind: 'node', key })} />}
    </div>
  );
}

const GLYPH: Record<string, string> = {
  firewall: 'FW', vpn_gateway: 'VPN', load_balancer: 'LB', router: 'R', wireless_controller: 'WLC', switch: 'SW', access_point: 'AP', network: 'N',
};

function deviceHref(n: TopoNode) {
  if (!n.assetId) return null;
  return n.role === 'endpoint' ? `/assets/${n.assetId}` : `/network/devices/${n.assetId}`;
}

function uptime(lastBoot: string | null) {
  if (!lastBoot) return null;
  const d = Math.floor((Date.now() - new Date(lastBoot).getTime()) / 86_400_000);
  return d >= 1 ? `${d} day(s)` : 'less than a day';
}

function NodePanel({ n, topo, onClose, onLink }: { n: TopoNode; topo: Topology; onClose: () => void; onLink: (id: number) => void }) {
  const href = deviceHref(n);
  const mine = topo.links.filter((l) => l.a === n.key || l.b === n.key);
  const other = (l: TopoLink) => topo.nodes.find((x) => x.key === (l.a === n.key ? l.b : l.a));
  const rows: [string, string | null | undefined][] = [
    ['Type', deviceTypeLabel(n.type) ?? ROLE_LABEL[n.role]], ['IP address', n.ip], ['Manufacturer', n.manufacturer], ['Model', n.model],
    ['Serial number', n.serialNumber], ['Firmware', n.firmware], ['Location', n.location ?? n.sysLocation], ['Contact', n.sysContact],
    ['Up time', uptime(n.lastBoot)], ['SNMP', n.snmpVersion ? n.snmpVersion.toUpperCase() : n.managed ? null : 'not managed over SNMP'],
    ['sysObjectID', n.sysObjectId], ['Vendor profile', n.vendorProfile], ['Ports', n.portsTotal ? `${n.portsUp} of ${n.portsTotal} up` : null],
    ['VLANs', n.vlans.length ? vlanText(n.vlans, null) : null], ['Subnets', n.subnets.length ? n.subnets.join(', ') : null],
    ...((n.facts ?? []).map((f) => [f.label, f.value] as [string, string])),
  ];
  return (
    <aside className="topo-side" aria-label="Device details">
      <header>
        <span className="dot" style={{ background: ROLE_COLOR[n.role] }} />
        <b>{n.name}</b>
        <button className="btn sm ghost" onClick={onClose} aria-label="Close">✕</button>
      </header>
      {!n.inInventory && <Callout tone="warn">Reported by a neighbour but not in the inventory. Scan its management address to add it.</Callout>}
      <dl className="kv">
        {rows.filter(([, v]) => v).map(([k, v]) => <div key={k}><dt>{k}</dt><dd className={k === 'sysObjectID' ? 'mono' : undefined}>{v}</dd></div>)}
      </dl>
      {href && <Link className="btn sm primary" to={href}>Open device</Link>}
      <h4>Links ({mine.length})</h4>
      <ul className="topo-links">
        {mine.map((l) => {
          const o = other(l);
          const myPort = l.a === n.key ? l.aPort : l.bPort; const theirPort = l.a === n.key ? l.bPort : l.aPort;
          return (
            <li key={l.id}>
              <button className="linkish" onClick={() => onLink(l.id)}>
                <span className="mono">{myPort ?? '—'}</span> → <b>{o?.name ?? '?'}</b> <span className="mono">{theirPort ?? ''}</span>
              </button>
              <Pill tone={CONFIDENCE[l.confidence]?.[1] ?? ''}>{CONFIDENCE[l.confidence]?.[0] ?? l.confidence}</Pill>
            </li>
          );
        })}
      </ul>
    </aside>
  );
}

function LinkPanel({ l, name, onClose, onNode }: { l: TopoLink; name: (k: string) => string; onClose: () => void; onNode: (k: string) => void }) {
  return (
    <aside className="topo-side" aria-label="Link details">
      <header><b>Link</b><button className="btn sm ghost" onClick={onClose} aria-label="Close">✕</button></header>
      <dl className="kv">
        <div><dt>Side A</dt><dd><button className="linkish" onClick={() => onNode(l.a)}>{name(l.a)}</button> <span className="mono">{l.aPort ?? ''}</span></dd></div>
        <div><dt>Side B</dt><dd><button className="linkish" onClick={() => onNode(l.b)}>{name(l.b)}</button> <span className="mono">{l.bPort ?? ''}</span></dd></div>
        <div><dt>Kind</dt><dd>{l.kind.split('-').map((r) => ROLE_LABEL[r] ?? r).join(' – ')}</dd></div>
        <div><dt>Confidence</dt><dd><Pill tone={CONFIDENCE[l.confidence]?.[1] ?? ''}>{CONFIDENCE[l.confidence]?.[0] ?? l.confidence}</Pill></dd></div>
        <div><dt>Evidence</dt><dd>{evidenceText(l.evidence, name(l.a), name(l.b)) || '—'}</dd></div>
        <div><dt>VLANs</dt><dd>{vlanText(l.vlans, l.nativeVlan)}</dd></div>
        {l.speedMbps ? <div><dt>Speed</dt><dd>{speedLabel(l.speedMbps)}</dd></div> : null}
        {l.oper && <div><dt>Port status</dt><dd>{fmt.label(l.oper)}</dd></div>}
        <div><dt>First seen</dt><dd>{fmt.date(l.firstSeen)}</dd></div>
        <div><dt>Last seen</dt><dd>{fmt.date(l.lastSeen)}</dd></div>
      </dl>
    </aside>
  );
}

function LinksTable({ topo }: { topo: Topology }) {
  const byKey = new Map(topo.nodes.map((n) => [n.key, n]));
  const nm = (k: string) => byKey.get(k)?.name ?? k;
  const cell = (k: string, port: string | null) => {
    const n = byKey.get(k);
    const href = n ? deviceHref(n) : null;
    return <>{href ? <Link to={href}><b>{nm(k)}</b></Link> : <b>{nm(k)}</b>}{n && !n.inInventory && <Pill tone="warn">Not in inventory</Pill>}
      {port && <div className="mono faint" style={{ fontSize: 11.5 }}>{port}</div>}</>;
  };
  return (
    <Panel flush>
      <DataTable rows={topo.links} empty="No links match." columns={[
        { key: 'a', label: 'Device', className: 'wrap', render: (l) => cell(l.a, l.aPort) },
        { key: 'b', label: 'Connected to', className: 'wrap', render: (l) => cell(l.b, l.bPort) },
        { key: 'k', label: 'Kind', render: (l) => l.kind.split('-').map((r) => ROLE_LABEL[r] ?? r).join(' – ') },
        { key: 'c', label: 'Confidence', render: (l) => <Pill tone={CONFIDENCE[l.confidence]?.[1] ?? ''}>{CONFIDENCE[l.confidence]?.[0] ?? l.confidence}</Pill> },
        { key: 'e', label: 'Evidence', className: 'wrap', render: (l) => evidenceText(l.evidence, nm(l.a), nm(l.b)) || '—' },
        { key: 'v', label: 'VLANs', className: 'wrap', render: (l) => vlanText(l.vlans, l.nativeVlan) },
        { key: 's', label: 'Speed', render: (l) => (l.speedMbps ? speedLabel(l.speedMbps) : '—') },
        { key: 'f', label: 'First seen', render: (l) => fmt.day(l.firstSeen) },
        { key: 'l', label: 'Last seen', render: (l) => fmt.ago(l.lastSeen) },
      ]} />
    </Panel>
  );
}
