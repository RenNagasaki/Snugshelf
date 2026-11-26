import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AccountPage } from '../pages/account';
import { rootRoute, type NavEntry } from './root';

/** Bereich `account`: eigenes Konto (Texte `locales/<sprache>/account.json`). Die Startseite `/` gehört `browse`. */
const accountRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/account',
  component: () => (
    <RequireAuth>
      <AccountPage />
    </RequireAuth>
  ),
});

export const routes = [accountRoute] as const;

export const slots: ItemSlots = {};

export const nav: readonly NavEntry[] = [
  {
    order: 10,
    group: 'account',
    visible: 'signedIn',
    Link: function AccountLink() {
      const { t } = useTranslation();
      return <Link to="/account">{t('nav.account')}</Link>;
    },
  },
];
