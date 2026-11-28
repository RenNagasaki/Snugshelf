import { Link, useNavigate } from '@tanstack/react-router';
import { useState, type ReactNode } from 'react';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import type { ItemDetail } from '../ui/items';
import './player.css';

/** Direkt abspielbar sind Filme und Episoden; Serie und Staffel fragen erst das Ziel ab (D122). */
export function isPlayable(kind: ItemDetail['kind']): boolean {
  return kind === 'movie' || kind === 'episode';
}

export interface PlayButtonProps {
  readonly id: string;
  readonly kind: ItemDetail['kind'];
  readonly className: string;
  readonly label?: string;
  readonly children: ReactNode;
  /** Playlist, deren nächster Eintrag nach dem Ende folgt (D123). */
  readonly playlist?: string;
}

/**
 * „Abspielen“ für jede Art (D122): Film und Episode als Link auf `/play/$id`, Serie und Staffel als Knopf, der
 * `GET /items/{id}/play-target` fragt (erste ungesehene Folge) und dorthin springt. Fehler (`item.nothing_to_play`)
 * stehen darunter.
 */
export function PlayButton({ id, kind, className, label, children, playlist }: PlayButtonProps) {
  const { api } = useServices();
  const navigate = useNavigate();
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const search = playlist === undefined ? {} : { playlist };
  if (isPlayable(kind))
    return (
      <Link to="/play/$id" params={{ id }} search={search} className={className} aria-label={label}>
        {children}
      </Link>
    );
  return (
    <>
      <button
        type="button"
        className={className}
        aria-label={label}
        disabled={busy}
        onClick={() => {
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
        }}
      >
        {children}
      </button>
      <ErrorText error={error} />
    </>
  );
}
