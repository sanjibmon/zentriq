// Build 147: accounts signed in to software (web-login / named-user licences) and the detection rules that find them
// and licence keys — built-in rules for Microsoft 365, Autodesk, Adobe, Bentley and SketchUp, and your own for any software.
import { useState } from 'react';
import { api } from '../../api/client';
import { Link } from '../../app/router';
import { useSticky } from '../../app/sticky';
import { useApi } from '../../app/useApi';
import { useConfirm } from '../../components/Confirm';
import { Field, Fields, Section } from '../../components/Form';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { Callout, DataTable, ErrorBox, fmt, Panel, Pill } from '../../components/ui';
import { errText } from '../deployment/types';
import type { Ctx } from './LicensesPage';
import { NAMED_LABEL, type DetectionRule, type FoundAccount, type ProductAccount } from './types';

const SOURCE_LABEL: Record<DetectionRule['source'], string> = { file: 'File', registry: 'Registry', search: 'Folder search' };
const OS_LABEL: Record<DetectionRule['os'], string> = { windows: 'Windows', macos: 'macOS', linux: 'Linux', any: 'Any' };

// ---- signed-in accounts ----------------------------------------------------------------------------------------------

export function AccountsTab({ tick }: Ctx) {
  const [q, setQ] = useSticky('LicensesPage.AccountsTab.q', '');
  const [rule, setRule] = useSticky('LicensesPage.AccountsTab.rule', '');
  const rules = useApi(() => api.get<{ enabled: boolean; rules: DetectionRule[] }>('/sam/detection-rules'), [tick]);
  const data = useApi(() => api.get<{ enabled: boolean; rows: FoundAccount[] }>('/sam/accounts', { q, ruleId: rule || null }), [q, rule, tick]);
  const [open, setOpen] = useState<FoundAccount | null>(null);
  const rows = (data.data?.rows ?? []).map((r) => ({ ...r, id: `${r.ruleId}|${r.account}` }));
  return (
    <>
      <div className="toolbar-row">
        <input className="in grow" placeholder="Search accounts, device users, devices, software…" value={q} onChange={(e) => setQ(e.target.value)} aria-label="Search" />
        <select className="in" value={rule} onChange={(e) => setRule(e.target.value)} aria-label="Software">
          <option value="">All software</option>
          {(rules.data?.rules ?? []).filter((r) => r.kind === 'account').map((r) => <option key={r.id} value={r.id}>{r.name}{r.os !== 'windows' ? ` (${OS_LABEL[r.os]})` : ''}</option>)}
        </select>
      </div>
      {data.data && !data.data.enabled && <Callout tone="warn" icon="alert">Detecting signed-in accounts is switched off (Settings tab).</Callout>}
      <Callout tone="info" icon="info">
        The account each device user is signed in to software with, found by the <Link to="/modules/licenses?tab=rules">Detection Rules</Link> at every
        inventory (Zentriq Agent 1.1.1.147 or later). Set a product to <b>Per Named Account</b> to count these as its licences in use; link the vendor&apos;s
        list of assigned accounts (a web app with its CSV export) to compare who is assigned with who actually signs in and uses it.
      </Callout>
      <ErrorBox error={data.error} />
      <Panel flush>
        <DataTable rows={rows} onRow={(r) => setOpen(r)} rowTitle="Where it was seen" empty={data.loading ? 'Loading…' : 'No accounts found yet. They come with the next inventory of devices with the Zentriq Agent 1.1.1.147 or later.'} columns={[
          { key: 'a', label: 'Account', className: 'wrap', render: (r) => <b>{r.account}</b> },
          { key: 's', label: 'Software', className: 'wrap', render: (r) => <>{r.rule}{r.vendor && <div className="faint" style={{ fontSize: 11.5 }}>{r.vendor}</div>}</> },
          { key: 'd', label: 'Devices', render: (r) => r.devices },
          { key: 'u', label: 'Device Users', className: 'wrap', render: (r) => Array.from(new Set(r.seen.map((x) => x.osUser).filter(Boolean))).slice(0, 3).join(', ') || '—' },
          { key: 'f', label: 'First Seen', render: (r) => fmt.day(r.firstSeenAt) },
          { key: 'l', label: 'Last Seen', render: (r) => fmt.ago(r.lastSeenAt) },
        ]} />
      </Panel>
      {open && (
        <Modal wide title="Where This Account Was Seen" onClose={() => setOpen(null)}>
          <p style={{ marginTop: 0 }}><b>{open.account}</b> <span className="faint">· {open.rule}{open.vendor ? ` · ${open.vendor}` : ''}</span></p>
          <DataTable rows={open.seen.map((s, i) => ({ ...s, id: i }))} columns={[
            { key: 'h', label: 'Device', render: (s) => <Link to={`/assets/${s.assetId}`}><b>{s.hostname}</b></Link> },
            { key: 'u', label: 'Device User', render: (s) => s.osUser || 'All users' },
            { key: 'w', label: 'Found In', className: 'wrap', render: (s) => <span className="mono" style={{ fontSize: 11.5 }}>{s.location ?? '—'}</span> },
            { key: 't', label: 'Last Seen', render: (s) => fmt.ago(s.lastSeenAt) },
          ]} />
        </Modal>
      )}
    </>
  );
}

