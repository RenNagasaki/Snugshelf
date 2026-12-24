import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Modal } from '../../cleanup/Dialogs';
import { IconButton } from '../../ui/IconButton';
import { Contributions } from '../Contributions';
import { addonName, sourceHref } from '../model';
import { PasswordDialog } from '../PasswordDialog';
import { useCommitInstall } from './api';
import { inspectionTrust, type AddonCommitted, type AddonInspection } from './model';
import { Refusal } from './Refusal';

function TrustLine({ inspection }: { readonly inspection: AddonInspection }) {
  const { t } = useTranslation();
  const trust = inspectionTrust(inspection);
  switch (trust.kind) {
    case 'signedBy':
      return <>{t('admin.addons.install.trust.signedBy', { key: trust.key })}</>;
    case 'unknownKey':
      return <>{t('admin.addons.install.trust.unknownKey', { fingerprint: trust.fingerprint })}</>;
    case 'unsigned':
      return <>{t('admin.addons.install.trust.unsigned')}</>;
  }
}

function KindLine({ inspection }: { readonly inspection: AddonInspection }) {
  const { t } = useTranslation();
  return (
    <>
      <p>{t(`admin.addons.install.kind.${inspection.kind}`, { version: inspection.version, installed: inspection.installedVersion ?? '' })}</p>
      {inspection.kind === 'pending' && inspection.pendingVersion !== null && (
        <p>{t('admin.addons.install.replacesPending', { version: inspection.pendingVersion })}</p>
      )}
    </>
  );
}

/**
 * What a checked package is (WP 16, ADDONS.md 8): the full-rights warning, what the install does, the package facts,
 * the signature line and the contributions.
 */
export function InspectionView({ inspection }: { readonly inspection: AddonInspection }) {
  const { t, i18n } = useTranslation();
  const none = t('admin.addons.none');
  const href = sourceHref(inspection.source);
  const description = addonName({ id: '', names: inspection.descriptions }, i18n.language);
  return (
    <div className="addon-inspection">
      <p className="addon-warning">{t('admin.addons.install.warning')}</p>
      <KindLine inspection={inspection} />
      {description !== '' && <p>{description}</p>}
      <dl className="addon-facts" aria-label={t('admin.addons.install.facts')}>
        <div>
          <dt>{t('admin.addons.facts.id')}</dt>
          <dd>
            <code>{inspection.addonId}</code>
          </dd>
        </div>
        <div>
          <dt>{t('admin.addons.facts.version')}</dt>
          <dd>{inspection.version}</dd>
        </div>
        <div>
          <dt>{t('admin.addons.facts.publisher')}</dt>
          <dd>{inspection.publisher ?? none}</dd>
        </div>
        <div>
          <dt>{t('admin.addons.facts.license')}</dt>
          <dd>{inspection.license ?? none}</dd>
        </div>
        <div>
          <dt>{t('admin.addons.facts.source')}</dt>
          <dd>
            {href === null ? (
              (inspection.source ?? none)
            ) : (
              <a href={href} target="_blank" rel="noreferrer">
                {inspection.source}
              </a>
            )}
          </dd>
        </div>
        <div>
          <dt>{t('admin.addons.install.from')}</dt>
          <dd>{t(`admin.addons.install.packageSource.${inspection.packageSource}`, { label: inspection.sourceLabel })}</dd>
        </div>
        <div>
          <dt>{t('admin.addons.facts.trust')}</dt>
          <dd>
            <TrustLine inspection={inspection} />
          </dd>
        </div>
      </dl>
      <Contributions contributes={inspection.contributes} />
    </div>
  );
}

function Committed({ committed, name, onClose }: { readonly committed: AddonCommitted; readonly name: string; readonly onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <Modal title={t('admin.addons.install.doneTitle', { name })} onClose={onClose}>
      <p role="status">
        {t(committed.awaitingConfirmation ? 'admin.addons.install.doneAwaiting' : `admin.addons.install.done.${committed.kind}`, {
          name,
          version: committed.version,
        })}
      </p>
      <div className="actions">
        <IconButton icon="cross" label={t('admin.addons.close')} onClick={onClose} />
      </div>
    </Modal>
  );
}

/**
 * The inspection of a staged package with its commit (`POST /addons/install`): password and, for an unsigned package,
 * the explicit checkbox; then the outcome. Install and update share it.
 */
export function InspectionStep({ inspection, onClose }: { readonly inspection: AddonInspection; readonly onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const commit = useCommitInstall();
  const [confirmUnsigned, setConfirmUnsigned] = useState(false);
  const unsigned = inspection.trust === 'unsigned';
  const name = addonName({ id: inspection.addonId, names: inspection.names }, i18n.language);
  if (commit.data !== undefined) return <Committed committed={commit.data} name={name} onClose={onClose} />;
  const update = inspection.kind === 'pending';
  return (
    <PasswordDialog
      title={t(update ? 'admin.addons.install.updateTitle' : 'admin.addons.install.title', { name, version: inspection.version })}
      submitLabel={t(update ? 'admin.addons.install.submitUpdate' : 'admin.addons.install.submit')}
      ready={!unsigned || confirmUnsigned}
      busy={commit.isPending}
      error={null}
      onSubmit={(password) => {
        commit.mutate({ token: inspection.token, confirmUnsigned: unsigned && confirmUnsigned, password });
      }}
      onClose={onClose}
    >
      <InspectionView inspection={inspection} />
      {unsigned && (
        <label className="choice">
          <input
            type="checkbox"
            checked={confirmUnsigned}
            onChange={(e) => {
              setConfirmUnsigned(e.target.checked);
            }}
          />
          {t('admin.addons.install.confirmUnsigned')}
        </label>
      )}
      <Refusal error={commit.error} />
    </PasswordDialog>
  );
}
