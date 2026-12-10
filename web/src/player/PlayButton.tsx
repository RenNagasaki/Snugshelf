import { Link, useNavigate } from '@tanstack/react-router';
import { useState, type ReactNode } from 'react';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { IconButton, IconLink } from '../ui/IconButton';
import type { IconName } from '../ui/icons';
import type { ItemDetail } from '../ui/items';
import './player.css';

/** Direkt abspielbar sind Filme und Episoden; Serie und Staffel fragen erst das Ziel ab (D122). */
export function isPlayable(kind: ItemDetail['kind']): boolean {
  return kind === 'movie' || kind === 'episode';
}

interface Target {
  readonly id: string;
  readonly kind: ItemDetail['kind'];
  /** Playlist, deren nächster Eintrag nach dem Ende folgt (D123). */
  readonly playlist?: string;
}

interface TextLook {
  readonly className: string;
  readonly label?: string;
  readonly children: ReactNode;
  readonly icon?: never;
}

/** Icon mode (card actions, D153): `label` is the name and the tooltip. */
interface IconLook {
  readonly icon: IconName;
  readonly label: string;
  readonly className?: string;
  readonly size?: number;
  readonly filled?: boolean;
  readonly tipAlign?: 'start' | 'end';
  readonly children?: never;
}

export type PlayButtonProps = Target & (TextLook | IconLook);

/**
 * „Abspielen“ für jede Art (D122): Film und Episode als Link auf `/play/$id`, Serie und Staffel als Knopf, der
 * `GET /items/{id}/play-target` fragt (erste ungesehene Folge) und dorthin springt. Fehler (`item.nothing_to_play`)
 * stehen darunter.
 */
export function PlayButton(props: PlayButtonProps) {
  const { id, kind, playlist } = props;
  const { api } = useServices();
  const navigate = useNavigate();
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const search = playlist === undefined ? {} : { playlist };
  const look = props.icon === undefined ? null : { icon: props.icon, label: props.label, className: props.className, size: props.size, filled: props.filled, tipAlign: props.tipAlign };
  if (isPlayable(kind))
    return look === null ? (
      <Link to="/play/$id" params={{ id }} search={search} className={props.className} aria-label={props.label}>
        {props.children}
      </Link>
    ) : (
      <IconLink to="/play/$id" params={{ id }} search={search} {...look} />
    );
  const play = () => {
    setBusy(true);
    setError(null);
    void (async () => {
      try {
        const target = unwrap(await api.GET('/api/v1/items/{id}/play-target', { params: { path: { id } } }));
        await navigate({ to: '/play/$id', params: { id: target.itemId }, search });
      } catch (e) {
        setError(e);
      } finally {
        setBusy(false);
      }
    })();
  };
  return (
    <>
      {look === null ? (
        <button type="button" className={props.className} aria-label={props.label} disabled={busy} onClick={play}>
          {props.children}
        </button>
      ) : (
        <IconButton {...look} disabled={busy} onClick={play} />
      )}
      <ErrorText error={error} />
    </>
  );
}
