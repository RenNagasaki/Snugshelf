import { createLink } from '@tanstack/react-router';
import type { AnchorHTMLAttributes, ButtonHTMLAttributes, Ref } from 'react';
import { Icon, iconPaths, type IconName } from './icons';

type Look = {
  readonly label: string;
  readonly on?: boolean | undefined;
  readonly tone?: 'danger' | undefined;
  readonly tip?: 'above' | 'below' | undefined;
  readonly tipAlign?: 'start' | 'end' | undefined;
  readonly filled?: boolean | undefined;
  readonly size?: number | undefined;
  readonly className?: string | undefined;
};

type Reserved = 'children' | 'aria-label' | 'title' | 'className';

export type IconButtonProps = Look &
  ({ readonly icon: IconName; readonly d?: never } | { readonly d: string; readonly icon?: never }) & {
    readonly pressed?: boolean;
    readonly ref?: Ref<HTMLButtonElement>;
  } & Omit<ButtonHTMLAttributes<HTMLButtonElement>, Reserved | 'type' | 'aria-pressed'>;

export type IconAnchorProps = Look & { readonly icon: IconName; readonly ref?: Ref<HTMLAnchorElement> } & Omit<AnchorHTMLAttributes<HTMLAnchorElement>, Reserved>;

function lookAttributes(path: string, { label, on = false, tone, tip = 'above', tipAlign, filled = false, size = 22, className }: Look) {
  return {
    className: ['icon-button', tone === 'danger' ? 'danger' : '', on ? 'is-on' : '', className ?? ''].filter((c) => c !== '').join(' '),
    'aria-label': label,
    'data-tip': label,
    'data-tip-pos': tip === 'below' ? 'below' : undefined,
    'data-tip-align': tipAlign,
    children: <Icon d={path} size={size} filled={filled} />,
  };
}

/**
 * Button that shows only an icon (D153): `label` is the accessible name and the visible tooltip at once. `icon` names
 * a path of `iconPaths`; only the player passes a raw path as `d`. `pressed` makes it a toggle (`aria-pressed`).
 */
export function IconButton({ label, on, tone, tip, tipAlign, filled, size, className, icon, d, pressed, ...rest }: IconButtonProps) {
  const path = icon === undefined ? d : iconPaths[icon];
  return <button {...rest} type="button" aria-pressed={pressed} {...lookAttributes(path, { label, on, tone, tip, tipAlign, filled, size, className })} />;
}

function IconAnchor({ label, on, tone, tip, tipAlign, filled, size, className, icon, ...rest }: IconAnchorProps) {
  return <a {...rest} {...lookAttributes(iconPaths[icon], { label, on, tone, tip, tipAlign, filled, size, className })} />;
}

/** Router link that shows only an icon, same props as `IconButton` (without `pressed` and `d`). */
export const IconLink = createLink(IconAnchor);
