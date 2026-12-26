import { useState } from 'react';
import { api } from '../../api/client';
import type { AssetVirtualization, InventoryDocument } from '../../api/types';
import { Link } from '../../app/router';
import { useApi } from '../../app/useApi';
import { DataTable, fmt, Panel, Pill } from '../../components/ui';

const PLATFORM: Record<string, string> = {
  vmware: 'VMware', hyperv: 'Microsoft Hyper-V', 'hyper-v': 'Microsoft Hyper-V', kvm: 'KVM / QEMU', xen: 'Xen', virtualbox: 'Oracle VirtualBox',
  parallels: 'Parallels', aws: 'Amazon EC2', azure: 'Microsoft Azure', gcp: 'Google Cloud', proxmox: 'Proxmox VE', esxi: 'VMware ESXi', other: 'Other',
};
const platformName = (p: string | null | undefined) => (p ? PLATFORM[p] ?? p : null);

/** Running processes and scheduled tasks / timers / cron entries from the deep inventory (build 175). */
export function ProcessesAndTasks({ doc }: { doc: InventoryDocument }) {
  const [filter, setFilter] = useState('');
  const [showBuiltIn, setShowBuiltIn] = useState(false);
  const f = filter.trim().toLowerCase();
  const procs = (doc.processes ?? []).filter((p) => !f || p.name.toLowerCase().includes(f) || (p.path ?? '').toLowerCase().includes(f) || (p.user ?? '').toLowerCase().includes(f));
  const allTasks = doc.scheduledTasks ?? [];
  const tasks = allTasks.filter((t) => (showBuiltIn || !t.builtIn) && (!f || t.name.toLowerCase().includes(f) || (t.path ?? '').toLowerCase().includes(f)));
  const builtIn = allTasks.filter((t) => t.builtIn).length;
  const linux = doc.os.family === 'linux';
  return (
    <>
      <Panel flush title={`${(doc.processes ?? []).length} processes`} sub={`Largest first by memory, as of the last inventory (${fmt.date(doc.collectedAt)}). Command lines are not collected.`}
        right={<input className="in" placeholder="Filter…" value={filter} onChange={(e) => setFilter(e.target.value)} aria-label="Filter processes and tasks" />}>
        <DataTable rows={procs.map((p) => ({ ...p, id: p.pid }))} empty={doc.processes ? 'No matching processes.' : 'Processes were not collected (older agent or collector).'} columns={[
          { key: 'n', label: 'Process', className: 'wrap', render: (p) => <><b>{p.name}</b>{p.path && <div className="faint mono" style={{ fontSize: 11 }}>{p.path}</div>}</> },
          { key: 'p', label: 'PID', render: (p) => <span className="mono">{p.pid}</span> },
          { key: 'pp', label: 'Parent', render: (p) => <span className="mono">{p.parentPid ?? '—'}</span> },
          ...(procs.some((p) => p.user) ? [{ key: 'u', label: 'User', render: (p: { user: string | null }) => p.user ?? '—' }] : []),
          { key: 'm', label: 'Memory', render: (p) => (p.memoryBytes != null ? fmt.bytes(p.memoryBytes) : '—') },
          { key: 's', label: 'Started', render: (p) => fmt.date(p.startedAt) },
        ]} />
      </Panel>
      <Panel flush title={linux ? 'Timers and cron jobs' : 'Scheduled tasks'}
        sub={builtIn > 0 ? <label style={{ display: 'inline-flex', gap: 6, alignItems: 'center' }}><input type="checkbox" checked={showBuiltIn} onChange={(e) => setShowBuiltIn(e.target.checked)} /> Show {builtIn} built-in {linux ? 'entries' : 'Microsoft tasks'}</label> : undefined}>
        <DataTable rows={tasks.map((t, i) => ({ ...t, id: i }))} empty={doc.scheduledTasks ? 'No tasks to show.' : 'Scheduled tasks were not collected.'} columns={[
          { key: 'n', label: 'Name', className: 'wrap', render: (t) => <><b>{t.name}</b>{t.path && <div className="faint mono" style={{ fontSize: 11 }}>{t.path}</div>}</> },
          { key: 'k', label: 'Kind', render: (t) => (t.kind === 'task' ? 'Task Scheduler' : t.kind === 'timer' ? 'systemd timer' : 'cron.d') },
          { key: 's', label: 'State', render: (t) => <Pill tone={/^(ready|running|active)$/i.test(t.state ?? '') ? 'ok' : /disabled|inactive/i.test(t.state ?? '') ? '' : 'warn'}>{t.state ?? '—'}</Pill> },
          ...(tasks.some((t) => t.nextRun) ? [{ key: 'x', label: 'Next run', render: (t: { nextRun: string | null }) => fmt.date(t.nextRun) }] : []),
          ...(tasks.some((t) => t.author) ? [{ key: 'a', label: 'Author', className: 'wrap', render: (t: { author: string | null }) => t.author ?? '—' }] : []),
          { key: 'b', label: '', render: (t) => (t.builtIn ? <span className="faint">built-in</span> : null) },
        ]} />
      </Panel>
    </>
  );
}

