import { useEffect, useId, useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import type { ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import type { ItemDetail } from '../ui/items';
import { ListBones, Skeleton } from '../ui/Skeleton';
import { useCollectionActions, useLibraryCollections } from './api';
import './collections.css';

/** Most characters of a collection name (`Collection.MaxNameLength`). */
export const maxCollectionName = 300;

/**
 * Menu "add to collection" (D155 (k)): the manual collections of the library the user may change (with a tick when the
 * one title is already in it) and a form for a new personal one. With one title a click on a ticked collection takes it
 * out again; with several (grid selection) a click only adds. Escape and a click outside close it.
 */
export function AddToCollectionMenu({
  libraryId,
  itemIds,
  label,
  onDone,
}: {
  readonly libraryId: string;
  readonly itemIds: readonly string[];
  readonly label: string;
  readonly onDone?: () => void;
}) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const [done, setDone] = useState<string | null>(null);
  const box = useRef<HTMLDivElement>(null);
  const id = useId();
  const single = itemIds.length === 1 ? itemIds[0] : undefined;
  const collections = useLibraryCollections(libraryId, single, open);
  const actions = useCollectionActions();
  const error = actions.change.error ?? actions.create.error;
  const editable = (collections.data ?? []).filter((c) => c.kind === 'manual' && c.canEdit);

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

  const finish = (message: string) => {
    setDone(message);
    setOpen(false);
    onDone?.();
  };
  const create = (event: SyntheticEvent) => {
    event.preventDefault();
    const trimmed = name.trim();
    if (trimmed === '') return;
    actions.create.mutate(
      { libraryId, name: trimmed, kind: 'manual', itemIds: [...itemIds] },
      {
        onSuccess: (view) => {
          setName('');
          finish(t('collections.add.added', { count: itemIds.length, collection: view.name }));
        },
      },
    );
  };
  return (
    <div
      ref={box}
      className="collection-add"
      onKeyDown={(event) => {
        if (event.key === 'Escape') setOpen(false);
      }}
    >
      <IconButton
        icon="collection"
        label={label}
        disabled={itemIds.length === 0}
        aria-expanded={open}
        aria-controls={`${id}-menu`}
        onClick={() => {
          setDone(null);
          setOpen((o) => !o);
        }}
      />
      {open && (
        <div id={`${id}-menu`} className="collection-menu" role="group" aria-label={label}>
          {collections.isPending && (
            <Skeleton>
              <ListBones rows={3} />
            </Skeleton>
          )}
          {collections.isError && <ErrorText error={collections.error} />}
          {collections.isSuccess && editable.length === 0 && <p>{t('collections.add.none')}</p>}
          {editable.length > 0 && (
            <ul>
              {editable.map((c) => {
                const contains = single !== undefined && c.containsItem === true;
                return (
                  <li key={c.id}>
                    <button
                      type="button"
                      aria-pressed={single === undefined ? undefined : contains}
                      disabled={actions.change.isPending}
                      onClick={() => {
                        const change = contains ? { id: c.id, remove: [...itemIds] } : { id: c.id, add: [...itemIds] };
                        actions.change.mutate(change, {
                          onSuccess: () => {
                            finish(
                              contains
                                ? t('collections.add.removed', { collection: c.name })
                                : t('collections.add.added', { count: itemIds.length, collection: c.name }),
                            );
                          },
                        });
                      }}
                    >
                      {c.name}
                      {!c.shared && <span className="collection-personal">{t('collections.personal')}</span>}
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
          <form onSubmit={create} className="collection-new">
            <label htmlFor={`${id}-name`}>{t('collections.add.newName')}</label>
            <input id={`${id}-name`} value={name} maxLength={maxCollectionName} onChange={(e) => { setName(e.target.value); }} />
            <IconButton
              icon="plus"
              label={t('collections.add.create')}
              disabled={actions.create.isPending || name.trim() === ''}
              onClick={create}
            />
          </form>
          <ErrorText error={error} />
        </div>
      )}
      {done !== null && (
        <p role="status" className="collection-done">
          {done}
        </p>
      )}
    </div>
  );
}

/** Button on the detail page (slot `actions` order 40): movies and series of a library, signed in (guests get 403 on create). */
export function AddToCollectionButton({ item }: ItemSlotProps) {
  return item === undefined || (item.kind !== 'movie' && item.kind !== 'show') ? null : <AddToCollectionFor item={item} />;
}

function AddToCollectionFor({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  return <AddToCollectionMenu libraryId={item.libraryId} itemIds={[item.id]} label={t('collections.add.titleOf', { title: item.title })} />;
}
