import { useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { useServices } from '../app/context';
import { playTargetQuery } from '../item/detail/playTarget';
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

/** Icon button (D153): `label` is the name and the tooltip. */
interface IconLook {
  readonly icon: IconName;
  readonly label: string;
  readonly className?: string;
  readonly size?: number;
  readonly filled?: boolean;
  readonly tipAlign?: 'start' | 'end';
}

export type PlayButtonProps = Target & IconLook;

/**
 * „Abspielen“ für jede Art (D122): Film und Episode als Link auf `/play/$id`, Serie und Staffel als Knopf, der
 * `GET /items/{id}/play-target` fragt (erste ungesehene Folge) und dorthin springt. Fehler (`item.nothing_to_play`)
 * stehen darunter.
 */
export function PlayButton(props: PlayButtonProps) {
  const { id, kind, playlist } = props;
  const { api } = useServices();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const search = playlist === undefined ? {} : { playlist };
  const look = { icon: props.icon, label: props.label, className: props.className, size: props.size, filled: props.filled, tipAlign: props.tipAlign };
  if (isPlayable(kind)) return <IconLink to="/play/$id" params={{ id }} search={search} {...look} />;
  const play = () => {
    setBusy(true);
    setError(null);
    void (async () => {
      try {
        const target = await queryClient.query(playTargetQuery(api, id));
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
      <IconButton {...look} disabled={busy} onClick={play} />
      <ErrorText error={error} />
    </>
  );
}
