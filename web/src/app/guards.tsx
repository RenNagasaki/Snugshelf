import { Navigate } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { PageSkeleton } from '../ui/Skeleton';
import { useAuth } from './context';

/**
 * Seiten nur für Angemeldete (admin: nur Admins). Abgemeldet geht es zur Anmeldung. Solange die Anmeldung prüft, steht
 * `skeleton` da (D128 Stufe 3): am besten das Skelett der Seite selbst, dann springt nichts, wenn sie übernimmt.
 */
export function RequireAuth({ admin = false, skeleton, children }: { readonly admin?: boolean; readonly skeleton?: ReactNode; readonly children: ReactNode }) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status === 'loading') return <>{skeleton ?? <PageSkeleton />}</>;
  if (auth.status === 'signedOut') return <Navigate to="/login" />;
  if (admin && auth.role !== 'admin') return <p>{t('app.adminOnly')}</p>;
  return <>{children}</>;
}
