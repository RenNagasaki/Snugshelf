import { createRoute } from '@tanstack/react-router';
import { returnTarget } from '../app/guards';
import { CodePage, InvitePage, LoginPage, ResetPage, SetupPage } from '../pages/auth';
import type { ItemSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

/** Bereich `auth`: Anmeldung, Ersteinrichtung, Codes (Texte `locales/<sprache>/auth.json`). */
const loginRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/login',
  validateSearch: (search: Record<string, unknown>): { reset?: boolean; redirect?: string } => {
    const redirect = returnTarget(search.redirect);
    return { ...(search.reset === true ? { reset: true } : {}), ...(redirect === undefined ? {} : { redirect }) };
  },
  component: function Login() {
    const { reset, redirect } = loginRoute.useSearch();
    return <LoginPage resetDone={reset === true} {...(redirect === undefined ? {} : { redirect })} />;
  },
});
const setupRoute = createRoute({ getParentRoute: () => rootRoute, path: '/setup', component: SetupPage });
const codeRoute = createRoute({ getParentRoute: () => rootRoute, path: '/code', component: CodePage });
const inviteRoute = createRoute({ getParentRoute: () => rootRoute, path: '/invite', component: InvitePage });
const resetRoute = createRoute({ getParentRoute: () => rootRoute, path: '/reset', component: ResetPage });

export const routes = [loginRoute, setupRoute, codeRoute, inviteRoute, resetRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
