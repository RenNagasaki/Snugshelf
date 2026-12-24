import { useTranslation } from 'react-i18next';
import { contributionEntries, type AddonView } from './model';

/** What an addon contributes, one line per key (`admin.addons.contributes.keys.<key>`, else the key). */
export function Contributions({ contributes }: { readonly contributes: AddonView['contributes'] }) {
  const { t } = useTranslation();
  const entries = contributionEntries(contributes);
  if (entries.length === 0) return <p className="hint">{t('admin.addons.contributes.none')}</p>;
  return (
    <dl className="addon-facts" aria-label={t('admin.addons.contributes.title')}>
      {entries.map(([key, values]) => (
        <div key={key}>
          <dt>{t(`admin.addons.contributes.keys.${key}`, { defaultValue: key })}</dt>
          <dd>{values.join(', ')}</dd>
        </div>
      ))}
    </dl>
  );
}
