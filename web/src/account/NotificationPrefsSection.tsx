import { useTranslation } from 'react-i18next';
import { useNotificationPrefs, useSaveNotificationPrefs } from '../notifications/api';
import { isNotificationKind, type NotificationPrefs } from '../notifications/model';
import { Switch } from '../ui/blocks';
import { ErrorText } from '../ui/forms';

/** Label of a switch: the WebUI text of a core kind, else the server's label (addon kinds), else the kind itself. */
export function prefLabel(prefs: Pick<NotificationPrefs, 'switches'>, kind: string, core: (kind: string) => string): string {
  if (isNotificationKind(kind)) return core(kind);
  return prefs.switches?.find((s) => s.kind === kind)?.label ?? kind;
}

/**
 * Notification switches on `/account` (D155): one per registered kind (`kinds`, core kinds and addon kinds), saved at
 * once, live across the own devices.
 */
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
      {kinds.map((kind) => (
        <Switch
          key={kind}
          label={prefLabel(prefs.data, kind, (core) => t(`notifications.prefs.kinds.${core}`))}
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
