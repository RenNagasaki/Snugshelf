import { useTranslation } from 'react-i18next';

/** Suchseite, Platzhalter bis `m2-search` (`GET /search`). */
export function SearchPage() {
  const { t } = useTranslation();
  return (
    <section>
      <h2>{t('search.title')}</h2>
    </section>
  );
}