// ---- detection rules -------------------------------------------------------------------------------------------------

export function RulesTab({ tick, canManage, changed, failed }: Ctx) {
  const confirm = useConfirm();
  const data = useApi(() => api.get<{ enabled: boolean; rules: DetectionRule[] }>('/sam/detection-rules'), [tick]);
  const [edit, setEdit] = useState<DetectionRule | 'new' | null>(null);
  async function toggle(r: DetectionRule) {
    try { await api.put(`/sam/detection-rules/${r.id}`, { ...r, enabled: !r.enabled }); changed(r.enabled ? `${r.name} switched off.` : `${r.name} switched on.`); } catch (e) { failed(e); }
  }
  async function remove(r: DetectionRule) {
    if (!await confirm({ title: `Delete ${r.name}?`, message: 'The rule and the accounts it found are removed. Devices stop applying it at their next check-in.', danger: true, confirmLabel: 'Delete' })) return;
    try { await api.del(`/sam/detection-rules/${r.id}`); changed('Rule deleted.'); } catch (e) { failed(e); }
  }
  const rules = data.data?.rules ?? [];
  return (
    <>
      <div className="toolbar-row">
        <span className="hint grow">
          Where software keeps the account it is signed in with, or its licence key. Agents apply the enabled rules at inventory time on Windows, macOS and Linux
          and send only the account or key they find. Add a rule for any software: an exact file, a registry value (Windows), or a search of the program&apos;s settings folder.
        </span>
        {canManage && <button className="btn primary" onClick={() => setEdit('new')}><Icon name="plus" size={14} /> Add Rule</button>}
      </div>
      {data.data && !data.data.enabled && <Callout tone="warn" icon="alert">Detection is switched off (Settings tab): devices do not apply these rules.</Callout>}
      <ErrorBox error={data.error} />
      <Panel flush>
        <DataTable rows={rules} onRow={canManage ? (r) => setEdit(r) : undefined} rowTitle="Edit" empty={data.loading ? 'Loading…' : 'No rules.'} columns={[
          { key: 'n', label: 'Rule', className: 'wrap', render: (r) => <><b>{r.name}</b>{r.builtin && <span className="faint" style={{ fontSize: 11.5 }}> · built-in</span>}<div className="faint" style={{ fontSize: 11.5 }}>{r.vendor ?? ''}{r.vendor && r.products.length ? ' · ' : ''}{r.products.slice(0, 4).join(', ')}{r.products.length > 4 ? ` +${r.products.length - 4}` : ''}</div></> },
          { key: 'k', label: 'Finds', render: (r) => (r.kind === 'key' ? 'Licence key' : 'Account') },
          { key: 's', label: 'Where', className: 'wrap', render: (r) => <><span className="faint">{SOURCE_LABEL[r.source]} · {OS_LABEL[r.os]}</span><div className="mono" style={{ fontSize: 11.5 }}>{r.path}{r.valueName ? ` › ${r.valueName}` : ''}</div></> },
          { key: 'f', label: 'Found', render: (r) => (r.kind === 'key' ? <Link to="/modules/licenses?tab=keys">Product Keys</Link> : <Link to={`/modules/licenses?tab=accounts`}>{r.accounts} account(s) · {r.devices} device(s)</Link>) },
          { key: 'e', label: 'State', render: (r) => <Pill tone={r.enabled ? 'ok' : ''}>{r.enabled ? 'On' : 'Off'}</Pill> },
          ...(canManage ? [{ key: 'x', label: '', render: (r: DetectionRule) => (
            <span style={{ display: 'flex', gap: 6 }} onClick={(e) => e.stopPropagation()}>
              <button className="btn sm ghost" onClick={() => void toggle(r)}>{r.enabled ? 'Switch Off' : 'Switch On'}</button>
              {!r.builtin && <button className="btn sm ghost" onClick={() => void remove(r)}>Delete</button>}
            </span>) }] : []),
        ]} />
      </Panel>
      {edit && <RuleDialog rule={edit === 'new' ? null : edit} onClose={() => setEdit(null)} onSaved={(t) => { setEdit(null); changed(t); }} />}
    </>
  );
}

