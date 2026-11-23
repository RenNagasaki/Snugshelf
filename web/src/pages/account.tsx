import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useId, useMemo, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { ErrorText, Field, Notice, usePasswordPair } from '../ui/forms';
import { useMe } from '../ui/me';
import { PasswordFields } from './auth';

type PlaybackPrefs = components['schemas']['PlaybackPrefs'];
type SubtitleMode = NonNullable<PlaybackPrefs['subtitleMode']>;

/** Untertitelmodi in der Reihenfolge der Auswahl; leer gilt wie `forced` (normale Untertitel aus, Forced-Subs nach Regel). */
const subtitleModes: readonly SubtitleMode[] = ['forced', 'off', 'always', 'foreignAudio'];
/** Wie `MaxQualities` im Server (keine API-Quelle, bei neuen Werten nachtragen). */
const maxQualities = ['original', '2160p', '1080p', '720p', '480p'] as const;

/** Sprachliste aus `GET /playback/languages` mit Namen über `Intl.DisplayNames` in der Sprache der Oberfläche (H-7). */
function useLanguageOptions() {
  const { api } = useServices();
  const { i18n } = useTranslation();
  const languages = useQuery({
    queryKey: ['playback', 'languages'],
    queryFn: async () => unwrap(await api.GET('/api/v1/playback/languages')),
    staleTime: Infinity,
  });
  return useMemo(() => {
    const names = new Intl.DisplayNames([i18n.language], { type: 'language' });
    return (languages.data ?? [])
      .map((l) => ({ code: l.code, name: names.of(l.bcp47) ?? l.code }))
      .sort((a, b) => a.name.localeCompare(b.name, i18n.language));
  }, [languages.data, i18n.language]);
}

