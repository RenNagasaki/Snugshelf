import { useNavigate } from '@tanstack/react-router';
import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap, type UserView } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { useUserAction } from './api';
import { IconButton } from '../ui/IconButton';

/** Delete in two steps with the choice to purge the watch history instead of anonymizing it; back to the list after. */
export function DeleteUserSection({ user }: { readonly user: UserView }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const navigate = useNavigate();
  const headingId = useId();
  const action = useUserAction();
  const [confirming, setConfirming] = useState(false);
  const [purgeHistory, setPurgeHistory] = useState(false);
  const remove = () => {
    action.run(async () => {
      const result = await api.DELETE('/api/v1/users/{id}', { params: { path: { id: user.id }, query: { purgeHistory } } });
      if (!result.response.ok) unwrap(result);
      await navigate({ to: '/admin/users' });
    });
  };
  return (
    <section className="user-section card user-danger" aria-labelledby={headingId}>
      <h3 id={headingId}>{t('admin.users.detail.delete')}</h3>
      {confirming ? (
        <div className="confirm">
          <label className="choice">
            <input type="checkbox" checked={purgeHistory} onChange={(e) => { setPurgeHistory(e.target.checked); }} />
            {t('admin.users.purgeHistory')}
          </label>
          <button type="button" className="danger" onClick={remove} disabled={action.pending}>
            {t('admin.users.confirmDelete', { name: user.name })}
          </button>
          <IconButton icon="cross" label={t('actions.cancel')} onClick={() => { setConfirming(false); setPurgeHistory(false); }} />
        </div>
      ) : (
        <IconButton icon="trash" label={t('admin.users.delete')} tone="danger" onClick={() => { setConfirming(true); }} />
      )}
      <ErrorText error={action.error} />
    </section>
  );
}
