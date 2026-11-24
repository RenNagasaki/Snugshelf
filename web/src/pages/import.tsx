import { useTranslation } from 'react-i18next';

/**
 * Admin „Import“ `/admin/import` (Bereich `import`, ROADMAP M3.5 Welle 0): in Welle 0 nur die Überschrift. Quellen,
 * Account- und Bibliotheks-Zuordnung, Läufe mit Bericht (CSV) und Fortschritt über das Event `import-progress` baut
 * `m35-web` hier ein, gegen die Endpunkte unter `/import` (bis zu den Plänen 501).
 */
export function AdminImportPage() {
  const { t } = useTranslation();
  return (
    <section aria-labelledby="import-title">
      <h2 id="import-title">{t('admin.import.title')}</h2>
      <p role="status">{t('admin.import.pending')}</p>
    </section>
  );
}
