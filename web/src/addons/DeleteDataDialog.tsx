import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Modal } from '../cleanup/Dialogs';
import { Field } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { JobStatus } from '../ui/jobStatus';
import { useDeleteAddonData } from './api';
import type { AddonView } from './model';
import { PasswordDialog } from './PasswordDialog';

/**
 * "Delete data" of a removed addon: the admin types the addon id and the password, the server queues the job
 * `addon-delete-data`; the dialog then follows that job live.
 */
export function DeleteDataDialog({ addon, name, onClose }: { readonly addon: AddonView; readonly name: string; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const remove = useDeleteAddonData(addon);
  const [typed, setTyped] = useState('');
  const title = t('admin.addons.deleteData.title', { name });
  if (remove.data !== undefined) {
    return (
      <Modal title={title} onClose={onClose}>
        <JobStatus key={remove.data.jobId} id={remove.data.jobId} label={t('jobs.kinds.addon-delete-data')} />
        <div className="actions">
          <IconButton icon="cross" label={t('admin.addons.close')} onClick={onClose} />
        </div>
      </Modal>
    );
  }
  return (
    <PasswordDialog
      title={title}
      submitLabel={t('admin.addons.deleteData.submit')}
      danger
      ready={typed === addon.id}
      busy={remove.isPending}
      error={remove.error}
      onSubmit={(password) => {
        remove.mutate(password);
      }}
      onClose={onClose}
    >
      <p>{t('admin.addons.deleteData.warning')}</p>
      <Field
        label={t('admin.addons.deleteData.typeId', { id: addon.id })}
        autoComplete="off"
        spellCheck={false}
        value={typed}
        onChange={(e) => {
          setTyped(e.target.value);
        }}
      />
    </PasswordDialog>
  );
}
