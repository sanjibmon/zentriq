import { useEffect, useRef, useState, type ReactNode } from 'react';
import { api } from '../api/client';
import { navState, type NavState } from '../app/access';
import { useAuth } from '../app/auth';
import { groupOf, GROUP_ICON, NAV, type NavItem } from '../app/nav';
import { PageTitleProvider, usePageTitle } from '../app/pageTitle';
import { crumbsOf, documentTitle, itemOfPath } from '../app/routes';
import { Link, useRouter } from '../app/router';
import { setTheme, THEMES, useThemeChoice, type ThemeChoice } from '../app/theme';
import { useMedia } from '../app/useMedia';
import { AssistantLauncher } from './Assistant';
import { CompanyLogo } from './CompanyLogo';
import { GlobalSearch } from './GlobalSearch';
import { Icon } from './Icon';
import type { IconName } from './icons';
import { LogoMark, PRODUCT } from './Logo';
import { DeviceFilterNotice } from '../features/dashboards/DeviceFilterBar';
import { useDialogFocus } from './Modal';
import { Popover } from './Popover';

const THEME_ICON: Record<ThemeChoice, IconName> = { light: 'sun', dark: 'moon', system: 'monitor' };

/** The frame around every page: navigation, top bar, license notice, page. */
export function Shell({ children }: { children: ReactNode }) {
  return <PageTitleProvider><Frame>{children}</Frame></PageTitleProvider>;
}

function Frame({ children }: { children: ReactNode }) {
  const { me } = useAuth();
  const { path } = useRouter();
  const mobile = useMedia('(max-width: 639px)');
  const narrow = useMedia('(max-width: 1023px)');
  // Tablets start with the icon menu; the button still opens the full one.
  const [collapsed, setCollapsed] = useState(narrow);
  const [drawer, setDrawer] = useState(false);
  const title = usePageTitle();
  useEffect(() => setCollapsed(narrow), [narrow]);
  useEffect(() => setDrawer(false), [path, mobile]);
  useEffect(() => { document.title = documentTitle(path, title); }, [path, title]);

  if (!me) return null;
  const lic = me.license;
  const small = collapsed && !mobile;
  const crumbs = <Breadcrumbs path={path} title={title} />;
  return (
    <div className={`zq-app${small ? ' collapsed' : ''}`}>
      <a className="zq-skip" href="#zq-main" onClick={(e) => { e.preventDefault(); document.getElementById('zq-main')?.focus(); }}>Skip to content</a>
      {!mobile && <aside className="zq-side" id="zq-side"><Brand /><Navigation small={small} /></aside>}
      {mobile && drawer && <Drawer onClose={() => setDrawer(false)} />}

      <div className="main-col">
        <header className="zq-top">
          <button type="button" className="icon-btn" aria-label={mobile ? 'Open navigation' : small ? 'Expand navigation' : 'Collapse navigation'} title={mobile ? 'Open navigation' : small ? 'Expand navigation' : 'Collapse navigation'}
            aria-expanded={mobile ? drawer : !small} aria-controls={mobile && !drawer ? undefined : 'zq-side'} onClick={() => (mobile ? setDrawer(true) : setCollapsed((c) => !c))}>
            <Icon name="menu" />
          </button>
          <CompanyLogo className="top-logo" height={30} />
          {!narrow && crumbs}
          <span className="top-spacer" />
          <GlobalSearch />
          <LicenseBadge mode={lic.mode} days={lic.daysRemaining} />
          <ThemeMenu />
          <Notifications />
          <ProfileMenu />
        </header>
        {!lic.featuresEnabled && (
          <div className="license-strip" role="alert">
            <Icon name="alert" size={14} /> {lic.summary} Your data stays available; backup, restore and license import keep working.{' '}
            <Link to="/licensing">Manage license</Link>
          </div>
        )}
        <main className="page" id="zq-main" tabIndex={-1}>
          {narrow && crumbs}
          <DeviceFilterNotice />
          {children}
        </main>
        <AssistantLauncher />
      </div>
    </div>
  );
}

