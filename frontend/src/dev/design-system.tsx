// Design system gallery (developers and CI only, never shipped). Every example below is a real Zentriq component from
// src/components with sample values that are clearly marked as examples and never reach the API. Built with
// vite.gallery.config.ts into dist-gallery/design-system.html; run locally with `npm run gallery`.
import { StrictMode, useState, type CSSProperties, type ReactNode } from 'react';
import { createRoot } from 'react-dom/client';
import { Router } from '../app/router';
import { ConfirmProvider, useConfirm } from '../components/Confirm';
import { ToastProvider, useToast } from '../components/Toast';
import { Modal } from '../components/Modal';
import { Field, Fields, Check, Section } from '../components/Form';
import { Callout, DataTable, ErrorBox, Kpis, Loading, Pager, Panel, Pill, type Column } from '../components/ui';
import {
  Alert, Badge, Button, Card, EmptyState, ErrorState, IconButton, Input, KpiCard, NoResults, PasswordInput, RadioGroup, SearchInput, Select, Skeleton,
  Spinner, StatusBadge, Switch, Tabs, Textarea, Tooltip, type Status,
} from '../components/ds';
import { ApiError } from '../api/client';
import '../styles/zentriq.css';
import '../styles/app.css';
import '../styles/modern.css';
import '../styles/tokens.css';
import '../styles/components.css';
import './design-system.css';

type Theme = 'light' | 'dark';
const initialTheme = (new URLSearchParams(window.location.search).get('theme') === 'dark' ? 'dark' : 'light') as Theme;
document.documentElement.dataset.theme = initialTheme;

function Block({ id, title, children, note }: { id: string; title: string; children: ReactNode; note?: ReactNode }) {
  return (
    <section className="ds-block" id={id} aria-labelledby={`${id}-h`}>
      <h2 id={`${id}-h`}>{title}</h2>
      {note && <p className="ds-note">{note}</p>}
      {children}
    </section>
  );
}

const COLOURS: [string, string][] = [
  ['--zq-navy-800', 'Primary navy'], ['--zq-primary', 'Primary blue'], ['--zq-accent', 'Accent teal'], ['--zq-bg', 'Page background'],
  ['--zq-surface-1', 'Surface 1'], ['--zq-surface-2', 'Surface 2'], ['--zq-surface-3', 'Surface 3'], ['--zq-border', 'Border'],
  ['--zq-text', 'Text'], ['--zq-text-muted', 'Text muted'], ['--zq-text-faint', 'Text faint'], ['--zq-text-link', 'Link'],
  ['--zq-success', 'Success'], ['--zq-warning', 'Warning'], ['--zq-critical', 'Critical'], ['--zq-info', 'Information'], ['--zq-pending', 'Pending'], ['--zq-neutral', 'Neutral'],
];
const TYPE: [string, string][] = [
  ['--zq-type-page-title', 'Page title · 22 / 600'], ['--zq-type-section', 'Section heading · 16 / 600'], ['--zq-type-card-title', 'Card title · 14 / 600'],
  ['--zq-type-body', 'Body · 14 / 400'], ['--zq-type-table', 'Table content · 13 / 400'], ['--zq-type-label', 'Label · 13 / 500'],
  ['--zq-type-helper', 'Helper text · 12 / 400'], ['--zq-type-meta', 'METADATA · 11 / 500'], ['--zq-type-button', 'Button · 13 / 500'], ['--zq-type-nav', 'Navigation · 13 / 500'],
];
const SPACE = [1, 2, 3, 4, 5, 6, 8, 10, 12];

interface Row { id: string; host: string; os: string; status: Status; seen: string; cpu: number }
const ROWS: Row[] = [
  { id: 'r1', host: 'EXAMPLE-LT-01', os: 'Windows 11 Pro', status: 'success', seen: '2 min ago', cpu: 12 },
  { id: 'r2', host: 'EXAMPLE-LT-02', os: 'Ubuntu 24.04', status: 'warning', seen: '1 h ago', cpu: 64 },
  { id: 'r3', host: 'EXAMPLE-SRV-01', os: 'Windows Server 2022', status: 'critical', seen: '3 d ago', cpu: 97 },
  { id: 'r4', host: 'EXAMPLE-MAC-01', os: 'macOS 15', status: 'pending', seen: 'never', cpu: 0 },
];

