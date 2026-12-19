import { IconButton as SharedIconButton } from '../ui/IconButton';
import type { IconName } from '../ui/icons';

export type PlayerIconButtonProps = {
  readonly label: string;
  readonly onClick: () => void;
  readonly pressed?: boolean | undefined;
  readonly tip?: 'above' | 'below' | undefined;
  readonly tipAlign?: 'start' | 'end' | undefined;
} & ({ readonly d: string; readonly icon?: never } | { readonly icon: IconName; readonly d?: never });

/** A player control over the shared `ui/IconButton` with the `player-icon` look; the player alone passes raw paths. */
export function IconButton({ label, d, icon, onClick, pressed, tip, tipAlign }: PlayerIconButtonProps) {
  const path = icon === undefined ? { d } : { icon };
  return <SharedIconButton className="player-icon" {...path} label={label} tip={tip} tipAlign={tipAlign} onClick={onClick} {...(pressed === undefined ? {} : { pressed })} />;
}
