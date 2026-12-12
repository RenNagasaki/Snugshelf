import { useTranslation } from 'react-i18next';
import { useDeleteOwnAvatar, useSetOwnAvatar } from '../avatars/api';
import { AvatarUpload } from '../avatars/AvatarUpload';
import { squareAspect } from '../avatars/crop';
import { UserAvatar } from '../avatars/UserAvatar';
import { Card } from '../ui/blocks';
import { useMe } from '../ui/me';

/** Account › own profile picture (D155): square crop, an animated GIF stays animated; deleting brings back the initials. */
export function AvatarSection() {
  const { t } = useTranslation();
  const me = useMe();
  const upload = useSetOwnAvatar();
  const remove = useDeleteOwnAvatar();
  if (me.data === undefined) return null;
  const avatarUrl = me.data.avatarUrl ?? null;
  return (
    <Card title={t('avatars.title')}>
      <AvatarUpload
        preview={<UserAvatar name={me.data.name} avatarUrl={avatarUrl} className="user-avatar-large" />}
        hasImage={avatarUrl !== null}
        aspect={squareAspect}
        texts={{
          choose: t('avatars.choose'),
          cropTitle: t('avatars.crop.title'),
          remove: t('avatars.remove'),
          removeQuestion: t('avatars.removeQuestion'),
          hint: t('avatars.hint'),
        }}
        upload={upload}
        remove={remove}
      />
    </Card>
  );
}
