// Zentriq design system components (Phase 1). Thin React components over the existing class names (.btn, .in,
// .pill, .tabs, .callout, .panel), so pages that still write the classes by hand and pages that use these components
// look the same. Tokens and styles: styles/tokens.css and styles/components.css; documentation: docs/design-system.md.
import {
  cloneElement, forwardRef, isValidElement, useId, useRef, useState,
  type ButtonHTMLAttributes, type InputHTMLAttributes, type KeyboardEvent, type ReactElement, type ReactNode, type SelectHTMLAttributes, type TextareaHTMLAttributes,
} from 'react';
import { ApiError } from '../api/client';
import { Icon } from './Icon';
import type { IconName } from './icons';

const cx = (...parts: (string | false | null | undefined)[]) => parts.filter(Boolean).join(' ');

/* ------------------------------------------------------------------ Buttons */

export type ButtonVariant = 'primary' | 'secondary' | 'outline' | 'ghost' | 'danger' | 'danger-solid' | 'default';
export type ButtonSize = 'sm' | 'md' | 'lg';

export interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: ButtonVariant;
  size?: ButtonSize;
  /** Shows a spinner, keeps the width, and blocks clicks; the button is announced as busy. */
  loading?: boolean;
  icon?: IconName;
}

/** Button. Same classes as the hand-written `<button className="btn primary">` used across the console. */
export const Button = forwardRef<HTMLButtonElement, ButtonProps>(function Button(
  { variant = 'default', size = 'md', loading = false, icon, className, children, disabled, type = 'button', ...rest }, ref,
) {
  return (
    <button ref={ref} type={type} className={cx('btn', variant !== 'default' && variant, size === 'sm' && 'sm', size === 'lg' && 'lg', loading && 'loading', className)}
      disabled={disabled || loading} aria-busy={loading || undefined} {...rest}>
      {loading && <Spinner label={null} />}
      {icon && <Icon name={icon} size={size === 'sm' ? 14 : 16} />}
      {children !== undefined && <span>{children}</span>}
    </button>
  );
});

/** Square button with only an icon: `label` is its accessible name (and tooltip). */
export function IconButton({ icon, label, size = 'md', variant, className, ...rest }: Omit<ButtonProps, 'children' | 'icon'> & { icon: IconName; label: string }) {
  if (variant && variant !== 'default')
    return <Button {...rest} variant={variant} size={size} icon={icon} aria-label={label} title={rest.title ?? label} className={cx('icon-only', className)} />;
  return (
    <button type="button" className={cx('icon-btn', className)} aria-label={label} title={rest.title ?? label} {...rest}>
      <Icon name={icon} size={size === 'sm' ? 14 : 18} />
    </button>
  );
}

/* ------------------------------------------------------------------ Status */

/** Status vocabulary shared by every page. Colour is never the only signal: each badge shows its label. */
export type Status = 'success' | 'warning' | 'critical' | 'info' | 'pending' | 'disabled' | 'unknown';
const STATUS_CLASS: Record<Status, string> = { success: 'ok', warning: 'warn', critical: 'crit', info: 'info', pending: 'pending', disabled: 'disabled', unknown: 'unknown' };
const STATUS_LABEL: Record<Status, string> = { success: 'Healthy', warning: 'Warning', critical: 'Critical', info: 'Information', pending: 'Pending', disabled: 'Disabled', unknown: 'Unknown' };

/** Status pill (dot + text). `children` replaces the default label ("Healthy", "Warning", ...). */
export function StatusBadge({ status, children, title }: { status: Status; children?: ReactNode; title?: string }) {
  return (
    <span className={cx('pill', STATUS_CLASS[status])} title={title} data-status={status}>
      <i aria-hidden="true" />
      {children ?? STATUS_LABEL[status]}
    </span>
  );
}

export type BadgeTone = 'neutral' | 'ok' | 'warn' | 'crit' | 'info' | 'pending' | 'primary';
/** Compact label or count (e.g. "NEW", "3"). For statuses use StatusBadge. */
export function Badge({ tone = 'neutral', count, outline, children, label }: { tone?: BadgeTone; count?: boolean; outline?: boolean; children: ReactNode; label?: string }) {
  return <span className={cx('zq-badge', tone !== 'neutral' && tone, count && 'count', outline && 'outline')} aria-label={label}>{children}</span>;
}

/* ------------------------------------------------------------------ Cards */