function Brand({ onClose }: { onClose?: () => void }) {
  return (
    <div className="zq-brand">
      <LogoMark className="brand-mark" />
      <div className="zq-brand-name">{PRODUCT.name}<small>{PRODUCT.tagline}</small></div>
      {onClose && <button type="button" className="icon-btn" aria-label="Close navigation" title="Close navigation" onClick={onClose}><Icon name="x" /></button>}
    </div>
  );
}

/** The navigation on phones: a drawer over the page that holds the focus until it is closed. */
function Drawer({ onClose }: { onClose: () => void }) {
  const box = useRef<HTMLDivElement>(null);
  useDialogFocus(box);
  useEffect(() => {
    const before = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => { document.body.style.overflow = before; };
  }, []);
  return (
    <div className="zq-drawer" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }} onKeyDown={(e) => { if (e.key === 'Escape') { e.stopPropagation(); onClose(); } }}>
      <div className="zq-side" id="zq-side" role="dialog" aria-modal="true" aria-label="Navigation" ref={box} tabIndex={-1}>
        <Brand onClose={onClose} />
        <Navigation small={false} onPick={onClose} />
      </div>
    </div>
  );
}

function Navigation({ small, onPick }: { small: boolean; onPick?: () => void }) {
  const { me, can } = useAuth();
  const { path } = useRouter();
  const current = itemOfPath(path);
  const currentGroup = current && groupOf(current.id);
  // One group open at a time: the group of the current page opens by itself; opening another closes it.
  const [open, setOpen] = useState<string | null>(currentGroup);
  useEffect(() => { if (currentGroup) setOpen(currentGroup); }, [currentGroup]);
  const lic = me!.license;

  return (
    <nav className="zq-nav" aria-label="Primary">
      <ul>
        {NAV.map(([group, items], g) => {
          const shown = items.map((i) => ({ i, s: navState(lic, i, can) })).filter((x) => x.s.state !== 'hidden');
          if (shown.length === 0) return null;
          const isOpen = small || open === group;
          const offers = new Set(shown.map((x) => x.s.offer));
          const allLocked = shown.every((x) => x.s.state === 'locked');
          const here = currentGroup === group;
          const listId = `zq-nav-${g}`;
          return (
            <li key={group} className={`zq-nav-sec${isOpen ? ' open' : ''}${here ? ' here' : ''}`}>
              {!small && (
                <button type="button" className="zq-nav-head" aria-expanded={isOpen} aria-controls={isOpen ? listId : undefined} onClick={() => setOpen(isOpen ? null : group)}>
                  <Icon name={GROUP_ICON[group] ?? 'apps'} size={18} />
                  <span className="zq-nav-l">{group}{allLocked && offers.size === 1 && <small>{offerText(shown[0]!.s.offer)}</small>}</span>
                  {allLocked && <Icon name="lock" size={13} className="zq-lock" />}
                  <Icon name="chev" size={14} className="zq-nav-chev" />
                </button>
              )}
              {isOpen && (
                <ul id={listId} aria-label={group}>
                  {shown.map(({ i, s }) => <li key={i.id}><NavLink item={i} state={s} current={current?.id === i.id} small={small} exact={path === i.path} onPick={onPick} /></li>)}
                </ul>
              )}
            </li>
          );
        })}
      </ul>
    </nav>
  );
}

