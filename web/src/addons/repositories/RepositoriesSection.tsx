import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { components } from '../../api/schema.gen';
import { Card, Tag } from '../../ui/blocks';
import { ConfirmButton } from '../../ui/ConfirmButton';
import { formatDate } from '../../ui/format';
import { ErrorText, Field } from '../../ui/forms';
import { IconButton } from '../../ui/IconButton';
import { isHttpsUrl } from '../install/model';
import { Refusal } from '../install/Refusal';
import { useAddRepository, useKeys, useRemoveRepository, useRepositories } from './api';
import { TrustKeyDialog, type OfferedKey } from './TrustKeyDialog';

type AddonRepositoryAdded = components['schemas']['AddonRepositoryAdded'];

/** The keys of a just added index, each offered for trust on its own (never trusted by adding). */
function OfferedKeys({ added, onClose }: { readonly added: AddonRepositoryAdded; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const trusted = useKeys();
  const [offered, setOffered] = useState<OfferedKey | null>(null);
  const isTrusted = (fingerprint: string) => trusted.data?.some((key) => key.fingerprint === fingerprint) ?? false;
  return (
    <section className="addon-offered" aria-label={t('admin.addons.repositories.offeredTitle', { name: added.repository.name })}>
      <div className="addon-row">
        <strong>{t('admin.addons.repositories.offeredTitle', { name: added.repository.name })}</strong>
        <IconButton icon="cross" label={t('admin.addons.close')} onClick={onClose} />
      </div>
      {added.keys.length === 0 ? (
        <p className="hint">{t('admin.addons.repositories.noKeys')}</p>
      ) : (
        <>
          <p className="hint">{t('admin.addons.repositories.offeredLead')}</p>
          <ul className="addon-rows">
            {added.keys.map((key) => (
              <li key={key.fingerprint} className="addon-row">
                <div>
                  <strong>{key.id}</strong>
                  <code className="addon-fingerprint">{key.fingerprint}</code>
                </div>
                {key.trusted || isTrusted(key.fingerprint) ? (
                  <Tag tone="ok">{t('admin.addons.repositories.keyTrusted')}</Tag>
                ) : (
                  <button
                    type="button"
                    onClick={() => {
                      setOffered({ publicKey: key.publicKey, fingerprint: key.fingerprint, name: key.id });
                    }}
                  >
                    {t('admin.addons.repositories.trustKey', { id: key.id })}
                  </button>
                )}
              </li>
            ))}
          </ul>
        </>
      )}
      {offered !== null && (
        <TrustKeyDialog
          offered={offered}
          onClose={() => {
            setOffered(null);
          }}
        />
      )}
    </section>
  );
}

/** Addon repositories (WP 16): add by index URL (then its keys are offered), list with last check and error, remove. */
export function RepositoriesSection() {
  const { t, i18n } = useTranslation();
  const repositories = useRepositories();
  const add = useAddRepository();
  const remove = useRemoveRepository();
  const [url, setUrl] = useState('');
  return (
    <Card title={t('admin.addons.repositories.title')} className="addon-section">
      <p className="hint">{t('admin.addons.repositories.lead')}</p>
      <form
        className="addon-add"
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          if (!isHttpsUrl(url) || add.isPending) return;
          add.mutate(url, {
            onSuccess: () => {
              setUrl('');
            },
          });
        }}
      >
        <Field
          label={t('admin.addons.repositories.url')}
          type="url"
          inputMode="url"
          autoComplete="off"
          spellCheck={false}
          placeholder="https://"
          value={url}
          onChange={(e) => {
            setUrl(e.target.value);
          }}
        />
        <IconButton icon="plus" submit label={t('admin.addons.repositories.add')} disabled={!isHttpsUrl(url) || add.isPending} />
      </form>
      {add.isPending && <p role="status">{t('admin.addons.repositories.adding')}</p>}
      <Refusal error={add.error} />
      {add.data !== undefined && (
        <OfferedKeys
          key={add.data.repository.id}
          added={add.data}
          onClose={() => {
            add.reset();
          }}
        />
      )}
      <ErrorText error={repositories.error} />
      {repositories.data?.length === 0 && <p>{t('admin.addons.repositories.empty')}</p>}
      {repositories.data !== undefined && repositories.data.length > 0 && (
        <ul className="addon-rows">
          {repositories.data.map((repository) => (
            <li key={repository.id} className="addon-row">
              <div>
                <strong>{repository.name}</strong>
                <code className="addon-fingerprint">{repository.url}</code>
                <span className="hint">
                  {repository.lastCheckedAt === null
                    ? t('admin.addons.repositories.notChecked')
                    : t('admin.addons.repositories.lastChecked', { date: formatDate(repository.lastCheckedAt, i18n.language) })}
                </span>
                {repository.lastError !== null && (
                  <span className="addon-reason">{t('admin.addons.repositories.lastError', { error: repository.lastError })}</span>
                )}
              </div>
              <ConfirmButton
                icon="trash"
                text={t('admin.addons.repositories.remove')}
                label={t('admin.addons.repositories.removeFor', { name: repository.name })}
                question={t('admin.addons.repositories.removeQuestion')}
                confirmLabel={t('admin.addons.repositories.removeConfirm')}
                busy={remove.isPending}
                onConfirm={() => {
                  remove.mutate(repository.id);
                }}
              />
            </li>
          ))}
        </ul>
      )}
      <Refusal error={remove.error} />
    </Card>
  );
}
