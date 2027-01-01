import { lazy, Suspense, useEffect } from 'react';
import { ModulePage, SectionLockedPage } from '../features/placeholder/ModulePage';
import { loadChunk } from './lazyPage';
import { closedSection } from './access';
import { LANDING_ORDER, navItem, navOfPath } from './nav';
import { matchRoute } from './routes';
import { Shell } from '../components/Shell';
import { LogoMark } from '../components/Logo';
import { AuthProvider, useAuth } from './auth';
import { Router, useRouter } from './router';
import { ConfirmProvider } from '../components/Confirm';
import { ToastProvider } from '../components/Toast';
import { IdleWatcher } from '../components/IdleWatcher';
import { PageBoundary } from '../components/PageBoundary';
import { Loading } from '../components/ui';

// Pages outside the shell. The signed-in pages are in routes.tsx.
const LoginPage = lazy(async () => ({ default: (await loadChunk(() => import('../features/login/LoginPage'))).LoginPage }));
const ResetPasswordPage = lazy(async () => ({ default: (await loadChunk(() => import('../features/login/ResetPasswordPage'))).ResetPasswordPage }));
const MfaRequiredPage = lazy(async () => ({ default: (await loadChunk(() => import('../features/account/AccountPage'))).MfaRequiredPage }));

/** The start page for users without the dashboard: the first area they may open. */
function FirstAllowed() {
  const { can } = useAuth();
  const { navigate } = useRouter();
  const first = LANDING_ORDER.map((id) => navItem(id)!).find((i) => i.ready && (!i.permission || can(i.permission)));
  useEffect(() => { if (first) navigate(first.path, true); }, [first, navigate]);
  return first ? null : <NoAccess />;
}

function NoAccess() {
  return <div className="empty-state" style={{ padding: 40 }}><h2>No access</h2><p className="muted">Your role does not include this page. Ask an administrator if you need it.</p></div>;
}

/**
 * The page of the current address. The checks run in this order for every address, aliases included: licence section,
 * permission, page. They only choose what to show; the server checks every request again.
 */
function Routes() {
  const { path, query } = useRouter();
  const { me, can } = useAuth();
  const match = matchRoute(path);
  const item = match ? match.item : navOfPath(path);
  // Sections not installed on this server, or not in the license, show what is needed instead of the page.
  const closed = item && me ? closedSection(me.license, item) : null;
  if (closed) return <SectionLockedPage section={closed} label={item!.label} />;
  // Pages outside the user's roles (opened by address or an old link).
  if (item?.permission && !can(item.permission)) return match?.route.landing ? <FirstAllowed /> : <NoAccess />;
  if (match) return match.route.render(match.id, query);
  return <ModulePage id={path.startsWith('/modules/') ? path.slice('/modules/'.length) : ''} />;
}

function Boot() {
  return <div className="boot" aria-busy="true"><LogoMark size={48} /></div>;
}

function Gate() {
  const { me, checking, logout } = useAuth();
  const { path } = useRouter();
  if (path === '/reset-password') return <ResetPasswordPage />;
  if (checking) return <Boot />;
  if (!me) return <LoginPage />;
  if (me.mfaEnrollmentRequired) return <MfaRequiredPage />;
  return (
    <Shell>
      <PageBoundary resetKey={path}>
        <Suspense fallback={<Loading what="Loading page" />}>
          <Routes />
        </Suspense>
      </PageBoundary>
      <IdleWatcher minutes={me.idleSignoutMinutes ?? 30} onSignOut={logout} />
    </Shell>
  );
}

export function App() {
  return (
    <Router>
      <AuthProvider>
        <ConfirmProvider>
          <ToastProvider>
            <PageBoundary>
              <Suspense fallback={<Boot />}>
                <Gate />
              </Suspense>
            </PageBoundary>
          </ToastProvider>
        </ConfirmProvider>
      </AuthProvider>
    </Router>
  );
}
