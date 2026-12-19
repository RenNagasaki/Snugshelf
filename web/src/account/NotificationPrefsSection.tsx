import { useTranslation } from 'react-i18next';
import { useNotificationPrefs, useSaveNotificationPrefs } from '../notifications/api';
import { isNotificationKind } from '../notifications/model';
import { Switch } from '../ui/blocks';
import { ErrorText } from '../ui/forms';

/** Notification switches on `/account` (D155): one per kind, saved at once, live across the own devices. */
export function NotificationPrefsSection() {
  const { t } = useTranslation();
  const prefs = useNotificationPrefs();
  const save = useSaveNotificationPrefs();
  if (prefs.data === undefined) return prefs.error === null ? null : <ErrorText error={prefs.error} />;
  const { off, kinds } = prefs.data;
  return (
    <div className="card">
      <h3>{t('notifications.prefs.title')}</h3>
      <p className="hint">{t('notifications.prefs.hint')}</p>
      {kinds.filter(isNotificationKind).map((kind) => (
        <Switch
          key={kind}
          label={t(`notifications.prefs.kinds.${kind}`)}
          checked={!off.includes(kind)}
          onChange={(on) => {
            save.mutate(on ? off.filter((k) => k !== kind) : [...off, kind]);
          }}
        />
      ))}
      <ErrorText error={save.error} />
    </div>
  );
}