export type CardVariant = 'standard' | 'info' | 'warning' | 'critical' | 'success' | 'status' | 'chart';
/** Card. `title` and `actions` form the header; `footer` a right-aligned action row. */
export function Card({ title, sub, actions, footer, variant = 'standard', children, className, as = 'section' }: {
  title?: ReactNode; sub?: ReactNode; actions?: ReactNode; footer?: ReactNode; variant?: CardVariant; children?: ReactNode; className?: string; as?: 'section' | 'div' | 'article';
}) {
  const Tag = as;
  const id = useId();
  return (
    <Tag className={cx('zq-card', variant !== 'standard' && variant, className)} aria-labelledby={title ? id : undefined}>
      {(title || actions) && (
        <div className="zq-card-h">
          <div>{title && <h3 className="zq-card-title" id={id}>{title}</h3>}{sub && <div className="zq-card-sub">{sub}</div>}</div>
          {actions && <div className="right">{actions}</div>}
        </div>
      )}
      {children !== undefined && <div className="zq-card-b">{children}</div>}
      {footer && <div className="zq-card-f">{footer}</div>}
    </Tag>
  );
}

/** A single KPI tile (the Kpis row in ui.tsx lays several out). */
export function KpiCard({ label, value, sub }: { label: string; value: ReactNode; sub?: ReactNode }) {
  return (
    <div className="kpi">
      <div className="l">{label}</div>
      <div className="v">{value}</div>
      {sub && <div className="s">{sub}</div>}
    </div>
  );
}

/* ------------------------------------------------------------------ Alerts */

export type AlertTone = 'info' | 'ok' | 'warn' | 'crit';
const ALERT_ICON: Record<AlertTone, IconName> = { info: 'info', ok: 'check', warn: 'alert', crit: 'alert' };
/** Inline message (the existing .callout). Critical alerts are announced immediately (role="alert"). */
export function Alert({ tone = 'info', title, children, icon }: { tone?: AlertTone; title?: ReactNode; children?: ReactNode; icon?: IconName }) {
  return (
    <div className={cx('callout', tone)} role={tone === 'crit' ? 'alert' : 'status'}>
      <Icon name={icon ?? ALERT_ICON[tone]} />
      <div>{title && <b className="zq-alert-title">{title}</b>}{children}</div>
    </div>
  );
}

/* ------------------------------------------------------------------ Tabs */

export interface TabItem { id: string; label: ReactNode; count?: number; disabled?: boolean }
/**
 * Tab bar with the WAI-ARIA tabs pattern (arrow keys, Home, End). Pass `idPrefix` when the content is rendered in
 * TabPanel elements with the same prefix (then each tab points at its panel with aria-controls). It only reports the chosen tab; pages keep their
 * own state and content, so their behaviour and addresses do not change. The look matches the existing `.tabs`.
 */
export function Tabs({ tabs, value, onChange, label, variant = 'segmented', idPrefix }: {
  tabs: TabItem[]; value: string; onChange: (id: string) => void; label: string; variant?: 'segmented' | 'underline'; idPrefix?: string;
}) {
  const auto = useId();
  const prefix = idPrefix ?? auto;
  const refs = useRef<(HTMLButtonElement | null)[]>([]);
  const enabled = tabs.map((t, i) => (t.disabled ? -1 : i)).filter((i) => i >= 0);
  const move = (e: KeyboardEvent<HTMLDivElement>) => {
    const cur = tabs.findIndex((t) => t.id === value);
    const pos = enabled.indexOf(cur);
    let next = -1;
    if (e.key === 'ArrowRight') next = enabled[(pos + 1) % enabled.length]!;
    else if (e.key === 'ArrowLeft') next = enabled[(pos - 1 + enabled.length) % enabled.length]!;
    else if (e.key === 'Home') next = enabled[0]!;
    else if (e.key === 'End') next = enabled[enabled.length - 1]!;
    if (next < 0) return;
    e.preventDefault();
    onChange(tabs[next]!.id);
    refs.current[next]?.focus();
  };
  return (
    <div className={cx('tabs', variant === 'underline' && 'underline')} role="tablist" aria-label={label} onKeyDown={move}>
      {tabs.map((t, i) => {
        const on = t.id === value;
        return (
          <button key={t.id} ref={(el) => { refs.current[i] = el; }} type="button" role="tab" id={`${prefix}-tab-${t.id}`} aria-selected={on}
            aria-controls={idPrefix ? `${prefix}-panel-${t.id}` : undefined} tabIndex={on ? 0 : -1} disabled={t.disabled} className={on ? 'on' : undefined} onClick={() => onChange(t.id)}>
            {t.label}{t.count !== undefined && <span className="cnt">{t.count.toLocaleString()}</span>}
          </button>
        );
      })}
    </div>
  );
}

/** The panel of a tab (pairs with Tabs through `idPrefix`). */
export function TabPanel({ idPrefix, id, children }: { idPrefix: string; id: string; children: ReactNode }) {
  return <div role="tabpanel" id={`${idPrefix}-panel-${id}`} aria-labelledby={`${idPrefix}-tab-${id}`} tabIndex={0}>{children}</div>;
}