/** Spurwahl-Präferenzen (`playbackPrefs` über `PUT /users/me`): Audio- und Untertitelsprache, Untertitelmodus, Qualität. */
function PlaybackPreferences({ prefs }: { readonly prefs: PlaybackPrefs | null | undefined }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queryClient = useQueryClient();
  const id = useId();
  const languages = useLanguageOptions();
  const [audioLang, setAudioLang] = useState(prefs?.audioLang ?? '');
  const [subtitleLang, setSubtitleLang] = useState(prefs?.subtitleLang ?? '');
  const [subtitleMode, setSubtitleMode] = useState<SubtitleMode>(prefs?.subtitleMode ?? 'forced');
  const [maxQuality, setMaxQuality] = useState(prefs?.maxQuality ?? 'original');
  const [error, setError] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);

  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    setError(null);
    setSaved(false);
    void (async () => {
      try {
        const playbackPrefs: PlaybackPrefs = {
          audioLang: audioLang === '' ? null : audioLang,
          subtitleLang: subtitleLang === '' ? null : subtitleLang,
          subtitleMode,
          maxQuality: maxQuality === 'original' ? null : maxQuality,
        };
        const me = unwrap(await api.PUT('/api/v1/users/me', { body: { playbackPrefs } }));
        queryClient.setQueryData(['users', 'me'], me);
        setSaved(true);
      } catch (e: unknown) {
        setError(e);
      }
    })();
  };

  return (
    <form className="card" onSubmit={save}>
      <h3>{t('account.playback.title')}</h3>
      <p>{t('account.playback.text')}</p>
      <div className="field">
        <label htmlFor={`${id}-audio`}>{t('account.playback.audioLang')}</label>
        <select id={`${id}-audio`} value={audioLang} onChange={(e) => { setAudioLang(e.target.value); }}>
          <option value="">{t('account.playback.original')}</option>
          {languages.map((l) => (
            <option key={l.code} value={l.code}>
              {l.name}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor={`${id}-mode`}>{t('account.playback.subtitleMode')}</label>
        <select id={`${id}-mode`} value={subtitleMode} onChange={(e) => { setSubtitleMode(e.target.value as SubtitleMode); }}>
          {subtitleModes.map((mode) => (
            <option key={mode} value={mode}>
              {t(`account.playback.modes.${mode}`)}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor={`${id}-subtitle`}>{t('account.playback.subtitleLang')}</label>
        <select id={`${id}-subtitle`} value={subtitleLang} onChange={(e) => { setSubtitleLang(e.target.value); }}>
          <option value="">{t('account.playback.interfaceLanguage')}</option>
          {languages.map((l) => (
            <option key={l.code} value={l.code}>
              {l.name}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor={`${id}-quality`}>{t('account.playback.maxQuality')}</label>
        <select id={`${id}-quality`} value={maxQuality} onChange={(e) => { setMaxQuality(e.target.value); }}>
          {maxQualities.map((q) => (
            <option key={q} value={q}>
              {t(`account.playback.qualities.${q}`)}
            </option>
          ))}
        </select>
      </div>
      <ErrorText error={error} />
      {saved && <Notice>{t('account.playback.saved')}</Notice>}
      <button type="submit">{t('account.playback.save')}</button>
    </form>
  );
}

export function AccountPage() {
  const { t } = useTranslation();
  const { api, session } = useServices();
  const me = useMe();
  const navigate = useNavigate();
  const [current, setCurrent] = useState('');
  const pair = usePasswordPair();
  const [error, setError] = useState<unknown>(null);
  const [changed, setChanged] = useState(false);
  const [confirmAll, setConfirmAll] = useState(false);
  const [allError, setAllError] = useState<unknown>(null);

  const changePassword = (event: SyntheticEvent) => {
    event.preventDefault();
    setError(null);
    setChanged(false);
    void (async () => {
      try {
        const tokens = unwrap(await api.PUT('/api/v1/users/me/password', { body: { currentPassword: current, newPassword: pair.password } }));
        // Neues Token-Paar für dieses Device; die anderen Tabs lesen das Refresh-Token aus IndexedDB nach (§7).
        await session.adopt(tokens);
        setCurrent('');
        pair.setPassword('');
        pair.setRepeat('');
        setChanged(true);
      } catch (e: unknown) {
        setError(e);
      }
    })();
  };

  const logoutAll = () => {
    setAllError(null);
    session
      .logoutAll()
      .then(() => navigate({ to: '/login' }))
      .catch((e: unknown) => {
        setAllError(e);
      });
  };

  return (
    <section>
      <h2>{t('account.title')}</h2>
      {me.data && (
        <dl className="facts">
          <dt>{t('fields.username')}</dt>
          <dd>{me.data.name}</dd>
          <dt>{t('account.role')}</dt>
          <dd>{t(`roles.${me.data.role}`)}</dd>
        </dl>
      )}
      {me.data && <PlaybackPreferences key={me.data.id} prefs={me.data.playbackPrefs} />}
      <form className="card" onSubmit={changePassword}>
        <h3>{t('account.password')}</h3>
        <Field label={t('fields.currentPassword')} type="password" autoComplete="current-password" required value={current} onChange={(e) => { setCurrent(e.target.value); }} />
        <PasswordFields pair={pair} />
        <ErrorText error={error} />
        {changed && <Notice>{t('account.passwordChanged')}</Notice>}
        <button type="submit" disabled={!pair.matches}>
          {t('account.changePassword')}
        </button>
      </form>
      <div className="card">
        <h3>{t('account.logoutAll')}</h3>
        <p>{t('account.logoutAllText')}</p>
        {confirmAll ? (
          <div className="actions">
            <button type="button" className="danger" onClick={logoutAll}>
              {t('account.logoutAllConfirm')}
            </button>
            <button type="button" onClick={() => { setConfirmAll(false); }}>
              {t('actions.cancel')}
            </button>
          </div>
        ) : (
          <button type="button" onClick={() => { setConfirmAll(true); }}>
            {t('account.logoutAll')}
          </button>
        )}
        <ErrorText error={allError} />
      </div>
    </section>
  );
}
