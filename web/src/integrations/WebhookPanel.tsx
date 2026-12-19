import { useTranslation } from 'react-i18next';
import { CopyField, Notice } from '../ui/forms';
import { useWebhookUrl } from './webhookUrl';
import { IconButton } from '../ui/IconButton';

export interface IssuedSecret {
  readonly id: string;
  readonly name: string;
  readonly secret: string;
}

/** Secret and webhook URL of one instance, shown once after create or renew, with the steps for the *arr side. */
export function WebhookPanel({ issued, onDone }: { readonly issued: IssuedSecret; readonly onDone: () => void }) {
  const { t } = useTranslation();
  const url = useWebhookUrl(issued.id);
  return (
    <div className="card arr-webhook" role="region" aria-label={t('admin.integrations.webhookTitle', { name: issued.name })}>
      <h3>{t('admin.integrations.webhookTitle', { name: issued.name })}</h3>
      <Notice>{t('admin.integrations.secretOnce', { name: issued.name })}</Notice>
      <CopyField label={t('admin.integrations.webhookSecret')} value={issued.secret} copyLabel={t('admin.integrations.copySecret')} />
      <CopyField label={t('admin.integrations.webhookUrl')} value={url} copyLabel={t('admin.integrations.copyUrl')} />
      <ol>
        <li>{t('admin.integrations.stepOpen')}</li>
        <li>{t('admin.integrations.stepUrl')}</li>
        <li>{t('admin.integrations.stepAuth')}</li>
        <li>{t('admin.integrations.stepTriggers')}</li>
      </ol>
      <p className="hint">{t('admin.integrations.webhookReachable')}</p>
      <IconButton icon="check" label={t('admin.integrations.done')} onClick={onDone} />
    </div>
  );
}
