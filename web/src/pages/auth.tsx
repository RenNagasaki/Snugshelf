import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, Navigate, useNavigate } from '@tanstack/react-router';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { clearPendingCode, peekPendingCode, setPendingCode, type CodeKind } from '../auth/fragment';
import { useAuth, useServices } from '../app/context';
import { returnTarget } from '../app/guards';
import { ErrorText, Field, Notice, usePasswordPair } from '../ui/forms';
import { useSystemInfo } from '../ui/system';
import './auth.css';

/** Absenden mit Fehler- und Ladezustand. */
function useSubmit(action: () => Promise<void>) {
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    action()
      .catch((e: unknown) => {
        setError(e);
      })
      .finally(() => {
        setBusy(false);
      });
  };
  return { error, setError, busy, onSubmit };
}

/** Sign-in; afterwards back to `redirect` (an in-app path, checked by `returnTarget`), otherwise home. */
export function LoginPage({ resetDone = false, redirect }: { readonly resetDone?: boolean; readonly redirect?: string }) {
  const { t } = useTranslation();
  const { session } = useServices();
  const auth = useAuth();
  const info = useSystemInfo();
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const submit = useSubmit(() => session.login(username, password));

  if (auth.status === 'signedIn') {
    const target = returnTarget(redirect);
    // `href` wins over `to` in TanStack Router; `to` only satisfies the typed route union.
    return target === undefined ? <Navigate to="/" replace /> : <Navigate to="/" href={target} replace />;
  }
  if (info.data?.setupRequired === true) return <Navigate to="/setup" />;
  return (
    <section className="card auth-card">
      <h2>{t('login.title')}</h2>
      {resetDone && <Notice>{t('reset.done')}</Notice>}
      {auth.status === 'signedOut' && auth.revoked && <Notice>{t('login.revoked')}</Notice>}
      <form onSubmit={submit.onSubmit}>
        <Field label={t('fields.username')} autoComplete="username" required value={username} onChange={(e) => { setUsername(e.target.value); }} />
        <Field label={t('fields.password')} type="password" autoComplete="current-password" required value={password} onChange={(e) => { setPassword(e.target.value); }} />
        <ErrorText error={submit.error} />
        <button type="submit" disabled={submit.busy}>
          {t('login.submit')}
        </button>
      </form>
      <p>
        <Link to="/code">{t('login.enterCode')}</Link>
      </p>
    </section>
  );
}

export function SetupPage() {
  const { t } = useTranslation();
  const { api, session } = useServices();
  const queries = useQueryClient();
  const auth = useAuth();
  const info = useSystemInfo();
  const navigate = useNavigate();
  const [setupToken, setSetupToken] = useState('');
  const [username, setUsername] = useState('');
  const pair = usePasswordPair();
  const submit = useSubmit(async () => {
    unwrap(await api.POST('/api/v1/setup', { body: { setupToken: setupToken.trim(), username, password: pair.password } }));
    await session.login(username, pair.password);
    await queries.invalidateQueries({ queryKey: ['system', 'info'] });
    await navigate({ to: '/' });
  });

  if (info.data?.setupRequired === false && auth.status !== 'loading') return <Navigate to={auth.status === 'signedIn' ? '/' : '/login'} />;
  return (
    <section className="card auth-card">
      <h2>{t('setup.title')}</h2>
      <p>{t('setup.intro')}</p>
      <form onSubmit={submit.onSubmit}>
        <Field label={t('setup.token')} autoComplete="off" required value={setupToken} onChange={(e) => { setSetupToken(e.target.value); }} />
        <Field label={t('setup.adminName')} autoComplete="username" required value={username} onChange={(e) => { setUsername(e.target.value); }} />
        <PasswordFields pair={pair} />
        <ErrorText error={submit.error} />
        <button type="submit" disabled={submit.busy || !pair.matches}>
          {t('setup.submit')}
        </button>
      </form>
    </section>
  );
}

function PasswordFields({ pair, label }: { readonly pair: ReturnType<typeof usePasswordPair>; readonly label?: string }) {
  const { t } = useTranslation();
  return (
    <>
      <Field label={label ?? t('fields.newPassword')} type="password" autoComplete="new-password" required minLength={8} value={pair.password} onChange={(e) => { pair.setPassword(e.target.value); }} />
      <Field label={t('fields.repeatPassword')} type="password" autoComplete="new-password" required value={pair.repeat} onChange={(e) => { pair.setRepeat(e.target.value); }} />
      {!pair.matches && pair.repeat !== '' && <p className="error">{t('fields.passwordMismatch')}</p>}
      <p className="hint">{t('fields.passwordRule')}</p>
    </>
  );
}

