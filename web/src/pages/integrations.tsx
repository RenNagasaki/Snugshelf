import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { ApiError } from '../api/problem';
import { useServices } from '../app/context';
import { arrInstancesKey, useArrInstances, type ArrInstanceView } from '../integrations/arrInstances';
import { InstanceForm } from '../integrations/InstanceForm';
import { TestButton, TestResult, useConnectionTest } from '../integrations/TestResult';
import { WebhookPanel, type IssuedSecret } from '../integrations/WebhookPanel';
import { PageHeader } from '../ui/blocks';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText, Notice } from '../ui/forms';
import { useLibraries } from '../ui/libraries';
import '../ui/admin.css';
import './integrations.css';

function useLibraryNames() {
  const libraries = useLibraries();
  const names = new Map(libraries.data?.map((l) => [l.id, l.name]) ?? []);
  return (ids: readonly string[]) => ids.map((id) => names.get(id)).filter((name): name is string => name !== undefined);
}

const columns = 5;

function InstanceRow({
  instance,
  libraryNames,
  onEdit,
  onIssued,
  onDeleted,
}: {
  readonly instance: ArrInstanceView;
  readonly libraryNames: (ids: readonly string[]) => string[];
  readonly onEdit: () => void;
  readonly onIssued: (issued: IssuedSecret) => void;
  readonly onDeleted: () => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const test = useConnectionTest(instance.id);
  const path = { params: { path: { id: instance.id } } };
  const renew = useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/integrations/arr/{id}/webhook-secret', path)),
    onSuccess: async (renewed) => {
      onIssued({ id: instance.id, name: instance.name, secret: renewed.webhookSecret });
      await queries.invalidateQueries({ queryKey: arrInstancesKey });
    },
  });
  const remove = useMutation({
    mutationFn: async () => {
      unwrap(await api.DELETE('/api/v1/integrations/arr/{id}', path));
    },
    onSuccess: onDeleted,
    onSettled: () => queries.invalidateQueries({ queryKey: arrInstancesKey }),
  });
  const linked = libraryNames(instance.libraryIds);
  const inUse = remove.error instanceof ApiError && remove.error.problem.code === 'arr.instance_in_use';
  const showResult = test.data !== undefined || test.error !== null;
  return (
    <>
      <tr>
        <th scope="row">{instance.name}</th>
        <td>{t(`admin.integrations.kinds.${instance.kind}`)}</td>
        <td>
          <code>{instance.baseUrl}</code>
        </td>
        <td>
          {linked.length === 0 ? (
            t('admin.integrations.noLibraries')
          ) : (
            <ul className="plain-list">
              {linked.map((name) => (
                <li key={name}>
                  <Link to="/admin/libraries">{name}</Link>
                </li>
              ))}
            </ul>
          )}
        </td>
        <td className="actions">
          <button
            type="button"
            aria-label={t('admin.integrations.editFor', { name: instance.name })}
            onClick={() => {
              test.reset();
              onEdit();
            }}
          >
            {t('admin.integrations.edit')}
          </button>
          <TestButton name={instance.name} pending={test.isPending} onTest={() => { test.mutate(); }} />
          <ConfirmButton
            text={t('admin.integrations.renew')}
            label={t('admin.integrations.renewFor', { name: instance.name })}
            question={t('admin.integrations.renewQuestion')}
            confirmLabel={t('admin.integrations.confirmRenew', { name: instance.name })}
            busy={renew.isPending}
            onConfirm={() => { renew.mutate(); }}
          />
          <ConfirmButton
            text={t('admin.integrations.delete')}
            label={t('admin.integrations.deleteFor', { name: instance.name })}
            confirmLabel={t('admin.integrations.confirmDelete', { name: instance.name })}
            busy={remove.isPending}
            onConfirm={() => { remove.mutate(); }}
          />
          <ErrorText error={renew.error ?? remove.error} />
          {inUse && linked.length > 0 && <p>{t('admin.integrations.inUseBy', { names: linked.join(', ') })}</p>}
        </td>
      </tr>
      {showResult && (
        <tr className="arr-test-row">
          <td colSpan={columns}>
            <TestResult result={test.data} error={test.error} />
          </td>
        </tr>
      )}
    </>
  );
}

/** Admin page `/admin/integrations`: Sonarr/Radarr instances, connection test, webhook secret (D20). */
export function AdminIntegrationsPage() {
  const { t } = useTranslation();
  const instances = useArrInstances();
  const libraryNames = useLibraryNames();
  const [editing, setEditing] = useState<ArrInstanceView | 'new' | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  // The plaintext secret lives only here: the server never returns it again.
  const [issued, setIssued] = useState<IssuedSecret | null>(null);
  const edit = (target: ArrInstanceView | 'new') => {
    setSaved(null);
    setEditing(target);
  };
  const issue = (next: IssuedSecret) => {
    setSaved(null);
    setIssued(next);
  };
  const add = (
    <button type="button" onClick={() => { edit('new'); }}>
      {t('admin.integrations.add')}
    </button>
  );
  return (
    <section className="integrations-page">
      <PageHeader title={t('admin.integrations.title')} lead={t('admin.integrations.lead')} />
      {editing === null ? (
        add
      ) : (
        <InstanceForm
          key={editing === 'new' ? 'new' : editing.id}
          instance={editing === 'new' ? undefined : editing}
          onCreated={(created) => {
            setEditing(null);
            issue({ id: created.instance.id, name: created.instance.name, secret: created.webhookSecret });
          }}
          onSaved={(view) => {
            setEditing(null);
            setSaved(view.name);
          }}
          onCancel={() => { setEditing(null); }}
        />
      )}
      {saved !== null && <Notice>{t('admin.integrations.saved', { name: saved })}</Notice>}
      {issued !== null && <WebhookPanel key={issued.secret} issued={issued} onDone={() => { setIssued(null); }} />}
      <ErrorText error={instances.error} />
      {instances.data?.length === 0 && <p>{t('admin.integrations.none')}</p>}
      {instances.data !== undefined && instances.data.length > 0 && (
        <table className="arr-table">
          <thead>
            <tr>
              <th scope="col">{t('admin.integrations.name')}</th>
              <th scope="col">{t('admin.integrations.kind')}</th>
              <th scope="col">{t('admin.integrations.baseUrl')}</th>
              <th scope="col">{t('admin.integrations.libraries')}</th>
              <th scope="col">{t('admin.integrations.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {instances.data.map((instance) => (
              <InstanceRow
                key={instance.id}
                instance={instance}
                libraryNames={libraryNames}
                onEdit={() => { edit(instance); }}
                onIssued={issue}
                onDeleted={() => {
                  setIssued((current) => (current?.id === instance.id ? null : current));
                  setEditing((current) => (current !== null && current !== 'new' && current.id === instance.id ? null : current));
                }}
              />
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
