import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Modal } from '../../cleanup/Dialogs';
import { IconButton } from '../../ui/IconButton';
import { addonName, type AddonView } from '../model';
import { useInspectUpdate } from './api';
import { InspectionStep } from './InspectionStep';
import { Refusal } from './Refusal';

/**
 * "Apply update" of an addon card (opened by the addons page): inspects the found update with
 * `POST /addons/{id}/update` once on open, then shows the same inspection and commit as an install.
 */
export function UpdateDialog({ addon, onClose }: { readonly addon: AddonView; readonly onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const inspect = useInspectUpdate(addon.id);
  const started = useRef(false);
  const { mutate } = inspect;
  useEffect(() => {
    // StrictMode runs the effect twice; a second POST would stage the package twice.
    if (started.current) return;
    started.current = true;
    mutate();
  }, [mutate]);
  if (inspect.data !== undefined) return <InspectionStep inspection={inspect.data} onClose={onClose} />;
  return (
    <Modal title={t('admin.addons.install.updateChecking', { name: addonName(addon, i18n.language) })} onClose={onClose}>
      {inspect.isError ? <Refusal error={inspect.error} /> : <p role="status">{t('admin.addons.install.checking')}</p>}
      <div className="actions">
        <IconButton icon="cross" label={t('actions.cancel')} onClick={onClose} />
      </div>
    </Modal>
  );
}
