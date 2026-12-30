import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { isAddonOff } from '../api/problem';
import { useServices } from '../app/context';
import { arrInstancesKey, instanceKind, useArrInstances, useReloadWhenArrOff, type ArrInstanceView } from '../integrations/arrInstances';
import { InstanceForm } from '../integrations/InstanceForm';
import { TargetBadges } from '../integrations/TargetEditor';
import { defaultWarnings, targetBadges } from '../integrations/targets';
import { TestButton, TestResult, useConnectionTest } from '../integrations/TestResult';
import { WebhookPanel, type IssuedSecret } from '../integrations/WebhookPanel';
import { YouTubeSettingsCard } from '../integrations/YouTubeSettings';
import { PageHeader, Tag } from '../ui/blocks';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText, Notice } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import '../ui/admin.css';
import './integrations.css';

function InstanceCard({
  instance,
  onEdit,
  onIssued,
  onDeleted,
}: {
  readonly instance: ArrInstanceView;
  readonly onEdit: () => void;
  readonly onIssued: (issued: IssuedSecret) => void;
  readonly onDeleted: () => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const headingId = useId();
  const test = useConnectionTest(instance.id);
  const path = { params: { path: { id: instance.id } } };
  const onRenewError = useReloadWhenArrOff();
  const renew = useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/integrations/arr/{id}/webhook-secret', path)),
    onSuccess: async (renewed) => {
      onIssued({ id: instance.id, name: instance.name, secret: renewed.webhookSecret });
      await queries.invalidateQueries({ queryKey: arrInstancesKey });
    },
    onError: onRenewError,
  });
  const remove = useMutation({
    mutationFn: async () => {
      unwrap(await api.DELETE('/api/v1/integrations/arr/{id}', path));
    },
    onSuccess: onDeleted,
    onSettled: () => queries.invalidateQueries({ queryKey: arrInstancesKey }),
  });
  const badges = targetBadges(instance.targets);
  return (
    <article className="card arr-card" aria-labelledby={headingId}>
      <div className="arr-card-head">
        <h3 id={headingId}>{instance.name}</h3>
        <span>{t(`admin.integrations.kinds.${instanceKind(instance)}`)}</span>
        {badges.length === 0 ? <Tag tone="warn">{t('admin.integrations.noTargetsBadge')}</Tag> : <TargetBadges badges={badges} />}
      </div>
      <p>
        <code>{instance.baseUrl}</code>
      </p>
      {instance.targets.length > 0 && (
        <ul className="plain-list arr-card-targets" aria-label={t('admin.integrations.targets.title')}>
          {instance.targets.map((target) => (
            <li key={target.id}>
              {target.name}{' '}
              <TargetBadges badges={[{ quality: target.is4K ? '4k' : 'standard', isDefault: target.isDefault }]} />
            </li>
          ))}
        </ul>
      )}
      <div className="actions">
        <IconButton
          icon="edit"
          tipAlign="start"
          label={t('admin.integrations.editFor', { name: instance.name })}
          onClick={() => {
            test.reset();
            onEdit();
          }}
        />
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
          icon="trash"
          text={t('admin.integrations.delete')}
          label={t('admin.integrations.deleteFor', { name: instance.name })}
          confirmLabel={t('admin.integrations.confirmDelete', { name: instance.name })}
          busy={remove.isPending}
          onConfirm={() => { remove.mutate(); }}
        />
      </div>
      <ErrorText error={renew.error ?? remove.error} />
      <TestResult result={test.data} error={test.error} />
    </article>
  );
}

/** Banners for kinds whose requests have no default target (warning) or no 4K default while 4K targets exist (info). */
function DefaultBanners({ instances }: { readonly instances: readonly ArrInstanceView[] }) {
  const { t } = useTranslation();
  return (
    <>
      {defaultWarnings(instances).map((w) => (
        <p key={`${w.kind}-${w.quality}`} className={`arr-banner ${w.severity}`} role={w.severity === 'warning' ? 'alert' : 'status'}>
          {t(w.quality === 'standard' ? 'admin.integrations.banners.noDefault' : 'admin.integrations.banners.no4kDefault', {
            kind: t(`admin.integrations.kinds.${w.kind}`),
          })}
        </p>
      ))}
    </>
  );
}

/** Admin page `/admin/integrations`: Sonarr/Radarr instances, connection test, webhook secret (D20); YouTube credentials (D155 (i)). */
export function AdminIntegrationsPage() {
  const { t } = useTranslation();
  const instances = useArrInstances();
  const [editing, setEditing] = useState<ArrInstanceView | 'new' | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  // The plaintext secret lives only here: the server never returns it again.
  const [issued, setIssued] = useState<IssuedSecret | null>(null);
  const off = isAddonOff(instances.failureReason);
  const edit = (target: ArrInstanceView | 'new') => {
    setSaved(null);
    setEditing(target);
  };
  const issue = (next: IssuedSecret) => {
    setSaved(null);
    setIssued(next);
  };
  const add = (
    <IconButton icon="plus" label={t('admin.integrations.add')} onClick={() => { edit('new'); }} />
  );
  return (
    <section className="integrations-page">
      <PageHeader title={t('admin.integrations.title')} lead={t('admin.integrations.lead')} />
      {off ? (
        <div className="card">
          <p>{t('admin.integrations.off')}</p>
        </div>
      ) : editing === null ? (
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
      {!off && saved !== null && <Notice>{t('admin.integrations.saved', { name: saved })}</Notice>}
      {issued !== null && <WebhookPanel key={issued.secret} issued={issued} onDone={() => { setIssued(null); }} />}
      {!off && <ErrorText error={instances.error} />}
      {!off && instances.data?.length === 0 && <p>{t('admin.integrations.none')}</p>}
      {!off && instances.data !== undefined && instances.data.length > 0 && (
        <>
          <DefaultBanners instances={instances.data} />
          <div className="arr-cards">
            {instances.data.map((instance) => (
              <InstanceCard
                key={instance.id}
                instance={instance}
                onEdit={() => { edit(instance); }}
                onIssued={issue}
                onDeleted={() => {
                  setIssued((current) => (current?.id === instance.id ? null : current));
                  setEditing((current) => (current !== null && current !== 'new' && current.id === instance.id ? null : current));
                }}
              />
            ))}
          </div>
        </>
      )}
      <YouTubeSettingsCard />
    </section>
  );
}