export { PasswordFields };

/** „Code eingeben“ (D42): Einladungs- oder Reset-Code von Hand, z. B. abgetippt vom Admin. */
export function CodePage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [code, setCode] = useState('');
  const [kind, setKind] = useState<CodeKind>('invite');
  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    setPendingCode({ kind, code: code.trim() });
    void navigate({ to: kind === 'invite' ? '/invite' : '/reset' });
  };
  return (
    <section className="card auth-card">
      <h2>{t('code.title')}</h2>
      <form onSubmit={onSubmit}>
        <fieldset>
          <legend>{t('code.kind')}</legend>
          <label className="choice">
            <input type="radio" name="kind" checked={kind === 'invite'} onChange={() => { setKind('invite'); }} />
            {t('code.invite')}
          </label>
          <label className="choice">
            <input type="radio" name="kind" checked={kind === 'reset'} onChange={() => { setKind('reset'); }} />
            {t('code.reset')}
          </label>
        </fieldset>
        <Field label={t('fields.code')} autoComplete="off" required value={code} onChange={(e) => { setCode(e.target.value); }} />
        <button type="submit">{t('code.next')}</button>
      </form>
      <p>
        <Link to="/login">{t('code.back')}</Link>
      </p>
    </section>
  );
}

export function InvitePage() {
  const { t } = useTranslation();
  const { api, session } = useServices();
  const navigate = useNavigate();
  const [code, setCode] = useState(() => peekPendingCode('invite'));
  const [checkedCode, setCheckedCode] = useState(() => code.trim());
  const [username, setUsername] = useState('');
  const [nameEdited, setNameEdited] = useState(false);
  const pair = usePasswordPair();
  // Asked once per entered code (on load and on leaving the field): a failed preview counts as a failed attempt.
  const preview = useQuery({
    queryKey: ['auth', 'invite-preview', checkedCode],
    enabled: checkedCode.length > 0,
    retry: false,
    staleTime: Infinity,
    queryFn: async () => unwrap(await api.POST('/api/v1/auth/invite/preview', { body: { code: checkedCode } })),
  });
  const presetName = preview.data?.presetName ?? '';
  const shownName = nameEdited ? username : username || presetName;
  const submit = useSubmit(async () => {
    unwrap(await api.POST('/api/v1/auth/invite', { body: { code, username: shownName, password: pair.password } }));
    clearPendingCode('invite');
    await session.login(shownName, pair.password);
    await navigate({ to: '/' });
  });
  return (
    <section className="card auth-card">
      <h2>{t('invite.title')}</h2>
      <form onSubmit={submit.onSubmit}>
        <Field
          label={t('fields.code')}
          autoComplete="off"
          required
          value={code}
          onChange={(e) => { setCode(e.target.value); }}
          onBlur={() => { setCheckedCode(code.trim()); }}
        />
        <ErrorText error={preview.error} />
        <Field
          label={t('fields.username')}
          autoComplete="username"
          required
          value={shownName}
          onChange={(e) => {
            setNameEdited(true);
            setUsername(e.target.value);
          }}
        />
        {presetName !== '' && !nameEdited && <p className="hint">{t('invite.presetName')}</p>}
        {preview.data?.hasAvatar === true && <p className="hint">{t('invite.presetAvatar')}</p>}
        <PasswordFields pair={pair} />
        <ErrorText error={submit.error} />
        <button type="submit" disabled={submit.busy || !pair.matches}>
          {t('invite.submit')}
        </button>
      </form>
    </section>
  );
}

export function ResetPage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const navigate = useNavigate();
  const [code, setCode] = useState(() => peekPendingCode('reset'));
  const pair = usePasswordPair();
  const submit = useSubmit(async () => {
    unwrap(await api.POST('/api/v1/auth/reset', { body: { code, password: pair.password } }));
    clearPendingCode('reset');
    await navigate({ to: '/login', search: { reset: true } });
  });
  return (
    <section className="card auth-card">
      <h2>{t('reset.title')}</h2>
      <form onSubmit={submit.onSubmit}>
        <Field label={t('fields.code')} autoComplete="off" required value={code} onChange={(e) => { setCode(e.target.value); }} />
        <PasswordFields pair={pair} />
        <ErrorText error={submit.error} />
        <button type="submit" disabled={submit.busy || !pair.matches}>
          {t('reset.submit')}
        </button>
      </form>
    </section>
  );
}
