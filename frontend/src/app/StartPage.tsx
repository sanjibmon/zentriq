import { useEffect } from 'react';
import { navState } from './access';
import { useAuth } from './auth';
import { LANDING_ORDER, navItem } from './nav';
import { useRouter } from './router';

/** Dashboards a user can start on, the Executive Dashboard first. */
const START = ['dash-executive', 'dash-operations', 'dash-security', 'dash-assets'];

/** The start page for users without any dashboard: the first area they may open. */
export function FirstAllowed() {
  const { can } = useAuth();
  const { navigate } = useRouter();
  const first = LANDING_ORDER.map((id) => navItem(id)!).find((i) => i.ready && (!i.permission || can(i.permission)));
  useEffect(() => { if (first) navigate(first.path, true); }, [first, navigate]);
  return first ? null : <NoAccess />;
}

export function NoAccess() {
  return <div className="empty-state" style={{ padding: 40 }}><h2>No access</h2><p className="muted">Your role does not include this page. Ask an administrator if you need it.</p></div>;
}

/**
 * `/`, the page after signing in: the Executive Dashboard, or the first dashboard that the role and the licence allow, or the
 * customizable Dashboard (also while the licence pauses features: it explains what to do). Without the dashboard permission,
 * the first page the user may open, as before. It only chooses; the page checks the rights again, and the server every request.
 */
export function StartPage() {
  const { me, can } = useAuth();
  const { navigate } = useRouter();
  const open = (id: string) => navState(me!.license, navItem(id)!, can).state === 'open';
  const to = !can('dashboard.view') ? null : (me!.license.featuresEnabled ? START.find(open) : undefined) ?? 'dashboard';
  useEffect(() => { if (to) navigate(navItem(to)!.path, true); }, [to, navigate]);
  return to ? null : <FirstAllowed />;
}
