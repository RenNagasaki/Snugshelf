import { useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { AvatarSection } from '../account/AvatarSection';
import { BlockedUsersSection } from '../account/BlockedUsersSection';
import { ContactLine } from '../account/ContactLine';
import { NotificationPrefsSection } from '../account/NotificationPrefsSection';
import { applyThemeLanguage, parseThemeLanguage } from '../account/themeLanguage';
import { LanguageSelect } from '../player/languages';
import { maxQualities } from '../player/quality';
import { ErrorText, Field, Notice, usePasswordPair } from '../ui/forms';
import { useMe } from '../ui/me';
import { parseUserLanguage, writeUserLanguage } from '../i18n/userLanguage';
import { supportedLanguages, type SupportedLanguage } from '../i18n';
import { usePresentation } from '../ui/presentation';
import { PasswordFields } from './auth';
import './account.css';
import { Card, PageHeader, Switch } from '../ui/blocks';
import { IconButton } from '../ui/IconButton';

type PlaybackPrefs = components['schemas']['PlaybackPrefs'];
type SubtitleMode = NonNullable<PlaybackPrefs['subtitleMode']>;

/** Untertitelmodi in der Reihenfolge der Auswahl; leer gilt wie `forced` (normale Untertitel aus, Forced-Subs nach Regel). */
const subtitleModes: readonly SubtitleMode[] = ['forced', 'off', 'always', 'foreignAudio'];

/**
 * Titelmelodie für den eigenen User an oder aus (D125). `PUT /users/me` setzt fehlende `playbackPrefs` auf den Standard,
 * deshalb gehen die vorhandenen mit.
 */
function useSaveOwnSwitch(prefs: PlaybackPrefs | null | undefined) {
  const { api } = useServices();
  const queryClient = useQueryClient();
  const [error, setError] = useState<unknown>(null);
  const save = (change: { readonly themeMusic?: boolean; readonly ambientBackdrop?: boolean }) => {
    setError(null);
    void (async () => {
      try {
        const me = unwrap(await api.PUT('/api/v1/users/me', { body: { playbackPrefs: prefs ?? null, ...change } }));
        queryClient.setQueryData(['users', 'me'], me);
      } catch (err: unknown) {
        setError(err);
      }
    })();
  };
  return { save, error };
}

/**
 * Theme option (D162) through `PUT /users/me/theme-language`: on = the variant in the user language first, off = the
 * original language first. Shows the wanted value while saving and the stored one again after an error.
 */
function ThemeLanguagePreference({ ownLanguage, themeMusicOn }: { readonly ownLanguage: boolean; readonly themeMusicOn: boolean }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queryClient = useQueryClient();
  const [pending, setPending] = useState<boolean | null>(null);
  const [error, setError] = useState<unknown>(null);

  const save = (value: boolean) => {
    setError(null);
    setPending(value);
    void (async () => {
      try {
        const stored = parseThemeLanguage(unwrap(await api.PUT('/api/v1/users/me/theme-language', { body: { ownLanguage: value } })));
        if (stored !== null) applyThemeLanguage(queryClient, stored);
      } catch (e: unknown) {
        setError(e);
      } finally {
        setPending(null);
      }
    })();
  };

  return (
    <>
      <Switch
        label={t('account.theme.ownLanguage')}
        hint={t('account.theme.ownLanguageHint')}
        checked={pending ?? ownLanguage}
        disabled={!themeMusicOn || pending !== null}
        onChange={save}
      />
      <ErrorText error={error} />
    </>
  );
}

function ThemeMusicPreference({ on, ownLanguage, prefs }: { readonly on: boolean; readonly ownLanguage: boolean; readonly prefs: PlaybackPrefs | null | undefined }) {
  const { t } = useTranslation();
  const { save, error } = useSaveOwnSwitch(prefs);
  return (
    <div className="card">
      <h3>{t('account.theme.title')}</h3>
      <Switch
        label={t('account.theme.label')}
        checked={on}
        onChange={(themeMusic) => {
          save({ themeMusic });
        }}
      />
      <ErrorText error={error} />
      <ThemeLanguagePreference ownLanguage={ownLanguage} themeMusicOn={on} />
    </div>
  );
}

/**
 * App-wide backdrop for the own user (D151), sent with the current `playbackPrefs` like theme music. Disabled while the
 * server has `backdropEnabled` or `ambientBackdropEnabled` off.
 */
function AmbientBackdropPreference({ on, prefs }: { readonly on: boolean; readonly prefs: PlaybackPrefs | null | undefined }) {
  const { t } = useTranslation();
  const { save, error } = useSaveOwnSwitch(prefs);
  const presentation = usePresentation().data;
  const serverOff = presentation !== undefined && (!presentation.backdropEnabled || !presentation.ambientBackdropEnabled);
  return (
    <div className="card">
      <h3>{t('account.backdrop.title')}</h3>
      <Switch
        label={t('account.backdrop.label')}
        hint={t(serverOff ? 'account.backdrop.serverOff' : 'account.backdrop.hint')}
        checked={on}
        disabled={serverOff}
        onChange={(ambientBackdrop) => {
          save({ ambientBackdrop });
        }}
      />
      <ErrorText error={error} />
    </div>
  );
}

/**
 * Own user language (D162) through `PUT /users/me/language`: empty = server default. The answer goes into `/users/me`,
 * from where the UI switches at once (`i18n/userLanguage.ts`).
 */
function LanguagePreference({ language }: { readonly language: string | null | undefined }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queryClient = useQueryClient();
  const id = useId();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);

  const save = (value: SupportedLanguage | null) => {
    setError(null);
    setBusy(true);
    void (async () => {
      try {
        const stored = parseUserLanguage(unwrap(await api.PUT('/api/v1/users/me/language', { body: { language: value } })));
        if (stored !== null) writeUserLanguage(queryClient, stored);
      } catch (e: unknown) {
        setError(e);
      } finally {
        setBusy(false);
      }
    })();
  };

  return (
    <div className="card">
      <h3 id={`${id}-title`}>{t('account.language.title')}</h3>
      <div className="field">
        <select
          aria-labelledby={`${id}-title`}
          value={language ?? ''}
          disabled={busy}
          onChange={(e) => {
            const value = e.target.value;
            save(supportedLanguages.find((l) => l === value) ?? null);
          }}
        >
          <option value="">{t('account.language.server')}</option>
          {supportedLanguages.map((l) => (
            <option key={l} value={l}>
              {t(`account.language.names.${l}`)}
            </option>
          ))}
        </select>
      </div>
      <ErrorText error={error} />
    </div>
  );
}

