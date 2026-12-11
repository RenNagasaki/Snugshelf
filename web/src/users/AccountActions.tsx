import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap, type ResetCodeCreated, type UserView } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { useUserAction } from './api';
import { CodeResult } from './parts';

/** Reset code (with its code result), disable/enable and make admin/make user; the last two not for oneself. */
export function AccountActions({ user, self }: { readonly user: UserView; readonly self: boolean }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const headingId = useId();
  const action = useUserAction();
  const [reset, setReset] = useState<ResetCodeCreated | null>(null);
  const path = { params: { path: { id: user.id } } };
  const resetCode = () => {
    action.run(async () => {
      setReset(unwrap(await api.POST('/api/v1/users/{id}/reset-code', path)));
    });
  };
  const toggleDisabled = () => {
    action.run(async () =>
      unwrap(user.disabled ? await api.POST('/api/v1/users/{id}/enable', path) : await api.POST('/api/v1/users/{id}/disable', path)),
    );
  };
  const toggleRole = () => {
    action.run(async () => unwrap(await api.PATCH('/api/v1/users/{id}', { ...path, body: { role: user.role === 'admin' ? 'user' : 'admin' } })));
  };
  return (
    <section className="user-section card" aria-labelledby={headingId}>
      <h3 id={headingId}>{t('admin.users.detail.account')}</h3>
      <div className="actions">
        <button type="button" onClick={resetCode} disabled={action.pending}>
          {t('admin.users.resetCode')}
        </button>
        {!self && (
          <>
            <button type="button" className={user.disabled ? undefined : 'danger'} onClick={toggleDisabled} disabled={action.pending}>
              {user.disabled ? t('admin.users.enable') : t('admin.users.disable')}
            </button>
            <button type="button" onClick={toggleRole} disabled={action.pending}>
              {user.role === 'admin' ? t('admin.users.makeUser') : t('admin.users.makeAdmin')}
            </button>
          </>
        )}
      </div>
      <ErrorText error={action.error} />
      {reset && <CodeResult kind="reset" code={reset.code} expiresAt={reset.expiresAt} />}
    </section>
  );
}
