import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { Icon } from './Icon';
import type { IconName } from './icons';

export type ToastTone = 'info' | 'ok' | 'warn' | 'crit';
export interface ToastOptions {
  title?: string;
  message: ReactNode;
  tone?: ToastTone;
  /** Milliseconds before it closes by itself; 0 keeps it until closed. Default 5 s (critical: kept). */
  duration?: number;
}
interface ToastItem extends Required<Pick<ToastOptions, 'tone' | 'duration'>> { id: number; title?: string; message: ReactNode }
interface ToastApi { show: (o: ToastOptions) => number; dismiss: (id: number) => void }

const Ctx = createContext<ToastApi | null>(null);
const ICON: Record<ToastTone, IconName> = { info: 'info', ok: 'check', warn: 'alert', crit: 'alert' };
const MAX = 4;

/**
 * Notification foundation (React context, no extra library). Polite toasts are read out by screen readers after the
 * current announcement, critical ones at once. Toasts confirm what happened; anything that needs a decision belongs in
 * a dialog, and anything the user must keep reading belongs on the page.
 */
export function ToastProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<ToastItem[]>([]);
  const next = useRef(1);
  const dismiss = useCallback((id: number) => setItems((xs) => xs.filter((x) => x.id !== id)), []);
  const show = useCallback((o: ToastOptions) => {
    const id = next.current++;
    const tone = o.tone ?? 'info';
    const duration = o.duration ?? (tone === 'crit' ? 0 : 5000);
    setItems((xs) => [...xs, { id, tone, duration, title: o.title, message: o.message }].slice(-MAX));
    return id;
  }, []);
  const api = useMemo(() => ({ show, dismiss }), [show, dismiss]);
  return (
    <Ctx.Provider value={api}>
      {children}
      <div className="zq-toasts" aria-live="polite" aria-relevant="additions">
        {items.map((t) => <Toast key={t.id} item={t} onDismiss={dismiss} />)}
      </div>
    </Ctx.Provider>
  );
}

function Toast({ item, onDismiss }: { item: ToastItem; onDismiss: (id: number) => void }) {
  const [paused, setPaused] = useState(false);
  const onClose = () => onDismiss(item.id);
  useEffect(() => {
    if (!item.duration || paused) return;
    const t = window.setTimeout(() => onDismiss(item.id), item.duration);
    return () => window.clearTimeout(t);
  }, [item.id, item.duration, paused, onDismiss]);
  return (
    <div className={`zq-toast ${item.tone}`} role={item.tone === 'crit' ? 'alert' : 'status'}
      onMouseEnter={() => setPaused(true)} onMouseLeave={() => setPaused(false)} onFocus={() => setPaused(true)} onBlur={() => setPaused(false)}>
      <Icon name={ICON[item.tone]} />
      <div className="zq-toast-body">{item.title && <b>{item.title}</b>}{item.message}</div>
      <button type="button" className="icon-btn" aria-label="Dismiss notification" onClick={onClose}><Icon name="x" size={14} /></button>
    </div>
  );
}

/** const toast = useToast(); toast.show({ tone: 'ok', message: 'Saved.' }); */
export function useToast(): ToastApi {
  const c = useContext(Ctx);
  if (!c) throw new Error('useToast outside ToastProvider');
  return c;
}
