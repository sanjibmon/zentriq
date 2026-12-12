import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { api } from '../api/client';
import type { Asset, Paged } from '../api/types';

export interface DeviceChoice { id: string; name: string }

/**
 * Type part of a device name, IP address or serial number and pick from the matching devices as you type
 * (from the first character; arrow keys, Enter to add, Escape to close). Used wherever devices are chosen one by one.
 */
export function DeviceSearch({ onPick, exclude = [], agentOnly = false, placeholder = 'Type a device name or IP address to add a device', autoFocus }: {
  onPick: (d: DeviceChoice) => void;
  /** Devices already chosen: not offered again. */
  exclude?: string[];
  /** Only devices with an active Zentriq Agent (patching, scripts, deployments). */
  agentOnly?: boolean;
  placeholder?: string;
  autoFocus?: boolean;
}) {
  const [text, setText] = useState('');
  const [items, setItems] = useState<Asset[]>([]);
  const [total, setTotal] = useState(0);
  const [state, setState] = useState<'idle' | 'loading' | 'done' | 'error'>('idle');
  const [open, setOpen] = useState(false);
  const [hi, setHi] = useState(0);
  const seq = useRef(0);
  const box = useRef<HTMLDivElement>(null);
  const listId = useId();

  useEffect(() => {
    const term = text.trim();
    if (!term) { setItems([]); setState('idle'); return; }
    const my = ++seq.current;
    setState('loading');
    const t = setTimeout(() => {
      api.get<Paged<Asset>>('/assets', { q: term, pageSize: 25, sort: 'hostname', dir: 'asc', agent: agentOnly ? 'with' : undefined })
        .then((r) => { if (seq.current === my) { setItems(r.items); setTotal(r.total); setState('done'); setHi(0); } })
        .catch(() => { if (seq.current === my) { setItems([]); setState('error'); } });
    }, 180);
    return () => clearTimeout(t);
  }, [text, agentOnly]);

  // Close when clicking elsewhere.
  useEffect(() => {
    if (!open) return;
    const h = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false); };
    document.addEventListener('mousedown', h);
    return () => document.removeEventListener('mousedown', h);
  }, [open]);

  const nameOf = (a: Asset) => a.hostname ?? a.ip ?? a.serialNumber ?? a.id;
  const lower = text.trim().toLowerCase();
  // Names that start with what was typed come first, then the other matches, each alphabetically.
  const shown = items.filter((a) => !exclude.includes(a.id))
    .map((a, i) => ({ a, i, s: nameOf(a).toLowerCase().startsWith(lower) ? 0 : 1 }))
    .sort((x, y) => x.s - y.s || x.i - y.i).map((x) => x.a);
  function pick(a: Asset) {
    onPick({ id: a.id, name: nameOf(a) });
    setText(''); setItems([]); setState('idle'); setOpen(false);
  }
  function key(e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === 'ArrowDown') { e.preventDefault(); setOpen(true); setHi((h) => Math.min(h + 1, Math.max(shown.length - 1, 0))); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setHi((h) => Math.max(h - 1, 0)); }
    else if (e.key === 'Enter') { if (open && shown[hi]) { e.preventDefault(); pick(shown[hi]); } else if (open) e.preventDefault(); }
    else if (e.key === 'Escape' && open) { e.preventDefault(); e.stopPropagation(); setOpen(false); }
  }

  const term = text.trim();
  return (
    <div className="dev-search" ref={box}>
      <input className="in" value={text} placeholder={placeholder} autoComplete="off" autoFocus={autoFocus}
        role="combobox" aria-expanded={open && term.length > 0} aria-controls={listId} aria-autocomplete="list"
        aria-activedescendant={open && shown[hi] ? `${listId}-${hi}` : undefined}
        onChange={(e) => { setText(e.target.value); setOpen(true); }} onFocus={() => setOpen(true)} onKeyDown={key} />
      {open && term.length > 0 && (
        <ul className="dev-search-list" id={listId} role="listbox" aria-label="Matching devices">
          {state === 'loading' && shown.length === 0 && <li className="dev-search-note">Searching…</li>}
          {state === 'error' && <li className="dev-search-note">The devices could not be searched.</li>}
          {state === 'done' && shown.length === 0 && <li className="dev-search-note">{items.length > 0 ? 'Every matching device is already chosen.' : `No device matches “${term}”${agentOnly ? ' among devices with the Zentriq Agent' : ''}.`}</li>}
          {shown.map((a, i) => (
            <li key={a.id} id={`${listId}-${i}`} role="option" aria-selected={i === hi} className={i === hi ? 'on' : undefined}
              onMouseEnter={() => setHi(i)} onMouseDown={(e) => { e.preventDefault(); pick(a); }}>
              <b><Mark text={nameOf(a)} term={term} /></b>
              <span className="faint">{[a.ip && a.ip !== nameOf(a) ? a.ip : null, a.osName, a.department].filter(Boolean).join(' · ')}</span>
            </li>
          ))}
          {state === 'done' && total > items.length && <li className="dev-search-note">{total - items.length} more match — type more of the name.</li>}
        </ul>
      )}
    </div>
  );
}

function Mark({ text, term }: { text: string; term: string }) {
  const i = text.toLowerCase().indexOf(term.toLowerCase());
  if (i < 0 || !term) return <>{text}</>;
  return <>{text.slice(0, i)}<mark>{text.slice(i, i + term.length)}</mark>{text.slice(i + term.length)}</>;
}