/** A locked page stays a link: it opens the page that explains which edition or add-on includes it. */
function NavLink({ item, state, current, exact, small, onPick }: { item: NavItem; state: NavState; current: boolean; exact: boolean; small: boolean; onPick?: () => void }) {
  const locked = state.state === 'locked';
  return (
    <Link to={item.path} onClick={onPick} className={`zq-nav-a${current ? ' active' : ''}${locked ? ' locked' : ''}`} title={locked ? `${item.label}: ${state.why}` : small ? item.label : undefined}
      aria-current={current ? (exact ? 'page' : 'true') : undefined}>
      <Icon name={item.icon} size={16} />
      <span className="zq-nav-l">{item.label}{locked && <small aria-hidden="true">{offerText(state.offer)}</small>}</span>
      {locked && <><Icon name="lock" size={13} className="zq-lock" /><span className="sr-only"> (locked. {state.why})</span></>}
    </Link>
  );
}

/** What to get to use a locked page: "Advanced edition", "Add-on", "Upgrade". */
const offerText = (offer?: string) => (offer === 'Advanced' || offer === 'Standard' ? `${offer} edition` : offer);

function Breadcrumbs({ path, title }: { path: string; title: string | null }) {
  const crumbs = crumbsOf(path, title);
  return (
    <nav className="zq-crumbs" aria-label="Breadcrumb">
      <ol>
        {crumbs.map((c, i) => (
          <li key={i}>{c.to ? <Link to={c.to}>{c.label}</Link> : <span aria-current={i === crumbs.length - 1 ? 'page' : undefined}>{c.label}</span>}</li>
        ))}
      </ol>
    </nav>
  );
}

function LicenseBadge({ mode, days }: { mode: string; days: number | null }) {
  const { navigate } = useRouter();
  const text =
    mode === 'Trial' ? `Trial · ${days ?? 0} day${days === 1 ? '' : 's'} left`
    : mode === 'Licensed' ? 'Licensed'
    : mode === 'LicensedGrace' ? `License grace · ${days ?? 0} d`
    : mode === 'TrialExpired' ? 'Trial expired'
    : mode === 'LicenseExpired' ? 'License expired'
    : mode === 'ClockRollback' ? 'Clock problem'
    : mode === 'Free' ? 'Free edition'
    : mode === 'FreeOverLimit' ? 'Over free limits'
    : mode === 'LeaseExpired' ? 'License not refreshed'
    : mode === 'SupportExpired' ? 'Support expired'
    : mode;
  const tone = mode === 'Licensed' ? 'ok' : mode === 'Free' ? 'info' : mode === 'Trial' && (days ?? 0) > 3 ? 'info' : mode === 'Trial' || mode === 'LicensedGrace' ? 'warn' : 'crit';
  return <button type="button" className={`zq-lic ${tone}`} onClick={() => navigate('/licensing')} title="Open Licensing" aria-label={`License: ${text}`}><i /><span>{text}</span></button>;
}

function ThemeItems({ onPick }: { onPick: () => void }) {
  const choice = useThemeChoice();
  return (
    <div role="group" aria-label="Theme">
      {THEMES.map(([id, label]) => (
        <button key={id} type="button" role="menuitemradio" aria-checked={choice === id} className="zq-menu-i" onClick={() => { setTheme(id); onPick(); }}>
          <Icon name={THEME_ICON[id]} size={16} /><span>{label}</span>{choice === id && <Icon name="check" size={14} />}
        </button>
      ))}
    </div>
  );
}

function ThemeMenu() {
  const choice = useThemeChoice();
  return (
    <div className="zq-theme">
      <Popover kind="menu" label={`Theme: ${THEMES.find(([id]) => id === choice)![1]}`} button={<Icon name={THEME_ICON[choice]} />}>{(close) => <ThemeItems onPick={close} />}</Popover>
    </div>
  );
}

function initials(name: string) {
  return name.split(/\s+/).filter(Boolean).slice(0, 2).map((x) => x[0]!.toUpperCase()).join('') || 'U';
}

