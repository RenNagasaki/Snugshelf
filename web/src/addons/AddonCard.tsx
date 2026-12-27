import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Switch, Tag } from '../ui/blocks';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { useAddonCommand } from './api';
import { Contributions } from './Contributions';
import { DeleteDataDialog } from './DeleteDataDialog';
import { addonName, canConfirm, canDeleteData, canRemove, sourceHref, statusTone, type AddonStatus, type AddonView } from './model';
import { PasswordDialog } from './PasswordDialog';

/** The versions a confirmation covers: the installed one while its status waits, the pending one while it waits. */
function waitingVersions(addon: AddonView): string[] {
  const versions = addon.status === 'awaitingConfirmation' ? [addon.version] : [];
  if (addon.pendingVersion !== null && addon.pendingAwaitingConfirmation) versions.push(addon.pendingVersion);
  return versions;
}

function StatusTag({ status }: { readonly status: AddonStatus }) {
  const { t } = useTranslation();
  const tone = statusTone(status);
  const text = t(`admin.addons.status.${status}`);
  return tone === undefined ? <Tag>{text}</Tag> : <Tag tone={tone}>{text}</Tag>;
}

function Facts({ addon }: { readonly addon: AddonView }) {
  const { t } = useTranslation();
  const href = sourceHref(addon.source);
  const none = t('admin.addons.none');
  return (
    <dl className="addon-facts">
      <div>
        <dt>{t('admin.addons.facts.id')}</dt>
        <dd>
          <code>{addon.id}</code>
        </dd>
      </div>
      <div>
        <dt>{t('admin.addons.facts.version')}</dt>
        <dd>{addon.version}</dd>
      </div>
      <div>
        <dt>{t('admin.addons.facts.publisher')}</dt>
        <dd>{addon.publisher ?? none}</dd>
      </div>
      <div>
        <dt>{t('admin.addons.facts.license')}</dt>
        <dd>{addon.license ?? none}</dd>
      </div>
      <div>
        <dt>{t('admin.addons.facts.source')}</dt>
        <dd>
          {href === null ? (addon.source ?? none) : (
            <a href={href} target="_blank" rel="noreferrer">
              {addon.source}
            </a>
          )}
        </dd>
      </div>
      <div>
        <dt>{t('admin.addons.facts.trust')}</dt>
        <dd>
          {addon.trust === 'signed' && addon.keyFingerprint !== null
            ? t('admin.addons.trust.signedBy', { fingerprint: addon.keyFingerprint })
            : t(`admin.addons.trust.${addon.trust}`)}
        </dd>
      </div>
      <div>
        <dt>{t('admin.addons.facts.contract')}</dt>
        <dd>{addon.contract ?? none}</dd>
      </div>
    </dl>
  );
}

/**
 * One installed addon (`GET /addons` row): status, trust, facts, contributions, reason, pending version, found update
 * and removal, with the actions the row allows. A first-party addon carries the "Built-in" tag and only the switch
 * (and "Delete data" once retired). `onApplyUpdate` opens the update inspection.
 */
export function AddonCard({ addon, onApplyUpdate }: { readonly addon: AddonView; readonly onApplyUpdate: (addon: AddonView) => void }) {
  const { t, i18n } = useTranslation();
  const headingId = useId();
  const command = useAddonCommand();
  const [dialog, setDialog] = useState<'confirm' | 'deleteData' | null>(null);
  const name = addonName(addon, i18n.language);
  const closeDialog = () => {
    setDialog(null);
    command.reset();
  };
  const present = addon.status !== 'missing';
  return (
    <article className="card addon-card" aria-labelledby={headingId}>
      <div className="addon-card-head">
        <h3 id={headingId}>{name}</h3>
        <StatusTag status={addon.status} />
        {addon.firstParty && <Tag title={t('admin.addons.firstPartyHint')}>{t('admin.addons.firstPartyTag')}</Tag>}
        <Tag tone={addon.trust === 'signed' ? 'ok' : 'warn'}>{t(`admin.addons.trust.${addon.trust}`)}</Tag>
        {addon.removePending && <Tag tone="warn">{t('admin.addons.removePendingTag')}</Tag>}
        {addon.restartPending && <Tag tone="info">{t('admin.addons.restartPendingTag')}</Tag>}
      </div>
      {addon.reason !== null && <p className="addon-reason">{t('admin.addons.reason', { reason: addon.reason })}</p>}
      <Facts addon={addon} />
      <Contributions contributes={addon.contributes} />
      {addon.pendingVersion !== null && (
        <p>
          {t(addon.pendingAwaitingConfirmation ? 'admin.addons.pendingAwaiting' : 'admin.addons.pending', {
            version: addon.pendingVersion,
            trust: t(`admin.addons.trust.${addon.pendingTrust ?? 'unsigned'}`),
          })}
        </p>
      )}
      {addon.update !== null && <p>{t('admin.addons.updateAvailable', { version: addon.update.version })}</p>}
      {addon.removePending && <p>{t('admin.addons.removePending')}</p>}
      {present && !addon.removePending && (
        <Switch
          label={t('admin.addons.enabled')}
          checked={addon.enabled}
          disabled={command.isPending}
          onChange={(enabled) => {
            command.mutate({ action: enabled ? 'enable' : 'disable', id: addon.id });
          }}
        />
      )}
      {dialog === null && <ErrorText error={command.error} />}
      <div className="actions">
        {canConfirm(addon) && (
          <button
            type="button"
            onClick={() => {
              command.reset();
              setDialog('confirm');
            }}
          >
            {t('admin.addons.confirm.button')}
          </button>
        )}
        {addon.update !== null && !addon.removePending && (
          <button
            type="button"
            onClick={() => {
              onApplyUpdate(addon);
            }}
          >
            {t('admin.addons.applyUpdate', { version: addon.update.version })}
          </button>
        )}
        {addon.removePending && !addon.firstParty ? (
          <IconButton
            icon="restore"
            label={t('admin.addons.undoRemovalFor', { name })}
            disabled={command.isPending}
            onClick={() => {
              command.mutate({ action: 'undoRemoval', id: addon.id });
            }}
          />
        ) : (
          canRemove(addon) && (
            <ConfirmButton
              icon="trash"
              text={t('admin.addons.remove')}
              label={t('admin.addons.removeFor', { name })}
              question={t('admin.addons.removeQuestion')}
              confirmLabel={t('admin.addons.removeConfirm')}
              busy={command.isPending}
              onConfirm={() => {
                command.mutate({ action: 'remove', id: addon.id });
              }}
            />
          )
        )}
        {canDeleteData(addon) && (
          <button
            type="button"
            className="danger"
            onClick={() => {
              setDialog('deleteData');
            }}
          >
            {t('admin.addons.deleteData.button')}
          </button>
        )}
      </div>
      {dialog === 'confirm' && (
        <PasswordDialog
          title={t('admin.addons.confirm.title', { name })}
          submitLabel={t('admin.addons.confirm.submit')}
          busy={command.isPending}
          error={command.error}
          onSubmit={(password) => {
            command.mutate({ action: 'confirm', id: addon.id, password }, { onSuccess: closeDialog });
          }}
          onClose={closeDialog}
        >
          <p className="notice">{t('admin.addons.confirm.warning')}</p>
          <p>{t('admin.addons.confirm.versions', { versions: waitingVersions(addon).join(', ') })}</p>
        </PasswordDialog>
      )}
      {dialog === 'deleteData' && <DeleteDataDialog addon={addon} name={name} onClose={closeDialog} />}
    </article>
  );
}
