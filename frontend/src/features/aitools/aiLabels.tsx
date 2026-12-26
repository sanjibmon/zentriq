import type { AiCategory, AiDetectionRow } from '../../api/types';
import { Pill } from '../../components/ui';

export const CATEGORY_LABEL: Record<AiCategory, string> = {
  desktop_assistant: 'AI desktop app',
  coding_assistant: 'AI coding assistant',
  local_llm_runtime: 'Local LLM runtime',
  agent_framework: 'Agent framework',
  agent_runtime: 'Agent runtime',
  orchestration: 'AI orchestration',
  ai_sdk: 'AI SDK (library)',
};

export const STATUS_LABEL: Record<string, string> = {
  unknown: 'Unknown status',
  installed: 'Installed',
  service_registered: 'Service registered',
  network_reachable: 'Network reachable',
  running: 'Running',
  execution_observed: 'Execution observed',
  supporting: 'Supporting',
};

export const STATUS_FILTERS: [string, string][] = [
  ['installed', 'Installed'], ['installed_only', 'Installed, not running'], ['running', 'Running or executing'], ['service_registered', 'Service registered'],
  ['network_reachable', 'Network reachable'], ['execution_observed', 'Execution observed'], ['agent_instance', 'Agent instances'],
];

/** Every status flag of a detection as small pills (installed / running / service / network / executing). */
export function StatusFlags({ d }: { d: Pick<AiDetectionRow, 'installed' | 'running' | 'serviceRegistered' | 'networkReachable' | 'executionObserved' | 'agentInstance'> }) {
  const flags: [boolean, string, 'ok' | 'warn' | 'info' | ''][] = [
    [d.executionObserved, 'Execution observed', 'warn'], [d.running, 'Running', 'ok'], [d.serviceRegistered, 'Service', 'info'],
    [d.networkReachable, 'Network reachable', 'info'], [d.installed, 'Installed', ''],
  ];
  const on = flags.filter((f) => f[0]);
  return (
    <span style={{ display: 'inline-flex', gap: 4, flexWrap: 'wrap' }}>
      {on.length === 0 ? <Pill>Unknown status</Pill> : on.map((f) => <Pill key={f[1]} tone={f[2]}>{f[1]}</Pill>)}
      {d.agentInstance && <Pill tone="crit">Agent instance</Pill>}
    </span>
  );
}

export function Confidence({ value }: { value: number }) {
  const tone = value >= 85 ? 'ok' : value >= 65 ? 'warn' : 'crit';
  return <span title="Detection confidence (strongest evidence, plus independent kinds of evidence)"><Pill tone={tone}>{value}%</Pill></span>;
}