function Gallery() {
  const [theme, setTheme] = useState<Theme>(initialTheme);
  const [tab, setTab] = useState('overview');
  const [modal, setModal] = useState(false);
  const [text, setText] = useState('');
  const [q, setQ] = useState('');
  const [sel, setSel] = useState('weekly');
  const [radio, setRadio] = useState('agent');
  const [chk, setChk] = useState(true);
  const [sw, setSw] = useState(true);
  const [sort, setSort] = useState<{ key: string; dir: 'asc' | 'desc' }>({ key: 'host', dir: 'asc' });
  const [picked, setPicked] = useState('r2');
  const [page, setPage] = useState(1);
  const confirm = useConfirm();
  const toast = useToast();
  const apply = (t: Theme) => { setTheme(t); document.documentElement.dataset.theme = t; };
  const rows = [...ROWS].sort((a, b) => (sort.dir === 'asc' ? 1 : -1) * String(a[sort.key as keyof Row]).localeCompare(String(b[sort.key as keyof Row]), undefined, { numeric: true }));
  const columns: Column<Row>[] = [
    { key: 'host', label: 'Device', sortable: true, render: (r) => <b>{r.host}</b> },
    { key: 'os', label: 'Operating system', sortable: true, render: (r) => r.os },
    { key: 'status', label: 'Status', render: (r) => <StatusBadge status={r.status} /> },
    { key: 'cpu', label: 'CPU %', align: 'right', sortable: true, render: (r) => r.cpu },
    { key: 'seen', label: 'Last seen', render: (r) => r.seen },
  ];
  return (
    <div className="ds" data-ds-theme={theme}>
      <header className="ds-top">
        <div>
          <h1>Zentriq design system</h1>
          <p className="ds-note">Developer gallery: real components, example values only (no API calls). Not part of the installed product.</p>
        </div>
        <div className="zq-cluster" role="group" aria-label="Theme">
          <Button variant={theme === 'light' ? 'primary' : 'default'} icon="sun" aria-pressed={theme === 'light'} onClick={() => apply('light')}>Light</Button>
          <Button variant={theme === 'dark' ? 'primary' : 'default'} icon="eye" aria-pressed={theme === 'dark'} onClick={() => apply('dark')}>Dark</Button>
        </div>
      </header>

      <Block id="colour" title="1. Colour" note="Semantic tokens from styles/tokens.css; the values change with the theme.">
        <div className="ds-swatches">
          {COLOURS.map(([v, n]) => <div key={v} className="ds-swatch"><span style={{ background: `var(${v})` }} /><b>{n}</b><code>{v}</code></div>)}
        </div>
      </Block>

      <Block id="type" title="2. Typography" note="Inter (self-hosted, weights 400–700), Segoe UI fallback.">
        <div className="zq-stack" style={{ '--zq-gap': '10px' } as CSSProperties}>
          {TYPE.map(([v, n]) => <div key={v} style={{ font: `var(${v})` }}>{n}</div>)}
        </div>
      </Block>

      <Block id="space" title="3. Spacing" note="4 px grid: --zq-space-1 … --zq-space-12.">
        <div className="zq-stack" style={{ '--zq-gap': '6px' } as CSSProperties}>
          {SPACE.map((n) => <div key={n} className="ds-space"><code>--zq-space-{n}</code><span style={{ width: `var(--zq-space-${n})` }} /></div>)}
        </div>
      </Block>

      <Block id="buttons" title="4. Buttons">
        <div className="zq-cluster">
          <Button variant="primary">Primary</Button>
          <Button variant="secondary">Secondary</Button>
          <Button>Default</Button>
          <Button variant="outline">Outline</Button>
          <Button variant="ghost">Ghost</Button>
          <Button variant="danger">Destructive</Button>
          <Button variant="danger-solid">Delete</Button>
          <Button variant="primary" icon="plus">With icon</Button>
          <IconButton icon="gear" label="Settings" />
          <IconButton icon="trash" label="Delete" variant="danger" />
          <Button disabled>Disabled</Button>
          <Button variant="primary" loading>Saving</Button>
        </div>
        <div className="zq-cluster" style={{ marginTop: 12 }}>
          <Button size="sm">Small</Button><Button>Medium</Button><Button size="lg" variant="primary">Large</Button>
        </div>
      </Block>

      <Block id="cards" title="5. Cards">
        <div className="zq-grid" style={{ '--zq-min': '240px' } as CSSProperties}>
          <Card title="Standard card" sub="Example" actions={<IconButton icon="more" label="More actions" size="sm" />}>Body text inside a card.</Card>
          <Card title="Information card" variant="info">Agents update automatically overnight.</Card>
          <Card title="Warning card" variant="warning">3 example devices have not reported for 7 days.</Card>
          <Card title="Status card" variant="status"><StatusBadge status="success">Database healthy</StatusBadge></Card>
          <Card title="Chart card" variant="chart" footer={<Button size="sm">View report</Button>}><Skeleton block /></Card>
          <Panel title="Panel (existing)" sub="ui.tsx">The existing Panel uses the same tokens.</Panel>
        </div>
      </Block>

      <Block id="kpis" title="6. KPI cards">
        <Kpis items={[{ label: 'Devices', value: '1,248', sub: 'Example' }, { label: 'Online', value: '1,190' }, { label: 'Patches missing', value: '37' }, { label: 'Critical CVEs', value: '4' }]} />
        <div className="zq-grid" style={{ '--zq-min': '180px', marginTop: 12 } as CSSProperties}><KpiCard label="Single KPI" value="98.2 %" sub="Patch compliance (example)" /></div>
      </Block>

      <Block id="status" title="7. Status badges" note="Every status has a text label; colour is never the only signal.">
        <div className="zq-cluster">
          {(['success', 'warning', 'critical', 'info', 'pending', 'disabled', 'unknown'] as Status[]).map((s) => <StatusBadge key={s} status={s} />)}
        </div>
        <div className="zq-cluster" style={{ marginTop: 12 }}>
          <Pill tone="ok">Pill ok (existing)</Pill><Pill tone="warn">Pill warn</Pill><Pill tone="crit">Pill crit</Pill><Pill>Pill neutral</Pill>
          <Badge>Label</Badge><Badge tone="primary">New</Badge><Badge tone="crit" count label="12 alerts">12</Badge><Badge tone="info" outline>Beta</Badge>
        </div>
      </Block>

      <Block id="inputs" title="8. Inputs">
        <Section title="Form fields" sub="Field, Fields and the input components">
          <Fields cols={2}>
            <Field label="Device name" hint="Shown in lists and reports." required><Input value={text} onChange={(e) => setText(e.target.value)} placeholder="EXAMPLE-LT-01" /></Field>
            <Field label="Search"><SearchInput value={q} onChange={setQ} label="Search devices" /></Field>
            <Field label="Password"><PasswordInput placeholder="Example only" autoComplete="new-password" /></Field>
            <Field label="Serial number" error="Enter the serial number printed on the device."><Input invalid defaultValue="??" /></Field>
            <Field label="Read-only"><Input readOnly value="Managed by directory sync" /></Field>
            <Field label="Disabled"><Input disabled value="Not available" /></Field>
            <Field label="Notes" span optional><Textarea rows={3} placeholder="Example notes" /></Field>
          </Fields>
        </Section>
      </Block>

      <Block id="select" title="9. Select controls">
        <Fields cols={2}>
          <Field label="Schedule"><Select value={sel} onChange={(e) => setSel(e.target.value)} options={[{ value: 'daily', label: 'Daily' }, { value: 'weekly', label: 'Weekly' }, { value: 'monthly', label: 'Monthly' }]} /></Field>
          <Field label="Disabled select"><Select disabled value="x" options={[{ value: 'x', label: 'Not available' }]} /></Field>
        </Fields>
      </Block>

      <Block id="choices" title="10. Checkboxes, radio buttons and switches">
        <div className="zq-stack">
          <Check checked={chk} onChange={setChk} hint="Existing Check component.">Include virtual machines</Check>
          <RadioGroup legend="Collection method" name="method" value={radio} onChange={setRadio} options={[{ value: 'agent', label: 'Agent' }, { value: 'wmi', label: 'WMI' }, { value: 'ssh', label: 'SSH' }, { value: 'none', label: 'Disabled', disabled: true }]} />
          <Switch checked={sw} onChange={setSw}>Automatic updates</Switch>
          <Switch checked={false} onChange={() => undefined} disabled>Disabled switch</Switch>
        </div>
      </Block>

      <Block id="tables" title="11. Tables" note="The existing DataTable: sorting indicators, a selected row, right-aligned numbers, loading, empty and error states.">
        <DataTable columns={columns} rows={rows} sort={sort} onSort={(k) => setSort((s) => ({ key: k, dir: s.key === k && s.dir === 'asc' ? 'desc' : 'asc' }))}
          selected={(r) => r.id === picked} onRow={(r) => setPicked(r.id)} rowTitle="Select (example)" />
        <Pager page={page} pageSize={25} total={94} onPage={setPage} />
        <div className="zq-grid" style={{ '--zq-min': '280px', marginTop: 12 } as CSSProperties}>
          <DataTable columns={columns.slice(0, 3)} rows={[]} loading filters={false} />
          <DataTable columns={columns.slice(0, 3)} rows={[]} empty="No devices match (example)." filters={false} />
          <DataTable columns={columns.slice(0, 3)} rows={[]} error={new ApiError(400, 'The filter is not valid (example).')} onRetry={() => undefined} filters={false} />
        </div>
      </Block>

      <Block id="tabs" title="12. Tabs">
        <Tabs label="Example tabs" value={tab} onChange={setTab} tabs={[{ id: 'overview', label: 'Overview' }, { id: 'hardware', label: 'Hardware', count: 14 }, { id: 'software', label: 'Software', count: 212 }, { id: 'history', label: 'History', disabled: true }]} />
        <Tabs label="Underline tabs" variant="underline" value={tab} onChange={setTab} tabs={[{ id: 'overview', label: 'Overview' }, { id: 'hardware', label: 'Hardware' }, { id: 'software', label: 'Software' }]} />
      </Block>

      <Block id="modals" title="13. Modals and confirmation">
        <div className="zq-cluster">
          <Button onClick={() => setModal(true)}>Open modal</Button>
          <Button variant="danger" onClick={() => void confirm({ title: 'Delete example device?', message: 'EXAMPLE-LT-01 will be removed from the gallery list.', danger: true })}>Open confirmation</Button>
        </div>
        {modal && (
          <Modal title="Edit example device" onClose={() => setModal(false)} footer={<><Button onClick={() => setModal(false)}>Cancel</Button><Button variant="primary" onClick={() => setModal(false)}>Save</Button></>}>
            <Fields cols={2}><Field label="Name"><Input defaultValue="EXAMPLE-LT-01" autoFocus /></Field><Field label="Owner"><Input defaultValue="Example user" /></Field></Fields>
          </Modal>
        )}
      </Block>

      <Block id="alerts" title="14. Alerts">
        <div className="zq-stack">
          <Alert tone="info" title="Information">Discovery runs every night at 02:00 (example).</Alert>
          <Alert tone="ok" title="Success">The example settings were saved.</Alert>
          <Alert tone="warn" title="Warning">The example licence expires in 14 days.</Alert>
          <Alert tone="crit" title="Critical">The example backup failed.</Alert>
          <Callout tone="info">The existing Callout component (ui.tsx).</Callout>
        </div>
      </Block>

      <Block id="toasts" title="15. Toast notifications">
        <div className="zq-cluster">
          <Button onClick={() => toast.show({ tone: 'ok', title: 'Saved', message: 'Example settings saved.' })}>Success toast</Button>
          <Button onClick={() => toast.show({ tone: 'info', message: 'Example scan queued.' })}>Info toast</Button>
          <Button onClick={() => toast.show({ tone: 'warn', message: 'Example: 2 devices skipped.' })}>Warning toast</Button>
          <Button onClick={() => toast.show({ tone: 'crit', title: 'Failed', message: 'Example: the job could not start.' })}>Critical toast</Button>
        </div>
      </Block>

      <Block id="loading" title="16. Loading states">
        <div className="zq-grid" style={{ '--zq-min': '220px' } as CSSProperties}>
          <Card title="Spinner"><div className="zq-cluster"><Spinner /><Spinner large /></div></Card>
          <Card title="Skeleton"><Skeleton title lines={3} /></Card>
          <Card title="Loading (existing)"><Loading what="Loading devices" /></Card>
        </div>
      </Block>

      <Block id="empty" title="17. Empty states">
        <div className="zq-grid" style={{ '--zq-min': '260px' } as CSSProperties}>
          <Card><EmptyState title="No devices yet" actions={<Button variant="primary" icon="plus">Add device</Button>}>Run a discovery scan or install the agent to see devices here.</EmptyState></Card>
          <Card><NoResults query="example-host" onClear={() => setQ('')} /></Card>
        </div>
      </Block>

      <Block id="errors" title="18. Error states" note="Plain explanations; no stack traces or server details.">
        <div className="zq-grid" style={{ '--zq-min': '260px' } as CSSProperties}>
          <Card><ErrorState error={new ApiError(403, 'Forbidden')} /></Card>
          <Card><ErrorState error={new TypeError('Failed to fetch')} onRetry={() => undefined} /></Card>
          <Card><ErrorState error={new ApiError(500, 'Internal Server Error')} onRetry={() => undefined} /></Card>
          <Card><ErrorState error={new ApiError(404, 'Not found')} /></Card>
        </div>
        <div className="zq-stack" style={{ marginTop: 12 }}>
          <ErrorState compact error={new TypeError('Failed to fetch')} onRetry={() => undefined} />
          <ErrorBox error={new ApiError(403, 'Forbidden')} />
        </div>
      </Block>

      <Block id="tooltips" title="Tooltips">
        <div className="zq-cluster">
          <Tooltip content="Example: last inventory 2 min ago"><button type="button" className="btn">Hover or focus me</button></Tooltip>
          <Tooltip content="Below the trigger" placement="bottom"><button type="button" className="btn">Tooltip below</button></Tooltip>
        </div>
      </Block>

      <p className="ds-note">19–20. Light and dark themes: switch with the buttons at the top, or open this page with ?theme=dark.</p>
    </div>
  );
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Router>
      <ConfirmProvider>
        <ToastProvider>
          <Gallery />
        </ToastProvider>
      </ConfirmProvider>
    </Router>
  </StrictMode>,
);
