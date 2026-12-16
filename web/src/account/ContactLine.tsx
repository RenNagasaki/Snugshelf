import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';

export const serverContactKey = ['server', 'contact'] as const;

/** The admin contact of the server settings (`GET /server/contact`, VIEWS.md 8.2); nothing while none is set. */
export function ContactLine() {
  const { t } = useTranslation();
  const { api } = useServices();
  const contact = useQuery({
    queryKey: serverContactKey,
    queryFn: async ({ signal }) => unwrap(await api.GET('/api/v1/server/contact', { signal })),
  });
  const text = contact.data?.contact ?? null;
  if (text === null) return null;
  return (
    <p className="contact-line">
      {t('account.contact')} <span className="contact-text">{text}</span>
    </p>
  );
}
