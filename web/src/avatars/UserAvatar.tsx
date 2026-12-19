import { useState } from 'react';
import { useServices } from '../app/context';
import { imageUrl } from '../ui/items';
import { initials } from './initials';
import { StillImage, useReducedMotion } from './StillImage';
import './avatars.css';

/**
 * A user's avatar (D155): the uploaded picture, else the initials; also the initials when the picture cannot be
 * loaded. Under `prefers-reduced-motion` an animation shows its first frame. Decorative, the name is told elsewhere.
 */
export function UserAvatar({
  name,
  avatarUrl,
  className,
}: {
  readonly name: string;
  readonly avatarUrl?: string | null | undefined;
  readonly className?: string;
}) {
  const { baseUrl } = useServices();
  const still = useReducedMotion();
  const [failed, setFailed] = useState<string | null>(null);
  const src = avatarUrl === undefined || avatarUrl === null || avatarUrl === '' ? null : imageUrl(baseUrl, avatarUrl);
  const classes = `user-avatar${className === undefined ? '' : ` ${className}`}`;
  if (src === null || failed === src) {
    return (
      <span aria-hidden="true" className={classes} data-avatar="initials">
        {initials(name)}
      </span>
    );
  }
  const fail = () => {
    setFailed(src);
  };
  return (
    <span aria-hidden="true" className={classes} data-avatar="image">
      {still ? (
        <StillImage src={src} className="user-avatar-image" onError={fail} />
      ) : (
        <img src={src} alt="" className="user-avatar-image" onError={fail} />
      )}
    </span>
  );
}