function ProfileMenu() {
  const { me, logout } = useAuth();
  const { navigate } = useRouter();
  const [org, setOrg] = useState<string | null>(null);
  const load = () => { if (org === null) api.get<{ profile: { name?: string | null } | null }>('/organization').then((o) => setOrg(o.profile?.name ?? '')).catch(() => { /* shown without it */ }); };
  if (!me) return null;
  return (
    <Popover kind="menu" label={`Account: ${me.displayName}`} button={initials(me.displayName)} buttonClass="zq-avatar" panelClass="profile" onOpen={load}>
      {(close) => (
        <>
          <div className="zq-who" role="presentation">
            <b>{me.displayName}</b>
            <span>{me.email}</span>
            <small>{[me.roles.map((r) => r.name).join(', '), org].filter(Boolean).join(' · ')}</small>
          </div>
          <button type="button" role="menuitem" className="zq-menu-i" onClick={() => { close(); navigate('/account'); }}>
            <Icon name="lock" size={16} /><span>My account and security</span>{!me.mfaEnabled && <small>MFA off</small>}
          </button>
          <div className="zq-menu-sep" role="separator" />
          <div className="zq-menu-h" aria-hidden="true">Theme</div>
          <ThemeItems onPick={close} />
          <div className="zq-menu-sep" role="separator" />
          <button type="button" role="menuitem" className="zq-menu-i" onClick={() => { close(); void logout(); }}><Icon name="x" size={16} /><span>Sign out</span></button>
        </>
      )}
    </Popover>
  );
}

interface Note { id: number; kind: 'info' | 'ok' | 'warn' | 'crit'; title: string; body: string; link: string | null; createdAt: string; read: boolean }
const NOTE_KIND: Record<Note['kind'], string> = { info: 'Information', ok: 'Success', warn: 'Warning', crit: 'Critical' };

/** The server's notifications (licence, web app, backup and agent alerts) with the unread count. Separate from toasts, which report what was just done. */
function Notifications() {
  const { navigate } = useRouter();
  const [notes, setNotes] = useState<Note[] | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let alive = true;
    const load = () => api.get<Note[]>('/system/notifications').then((n) => { if (alive) { setNotes(n); setFailed(false); } }, () => { if (alive) setFailed(true); });
    void load();
    const t = window.setInterval(load, 60000);
    return () => { alive = false; window.clearInterval(t); };
  }, []);
  const unread = notes?.filter((n) => !n.read).length ?? 0;
  async function markRead() {
    try { await api.post('/system/notifications/read'); setNotes((n) => n?.map((x) => ({ ...x, read: true })) ?? null); } catch { setFailed(true); }
  }
  return (
    <Popover kind="dialog" label={`Notifications${unread ? ` (${unread} unread)` : ''}`} title="Notifications" panelClass="notes" button={<><Icon name="bell" />{unread > 0 && <span className="zq-bell-n" aria-hidden="true">{unread > 99 ? '99+' : unread}</span>}</>}>
      {(close) => (
        <>
          <div className="zq-notes-h"><b>Notifications</b>{unread > 0 && <button type="button" className="link-btn" onClick={() => void markRead()}>Mark all as read</button>}</div>
          {failed && <p className="zq-notes-e" role="alert">Notifications could not be loaded. The list refreshes by itself every minute.</p>}
          {notes === null ? !failed && <p className="zq-notes-0">Loading…</p> : notes.length === 0 ? <p className="zq-notes-0">You have no notifications.</p> : (
            <ul className="zq-notes-l">
              {notes.map((n) => {
                const body = <><i aria-hidden="true" /><span><span className="sr-only">{NOTE_KIND[n.kind]}{n.read ? '' : ', unread'}: </span><b>{n.title}</b>{n.body && <span>{n.body}</span>}<small>{new Date(n.createdAt).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })}</small></span></>;
                const cls = `zq-note ${n.kind}${n.read ? '' : ' unread'}`;
                return <li key={n.id}>{n.link ? <button type="button" className={cls} onClick={() => { close(); navigate(n.link!); }}>{body}</button> : <div className={cls}>{body}</div>}</li>;
              })}
            </ul>
          )}
        </>
      )}
    </Popover>
  );
}
