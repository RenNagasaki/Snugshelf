import { useTranslation } from 'react-i18next';
import { useDeleteLogo, useSetLogo } from '../avatars/api';
import { AvatarUpload } from '../avatars/AvatarUpload';
import { logoAspect } from '../avatars/crop';
import { ServerLogo } from '../avatars/ServerLogo';
import { useAppearance } from '../ui/appearance';

/** Server logo (D155): replaces the mark top left and on the sign-in page at once, outside the draft. */
export function LogoSection() {
  const { t } = useTranslation();
  const appearance = useAppearance();
  const upload = useSetLogo();
  const remove = useDeleteLogo();
  const logoUrl = appearance.data?.logoUrl ?? null;
  return (
    <section className="appearance-card" aria-labelledby="appearance-logo">
      <h3 id="appearance-logo">{t('admin.appearance.logo.title')}</h3>
      <p>{t('admin.appearance.logo.text')}</p>
      <AvatarUpload
        preview={
          <span className="logo-preview">
            <ServerLogo />
          </span>
        }
        hasImage={logoUrl !== null}
        aspect={logoAspect}
        texts={{
          choose: t('admin.appearance.logo.choose'),
          cropTitle: t('admin.appearance.logo.cropTitle'),
          remove: t('admin.appearance.logo.remove'),
          removeQuestion: t('admin.appearance.logo.removeQuestion'),
          hint: t('admin.appearance.logo.hint'),
        }}
        upload={upload}
        remove={remove}
      />
    </section>
  );
}