/* ------------------------------------------------------------------ Form controls */

type InputProps = InputHTMLAttributes<HTMLInputElement> & { invalid?: boolean; size?: 'sm' | 'md' };

/** Text box (`.in`). `invalid` marks it for assistive technology and styles the border. */
export const Input = forwardRef<HTMLInputElement, InputProps>(function Input({ invalid, size = 'md', className, ...rest }, ref) {
  return <input ref={ref} className={cx('in', size === 'sm' && 'sm', invalid && 'err', className)} aria-invalid={invalid || undefined} {...rest} />;
});

/** Search box with a leading icon; Escape clears it. */
export function SearchInput({ value, onChange, placeholder = 'Search…', label, className, ...rest }: Omit<InputProps, 'onChange' | 'value' | 'type'> & {
  value: string; onChange: (v: string) => void; label: string;
}) {
  return (
    <span className={cx('zq-search', className)}>
      <Icon name="search" />
      <Input type="search" value={value} placeholder={placeholder} aria-label={label} onChange={(e) => onChange(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Escape' && value) { e.stopPropagation(); onChange(''); } }} {...rest} />
    </span>
  );
}

/** Password box with a show / hide button. The value is never logged or stored by the component. */
export function PasswordInput({ className, ...rest }: Omit<InputProps, 'type'>) {
  const [shown, setShown] = useState(false);
  return (
    <span className={cx('zq-password', className)}>
      <Input type={shown ? 'text' : 'password'} autoComplete={rest.autoComplete ?? 'current-password'} spellCheck={false} {...rest} />
      <button type="button" className="icon-btn" aria-label={shown ? 'Hide password' : 'Show password'} aria-pressed={shown} onClick={() => setShown((s) => !s)} disabled={rest.disabled}>
        <Icon name="eye" size={16} />
      </button>
    </span>
  );
}

export const Textarea = forwardRef<HTMLTextAreaElement, TextareaHTMLAttributes<HTMLTextAreaElement> & { invalid?: boolean }>(function Textarea({ invalid, className, ...rest }, ref) {
  return <textarea ref={ref} className={cx('in', invalid && 'err', className)} aria-invalid={invalid || undefined} {...rest} />;
});

export interface SelectOption { value: string; label: string; disabled?: boolean }
/** Native select (keyboard and screen readers work without extra code). */
export const Select = forwardRef<HTMLSelectElement, Omit<SelectHTMLAttributes<HTMLSelectElement>, 'size'> & { options: SelectOption[]; placeholder?: string; invalid?: boolean; size?: 'sm' | 'md' }>(
  function Select({ options, placeholder, invalid, size = 'md', className, ...rest }, ref) {
    return (
      <select ref={ref} className={cx('in', size === 'sm' && 'sm', invalid && 'err', className)} aria-invalid={invalid || undefined} {...rest}>
        {placeholder !== undefined && <option value="" disabled>{placeholder}</option>}
        {options.map((o) => <option key={o.value} value={o.value} disabled={o.disabled}>{o.label}</option>)}
      </select>
    );
  },
);

/** Radio buttons in a fieldset with a legend. */
export function RadioGroup({ legend, name, value, onChange, options, disabled }: {
  legend: ReactNode; name: string; value: string; onChange: (v: string) => void; options: SelectOption[]; disabled?: boolean;
}) {
  return (
    <fieldset className="zq-radio-group" disabled={disabled}>
      <legend>{legend}</legend>
      {options.map((o) => (
        <label key={o.value} className="zq-choice">
          <input type="radio" name={name} value={o.value} checked={value === o.value} disabled={o.disabled} onChange={() => onChange(o.value)} />
          <span>{o.label}</span>
        </label>
      ))}
    </fieldset>
  );
}

/** On / off switch: a checkbox announced as a switch. */
export function Switch({ checked, onChange, children, disabled }: { checked: boolean; onChange: (v: boolean) => void; children: ReactNode; disabled?: boolean }) {
  return (
    <label className="zq-switch">
      <input type="checkbox" role="switch" checked={checked} aria-checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
      <span>{children}</span>
    </label>
  );
}

/* ------------------------------------------------------------------ Feedback */

/** Spinner. With `label` it is announced ("Loading"); with `label={null}` it is decoration inside a busy control. */
export function Spinner({ label = 'Loading', large }: { label?: string | null; large?: boolean }) {
  return label === null
    ? <span className={cx('zq-spinner', large && 'lg')} aria-hidden="true" />
    : <span className={cx('zq-spinner', large && 'lg')} role="status" aria-label={label} />;
}

/** Placeholder lines while content loads. */
export function Skeleton({ lines = 3, title, block }: { lines?: number; title?: boolean; block?: boolean }) {
  return (
    <div className="zq-skel-lines" aria-hidden="true">
      {title && <span className="zq-skel title" />}
      {block ? <span className="zq-skel block" /> : Array.from({ length: lines }, (_, i) => <span key={i} className="zq-skel" style={{ width: `${[92, 78, 64, 85, 70][i % 5]}%` }} />)}
    </div>
  );
}

/** Empty or informational state with an optional action. */
export function EmptyState({ icon = 'box', title, children, actions, tone }: { icon?: IconName; title: ReactNode; children?: ReactNode; actions?: ReactNode; tone?: 'crit' | 'warn' }) {
  return (
    <div className={cx('zq-empty', tone)} role={tone === 'crit' ? 'alert' : undefined}>
      <span className="zq-empty-i" aria-hidden="true"><Icon name={icon} /></span>
      <h3>{title}</h3>
      {children && <p>{children}</p>}
      {actions && <div className="zq-cluster">{actions}</div>}
    </div>
  );
}

/** No results for a search or filter. */
export function NoResults({ query, onClear }: { query?: string; onClear?: () => void }) {
  return (
    <EmptyState icon="search" title="No matching results" actions={onClear && <Button size="sm" onClick={onClear}>Clear search</Button>}>
      {query ? <>Nothing matches “{query}”. Check the spelling or try fewer words.</> : 'Nothing matches the current filters.'}
    </EmptyState>
  );
}

export type ErrorKind = 'network' | 'permission' | 'notfound' | 'server' | 'request';
/** What kind of failure an error is, without reading its technical detail. */
export function errorKind(error: unknown): ErrorKind {
  if (error instanceof ApiError) {
    if (error.status === 401 || error.status === 403) return 'permission';
    if (error.status === 404) return 'notfound';
    if (error.status >= 500) return 'server';
    return 'request';
  }
  // fetch() rejects with a TypeError when the server cannot be reached.
  if (error instanceof TypeError) return 'network';
  return 'server';
}

const ERROR_TEXT: Record<ErrorKind, { icon: IconName; title: string; text: string }> = {
  network: { icon: 'network', title: 'Cannot reach the Zentriq server', text: 'Check the network connection, then try again.' },
  permission: { icon: 'lock', title: 'You do not have access', text: 'Your role does not include this, or the current licence does not cover it. Ask an administrator if you need it.' },
  notfound: { icon: 'search', title: 'Not found', text: 'The item may have been deleted or moved.' },
  server: { icon: 'alert', title: 'Something went wrong', text: 'The server could not complete the request. Try again; if it keeps happening, check the Zentriq logs.' },
  request: { icon: 'alert', title: 'The request was not accepted', text: '' },
};

/**
 * Error state for a panel or page. Shows a plain explanation; for rejected requests (4xx) the API's own problem title
 * is shown, which is written for users. Stack traces and server details are never shown.
 */
export function ErrorState({ error, onRetry, compact }: { error: unknown; onRetry?: () => void; compact?: boolean }) {
  const kind = errorKind(error);
  const t = ERROR_TEXT[kind];
  const detail = kind === 'request' && error instanceof ApiError ? error.message : t.text;
  if (compact)
    return <Alert tone={kind === 'permission' ? 'warn' : 'crit'} title={t.title} icon={t.icon}>{detail}{onRetry && <> <button type="button" className="link-btn" onClick={onRetry}>Try again</button></>}</Alert>;
  return (
    <EmptyState icon={t.icon} tone={kind === 'permission' ? 'warn' : 'crit'} title={t.title} actions={onRetry && <Button size="sm" icon="retry" onClick={onRetry}>Try again</Button>}>
      {detail}
    </EmptyState>
  );
}

/* ------------------------------------------------------------------ Tooltip */

/**
 * Short hint shown on hover and on keyboard focus, linked with aria-describedby. Only for supplementary text: anything
 * a user must read belongs on the page.
 */
export function Tooltip({ content, children, placement = 'top' }: { content: string; children: ReactElement<Record<string, unknown>>; placement?: 'top' | 'bottom' }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const trigger = isValidElement(children) ? cloneElement(children, { 'aria-describedby': id }) : children;
  return (
    <span className="zq-tip-wrap" onMouseEnter={() => setOpen(true)} onMouseLeave={() => setOpen(false)} onFocus={() => setOpen(true)} onBlur={() => setOpen(false)}
      onKeyDown={(e) => { if (e.key === 'Escape') setOpen(false); }}>
      {trigger}
      <span role="tooltip" id={id} className={cx('zq-tip', placement === 'bottom' && 'below')} hidden={!open}>{content}</span>
    </span>
  );
}
