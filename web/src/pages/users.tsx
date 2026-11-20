import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap, type InvitationCreated, type ResetCodeCreated, type UserView } from '../api/client';
import { codeLink } from '../auth/fragment';
import { useAuth, useServices } from '../app/context';
import { formatDate } from '../ui/format';
import { CopyField, ErrorText } from '../ui/forms';
import { useLibraries } from '../ui/libraries';

function useCodeLink(kind: 'invite' | 'reset', code: string): string {
  const { baseUrl } = useServices();
  return codeLink(window.location.origin, baseUrl, kind, code);
}

/** Code und Link einmalig zeigen (D42): gespeichert ist nur der Hash. */
function CodeResult({ kind, code, expiresAt }: { readonly kind: 'invite' | 'reset'; readonly code: string; readonly expiresAt: string }) {
  const { t, i18n } = useTranslation();
  const link = useCodeLink(kind, code);
  return (
    <div className="card result" role="region" aria-label={t(`admin.users.${kind}Result`)}>
      <p className="notice">{t('admin.users.onlyOnce', { date: formatDate(expiresAt, i18n.language) })}</p>
      <CopyField label={t('fields.code')} value={code} copyLabel={t('admin.users.copyCode')} />
      <CopyField label={t('admin.users.link')} value={link} copyLabel={t(`admin.users.copy${kind === 'invite' ? 'Invite' : 'Reset'}Link`)} />
    </div>
  );
}

