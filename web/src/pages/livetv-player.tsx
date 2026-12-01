import { useTranslation } from 'react-i18next';
import { PageHeader } from '../ui/blocks';

/** Live TV player placeholder until `m6-stitch` and `m6-livehls` play the channel `id`. */
export function LiveTvPlayerPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  return (
    <section data-channel-id={id}>
      <PageHeader title={t('livetvPlayer.title')} />
      <p>{t('livetvPlayer.placeholder')}</p>
    </section>
  );
}
