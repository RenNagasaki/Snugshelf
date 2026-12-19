import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText, Notice } from '../ui/forms';
import { formatDate } from '../ui/format';
import { CodeResult } from '../users/parts';
import { accountChoice, importKeys, skipAccount, toAccountAssignments, type ImportAccountView, type ImportSourceView } from './model';
import { useUsers } from '../ui/users';
import { IconButton } from '../ui/IconButton';

function choicesOf(accounts: readonly ImportAccountView[]): Record<string, string> {
  return Object.fromEntries(accounts.map((a) => [a.sourceAccountKey, accountChoice(a)]));
}

/**
 * Account-Zuordnung (IMPORT „Ablauf“ Schritt 2): je Account ein User oder „überspringen“, vorbelegt mit dem Vorschlag
 * (gespeichert erst mit „Speichern“). `historyOnly` ist eine Lese-Lücke, die der Admin am Lauf bestätigt,
 * `unavailable` ist heute nicht lesbar und kommt mit dem nächsten Lauf.
 */
export function AccountMapping({ source }: { readonly source: ImportSourceView }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const users = useUsers();
  const path = { params: { path: { id: source.id } } };
  const accounts = useQuery({
    queryKey: importKeys.accounts(source.id),
    queryFn: async () => unwrap(await api.GET('/api/v1/import/sources/{id}/accounts', path)),
  });
  const [edits, setEdits] = useState<Record<string, string>>({});
  const [saved, setSaved] = useState(false);
  const choices = { ...choicesOf(accounts.data ?? []), ...edits };
  const save = useMutation({
    mutationFn: async () => unwrap(await api.PUT('/api/v1/import/sources/{id}/accounts', { ...path, body: { accounts: toAccountAssignments(choices) } })),
    onMutate: () => {
      setSaved(false);
    },
    onSuccess: (view) => {
      queries.setQueryData(importKeys.accounts(source.id), view);
      setEdits({});
      setSaved(true);
    },
  });
  const [invited, setInvited] = useState<{ readonly account: string; readonly code: string; readonly expiresAt: string } | null>(null);
  const invite = useMutation({
    mutationFn: async (accountKey: string) =>
      unwrap(await api.POST('/api/v1/import/sources/{id}/accounts/{accountKey}/invite', { params: { path: { id: source.id, accountKey } } })),
    onMutate: () => {
      setInvited(null);
    },
    onSuccess: (created, accountKey) => {
      setInvited({ account: accountKey, code: created.code, expiresAt: created.expiresAt });
      void queries.invalidateQueries({ queryKey: importKeys.accounts(source.id) });
    },
  });
  const userName = new Map(users.data?.map((u) => [u.id, u.name]));
  return (
    <section aria-labelledby={`accounts-${source.id}`}>
      <h3 id={`accounts-${source.id}`}>{t('admin.import.accounts')}</h3>
      <p className="hint">{t('admin.import.accountsHint')}</p>
      <ErrorText error={accounts.error ?? users.error} />
      {accounts.data?.length === 0 && <p>{t('admin.import.noAccounts')}</p>}
      {accounts.data !== undefined && accounts.data.length > 0 && (
        <table aria-label={t('admin.import.accounts')}>
          <thead>
            <tr>
              <th scope="col">{t('admin.import.account')}</th>
              <th scope="col">{t('admin.import.access')}</th>
              <th scope="col">{t('admin.import.user')}</th>
              <th scope="col">{t('admin.import.invitation')}</th>
            </tr>
          </thead>
          <tbody>
            {accounts.data.map((account) => {
              const suggested = account.suggestedUserId === null ? undefined : userName.get(account.suggestedUserId);
              return (
                <tr key={account.sourceAccountKey}>
                  <th scope="row">{account.name}</th>
                  <td>
                    <span className={`import-access import-access-${account.access}`}>{t(`admin.import.accessLevels.${account.access}`)}</span>
                    {account.access !== 'full' && <p className="hint">{t(`admin.import.accessHints.${account.access}`)}</p>}
                  </td>
                  <td>
                    <select
                      aria-label={t('admin.import.userFor', { account: account.name })}
                      value={choices[account.sourceAccountKey] ?? ''}
                      onChange={(e) => {
                        const value = e.target.value;
                        setEdits((old) => ({ ...old, [account.sourceAccountKey]: value }));
                      }}
                    >
                      <option value="">{t('admin.import.undecided')}</option>
                      <option value={skipAccount}>{t('admin.import.skip')}</option>
                      {users.data?.map((u) => (
                        <option key={u.id} value={u.id}>
                          {u.name}
                        </option>
                      ))}
                    </select>
                    {!account.mapped && suggested !== undefined && <p className="hint">{t('admin.import.suggested', { name: suggested })}</p>}
                  </td>
                  <td>
                    <AccountInvitation account={account} busy={invite.isPending} onInvite={() => { invite.mutate(account.sourceAccountKey); }} />
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      <ErrorText error={invite.error} />
      {invited !== null && (
        <>
          <Notice>{t('admin.import.invited', { account: accounts.data?.find((a) => a.sourceAccountKey === invited.account)?.name ?? invited.account })}</Notice>
          <CodeResult kind="invite" code={invited.code} expiresAt={invited.expiresAt} />
        </>
      )}
      <ErrorText error={save.error} />
      {saved && <Notice>{t('admin.import.accountsSaved')}</Notice>}
      {accounts.data !== undefined && accounts.data.length > 0 && (
        <IconButton icon="save" label={t('admin.import.saveAccounts')} disabled={save.isPending} onClick={() => { save.mutate(); }} />
      )}
    </section>
  );
}

/**
 * "Invite as new user" of an unmapped account (D155 (o)): the redemption creates the user and maps the account, the
 * import itself never creates users. Pending until redeemed, expired after `invitationExpiresAt`.
 */
function AccountInvitation({ account, busy, onInvite }: { readonly account: ImportAccountView; readonly busy: boolean; readonly onInvite: () => void }) {
  const { t, i18n } = useTranslation();
  if (account.mapped && account.userId !== null) return null;
  if (account.invitation === 'pending') {
    return <p className="hint">{t('admin.import.invitationPending', { date: formatDate(account.invitationExpiresAt, i18n.language) })}</p>;
  }
  const expired = account.invitation === 'expired';
  return (
    <>
      {expired && <p className="hint">{t('admin.import.invitationExpired')}</p>}
      <button type="button" disabled={busy} onClick={onInvite} aria-label={t(expired ? 'admin.import.inviteAgainFor' : 'admin.import.inviteFor', { account: account.name })}>
        {t(expired ? 'admin.import.inviteAgain' : 'admin.import.invite')}
      </button>
    </>
  );
}
