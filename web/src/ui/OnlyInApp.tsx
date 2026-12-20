import { useTranslation } from 'react-i18next';
import { PageHeader } from './blocks';

/**
 * A library or title of a type this WebUI has no pages for (work package m8-ext decision 7): its name and the hint that
 * an app shows it.
 */
export function OnlyInApp({ title, subject }: { readonly title: string; readonly subject: 'library' | 'item' }) {
  const { t } = useTranslation();
  return (
    <section className="only-in-app">
      <PageHeader title={title} />
      <p>{t(subject === 'library' ? 'app.onlyInApp.library' : 'app.onlyInApp.item')}</p>
    </section>
  );
}