/** Virtual platform of a VM, the host it runs on, and the VMs of a hypervisor host. */
export function VirtualizationPanel({ assetId }: { assetId: string }) {
  const v = useApi(() => api.get<AssetVirtualization>(`/assets/${assetId}/virtualization`), [assetId]);
  const x = v.data;
  if (!x || (!x.isVirtual && !x.hypervisor && x.vms.length === 0 && x.runsOn.length === 0)) return null;
  return (
    <Panel flush={x.vms.length > 0} title="Virtualization"
      sub={x.hypervisor
        ? `Hypervisor host: ${platformName(x.hypervisor)}${x.hypervisorVersion ? ' ' + x.hypervisorVersion : ''} · ${x.vms.length} virtual machine${x.vms.length === 1 ? '' : 's'}. A VM that is also inventoried on its own is linked, not counted twice.`
        : `Virtual machine${x.platform ? ' on ' + platformName(x.platform) : ''}`}>
      {x.runsOn.length > 0 && (
        <div style={{ padding: x.vms.length > 0 ? '8px 14px' : 0 }}>
          {x.runsOn.map((r, i) => (
            <div key={i}>Runs on {r.hostAssetId ? <Link to={`/assets/${r.hostAssetId}`}>{r.hostName ?? 'host'}</Link> : <b>{r.hostName ?? 'unknown host'}</b>}
              <span className="faint"> · {platformName(r.hypervisor) ?? r.source}{r.vmName ? ` · VM “${r.vmName}”` : ''}{r.state ? ` · ${r.state}` : ''} · from {r.source === 'host inventory' ? "the host's inventory" : `the ${r.source} connection`}</span></div>
          ))}
        </div>
      )}
      {x.isVirtual && x.runsOn.length === 0 && !x.hypervisor && <div className="faint">The host is not inventoried, or this VM's BIOS UUID is not in a host's VM list yet.</div>}
      {x.vms.length > 0 && (
        <DataTable rows={x.vms.map((m) => ({ ...m, id: m.vmId }))} columns={[
          { key: 'n', label: 'Virtual machine', className: 'wrap', render: (m) => <b>{m.name}</b> },
          { key: 's', label: 'State', render: (m) => <Pill tone={m.state === 'running' ? 'ok' : ''}>{m.state ?? '—'}</Pill> },
          { key: 'g', label: 'Gen', render: (m) => m.generation ?? '—' },
          { key: 'd', label: 'Device record', render: (m) => (m.guestAssetId ? <Link to={`/assets/${m.guestAssetId}`}>{m.guestName ?? 'open'}</Link> : <span className="faint">not inventoried</span>) },
          { key: 'u', label: 'BIOS UUID', render: (m) => <span className="mono" style={{ fontSize: 11 }}>{m.biosUuid ?? '—'}</span> },
        ]} />
      )}
    </Panel>
  );
}
