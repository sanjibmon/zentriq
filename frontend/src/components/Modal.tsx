import { titleCase } from './ui';
import { useEffect, useId, useRef, useState, type ReactNode, type RefObject } from 'react';
import { Icon } from './Icon';

const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

/** Keeps Tab and Shift+Tab inside `box`; returns focus to the element that had it when the dialog opened. */
export function useDialogFocus(box: RefObject<HTMLElement | null>) {
  // Read while rendering: an autoFocus field inside the dialog takes the focus before effects run.
  const [opener] = useState(() => (document.activeElement instanceof HTMLElement ? document.activeElement : null));
  useEffect(() => {
    const el = box.current;
    // Initial focus: a field the dialog asked for (autoFocus), otherwise the dialog itself.
    if (el && !el.contains(document.activeElement)) el.focus({ preventScroll: true });
    const trap = (e: KeyboardEvent) => {
      if (e.key !== 'Tab' || !box.current) return;
      const items = Array.from(box.current.querySelectorAll<HTMLElement>(FOCUSABLE)).filter((x) => !x.closest('[hidden], [inert]'));
      if (items.length === 0) { e.preventDefault(); return; }
      const first = items[0]!, last = items[items.length - 1]!;
      if (e.shiftKey && (document.activeElement === first || document.activeElement === box.current)) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    };
    document.addEventListener('keydown', trap);
    return () => {
      document.removeEventListener('keydown', trap);
      if (opener && opener.isConnected) opener.focus({ preventScroll: true });
    };
  }, [box, opener]);
}

/** Dialog with a sticky header and footer; closes on Escape or a click outside. */
export function Modal({ title, wide, onClose, children, footer }: { title: string; wide?: boolean; onClose: () => void; children: ReactNode; footer?: ReactNode }) {
  const card = useRef<HTMLDivElement>(null);
  const titleId = useId();
  useDialogFocus(card);
  useEffect(() => {
    const esc = (e: KeyboardEvent) => e.key === 'Escape' && onClose();
    window.addEventListener('keydown', esc);
    return () => window.removeEventListener('keydown', esc);
  }, [onClose]);
  return (
    <div className="modal-scrim" role="dialog" aria-modal="true" aria-labelledby={titleId} onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className={`modal-card${wide ? ' wide' : ''}`} ref={card} tabIndex={-1}>
        <header><h2 id={titleId}>{titleCase(title)}</h2><button className="icon-btn" style={{ marginLeft: 'auto' }} onClick={onClose} aria-label="Close"><Icon name="x" /></button></header>
        <div className="body">{children}</div>
        {footer && <footer>{footer}</footer>}
      </div>
    </div>
  );
}
