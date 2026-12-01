import { useTranslation } from 'react-i18next';
import { PageHeader } from '../ui/blocks';

/** Live TV placeholder until `m6-web` brings the channel list and the guide. */
export function LiveTvPage() {
  const { t } = useTranslation();
  return (
    <section>
      <PageHeader title={t('livetv.title')} />
      <p>{t('livetv.placeholder')}</p>
    </section>
  );
}
