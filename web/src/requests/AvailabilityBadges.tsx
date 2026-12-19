import { useTranslation } from 'react-i18next';
import { Tag, type TagTone } from '../ui/blocks';
import { availabilityBadges, badgeKey, type Availability, type AvailabilityBadge } from './model';

const tones: Record<AvailabilityBadge['state'], TagTone> = { available: 'ok', partial: 'info', requested: 'info', downloading: 'live' };

export function useBadgeText(): (badge: AvailabilityBadge) => string {
  const { t } = useTranslation();
  return (badge) => (badge.percent === null ? t(badgeKey(badge)) : t(`${badgeKey(badge)}Percent`, { percent: badge.percent }));
}

/** State per quality of a title (available, partly, requested, downloading); nothing for `none`. */
export function AvailabilityBadges({ availability }: { readonly availability: Availability | null | undefined }) {
  const text = useBadgeText();
  const badges = availabilityBadges(availability);
  if (badges.length === 0) return null;
  return (
    <span className="request-badges">
      {badges.map((badge) => (
        <Tag key={badge.quality} tone={tones[badge.state]}>
          {text(badge)}
        </Tag>
      ))}
    </span>
  );
}
