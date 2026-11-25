import type { ComponentType } from 'react';
import { useTranslation } from 'react-i18next';
import type { ItemSlotProps } from '../item/slots';
import { formatDay } from '../ui/format';

/**
 * Slot `banner` der Detailseite (M4 Welle 0c): „wird am … gelöscht“ aus `item.cleanup` (`CleanupBadge`), dazu ob der
 * User das Item behält oder ein Admin-Schutz besteht. Regelnamen nur für Admins (der Server liefert sie nur dann).
 */
export function CleanupBanner({ item }: ItemSlotProps) {
  const { t, i18n } = useTranslation();
  const badge = item.cleanup;
  if (badge == null || badge.deleteAt == null) return null;
  const rules = badge.ruleNames ?? [];
  return (
    <p className="cleanup-banner" role="status">
      {t('cleanup.banner.deleteAt', { date: formatDay(badge.deleteAt, i18n.language) })}
      {badge.keptByMe && ` ${t('cleanup.banner.keptByMe')}`}
      {badge.locked && ` ${t('cleanup.banner.locked')}`}
      {rules.length > 0 && ` ${t('cleanup.banner.rules', { rules: rules.join(', ') })}`}
    </p>
  );
}

/**
 * Slot `actions`: Behalten-Schalter (`POST/DELETE /items/{id}/keep`). Stub bis `m4-web` (der Server antwortet bis
 * `m4-candidates` mit 501), rendert nichts.
 */
export const KeepAction: ComponentType<ItemSlotProps> = () => null;