const PATH_HINT: Record<DetectionRule['source'], string> = {
  file: 'A file; * in any part. Windows: %APPDATA%, %LOCALAPPDATA%, %USERPROFILE%, %PROGRAMDATA% … macOS/Linux: ~/… (each user\'s home).',
  registry: 'HKCU\\… (each signed-in user) or HKLM\\… (the machine); * in any part.',
  search: 'A folder searched with its subfolders (caches and logs skipped, up to 2 000 files); the address found in most files comes first.',
};

function RuleDialog({ rule, onClose, onSaved }: { rule: DetectionRule | null; onClose: () => void; onSaved: (text: string) => void }) {
  const builtin = rule?.builtin ?? false;
  const [f, setF] = useState({
    name: rule?.name ?? '', vendor: rule?.vendor ?? '', kind: rule?.kind ?? 'account', source: rule?.source ?? 'file', os: rule?.os ?? 'windows', path: rule?.path ?? '',
    valueName: rule?.valueName ?? '', pattern: rule?.pattern ?? '', extensions: rule?.extensions ?? '', exclude: rule?.exclude ?? '', products: (rule?.products ?? []).join('\n'),
    keyProduct: rule?.keyProduct ?? '', enabled: rule?.enabled ?? true, notes: rule?.notes ?? '',
  });
  const [sample, setSample] = useState('');
  const [tested, setTested] = useState<string[] | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const products = useApi(() => api.get<{ id: string; name: string }[]>('/sam/products').catch(() => []), []);
  const set = <K extends keyof typeof f>(k: K, v: (typeof f)[K]) => setF((p) => ({ ...p, [k]: v }));
  const body = () => ({
    ...f, products: f.products.split(/[\n;]/).map((x) => x.trim()).filter(Boolean),
    vendor: f.vendor || null, valueName: f.source === 'registry' ? f.valueName || null : null, pattern: f.pattern || null, extensions: f.source === 'search' ? f.extensions || null : null,
    exclude: f.exclude || null, keyProduct: f.kind === 'key' ? f.keyProduct || null : null, notes: f.notes || null,
  });
  async function test() {
    setErr(null);
    try { setTested((await api.post<{ values: string[] }>('/sam/detection-rules/test', { rule: body(), text: sample })).values); } catch (e) { setErr(errText(e)); }
  }
  async function save() {
    setBusy(true); setErr(null);
    try {
      if (rule) await api.put(`/sam/detection-rules/${rule.id}`, body()); else await api.post('/sam/detection-rules', body());
      onSaved(rule ? 'Rule saved. Devices use it from their next inventory.' : 'Rule added. Devices use it from their next inventory.');
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  }
  const productNames = (products.data ?? []).map((p) => p.name);
  return (
    <Modal wide title={rule ? 'Edit Detection Rule' : 'Add Detection Rule'} onClose={onClose}
      footer={<><button className="btn" onClick={onClose}>Cancel</button><button className="btn primary" disabled={busy || !f.name.trim() || !f.path.trim()} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button></>}>
      <div className="form-v">
        {err && <Callout tone="crit" icon="alert">{err}</Callout>}
        {builtin && <Callout tone="info" icon="info">A built-in rule: you can switch it on or off and change which products it counts and which addresses it ignores. Add your own rule for a different location.</Callout>}
        <Section title="Software">
          <Fields>
            <Field label="Name" required><input className="in" value={f.name} disabled={builtin} maxLength={120} autoFocus={!builtin} onChange={(e) => set('name', e.target.value)} placeholder="e.g. Tekla Structures account" /></Field>
            <Field label="Vendor" optional><input className="in" value={f.vendor} disabled={builtin} maxLength={120} onChange={(e) => set('vendor', e.target.value)} placeholder="e.g. Trimble" /></Field>
            <Field label="Finds">
              <select className="in" value={f.kind} disabled={builtin} onChange={(e) => set('kind', e.target.value as DetectionRule['kind'])}>
                <option value="account">The signed-in account (web login, named user)</option>
                <option value="key">A licence key or serial number</option>
              </select>
            </Field>
            {f.kind === 'account'
              ? <Field label="Counts for products" hint="Software products whose named accounts this rule counts, one per line; * and ? are wildcards.">
                  <textarea className="in mono" rows={3} value={f.products} onChange={(e) => set('products', e.target.value)} placeholder={productNames.slice(0, 2).join('\n') || 'Tekla*'} />
                </Field>
              : <Field label="Product name shown with the key" optional><input className="in" value={f.keyProduct} disabled={builtin} onChange={(e) => set('keyProduct', e.target.value)} placeholder="e.g. MicroStation" /></Field>}
          </Fields>
        </Section>
        <Section title="Where It Is Kept">
          <Fields>
            <Field label="Look in">
              <select className="in" value={f.source} disabled={builtin} onChange={(e) => set('source', e.target.value as DetectionRule['source'])}>
                <option value="file">A file</option><option value="registry">A registry value (Windows)</option>{f.kind === 'account' && <option value="search">A settings folder (search)</option>}
              </select>
            </Field>
            <Field label="On">
              <select className="in" value={f.os} disabled={builtin || f.source === 'registry'} onChange={(e) => set('os', e.target.value as DetectionRule['os'])}>
                <option value="windows">Windows</option><option value="macos">macOS</option><option value="linux">Linux</option><option value="any">Any</option>
              </select>
            </Field>
            <Field label={f.source === 'search' ? 'Folder' : f.source === 'registry' ? 'Registry key' : 'File'} required span hint={PATH_HINT[f.source]}>
              <input className="in mono" value={f.path} disabled={builtin} maxLength={500} onChange={(e) => set('path', e.target.value)}
                placeholder={f.source === 'registry' ? 'HKCU\\Software\\Vendor\\Product\\Login' : f.source === 'search' ? '%APPDATA%\\Vendor' : '%APPDATA%\\Vendor\\Product\\user.json'} />
            </Field>
            {f.source === 'registry' && <Field label="Value name" required hint="* for every value of the key."><input className="in mono" value={f.valueName} disabled={builtin} onChange={(e) => set('valueName', e.target.value)} placeholder="UserEmail" /></Field>}
            {f.source === 'search' && <Field label="File types" optional hint="Comma-separated; empty: the usual settings files (xml, json, ini, cfg, dat, db, plist …)."><input className="in mono" value={f.extensions} disabled={builtin} onChange={(e) => set('extensions', e.target.value)} placeholder="json,xml" /></Field>}
            <Field label="Pattern" optional hint={f.kind === 'account' ? 'A regular expression; the group named v (or the first group) is the value. Empty: an e-mail address.' : 'A regular expression capturing the key in the group named v.'}>
              <input className="in mono" value={f.pattern} disabled={builtin} maxLength={500} onChange={(e) => set('pattern', e.target.value)} placeholder={f.kind === 'account' ? '"userName"\\s*:\\s*"(?<v>[^"]+)"' : 'SerialNumber=(?<v>[A-Z0-9-]+)'} />
            </Field>
            {f.kind === 'account' && <Field label="Ignore" optional hint="Addresses that are not the user's, comma-separated wildcards."><input className="in mono" value={f.exclude} onChange={(e) => set('exclude', e.target.value)} placeholder="*@vendor.com, support@*" /></Field>}
          </Fields>
          <datalist id="zq-products">{productNames.map((n) => <option key={n} value={n} />)}</datalist>
        </Section>
        {!builtin && (
          <Section title="Try It" sub="Paste a few lines of the file or the registry value to see what the rule would find.">
            <textarea className="in mono" rows={3} value={sample} onChange={(e) => { setSample(e.target.value); setTested(null); }} placeholder={'{"account": {"email": "anita@contoso.com"}}'} />
            <div style={{ display: 'flex', gap: 10, alignItems: 'center', marginTop: 6 }}>
              <button type="button" className="btn" disabled={!sample.trim()} onClick={() => void test()}>Test Pattern</button>
              {tested && (tested.length ? <span>Finds: <b className="mono">{tested.join(', ')}</b></span> : <span className="faint">Nothing found.</span>)}
            </div>
          </Section>
        )}
        <small className="faint">Locations that hold passwords or keys (browser logins and cookies, Windows credential stores, SSH and certificate files, the security hives) are never read. Every change is recorded in the audit log.</small>
      </div>
    </Modal>
  );
}

// ---- a product's named accounts (product page) ----------------------------------------------------------------------

export function ProductAccounts({ productId, tick }: { productId: string; tick: number }) {
  const data = useApi(() => api.get<{ unusedDays: number; vendorList: boolean; rows: ProductAccount[] }>(`/sam/products/${productId}/accounts`), [productId, tick]);
  const [state, setState] = useState('');
  const all = (data.data?.rows ?? []).map((r) => ({ ...r, id: r.account }));
  const rows = state ? all.filter((r) => r.state === state) : all;
  const n = (s: string) => all.filter((r) => r.state === s).length;
  return (
    <Panel flush title="Named Accounts" sub={data.data?.vendorList ? 'Vendor list compared with the accounts signed in on devices' : 'Accounts signed in on devices where it is installed'}
      right={all.length > 0 && <select className="in" value={state} onChange={(e) => setState(e.target.value)} aria-label="Show">
        <option value="">All ({all.length})</option>
        {(Object.keys(NAMED_LABEL) as (keyof typeof NAMED_LABEL)[]).filter((s) => n(s) > 0).map((s) => <option key={s} value={s}>{NAMED_LABEL[s][0]} ({n(s)})</option>)}
      </select>}>
      <ErrorBox error={data.error} />
      <DataTable rows={rows} empty={data.loading ? 'Loading…' : 'No named accounts: no detection rule counts this product, or nobody is signed in on a device where it is installed.'} columns={[
        { key: 'a', label: 'Account', className: 'wrap', render: (r) => <><b>{r.account}</b>{r.plan && <div className="faint" style={{ fontSize: 11.5 }}>{r.plan}</div>}</> },
        { key: 's', label: 'State', render: (r) => <Pill tone={NAMED_LABEL[r.state][1]}>{NAMED_LABEL[r.state][0]}</Pill> },
        { key: 'v', label: 'Vendor List', render: (r) => (r.vendorStatus ? `${fmt.label(r.vendorStatus)}${r.vendorLastLogin ? ` · signed in ${fmt.ago(r.vendorLastLogin)}` : ''}` : '—') },
        { key: 'd', label: 'Devices', className: 'wrap', render: (r) => (r.seen ?? []).slice(0, 3).map((s, i) => <div key={i}><Link to={`/assets/${s.assetId}`}>{s.hostname}</Link>{s.osUser && <span className="faint"> · {s.osUser}</span>}</div>) },
        { key: 'u', label: 'Last Used', render: (r) => (r.lastUsed ? fmt.day(r.lastUsed) : r.state === 'seen' ? <span className="faint">not metered</span> : '—') },
        { key: 'l', label: 'Last Seen', render: (r) => (r.lastSeenAt ? fmt.ago(r.lastSeenAt) : '—') },
      ]} />
    </Panel>
  );
}