/** Spurwahl-Präferenzen (`playbackPrefs` über `PUT /users/me`): Audio- und Untertitelsprache, Untertitelmodus, Qualität. */
function PlaybackPreferences({ prefs }: { readonly prefs: PlaybackPrefs | null | undefined }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queryClient = useQueryClient();
  const id = useId();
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
      <p className="hint">{t('account.playback.text')}</p>
      <div className="settings-grid">
        <LanguageSelect
          id={`${id}-audio`}
          label={t('account.playback.audioLang')}
          emptyLabel={t('account.playback.original')}
          value={audioLang}
          onChange={setAudioLang}
        />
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
        <LanguageSelect
          id={`${id}-subtitle`}
          label={t('account.playback.subtitleLang')}
          emptyLabel={t('account.playback.interfaceLanguage')}
          value={subtitleLang}
          onChange={setSubtitleLang}
        />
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
      </div>
      <ErrorText error={error} />
      {saved && <Notice>{t('account.playback.saved')}</Notice>}
      <IconButton icon="save" label={t('account.playback.save')} submit />
    </form>
  );
}

type ExportScope = 'history' | 'full';

/** Datenexport (`GET /users/me/export`, IMPORT „Datei-Format“): lädt die JSON-Datei herunter, nie Pfade, nie andere User. */
function DataExport() {
  const { t } = useTranslation();
  const { api } = useServices();
  const [scope, setScope] = useState<ExportScope>('history');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const id = useId();

  const download = () => {
    setError(null);
    setBusy(true);
    void (async () => {
      try {
        const data = unwrap(await api.GET('/api/v1/users/me/export', { params: { query: { scope } } }));
        const blob = new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' });
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = `snugshelf-export-${scope}-${new Date().toISOString().slice(0, 10)}.json`;
        document.body.append(link);
        link.click();
        link.remove();
        URL.revokeObjectURL(url);
      } catch (e: unknown) {
        setError(e);
      } finally {
        setBusy(false);
      }
    })();
  };

  return (
    <div className="card">
      <h3>{t('account.export.title')}</h3>
      <p>{t('account.export.text')}</p>
      <div className="field">
        <label htmlFor={`${id}-scope`}>{t('account.export.scope')}</label>
        <select id={`${id}-scope`} value={scope} onChange={(e) => { setScope(e.target.value as ExportScope); }}>
          <option value="history">{t('account.export.scopes.history')}</option>
          <option value="full">{t('account.export.scopes.full')}</option>
        </select>
      </div>
      <ErrorText error={error} />
      <IconButton icon="download" label={t('account.export.download')} onClick={download} disabled={busy} />
    </div>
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
    <div className="settings-page">
      <PageHeader title={t('account.title')} lead={t('account.lead')} />
      <section id="profile" className="settings-section" aria-labelledby="account-profile">
        <h3 id="account-profile" className="sr-only">
          {t('account.sections.profile')}
        </h3>
        {me.data && (
          <Card title={t('account.profile')}>
            <dl className="facts">
              <dt>{t('fields.username')}</dt>
              <dd>{me.data.name}</dd>
              <dt>{t('account.role')}</dt>
              <dd>{t(`roles.${me.data.role}`)}</dd>
            </dl>
            <ContactLine />
          </Card>
        )}
        {me.data && <LanguagePreference language={me.data.language} />}
        <AvatarSection />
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
              <IconButton icon="cross" label={t('actions.cancel')} onClick={() => { setConfirmAll(false); }} />
            </div>
          ) : (
            <button type="button" onClick={() => { setConfirmAll(true); }}>
              {t('account.logoutAll')}
            </button>
          )}
          <ErrorText error={allError} />
        </div>
        <BlockedUsersSection />
      </section>
      <section id="playback" className="settings-section" aria-labelledby="account-playback">
        <h3 id="account-playback" className="sr-only">
          {t('account.sections.playback')}
        </h3>
        {me.data && <PlaybackPreferences key={me.data.id} prefs={me.data.playbackPrefs} />}
        {me.data && (
          <ThemeMusicPreference on={me.data.themeMusic !== false} ownLanguage={me.data.themeOwnLanguage === true} prefs={me.data.playbackPrefs} />
        )}
        {me.data && <AmbientBackdropPreference on={me.data.ambientBackdrop !== false} prefs={me.data.playbackPrefs} />}
        <NotificationPrefsSection />
      </section>
      <section id="data" className="settings-section" aria-labelledby="account-data">
        <h3 id="account-data" className="sr-only">
          {t('account.sections.data')}
        </h3>
        <DataExport />
      </section>
    </div>
  );
}
