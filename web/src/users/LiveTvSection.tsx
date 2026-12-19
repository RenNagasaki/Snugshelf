import { useTranslation } from 'react-i18next';
import type { UserView } from '../api/client';
import { useServerSettings } from '../pages/settings';
import { Switch } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { usePatchUser } from './api';

/** "May create channels" (M6): the hint says it has no effect while the server lets only admins create channels. */
export function LiveTvSection({ user }: { readonly user: UserView }) {
  const { t } = useTranslation();
  const settings = useServerSettings();
  const adminsOnly = settings.data?.liveTvCreators === 'admins';
  const { patch, error } = usePatchUser(user);
  return (
    <fieldset className="user-section">
      <legend>{t('admin.users.channels.title')}</legend>
      <Switch
        label={t('admin.users.channels.mayCreate')}
        hint={adminsOnly ? t('admin.users.channels.adminsOnly') : undefined}
        checked={user.canCreateChannels}
        onChange={(canCreateChannels) => {
          patch({ canCreateChannels });
        }}
      />
      <ErrorText error={error} />
    </fieldset>
  );
}
