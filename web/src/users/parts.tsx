import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { codeLink } from '../auth/fragment';
import { formatDate } from '../ui/format';
import { CopyField } from '../ui/forms';
import { ageStages } from './patches';

export function AgeOptions() {
  const { t } = useTranslation();
  return (
    <>
      <option value="">{t('admin.users.maxAgeNone')}</option>
      {ageStages.map((age) => (
        <option key={age} value={String(age)}>
          {t('admin.users.maxAgeValue', { age })}
        </option>
      ))}
    </>
  );
}

/** Code und Link einmalig zeigen (D42): gespeichert ist nur der Hash. */
export function CodeResult({ kind, code, expiresAt }: { readonly kind: 'invite' | 'reset'; readonly code: string; readonly expiresAt: string }) {
  const { t, i18n } = useTranslation();
  const { baseUrl } = useServices();
  const link = codeLink(window.location.origin, baseUrl, kind, code);
  return (
    <div className="card result" role="region" aria-label={t(`admin.users.${kind}Result`)}>
      <p className="notice">{t('admin.users.onlyOnce', { date: formatDate(expiresAt, i18n.language) })}</p>
      <CopyField label={t('fields.code')} value={code} copyLabel={t('admin.users.copyCode')} />
      <CopyField label={t('admin.users.link')} value={link} copyLabel={t(`admin.users.copy${kind === 'invite' ? 'Invite' : 'Reset'}Link`)} />
    </div>
  );
}
