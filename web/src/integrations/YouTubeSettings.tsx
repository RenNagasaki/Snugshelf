import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { Tag } from '../ui/blocks';
import { ConfirmButton } from '../ui/ConfirmButton';
import { CopyField, ErrorText, Notice } from '../ui/forms';
import { IconButton } from '../ui/IconButton';

export type YouTubeSettingsView = components['schemas']['YouTubeSettingsResponse'];
export type YouTubeSettingsInput = components['schemas']['YouTubeSettingsInput'];

export const youTubeSettingsKey = ['youtube', 'settings'] as const;

/**
 * What a save sends: the client id only when it changed (empty removes it), secret and key only when typed; the
 * server keeps every field the body leaves out, and never returns secret or key.
 */
export function settingsInput(stored: YouTubeSettingsView, draft: { clientId: string; clientSecret: string; apiKey: string }): YouTubeSettingsInput {
  const clientId = draft.clientId.trim();
  const clientSecret = draft.clientSecret.trim();
  const apiKey = draft.apiKey.trim();
  return {
    ...(clientId === (stored.clientId ?? '') ? {} : { clientId }),
    ...(clientSecret === '' ? {} : { clientSecret }),
    ...(apiKey === '' ? {} : { apiKey }),
  };
}

function useYouTubeSettings() {
  const { api } = useServices();
  return useQuery({ queryKey: youTubeSettingsKey, queryFn: async () => unwrap(await api.GET('/api/v1/youtube/settings')) });
}

function useSaveYouTubeSettings() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (body: YouTubeSettingsInput) => unwrap(await api.PUT('/api/v1/youtube/settings', { body })),
    onSuccess: (view) => {
      queries.setQueryData(youTubeSettingsKey, view);
      // Library pages show the handle hint and the import button from these settings.
      void queries.invalidateQueries({ queryKey: ['youtube'], predicate: (q) => q.queryKey[1] !== 'settings' });
    },
  });
}

function SettingsForm({ stored, onSaved }: { readonly stored: YouTubeSettingsView; readonly onSaved: (saved: boolean) => void }) {
  const { t } = useTranslation();
  const id = useId();
  const save = useSaveYouTubeSettings();
  const remove = useSaveYouTubeSettings();
  const [clientId, setClientId] = useState(stored.clientId ?? '');
  const [clientSecret, setClientSecret] = useState('');
  const [apiKey, setApiKey] = useState('');
  const input = settingsInput(stored, { clientId, clientSecret, apiKey });
  const dirty = Object.keys(input).length > 0;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (!dirty) return;
    onSaved(false);
    save.mutate(input, {
      onSuccess: () => {
        setClientSecret('');
        setApiKey('');
        onSaved(true);
      },
    });
  };
  const removeField = (body: YouTubeSettingsInput) => {
    onSaved(false);
    remove.mutate(body);
  };
  return (
    <form aria-label={t('admin.integrations.youtube.title')} onSubmit={submit} autoComplete="off">
      <div className="field">
        <label htmlFor={`${id}-client`}>{t('admin.integrations.youtube.clientId')}</label>
        <input id={`${id}-client`} value={clientId} maxLength={300} spellCheck={false} onChange={(e) => { setClientId(e.target.value); }} />
      </div>
      <div className="field">
        <label htmlFor={`${id}-secret`}>{t('admin.integrations.youtube.clientSecret')}</label>
        <input
          id={`${id}-secret`}
          type="password"
          autoComplete="new-password"
          aria-describedby={`${id}-secret-hint`}
          value={clientSecret}
          maxLength={500}
          onChange={(e) => { setClientSecret(e.target.value); }}
        />
        <p id={`${id}-secret-hint`} className="hint">
          {stored.hasSecret ? t('admin.integrations.youtube.keepHint') : t('admin.integrations.youtube.secretHint')}
        </p>
      </div>
      <div className="field">
        <label htmlFor={`${id}-key`}>{t('admin.integrations.youtube.apiKey')}</label>
        <input
          id={`${id}-key`}
          type="password"
          autoComplete="new-password"
          aria-describedby={`${id}-key-hint`}
          value={apiKey}
          maxLength={500}
          onChange={(e) => { setApiKey(e.target.value); }}
        />
        <p id={`${id}-key-hint`} className="hint">
          {stored.hasApiKey ? t('admin.integrations.youtube.keepHint') : t('admin.integrations.youtube.apiKeyHint')}
        </p>
      </div>
      <CopyField label={t('admin.integrations.youtube.redirectUri')} value={stored.redirectUri} copyLabel={t('admin.integrations.youtube.copyRedirectUri')} />
      <p className="hint">{t('admin.integrations.youtube.redirectHint')}</p>
      <div className="actions">
        <IconButton icon="save" label={t('admin.integrations.youtube.save')} submit disabled={!dirty || save.isPending} />
        {stored.hasSecret && (
          <ConfirmButton
            text={t('admin.integrations.youtube.removeSecret')}
            confirmLabel={t('admin.integrations.youtube.confirmRemove')}
            busy={remove.isPending}
            onConfirm={() => { removeField({ clientSecret: '' }); }}
          />
        )}
        {stored.hasApiKey && (
          <ConfirmButton
            text={t('admin.integrations.youtube.removeApiKey')}
            confirmLabel={t('admin.integrations.youtube.confirmRemove')}
            busy={remove.isPending}
            onConfirm={() => { removeField({ apiKey: '' }); }}
          />
        )}
      </div>
      <ErrorText error={save.error ?? remove.error} />
    </form>
  );
}

/** Admin card of the YouTube libraries (D155 (i)): Google OAuth client for the subscription import and the Data API key for handles. */
export function YouTubeSettingsCard() {
  const { t } = useTranslation();
  const settings = useYouTubeSettings();
  const headingId = useId();
  // Lives here: a new client id remounts the form with the stored values.
  const [saved, setSaved] = useState(false);
  return (
    <section className="card youtube-settings" aria-labelledby={headingId}>
      <div className="arr-card-head">
        <h3 id={headingId}>{t('admin.integrations.youtube.title')}</h3>
        {settings.data !== undefined && (
          <>
            <Tag {...(settings.data.clientId !== null && settings.data.hasSecret ? { tone: 'ok' as const } : {})}>
              {settings.data.clientId !== null && settings.data.hasSecret
                ? t('admin.integrations.youtube.importOn')
                : t('admin.integrations.youtube.importOff')}
            </Tag>
            <Tag {...(settings.data.hasApiKey ? { tone: 'ok' as const } : {})}>
              {settings.data.hasApiKey ? t('admin.integrations.youtube.handlesOn') : t('admin.integrations.youtube.handlesOff')}
            </Tag>
          </>
        )}
      </div>
      <p>{t('admin.integrations.youtube.lead')}</p>
      <ErrorText error={settings.error} />
      {settings.data !== undefined && <SettingsForm key={settings.data.clientId ?? ''} stored={settings.data} onSaved={setSaved} />}
      {saved && <Notice>{t('admin.integrations.youtube.saved')}</Notice>}
    </section>
  );
}
