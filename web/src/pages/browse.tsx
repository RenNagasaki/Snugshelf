import { useTranslation } from 'react-i18next';
import { useMe } from '../ui/me';

/** Startseite, Platzhalter bis `m2-browse` (Hubs aus `GET /home`). */
export function BrowseHomePage() {
  const { t } = useTranslation();
  const me = useMe();
  return (
    <section>
      <h2>{t('home.welcome', { name: me.data?.name ?? '' })}</h2>
      <p>{t('home.empty')}</p>
    </section>
  );
}
