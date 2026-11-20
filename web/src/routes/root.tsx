import { createRootRouteWithContext, Link, Outlet, useNavigate } from '@tanstack/react-router';
import type { ComponentType } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth, useServices } from '../app/context';
import { hasSecureContext } from '../platform/secure';

/**
 * Eintrag der Navigation, den ein Bereich beiträgt (`routes/<bereich>.tsx` › `nav`). `order` legt die Reihenfolge
 * fest (Lücken lassen), `visible` die Sichtbarkeit. `Link` rendert den Link samt übersetztem Text.
 */
export interface NavEntry {
  readonly order: number;
  readonly visible: 'always' | 'signedIn' | 'admin';
  readonly Link: ComponentType;
}

export interface RouterContext {
  readonly nav: readonly NavEntry[];
}

function RootLayout() {
  const { t } = useTranslation();
  const auth = useAuth();
  const { session } = useServices();
  const navigate = useNavigate();
  const { nav } = rootRoute.useRouteContext();
  const signedIn = auth.status === 'signedIn';
  const admin = signedIn && auth.role === 'admin';
  const logout = () => {
    void session.logout().then(() => navigate({ to: '/login' }));
  };
  const shown = nav.filter((e) => e.visible === 'always' || (e.visible === 'signedIn' && signedIn) || (e.visible === 'admin' && admin));
  return (
    <>
      <header className="top">
        <h1>
          <Link to="/">{t('app.name')}</Link>
        </h1>
        <nav aria-label={t('nav.label')}>
          {shown.map((entry) => (
            <entry.Link key={entry.order} />
          ))}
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

export const rootRoute = createRootRouteWithContext<RouterContext>()({ component: RootLayout });
