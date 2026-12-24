import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Field } from '../../ui/forms';
import { Refusal } from '../install/Refusal';
import { PasswordDialog } from '../PasswordDialog';
import { useTrustKey } from './api';

/** The key a repository index offers: its public key is fixed and shown by fingerprint. */
export type OfferedKey = { readonly publicKey: string; readonly fingerprint: string; readonly name: string };

/**
 * Trusts a publisher key with the password (`POST /addons/keys`): a key a repository offers, or (without `offered`) a
 * public key the admin pastes. The name is optional.
 */
export function TrustKeyDialog({ offered, onClose }: { readonly offered?: OfferedKey; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const trust = useTrustKey();
  const [publicKey, setPublicKey] = useState(offered?.publicKey ?? '');
  const [name, setName] = useState(offered?.name ?? '');
  return (
    <PasswordDialog
      title={t('admin.addons.keys.trustTitle')}
      submitLabel={t('admin.addons.keys.trustSubmit')}
      ready={publicKey.trim() !== ''}
      busy={trust.isPending}
      error={null}
      onSubmit={(password) => {
        trust.mutate({ publicKey, name, password }, { onSuccess: onClose });
      }}
      onClose={onClose}
    >
      <p className="addon-warning">{t('admin.addons.keys.trustWarning')}</p>
      {offered === undefined ? (
        <Field
          label={t('admin.addons.keys.publicKey')}
          autoComplete="off"
          spellCheck={false}
          value={publicKey}
          onChange={(e) => {
            setPublicKey(e.target.value);
          }}
        />
      ) : (
        <p>
          {t('admin.addons.keys.fingerprint')}: <code>{offered.fingerprint}</code>
        </p>
      )}
      <Field
        label={t('admin.addons.keys.name')}
        autoComplete="off"
        maxLength={200}
        value={name}
        onChange={(e) => {
          setName(e.target.value);
        }}
      />
      <Refusal error={trust.error} />
    </PasswordDialog>
  );
}
