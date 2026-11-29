import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText, Notice } from '../ui/forms';
import { languageName, languageOptions } from '../ui/languages';
import { useLibraries } from '../ui/libraries';
import type { components } from '../api/schema.gen';
import { ListBones, Skeleton } from '../ui/Skeleton';

const settingsKey = ['server-settings'] as const;

export function useServerSettings() {
  const { api } = useServices();
  return useQuery({ queryKey: settingsKey, queryFn: async () => unwrap(await api.GET('/api/v1/server-settings')) });
}

type ServerSettings = components['schemas']['ServerSettingsView'];

/**
 * `/admin/settings` (D120, D125): Sprache der Metadaten (wirkt erst nach „Metadaten aktualisieren“), unscharfer
 * Hintergrund, Titelmelodie mit Lautstärke und automatischem Download, Bibliotheken des Karussells (leer = alle).
 */
export function AdminSettingsPage() {
  const { t } = useTranslation();
  const settings = useServerSettings();
  return (
    <section>
      <h2>{t('admin.settings.title')}</h2>
      <ErrorText error={settings.error} />
      {settings.isPending && (
        <Skeleton>
          <ListBones />
        </Skeleton>
      )}
      {settings.data !== undefined && <SettingsForm saved={settings.data} />}
    </section>
  );
}

function SettingsForm({ saved }: { readonly saved: ServerSettings }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const libraries = useLibraries();
  const id = useId();
  const [form, setForm] = useState({
    metadataLanguage: saved.metadataLanguage,
    backdropEnabled: saved.backdropEnabled,
    themeMusicEnabled: saved.themeMusicEnabled,
    themeVolume: Number(saved.themeVolume),
    themeDownload: saved.themeDownload,
    featuredLibraryIds: saved.featuredLibraryIds,
  });
  const [done, setDone] = useState<'language' | 'plain' | null>(null);
  const change = (patch: Partial<typeof form>) => {
    setDone(null);
    setForm((f) => ({ ...f, ...patch }));
  };
  const save = useMutation({
    mutationFn: async () => unwrap(await api.PUT('/api/v1/server-settings', { body: form })),
    onSuccess: (view) => {
      setDone(view.metadataLanguage !== saved.metadataLanguage ? 'language' : 'plain');
      queries.setQueryData(settingsKey, view);
      void queries.invalidateQueries({ queryKey: ['playback', 'presentation'] });
    },
  });
  const submit = (e: SyntheticEvent) => {
    e.preventDefault();
    setDone(null);
    save.mutate();
  };
  const unchanged =
    form.metadataLanguage === saved.metadataLanguage &&
    form.backdropEnabled === saved.backdropEnabled &&
    form.themeMusicEnabled === saved.themeMusicEnabled &&
    form.themeVolume === Number(saved.themeVolume) &&
    form.themeDownload === saved.themeDownload &&
    sameIds(form.featuredLibraryIds, saved.featuredLibraryIds);
  const visible = (libraries.data ?? []).filter((l) => l.deletingAt === null);
  return (
    <form onSubmit={submit} aria-label={t('admin.settings.title')}>
      <div className="field">
        <label htmlFor={id}>{t('admin.settings.metadataLanguage')}</label>
        <select id={id} value={form.metadataLanguage} onChange={(e) => { change({ metadataLanguage: e.target.value }); }}>
          {languageOptions(form.metadataLanguage).map((tag) => (
            <option key={tag} value={tag}>
              {languageName(tag, i18n.language)}
            </option>
          ))}
        </select>
        <p className="hint">{t('admin.settings.metadataLanguageHint')}</p>
      </div>
      <fieldset className="field">
        <legend>{t('admin.settings.presentation')}</legend>
        <label className="choice">
          <input type="checkbox" checked={form.backdropEnabled} onChange={(e) => { change({ backdropEnabled: e.target.checked }); }} />
          {t('admin.settings.backdrop')}
        </label>
        <label className="choice">
          <input type="checkbox" checked={form.themeMusicEnabled} onChange={(e) => { change({ themeMusicEnabled: e.target.checked }); }} />
          {t('admin.settings.themeMusic')}
        </label>
        <label htmlFor={`${id}-volume`}>{t('admin.settings.themeVolume', { volume: form.themeVolume })}</label>
        <input
          id={`${id}-volume`}
          type="range"
          min={0}
          max={100}
          step={5}
          value={form.themeVolume}
          disabled={!form.themeMusicEnabled}
          onChange={(e) => { change({ themeVolume: Number(e.target.value) }); }}
        />
        <label className="choice">
          <input type="checkbox" checked={form.themeDownload} onChange={(e) => { change({ themeDownload: e.target.checked }); }} />
          {t('admin.settings.themeDownload')}
        </label>
        <p className="hint">{t('admin.settings.themeHint')}</p>
      </fieldset>
      <fieldset className="field">
        <legend>{t('admin.settings.featured')}</legend>
        {visible.map((l) => (
          <label key={l.id} className="choice">
            <input
              type="checkbox"
              checked={form.featuredLibraryIds.includes(l.id)}
              onChange={(e) => {
                change({ featuredLibraryIds: e.target.checked ? [...form.featuredLibraryIds, l.id] : form.featuredLibraryIds.filter((x) => x !== l.id) });
              }}
            />
            {l.name}
          </label>
        ))}
        <p className="hint">{t('admin.settings.featuredHint')}</p>
      </fieldset>
      <button type="submit" disabled={save.isPending || unchanged}>
        {t('admin.settings.save')}
      </button>
      <ErrorText error={save.error} />
      {done !== null && <Notice>{t(done === 'language' ? 'admin.settings.saved' : 'admin.settings.savedPlain')}</Notice>}
    </form>
  );
}

function sameIds(a: readonly string[], b: readonly string[]): boolean {
  return a.length === b.length && a.every((x) => b.includes(x));
}
