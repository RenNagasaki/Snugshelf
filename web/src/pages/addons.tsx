import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAddons, useUpdateCheck } from '../addons/api';
import { AddonCard } from '../addons/AddonCard';
import { addonJobKinds, addonsKey, type AddonView } from '../addons/model';
import { InstallDialog } from '../addons/install/InstallDialog';
import { UpdateDialog } from '../addons/install/UpdateDialog';
import { KeysSection } from '../addons/repositories/KeysSection';
import { RepositoriesSection } from '../addons/repositories/RepositoriesSection';
import { RestartBanner } from '../addons/RestartBanner';
import { useServerEvent } from '../app/context';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { JobStatus, useJobEvents } from '../ui/jobStatus';
import { isFinished, type JobView } from '../ui/jobs';
import '../ui/admin.css';
import '../addons/addons.css';
import '../addons/install/install.css';

/**
 * Admin page `/admin/addons` (WP 16): restart banner, install and update check, one card per addon, then the
 * repositories and the trusted keys. "Apply update" of a card opens the `UpdateDialog` of the install area.
 */
export function AdminAddonsPage() {
  const { t } = useTranslation();
  const queries = useQueryClient();
  const addons = useAddons();
  const check = useUpdateCheck();
  const [updating, setUpdating] = useState<AddonView | null>(null);
  const [installing, setInstalling] = useState(false);
  const reload = useCallback(() => void queries.invalidateQueries({ queryKey: addonsKey }), [queries]);
  useJobEvents(
    useCallback(
      (job: JobView) => {
        if (addonJobKinds.has(job.kind) && isFinished(job.state)) reload();
      },
      [reload],
    ),
  );
  useServerEvent('addons-changed', reload);
  const list = addons.data;
  return (
    <section className="addons-page">
      <PageHeader
        title={t('admin.addons.title')}
        lead={t('admin.addons.lead')}
        actions={
          <>
            <button
              type="button"
              onClick={() => {
                setInstalling(true);
              }}
            >
              {t('admin.addons.install.button')}
            </button>
            <button
              type="button"
              disabled={check.isPending}
              onClick={() => {
                check.mutate();
              }}
            >
              {t('admin.addons.checkUpdates')}
            </button>
          </>
        }
      />
      <ErrorText error={addons.error ?? check.error} />
      {check.data !== undefined && <JobStatus key={check.data.jobId} id={check.data.jobId} label={t('jobs.kinds.addon-update-check')} />}
      {list?.restartPending === true && <RestartBanner allowed={list.restartAllowed} />}
      {addons.isPending && <p>{t('admin.addons.loading')}</p>}
      {list?.addons.length === 0 && <p>{t('admin.addons.empty')}</p>}
      <div className="addon-list">
        {list?.addons.map((addon) => (
          <AddonCard key={addon.id} addon={addon} onApplyUpdate={setUpdating} />
        ))}
      </div>
      <RepositoriesSection />
      <KeysSection />
      {installing && (
        <InstallDialog
          onClose={() => {
            setInstalling(false);
          }}
        />
      )}
      {updating !== null && (
        <UpdateDialog
          addon={updating}
          onClose={() => {
            setUpdating(null);
          }}
        />
      )}
    </section>
  );
}