export function AdminUsersPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const auth = useAuth();
  const queries = useQueryClient();
  const users = useQuery({ queryKey: ['users'], queryFn: async () => unwrap(await api.GET('/api/v1/users')) });
  const [role, setRole] = useState<'user' | 'admin'>('user');
  const [isGuest, setIsGuest] = useState(false);
  // Bibliotheksauswahl beim Einladen (ROADMAP M1): nur für die Rolle User, Admins sehen alles.
  const libraries = useLibraries();
  const [libraryIds, setLibraryIds] = useState<readonly string[]>([]);
  const toggleLibrary = (id: string, checked: boolean) => {
    setLibraryIds((ids) => (checked ? [...ids, id] : ids.filter((i) => i !== id)));
  };
  const [invitation, setInvitation] = useState<InvitationCreated | null>(null);
  const [reset, setReset] = useState<ResetCodeCreated | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [deleting, setDeleting] = useState<string | null>(null);
  const [purgeHistory, setPurgeHistory] = useState(false);

  const run = useMutation({
    mutationFn: (action: () => Promise<unknown>) => action(),
    onMutate: () => {
      setError(null);
    },
    onError: (e: unknown) => {
      setError(e);
    },
    onSettled: () => queries.invalidateQueries({ queryKey: ['users'] }),
  });

  const invite = (event: SyntheticEvent) => {
    event.preventDefault();
    setReset(null);
    run.mutate(async () => {
      const body = { role, isGuest, maxAge: null, libraryIds: role === 'user' ? [...libraryIds] : null };
      setInvitation(unwrap(await api.POST('/api/v1/users/invite', { body })));
      setLibraryIds([]);
    });
  };
  const path = (user: UserView) => ({ params: { path: { id: user.id } } });
  const resetCode = (user: UserView) => {
    setInvitation(null);
    run.mutate(async () => {
      setReset(unwrap(await api.POST('/api/v1/users/{id}/reset-code', path(user))));
    });
  };
  const toggleDisabled = (user: UserView) => {
    run.mutate(async () =>
      unwrap(user.disabled ? await api.POST('/api/v1/users/{id}/enable', path(user)) : await api.POST('/api/v1/users/{id}/disable', path(user))),
    );
  };
  const toggleRole = (user: UserView) => {
    run.mutate(async () =>
      unwrap(await api.PATCH('/api/v1/users/{id}', { ...path(user), body: { role: user.role === 'admin' ? 'user' : 'admin' } })),
    );
  };
  const remove = (user: UserView) => {
    run.mutate(async () => {
      const result = await api.DELETE('/api/v1/users/{id}', { params: { path: { id: user.id }, query: { purgeHistory } } });
      if (!result.response.ok) unwrap(result);
      setDeleting(null);
      setPurgeHistory(false);
    });
  };

  const self = auth.status === 'signedIn' ? auth.userId : '';
  return (
    <section>
      <h2>{t('admin.users.title')}</h2>
      <form className="card" onSubmit={invite}>
        <h3>{t('admin.users.invite')}</h3>
        <div className="field">
          <label htmlFor="invite-role">{t('account.role')}</label>
          <select id="invite-role" value={role} onChange={(e) => { setRole(e.target.value === 'admin' ? 'admin' : 'user'); }}>
            <option value="user">{t('roles.user')}</option>
            <option value="admin">{t('roles.admin')}</option>
          </select>
        </div>
        <label className="choice">
          <input type="checkbox" checked={isGuest} onChange={(e) => { setIsGuest(e.target.checked); }} />
          {t('admin.users.guest')}
        </label>
        {role === 'user' && (
          <fieldset>
            <legend>{t('admin.users.inviteLibraries')}</legend>
            {libraries.data?.filter((l) => l.deletingAt === null).map((l) => (
              <label key={l.id} className="choice">
                <input type="checkbox" checked={libraryIds.includes(l.id)} onChange={(e) => { toggleLibrary(l.id, e.target.checked); }} />
                {l.name}
              </label>
            ))}
            {libraries.data?.every((l) => l.deletingAt !== null) === true && <p className="hint">{t('admin.users.noLibraries')}</p>}
          </fieldset>
        )}
        <button type="submit" disabled={run.isPending}>
          {t('admin.users.createInvite')}
        </button>
      </form>
      {invitation && <CodeResult kind="invite" code={invitation.code} expiresAt={invitation.expiresAt} />}
      {reset && <CodeResult kind="reset" code={reset.code} expiresAt={reset.expiresAt} />}
      <ErrorText error={error ?? users.error} />
      <table>
        <thead>
          <tr>
            <th scope="col">{t('fields.username')}</th>
            <th scope="col">{t('account.role')}</th>
            <th scope="col">{t('admin.users.status')}</th>
            <th scope="col">{t('admin.users.lastLogin')}</th>
            <th scope="col">{t('admin.users.actions')}</th>
          </tr>
        </thead>
        <tbody>
          {users.data?.map((user) => (
            <tr key={user.id}>
              <td>
                {user.name}
                {user.id === self && ` (${t('admin.users.you')})`}
              </td>
              <td>{t(`roles.${user.role}`)}{user.isGuest && `, ${t('admin.users.guest')}`}</td>
              <td>{user.disabled ? t('admin.users.disabled') : t('admin.users.active')}</td>
              <td>{formatDate(user.lastLoginAt, i18n.language)}</td>
              <td className="actions">
                <button type="button" onClick={() => { resetCode(user); }} aria-label={t('admin.users.resetCodeFor', { name: user.name })}>
                  {t('admin.users.resetCode')}
                </button>
                {user.id !== self && (
                  <>
                    <button type="button" onClick={() => { toggleDisabled(user); }}>
                      {user.disabled ? t('admin.users.enable') : t('admin.users.disable')}
                    </button>
                    <button type="button" onClick={() => { toggleRole(user); }}>
                      {user.role === 'admin' ? t('admin.users.makeUser') : t('admin.users.makeAdmin')}
                    </button>
                    {deleting === user.id ? (
                      <span className="confirm">
                        <label className="choice">
                          <input type="checkbox" checked={purgeHistory} onChange={(e) => { setPurgeHistory(e.target.checked); }} />
                          {t('admin.users.purgeHistory')}
                        </label>
                        <button type="button" className="danger" onClick={() => { remove(user); }}>
                          {t('admin.users.confirmDelete', { name: user.name })}
                        </button>
                        <button type="button" onClick={() => { setDeleting(null); }}>
                          {t('actions.cancel')}
                        </button>
                      </span>
                    ) : (
                      <button type="button" onClick={() => { setDeleting(user.id); }}>
                        {t('admin.users.delete')}
                      </button>
                    )}
                  </>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}
