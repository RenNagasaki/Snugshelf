import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText, Notice } from '../ui/forms';
import { languageName, languageOptions } from '../ui/languages';

const settingsKey = ['server-settings'] as const;

export function useServerSettings() {
  const { api } = useServices();
  return useQuery({ queryKey: settingsKey, queryFn: async () => unwrap(await api.GET('/api/v1/server-settings')) });
}

/** `/admin/settings` (D120): Sprache der Metadaten. Ein Wechsel wirkt erst nach „Metadaten aktualisieren“. */
export function AdminSettingsPage() {
  const { t } = useTranslation();
  const settings = useServerSettings();
  return (
    <section>
      <h2>{t('admin.settings.title')}</h2>
      <ErrorText error={settings.error} />
      {settings.isPending && <p>{t('app.loading')}</p>}
      {settings.data !== undefined && <SettingsForm saved={settings.data.metadataLanguage} />}
    </section>
  );
}

function SettingsForm({ saved }: { readonly saved: string }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const id = useId();
  const [language, setLanguage] = useState(saved);
  const [done, setDone] = useState(false);
  const save = useMutation({
    mutationFn: async () => unwrap(await api.PUT('/api/v1/server-settings', { body: { metadataLanguage: language } })),
    onSuccess: (view) => {
      queries.setQueryData(settingsKey, view);
      setDone(true);
    },
  });
  const submit = (e: SyntheticEvent) => {
    e.preventDefault();
    setDone(false);
    save.mutate();
  };
  return (
    <form onSubmit={submit} aria-label={t('admin.settings.title')}>
      <div className="field">
        <label htmlFor={id}>{t('admin.settings.metadataLanguage')}</label>
        <select id={id} value={language} onChange={(e) => { setDone(false); setLanguage(e.target.value); }}>
          {languageOptions(language).map((tag) => (
            <option key={tag} value={tag}>
              {languageName(tag, i18n.language)}
            </option>
          ))}
        </select>
        <p className="hint">{t('admin.settings.metadataLanguageHint')}</p>
      </div>
      <button type="submit" disabled={save.isPending || language === saved}>
        {t('admin.settings.save')}
      </button>
      <ErrorText error={save.error} />
      {done && <Notice>{t('admin.settings.saved')}</Notice>}
    </form>
  );
}
