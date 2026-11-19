import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText, Field, Notice, usePasswordPair } from '../ui/forms';
import { PasswordFields } from './auth';

export function useMe() {
  const { api } = useServices();
  return useQuery({ queryKey: ['users', 'me'], queryFn: async () => unwrap(await api.GET('/api/v1/users/me')) });
}

export function HomePage() {
  const { t } = useTranslation();
  const me = useMe();
  return (
    <section>
      <h2>{t('home.welcome', { name: me.data?.name ?? '' })}</h2>
      <p>{t('home.empty')}</p>
    </section>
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
