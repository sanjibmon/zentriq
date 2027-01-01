import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';

const ITEMS = '[role="menuitem"]:not([disabled]), [role="menuitemradio"]:not([disabled])';

/**
 * A button that opens a panel below it. `menu` follows the ARIA menu pattern (arrow keys, Home, End; Tab closes);
 * `dialog` is for panels with other content, such as the notification list. Escape and a click elsewhere close both, and
 * Escape or choosing an item returns the focus to the button.
 */
export function Popover({ kind, label, button, buttonClass = 'icon-btn', panelClass, title, onOpen, children }: {
  kind: 'menu' | 'dialog'; label: string; button: ReactNode; buttonClass?: string; panelClass?: string; title?: string; onOpen?: () => void;
  children: (close: () => void) => ReactNode;
}) {
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const id = useId();
  const close = () => { setOpen(false); trigger.current?.focus(); };

  useEffect(() => {
    if (!open) return;
    (kind === 'menu' ? panel.current?.querySelector<HTMLElement>(ITEMS) : panel.current)?.focus();
    const away = (e: MouseEvent) => { if (!wrap.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener('mousedown', away);
    return () => document.removeEventListener('mousedown', away);
  }, [open, kind]);

  function key(e: KeyboardEvent) {
    if (!open) return;
    if (e.key === 'Escape') { e.stopPropagation(); close(); return; }
    if (kind !== 'menu') return;
    if (e.key === 'Tab') { setOpen(false); return; }
    const items = Array.from(panel.current?.querySelectorAll<HTMLElement>(ITEMS) ?? []);
    const at = items.indexOf(document.activeElement as HTMLElement);
    const next = e.key === 'ArrowDown' ? (at + 1) % items.length : e.key === 'ArrowUp' ? (at - 1 + items.length) % items.length : e.key === 'Home' ? 0 : e.key === 'End' ? items.length - 1 : -1;
    if (next >= 0 && items[next]) { e.preventDefault(); items[next].focus(); }
  }

  return (
    <div className="zq-pop" ref={wrap} onKeyDown={key} onBlur={(e) => { if (kind === 'dialog' && open && e.relatedTarget && !e.currentTarget.contains(e.relatedTarget)) setOpen(false); }}>
      <button ref={trigger} type="button" className={buttonClass} aria-label={label} title={title ?? label} aria-haspopup={kind} aria-expanded={open} aria-controls={open ? id : undefined}
        onClick={() => { if (!open) onOpen?.(); setOpen(!open); }}>
        {button}
      </button>
      {open && <div ref={panel} id={id} role={kind} aria-label={label} tabIndex={-1} className={`zq-pop-panel${panelClass ? ` ${panelClass}` : ''}`}>{children(close)}</div>}
    </div>
  );
}
