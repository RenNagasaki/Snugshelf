import { Navigate, useMatch, useRouter } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { PageSkeleton } from '../ui/Skeleton';
import { useAuth } from './context';

/**
 * Seiten nur für Angemeldete (admin: nur Admins). Abgemeldet geht es zur Anmeldung. Solange die Anmeldung prüft, steht
 * `skeleton` da (D128 Stufe 3): am besten das Skelett der Seite selbst, dann springt nichts, wenn sie übernimmt.
 * The sign-in gets the current path and search as `redirect` and returns there afterwards (D138 decision 9).
 */
export function RequireAuth({ admin = false, skeleton, children }: { readonly admin?: boolean; readonly skeleton?: ReactNode; readonly children: ReactNode }) {
  const { t } = useTranslation();
  const auth = useAuth();
  // The match of this page, not the latest location: while the sign-in loads, the latter is already /login.
  const match = useMatch({ strict: false });
  const router = useRouter();
  if (auth.status === 'loading') return <>{skeleton ?? <PageSkeleton />}</>;
  if (auth.status === 'signedOut') {
    const redirect = `${match.pathname}${router.options.stringifySearch(match.search)}`;
    return <Navigate to="/login" search={redirect === '/' ? {} : { redirect }} />;
  }
  if (admin && auth.role !== 'admin') return <p>{t('app.adminOnly')}</p>;
  return <>{children}</>;
}

/**
 * The in-app path a sign-in may return to, otherwise `undefined` (then home). Only a path of this app: it starts with
 * `/`, never `//` or `/\`, which browsers read as another host (open redirect).
 */
export function returnTarget(redirect: unknown): string | undefined {
  if (typeof redirect !== 'string' || !redirect.startsWith('/')) return undefined;
  if (redirect.startsWith('//') || redirect.startsWith('/\\')) return undefined;
  return redirect;
}
