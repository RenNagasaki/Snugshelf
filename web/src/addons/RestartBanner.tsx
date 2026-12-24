import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Notice } from '../ui/forms';
import { useRestartServer } from './api';
import { PasswordDialog } from './PasswordDialog';

/**
 * Shown while a change waits for the next start. With `Server:AllowRestart` (`allowed`) the admin restarts from here
 * with the password (`POST /admin/restart`), otherwise the banner says to restart the container.
 */
export function RestartBanner({ allowed }: { readonly allowed: boolean }) {
  const { t } = useTranslation();
  const restart = useRestartServer();
  const [asking, setAsking] = useState(false);
  if (restart.isSuccess) return <Notice>{t('admin.addons.restart.started')}</Notice>;
  return (
    <div className="notice addon-restart" role="status">
      <p>{t(allowed ? 'admin.addons.restart.pending' : 'admin.addons.restart.pendingManual')}</p>
      {allowed && (
        <button
          type="button"
          className="danger"
          onClick={() => {
            setAsking(true);
          }}
        >
          {t('admin.addons.restart.button')}
        </button>
      )}
      {asking && (
        <PasswordDialog
          title={t('admin.addons.restart.title')}
          submitLabel={t('admin.addons.restart.submit')}
          danger
          busy={restart.isPending}
          error={restart.error}
          onSubmit={(password) => {
            restart.mutate(password);
          }}
          onClose={() => {
            setAsking(false);
            restart.reset();
          }}
        >
          <p>{t('admin.addons.restart.question')}</p>
        </PasswordDialog>
      )}
    </div>
  );
}
