import type { ItemDetail } from '../ui/items';
import { useEffect, useId, useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import type { CardSlotProps, ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { usePlaylistActions, usePlaylists } from './api';
import './playlists.css';
import { ListBones, Skeleton } from '../ui/Skeleton';

/**
 * Menü „Zur Playlist hinzufügen“ (D123): vorhandene Playlists als Knöpfe, darunter eine neue anlegen. Serie und Staffel
 * fügt der Server als Folgen ein. Escape und ein Klick daneben schließen, die Rückmeldung steht als Status da.
 */
function AddToPlaylistMenu({ itemId, title, compact }: { readonly itemId: string; readonly title: string; readonly compact: boolean }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const [done, setDone] = useState<string | null>(null);
  const box = useRef<HTMLDivElement>(null);
  const id = useId();
  const playlists = usePlaylists(open);
  const actions = usePlaylistActions();
  const error = actions.add.error ?? actions.create.error;

  useEffect(() => {
    if (!open) return;
    const onDown = (event: MouseEvent) => {
      if (box.current !== null && !box.current.contains(event.target as Node)) setOpen(false);
    };
    document.addEventListener('mousedown', onDown);
    return () => {
      document.removeEventListener('mousedown', onDown);
    };
  }, [open]);

  const added = (playlistName: string) => {
    setDone(t('playlists.added', { title, playlist: playlistName }));
    setOpen(false);
  };
  const create = (event: SyntheticEvent) => {
    event.preventDefault();
    const trimmed = name.trim();
    if (trimmed === '') return;
    actions.create.mutate(
      { name: trimmed, itemIds: [itemId] },
      {
        onSuccess: (view) => {
          setName('');
          added(view.name);
        },
      },
    );
  };
  const label = t('playlists.addTitle', { title });
  return (
    <div
      ref={box}
      className="playlist-add"
      onKeyDown={(event) => {
        if (event.key === 'Escape') setOpen(false);
      }}
    >
      <IconButton
        icon="playlist"
        className={compact ? 'card-action' : undefined}
        size={compact ? 20 : 22}
        label={compact ? label : t('playlists.add')}
        tipAlign={compact ? 'end' : undefined}
        aria-expanded={open}
        aria-controls={`${id}-menu`}
        onClick={() => {
          setDone(null);
          setOpen((o) => !o);
        }}
      />
      {open && (
        <div id={`${id}-menu`} className="playlist-menu" role="group" aria-label={label}>
          {playlists.isPending && (
            <Skeleton>
              <ListBones rows={3} />
            </Skeleton>
          )}
          {playlists.isError && <ErrorText error={playlists.error} />}
          {playlists.data !== undefined && playlists.data.length > 0 && (
            <ul>
              {playlists.data.map((p) => (
                <li key={p.id}>
                  <button
                    type="button"
                    disabled={actions.add.isPending}
                    onClick={() => {
                      actions.add.mutate({ id: p.id, itemIds: [itemId] }, { onSuccess: () => { added(p.name); } });
                    }}
                  >
                    {p.name}
                  </button>
                </li>
              ))}
            </ul>
          )}
          <form onSubmit={create} className="playlist-new">
            <label htmlFor={`${id}-name`}>{t('playlists.newName')}</label>
            <input id={`${id}-name`} value={name} maxLength={100} onChange={(e) => { setName(e.target.value); }} />
            <IconButton icon="plus" label={t('playlists.create')} submit disabled={actions.create.isPending || name.trim() === ''} />
          </form>
          <ErrorText error={error} />
        </div>
      )}
      {done !== null && (
        <p role="status" className="playlist-done">
          {done}
        </p>
      )}
    </div>
  );
}

/** Knopf auf der Detailseite (Slot `actions` order 15). */
export function PlaylistAction({ item }: ItemSlotProps) {
  return item === undefined ? null : <PlaylistActionFor item={item} />;
}

function PlaylistActionFor({ item }: { readonly item: ItemDetail }) {
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  return <AddToPlaylistMenu itemId={item.id} title={item.title} compact={false} />;
}

/** Schnellknopf auf einer `PosterCard` (Slot `cardActions` order 20). */
export function CardPlaylistAction({ card }: CardSlotProps) {
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  return <AddToPlaylistMenu itemId={card.id} title={card.title} compact />;
}
