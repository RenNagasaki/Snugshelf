import { createRootRoute, createRoute, createRouter, Link, Outlet, useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useAuth, useServices } from './app/context';
import { RequireAuth } from './app/guards';
import { hasSecureContext } from './platform/secure';
import { AboutPage } from './pages/about';
import { AccountPage, HomePage } from './pages/account';
import { AdminNoticesPage, AdminUsersPage } from './pages/admin';
import { CodePage, InvitePage, LoginPage, ResetPage, SetupPage } from './pages/auth';

function RootLayout() {
  const { t } = useTranslation();
  const auth = useAuth();
  const { session } = useServices();
  const navigate = useNavigate();
  const signedIn = auth.status === 'signedIn';
  const admin = signedIn && auth.role === 'admin';
  const logout = () => {
    void session.logout().then(() => navigate({ to: '/login' }));
  };
  return (
    <>
      <header className="top">
        <h1>
          <Link to="/">{t('app.name')}</Link>
        </h1>
        <nav aria-label={t('nav.label')}>
          {signedIn && <Link to="/account">{t('nav.account')}</Link>}
          {admin && <Link to="/admin/users">{t('nav.users')}</Link>}
          {admin && <Link to="/admin/notices">{t('nav.notices')}</Link>}
          <Link to="/about">{t('nav.about')}</Link>
          {signedIn && (
            <button type="button" className="link" onClick={logout}>
              {t('nav.logout')}
            </button>
          )}
        </nav>
      </header>
      {/* D36: ohne Secure Context (z. B. http://<LAN-IP>) fehlen Web Locks, Zwischenablage und PWA. */}
      {admin && !hasSecureContext() && (
        <p className="banner" role="status">
          {t('banner.insecure')}
        </p>
      )}
      <main>
        <Outlet />
      </main>
    </>
  );
}

const rootRoute = createRootRoute({ component: RootLayout });

const homeRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/',
  component: () => (
    <RequireAuth>
      <HomePage />
    </RequireAuth>
  ),
});
const loginRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/login',
  validateSearch: (search: Record<string, unknown>): { reset?: boolean } => (search.reset === true ? { reset: true } : {}),
  component: function Login() {
    const { reset } = loginRoute.useSearch();
    return <LoginPage resetDone={reset === true} />;
  },
});
const setupRoute = createRoute({ getParentRoute: () => rootRoute, path: '/setup', component: SetupPage });
const codeRoute = createRoute({ getParentRoute: () => rootRoute, path: '/code', component: CodePage });
const inviteRoute = createRoute({ getParentRoute: () => rootRoute, path: '/invite', component: InvitePage });
const resetRoute = createRoute({ getParentRoute: () => rootRoute, path: '/reset', component: ResetPage });
const aboutRoute = createRoute({ getParentRoute: () => rootRoute, path: '/about', component: AboutPage });
const accountRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/account',
  component: () => (
    <RequireAuth>
      <AccountPage />
    </RequireAuth>
  ),
});
const usersRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/users',
  component: () => (
    <RequireAuth admin>
      <AdminUsersPage />
    </RequireAuth>
  ),
});
const noticesRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/notices',
  component: () => (
    <RequireAuth admin>
      <AdminNoticesPage />
    </RequireAuth>
  ),
});

const routeTree = rootRoute.addChildren([
  homeRoute,
  loginRoute,
  setupRoute,
  codeRoute,
  inviteRoute,
  resetRoute,
  aboutRoute,
  accountRoute,
  usersRoute,
  noticesRoute,
]);

/** basepath = Http:BaseUrl aus dem Datenblock (ARCHITECTURE §8). */
export function createAppRouter(basepath: string) {
  return createRouter({ routeTree, basepath: basepath === '' ? '/' : basepath });
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
