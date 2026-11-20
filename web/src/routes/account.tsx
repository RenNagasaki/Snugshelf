import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { AccountPage, HomePage } from '../pages/account';
import { rootRoute, type NavEntry } from './root';

/** Bereich `account`: Startseite und eigenes Konto (Texte `locales/<sprache>/account.json`). */
const homeRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/',
  component: () => (
    <RequireAuth>
      <HomePage />
    </RequireAuth>
  ),
});
const accountRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/account',
  component: () => (
    <RequireAuth>
      <AccountPage />
    </RequireAuth>
  ),
});

export const routes = [homeRoute, accountRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 10,
    visible: 'signedIn',
    Link: function AccountLink() {
      const { t } = useTranslation();
      return <Link to="/account">{t('nav.account')}</Link>;
    },
  },
];
