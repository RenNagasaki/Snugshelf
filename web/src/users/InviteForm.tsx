import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap, type InvitationCreated } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { useLibraries } from '../ui/libraries';
import { useUserAction } from './api';
import { AgeOptions, CodeResult } from './parts';
import { IconButton } from '../ui/IconButton';

/** Einladung erstellen (D42) mit Rolle, Gast, Bibliotheksauswahl und Altersfreigabe (beides nur für die Rolle User). */
export function InviteForm() {
  const { t } = useTranslation();
  const { api } = useServices();
  const action = useUserAction();
  const [role, setRole] = useState<'user' | 'admin'>('user');
  const [isGuest, setIsGuest] = useState(false);
  const libraries = useLibraries();
  const [libraryIds, setLibraryIds] = useState<readonly string[]>([]);
  const [inviteMaxAge, setInviteMaxAge] = useState('');
  const [invitation, setInvitation] = useState<InvitationCreated | null>(null);
  const toggleLibrary = (id: string, checked: boolean) => {
    setLibraryIds((ids) => (checked ? [...ids, id] : ids.filter((i) => i !== id)));
  };
  const invite = (event: SyntheticEvent) => {
    event.preventDefault();
    action.run(async () => {
      const maxAge = role === 'user' && inviteMaxAge !== '' ? Number(inviteMaxAge) : null;
      const body = { role, isGuest, maxAge, libraryIds: role === 'user' ? [...libraryIds] : null };
      setInvitation(unwrap(await api.POST('/api/v1/users/invite', { body })));
      setLibraryIds([]);
      setInviteMaxAge('');
    });
  };
  return (
    <>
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
        {role === 'user' && (
          <div className="field">
            <label htmlFor="invite-max-age">{t('admin.users.maxAge')}</label>
            <select id="invite-max-age" value={inviteMaxAge} onChange={(e) => { setInviteMaxAge(e.target.value); }}>
              <AgeOptions />
            </select>
          </div>
        )}
        <IconButton icon="plus" label={t('admin.users.createInvite')} submit disabled={action.pending} />
        <ErrorText error={action.error} />
      </form>
      {invitation && <CodeResult kind="invite" code={invitation.code} expiresAt={invitation.expiresAt} />}
    </>
  );
}
