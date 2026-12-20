import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { Switch, PageHeader } from '../ui/blocks';
import { ErrorText, Notice } from '../ui/forms';
import { languageName, languageOptions } from '../ui/languages';
import { isBrowsableLibrary, useLibraries, useLibraryTypes } from '../ui/libraries';
import type { components } from '../api/schema.gen';
import { ListBones, Skeleton } from '../ui/Skeleton';
import { IconButton } from '../ui/IconButton';

const settingsKey = ['server-settings'] as const;

export function useServerSettings() {
  const { api } = useServices();
  return useQuery({ queryKey: settingsKey, queryFn: async () => unwrap(await api.GET('/api/v1/server-settings')) });
}

type ServerSettings = components['schemas']['ServerSettingsView'];

export const liveTvCreatorsValues = ['admins', 'adminsAndAllowed'] as const;
export const liveTvPlaybackValues = ['clientStitching', 'liveHls'] as const;

/** Server limit `ServerSettings.MaxAdminContactLength`, counted after trimming. */
export const maxAdminContactLength = 500;

/**
 * `/admin/settings` (D120, D125): Sprache der Metadaten (wirkt erst nach „Metadaten aktualisieren“), unscharfer
 * Hintergrund (app-wide part D151), Titelmelodie mit Lautstärke und automatischem Download, Trailer einbetten (D149), Bibliotheken des
 * Karussells (leer = alle), the admin contact every user sees in the own settings (VIEWS.md 8.2, empty = none).
 */
export function AdminSettingsPage() {
  const { t } = useTranslation();
  const settings = useServerSettings();
  return (
    <section>
      <PageHeader title={t('admin.settings.title')} />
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
  const types = useLibraryTypes();
  const id = useId();
  const [form, setForm] = useState({
    metadataLanguage: saved.metadataLanguage,
    backdropEnabled: saved.backdropEnabled,
    ambientBackdropEnabled: saved.ambientBackdropEnabled,
    themeMusicEnabled: saved.themeMusicEnabled,
    themeVolume: Number(saved.themeVolume),
    themeDownload: saved.themeDownload,
    featuredLibraryIds: saved.featuredLibraryIds,
    liveTvCreators: saved.liveTvCreators,
    liveTvDefaultPlayback: saved.liveTvDefaultPlayback,
    trailerEmbedEnabled: saved.trailerEmbedEnabled,
    adminContact: saved.adminContact ?? '',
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
    form.ambientBackdropEnabled === saved.ambientBackdropEnabled &&
    form.themeMusicEnabled === saved.themeMusicEnabled &&
    form.themeVolume === Number(saved.themeVolume) &&
    form.themeDownload === saved.themeDownload &&
    sameIds(form.featuredLibraryIds, saved.featuredLibraryIds) &&
    form.liveTvCreators === saved.liveTvCreators &&
    form.liveTvDefaultPlayback === saved.liveTvDefaultPlayback &&
    form.trailerEmbedEnabled === saved.trailerEmbedEnabled &&
    form.adminContact.trim() === (saved.adminContact ?? '');
  const contactLength = form.adminContact.trim().length;
  const visible = (libraries.data ?? []).filter((l) => l.deletingAt === null && isBrowsableLibrary(l, types.data));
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
        <Switch label={t('admin.settings.backdrop')} checked={form.backdropEnabled} onChange={(backdropEnabled) => { change({ backdropEnabled }); }} />
        <Switch
          label={t('admin.settings.ambientBackdrop')}
          hint={t('admin.settings.ambientBackdropHint')}
          checked={form.ambientBackdropEnabled}
          disabled={!form.backdropEnabled}
          onChange={(ambientBackdropEnabled) => { change({ ambientBackdropEnabled }); }}
        />
        <Switch label={t('admin.settings.themeMusic')} checked={form.themeMusicEnabled} onChange={(themeMusicEnabled) => { change({ themeMusicEnabled }); }} />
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
        <Switch label={t('admin.settings.themeDownload')} checked={form.themeDownload} onChange={(themeDownload) => { change({ themeDownload }); }} />
        <p className="hint">{t('admin.settings.themeHint')}</p>
        <Switch
          label={t('admin.settings.trailerEmbed')}
          hint={t('admin.settings.trailerEmbedHint')}
          checked={form.trailerEmbedEnabled}
          onChange={(trailerEmbedEnabled) => { change({ trailerEmbedEnabled }); }}
        />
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
      <fieldset className="field">
        <legend>{t('admin.settings.liveTv.title')}</legend>
        <label htmlFor={`${id}-creators`}>{t('admin.settings.liveTv.creators')}</label>
        <select
          id={`${id}-creators`}
          aria-describedby={`${id}-creators-hint`}
          value={form.liveTvCreators}
          onChange={(e) => { change({ liveTvCreators: e.target.value }); }}
        >
          {withStored(liveTvCreatorsValues, form.liveTvCreators).map((value) => (
            <option key={value} value={value}>
              {t(`admin.settings.liveTv.creatorsValues.${value}`, { defaultValue: value })}
            </option>
          ))}
        </select>
        <p id={`${id}-creators-hint`} className="hint">{t('admin.settings.liveTv.creatorsHint')}</p>
        <label htmlFor={`${id}-playback`}>{t('admin.settings.liveTv.playback')}</label>
        <select
          id={`${id}-playback`}
          aria-describedby={`${id}-playback-hint`}
          value={form.liveTvDefaultPlayback}
          onChange={(e) => { change({ liveTvDefaultPlayback: e.target.value }); }}
        >
          {withStored(liveTvPlaybackValues, form.liveTvDefaultPlayback).map((value) => (
            <option key={value} value={value}>
              {t(`admin.settings.liveTv.playbackValues.${value}`, { defaultValue: value })}
            </option>
          ))}
        </select>
        <p id={`${id}-playback-hint`} className="hint">{t('admin.settings.liveTv.playbackHint')}</p>
      </fieldset>
      <div className="field">
        <label htmlFor={`${id}-contact`}>{t('admin.settings.adminContact')}</label>
        <input
          id={`${id}-contact`}
          type="text"
          maxLength={maxAdminContactLength + 100}
          aria-describedby={`${id}-contact-hint`}
          value={form.adminContact}
          onChange={(e) => { change({ adminContact: e.target.value }); }}
        />
        <p id={`${id}-contact-hint`} className="hint">
          {t('admin.settings.adminContactHint', { count: contactLength, max: maxAdminContactLength })}
        </p>
      </div>
      <IconButton
        icon="save"
        label={t('admin.settings.save')}
        submit
        disabled={save.isPending || unchanged || contactLength > maxAdminContactLength}
      />
      <ErrorText error={save.error} />
      {done !== null && <Notice>{t(done === 'language' ? 'admin.settings.saved' : 'admin.settings.savedPlain')}</Notice>}
    </form>
  );
}

function withStored(values: readonly string[], stored: string): readonly string[] {
  return values.includes(stored) ? values : [...values, stored];
}

function sameIds(a: readonly string[], b: readonly string[]): boolean {
  return a.length === b.length && a.every((x) => b.includes(x));
}
