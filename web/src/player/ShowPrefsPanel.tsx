import type { ItemDetail } from '../ui/items';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useAuth, useServices } from '../app/context';
import type { ItemSlotProps } from '../item/slots';
import { ErrorText, Notice } from '../ui/forms';
import { LanguageSelect } from './languages';
import './player.css';
import { IconButton } from '../ui/IconButton';

type ShowPrefs = components['schemas']['ShowPrefsView'];
type SubtitleMode = NonNullable<ShowPrefs['subtitleMode']>;

/** Untertitelmodi wie auf `/account`, hier mit „wie im Konto“ (`null`) davor. */
const subtitleModes: readonly SubtitleMode[] = ['off', 'forced', 'always', 'foreignAudio'];

export const showPrefsKey = (id: string) => ['playback', 'show-prefs', id] as const;

/**
 * Spurwahl je Serie (D83, Slot `panels` der Detailseite, nur Serien und angemeldet): Audiosprache, Untertitelmodus,
 * Untertitelsprache über `GET/PUT /items/{id}/playback-prefs`. Leer = „wie im Konto“ (`null`), `PUT` ersetzt ganz.
 */
export function ShowPrefsPanel({ item }: ItemSlotProps) {
  return item === undefined ? null : <ShowPrefsPanelFor item={item} />;
}

function ShowPrefsPanelFor({ item }: { readonly item: ItemDetail }) {
  const auth = useAuth();
  if (auth.status !== 'signedIn' || item.kind !== 'show') return null;
  return <ShowPrefsLoader id={item.id} />;
}

function ShowPrefsLoader({ id }: { readonly id: string }) {
  const { api } = useServices();
  const prefs = useQuery({
    queryKey: showPrefsKey(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}/playback-prefs', { params: { path: { id } } })),
  });
  if (prefs.isError) return <ErrorText error={prefs.error} />;
  if (!prefs.isSuccess) return null;
  return <ShowPrefsForm id={id} prefs={prefs.data} />;
}

function ShowPrefsForm({ id, prefs }: { readonly id: string; readonly prefs: ShowPrefs }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const formId = useId();
  const [audioLang, setAudioLang] = useState(prefs.audioLang ?? '');
  const [subtitleMode, setSubtitleMode] = useState<string>(prefs.subtitleMode ?? '');
  const [subtitleLang, setSubtitleLang] = useState(prefs.subtitleLang ?? '');
  const [error, setError] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);

  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    setError(null);
    setSaved(false);
    void (async () => {
      try {
        const body: ShowPrefs = {
          audioLang: audioLang === '' ? null : audioLang,
          subtitleMode: subtitleMode === '' ? null : (subtitleMode as SubtitleMode),
          subtitleLang: subtitleLang === '' ? null : subtitleLang,
        };
        const result = unwrap(await api.PUT('/api/v1/items/{id}/playback-prefs', { params: { path: { id } }, body }));
        queries.setQueryData(showPrefsKey(id), result);
        setSaved(true);
      } catch (e: unknown) {
        setError(e);
      }
    })();
  };

  return (
    <form className="card show-prefs" aria-labelledby={`${formId}-title`} onSubmit={save}>
      <h3 id={`${formId}-title`}>{t('player.showPrefs.title')}</h3>
      <p>{t('player.showPrefs.text')}</p>
      <LanguageSelect id={`${formId}-audio`} label={t('player.showPrefs.audioLang')} emptyLabel={t('player.showPrefs.asAccount')} value={audioLang} onChange={setAudioLang} />
      <div className="field">
        <label htmlFor={`${formId}-mode`}>{t('player.showPrefs.subtitleMode')}</label>
        <select id={`${formId}-mode`} value={subtitleMode} onChange={(e) => { setSubtitleMode(e.target.value); }}>
          <option value="">{t('player.showPrefs.asAccount')}</option>
          {subtitleModes.map((mode) => (
            <option key={mode} value={mode}>
              {t(`player.showPrefs.modes.${mode}`)}
            </option>
          ))}
        </select>
      </div>
      <LanguageSelect id={`${formId}-subtitle`} label={t('player.showPrefs.subtitleLang')} emptyLabel={t('player.showPrefs.asAccount')} value={subtitleLang} onChange={setSubtitleLang} />
      <ErrorText error={error} />
      {saved && <Notice>{t('player.showPrefs.saved')}</Notice>}
      <IconButton icon="save" label={t('player.showPrefs.save')} submit />
    </form>
  );
}
