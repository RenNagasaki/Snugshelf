import { createLink } from '@tanstack/react-router';
import { useId, type AnchorHTMLAttributes, type ButtonHTMLAttributes, type InputHTMLAttributes, type Ref } from 'react';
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
    readonly submit?: boolean;
    readonly ref?: Ref<HTMLButtonElement>;
  } & Omit<ButtonHTMLAttributes<HTMLButtonElement>, Reserved | 'type' | 'aria-pressed'>;

export type IconFileInputProps = Pick<Look, 'label' | 'tip' | 'tipAlign'> & {
  readonly icon: IconName;
  readonly ref?: Ref<HTMLInputElement>;
} & Omit<InputHTMLAttributes<HTMLInputElement>, Reserved | 'type' | 'id'>;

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
 * a path of `iconPaths`; only the player passes a raw path as `d`. `pressed` makes it a toggle (`aria-pressed`),
 * `submit` the submit button of its form.
 */
export function IconButton({ label, on, tone, tip, tipAlign, filled, size, className, icon, d, pressed, submit = false, ...rest }: IconButtonProps) {
  const path = icon === undefined ? d : iconPaths[icon];
  return <button {...rest} type={submit ? 'submit' : 'button'} aria-pressed={pressed} {...lookAttributes(path, { label, on, tone, tip, tipAlign, filled, size, className })} />;
}

function IconAnchor({ label, on, tone, tip, tipAlign, filled, size, className, icon, ...rest }: IconAnchorProps) {
  return <a {...rest} {...lookAttributes(iconPaths[icon], { label, on, tone, tip, tipAlign, filled, size, className })} />;
}

/** Router link that shows only an icon, same props as `IconButton` (without `pressed` and `d`). */
export const IconLink = createLink(IconAnchor);

/**
 * File input shown as an icon button: the visually hidden input keeps the focus, the keyboard and the name (`label`),
 * the `<label>` after it shows the icon and the tooltip and opens the picker on click.
 */
export function IconFileInput({ label, tip, tipAlign, icon, ref, ...rest }: IconFileInputProps) {
  const id = useId();
  const { className, 'data-tip': dataTip, 'data-tip-pos': tipPos, 'data-tip-align': align, children } = lookAttributes(iconPaths[icon], { label, tip, tipAlign });
  return (
    <>
      <input {...rest} ref={ref} id={id} type="file" className="sr-only icon-file-input" aria-label={label} />
      <label htmlFor={id} className={className} data-tip={dataTip} data-tip-pos={tipPos} data-tip-align={align}>
        {children}
      </label>
    </>
  );
}
