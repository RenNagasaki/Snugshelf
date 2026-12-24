import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Card } from '../../ui/blocks';
import { ConfirmButton } from '../../ui/ConfirmButton';
import { formatDate } from '../../ui/format';
import { ErrorText } from '../../ui/forms';
import { IconButton } from '../../ui/IconButton';
import { Refusal } from '../install/Refusal';
import { useKeys, useUntrustKey } from './api';
import { TrustKeyDialog } from './TrustKeyDialog';

/** Trusted publisher keys (WP 16): list with fingerprints, add by public key, remove with the warning about its addons. */
export function KeysSection() {
  const { t, i18n } = useTranslation();
  const keys = useKeys();
  const untrust = useUntrustKey();
  const [adding, setAdding] = useState(false);
  return (
    <Card
      title={t('admin.addons.keys.title')}
      className="addon-section"
      actions={
        <IconButton
          icon="plus"
          label={t('admin.addons.keys.add')}
          onClick={() => {
            setAdding(true);
          }}
        />
      }
    >
      <p className="hint">{t('admin.addons.keys.lead')}</p>
      <ErrorText error={keys.error} />
      {keys.data?.length === 0 && <p>{t('admin.addons.keys.empty')}</p>}
      {keys.data !== undefined && keys.data.length > 0 && (
        <ul className="addon-rows">
          {keys.data.map((key) => {
            const name = key.name ?? t('admin.addons.keys.unnamed');
            return (
              <li key={key.fingerprint} className="addon-row">
                <div>
                  <strong>{name}</strong>
                  <code className="addon-fingerprint">{key.fingerprint}</code>
                  <span className="hint">{t('admin.addons.keys.trustedAt', { date: formatDate(key.trustedAt, i18n.language) })}</span>
                </div>
                <ConfirmButton
                  icon="trash"
                  text={t('admin.addons.keys.remove')}
                  label={t('admin.addons.keys.removeFor', { name })}
                  question={t('admin.addons.keys.removeQuestion')}
                  confirmLabel={t('admin.addons.keys.removeConfirm')}
                  busy={untrust.isPending}
                  onConfirm={() => {
                    untrust.mutate(key.fingerprint);
                  }}
                />
              </li>
            );
          })}
        </ul>
      )}
      <Refusal error={untrust.error} />
      {adding && (
        <TrustKeyDialog
          onClose={() => {
            setAdding(false);
          }}
        />
      )}
    </Card>
  );
}
