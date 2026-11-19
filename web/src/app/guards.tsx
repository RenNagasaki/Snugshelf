import { Navigate } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from './context';

/** Seiten nur für Angemeldete (admin: nur Admins). Abgemeldet geht es zur Anmeldung. */
export function RequireAuth({ admin = false, children }: { readonly admin?: boolean; readonly children: ReactNode }) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status === 'loading') return <p>{t('app.loading')}</p>;
  if (auth.status === 'signedOut') return <Navigate to="/login" />;
  if (admin && auth.role !== 'admin') return <p>{t('app.adminOnly')}</p>;
  return <>{children}</>;
}
