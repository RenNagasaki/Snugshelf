import { useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth, useServices } from '../app/context';
import { playTargetQuery, usePlayTarget, type PlayTarget } from '../item/detail/playTarget';
import type { CardSlotProps, ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { Icon, iconPaths } from '../ui/icons';
import type { ItemDetail } from '../ui/items';
import { isPlayable, PlayButton } from './PlayButton';
import './player.css';

export { isPlayable } from './PlayButton';

/**
 * Primary play button of the detail page (slot `actions` order 5, Feedback J scope 9): icon and text, "Play" or, when
 * the target resumes, "Resume" plus "From start" (`/play/$id?start=0`), on a line of their own above the other actions
 * so the row below sits the same in every state. Movie and episode link to themselves, show and
 * season jump to the target of `GET /items/{id}/play-target` (D122). Signed in only.
 */
export function PlayAction({ item }: ItemSlotProps) {
  return item === undefined ? null : <PlayActionFor item={item} />;
}

function PlayActionFor({ item }: { readonly item: ItemDetail }) {
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  return <PlayActions item={item} />;
}

function PlayActions({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const target = usePlayTarget(item.id).data;
  const resume = target?.resume === true;
  const content = (
    <>
      <Icon d={resume ? iconPaths.resume : iconPaths.play} filled />
      {resume ? t('player.resume') : t('player.play')}
    </>
  );
  return (
    <div className="play-actions">
      {isPlayable(item.kind) ? (
        <Link to="/play/$id" params={{ id: item.id }} className="play-action">
          {content}
        </Link>
      ) : (
        <PlayTargetButton id={item.id} target={target}>
          {content}
        </PlayTargetButton>
      )}
      {resume && (
        <Link to="/play/$id" params={{ id: target.itemId }} search={{ start: 0 }} className="button play-from-start">
          {t('player.fromStart')}
        </Link>
      )}
    </div>
  );
}

/** Show and season: plays the target the button shows, or asks for it when none is loaded (409 stays below). */
function PlayTargetButton({ id, target, children }: { readonly id: string; readonly target: PlayTarget | undefined; readonly children: ReactNode }) {
  const { api } = useServices();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const play = () => {
    setBusy(true);
    setError(null);
    void (async () => {
      try {
        const itemId = (target ?? (await queryClient.query(playTargetQuery(api, id)))).itemId;
        await navigate({ to: '/play/$id', params: { id: itemId } });
      } catch (e) {
        setError(e);
      } finally {
        setBusy(false);
      }
    })();
  };
  return (
    <>
      <button type="button" className="play-action" disabled={busy} onClick={play}>
        {children}
      </button>
      <ErrorText error={error} />
    </>
  );
}

/** Kleiner Abspielen-Knopf auf einer `PosterCard` (Slot `cardActions` order 5, D121). */
export function CardPlayAction({ card }: CardSlotProps) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  const label = t('player.playTitle', { title: card.title });
  return (
    <PlayButton id={card.id} kind={card.kind} icon="play" className="card-action" label={label} size={18} filled tipAlign="start" />
  );
}
