import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText, Notice } from '../ui/forms';
import { accountChoice, importKeys, skipAccount, toAccountAssignments, type ImportAccountView, type ImportSourceView } from './model';

/** Alle User (für Zuordnung und Bericht), gleicher Schlüssel wie die Seite Bibliotheken. */
export function useUsers() {
  const { api } = useServices();
  return useQuery({ queryKey: ['users'], queryFn: async () => unwrap(await api.GET('/api/v1/users')) });
}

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
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      <ErrorText error={save.error} />
      {saved && <Notice>{t('admin.import.accountsSaved')}</Notice>}
      {accounts.data !== undefined && accounts.data.length > 0 && (
        <button type="button" disabled={save.isPending} onClick={() => { save.mutate(); }}>
          {t('admin.import.saveAccounts')}
        </button>
      )}
    </section>
  );
}
