import { useTranslation } from 'react-i18next';

/**
 * Admin „Aktivität“ `/admin/activity` (Bereich `activity`, ROADMAP M3 0c): in Welle 0 nur die Überschrift. Die Liste
 * aus `GET /activity` mit Live-Pflege über das Event `session` baut `m3-player-web` hier ein.
 */
export function AdminActivityPage() {
  const { t } = useTranslation();
  return (
    <section aria-labelledby="activity-title">
      <h2 id="activity-title">{t('admin.activity.title')}</h2>
      <p role="status">{t('admin.activity.pending')}</p>
    </section>
  );
}
