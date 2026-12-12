import { Link, useNavigate } from '@tanstack/react-router';
import { useEffect, useId, useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import { Tag } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { Image } from '../ui/Image';
import { ListBones, Skeleton } from '../ui/Skeleton';
import { maxCollectionName } from './AddToCollectionButton';
import { useCollectionActions, useLibraryCollections, type CollectionView, type SmartCollectionFilter } from './api';
import { FilterSummary } from './FilterSummary';
import './collections.css';

/** Kind and audience of a collection as marks: TMDB/NFO, manual or smart; shared or personal. */
export function CollectionMarks({ collection }: { readonly collection: Pick<CollectionView, 'kind' | 'shared'> }) {
  const { t } = useTranslation();
  return (
    <span className="collection-marks">
      <Tag>{t(`collections.kinds.${collection.kind}`)}</Tag>
      {collection.kind !== 'tmdb' && (collection.shared ? <Tag tone="info">{t('collections.shared')}</Tag> : <Tag>{t('collections.personal')}</Tag>)}
    </span>
  );
}

/**
 * Collections of a library for the Kollektionen tab (D155 (k)): TMDB/NFO, shared and the user's own personal ones, by
 * name, each with up to four posters and the number of titles the user sees. The button opens `CreateCollectionDialog`.
 */
export function CollectionList({ libraryId }: { readonly libraryId: string }) {
  const { t } = useTranslation();
  const collections = useLibraryCollections(libraryId);
  const [creating, setCreating] = useState(false);
  return (
    <section className="collection-list" aria-label={t('collections.list.label')}>
      <div className="actions">
        <IconButton icon="plus" label={t('collections.create.open')} aria-haspopup="dialog" onClick={() => { setCreating(true); }} />
      </div>
      {creating && <CreateCollectionDialog libraryId={libraryId} onClose={() => { setCreating(false); }} />}
      {collections.isPending && (
        <Skeleton>
          <ListBones />
        </Skeleton>
      )}
      {collections.isError && <ErrorText error={collections.error} />}
      {collections.data?.length === 0 && <p>{t('collections.list.empty')}</p>}
      {collections.data !== undefined && collections.data.length > 0 && (
        <ul className="collection-cards">
          {collections.data.map((c) => (
            <li key={c.id} className="collection-card">
              <Link to="/collections/$id" params={{ id: c.id }} className="collection-link">
                <span className="collection-posters" aria-hidden="true">
                  {c.preview.map((card) => (
                    <Image key={card.id} image={card.poster} alt="" fallbackTitle={card.title} sizes="6rem" />
                  ))}
                </span>
                <span className="collection-name">{c.name}</span>
              </Link>
              <span className="collection-count">{t('collections.count', { count: Number(c.itemCount) })}</span>
              <CollectionMarks collection={c} />
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/**
 * Create a collection as a modal `<dialog>`: name, for admins "shared with everyone of the library". Without `filter`
 * it becomes a manual collection, with `filter` (the grid's "save filter as collection") a smart one. On success it
 * opens the new collection.
 */
export function CreateCollectionDialog({
  libraryId,
  filter,
  onClose: closed,
}: {
  readonly libraryId: string;
  readonly filter?: SmartCollectionFilter;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation();
  const auth = useAuth();
  const navigate = useNavigate();
  const actions = useCollectionActions();
  const dialog = useRef<HTMLDialogElement>(null);
  const id = useId();
  const [name, setName] = useState('');
  const [shared, setShared] = useState(false);
  const admin = auth.status === 'signedIn' && auth.role === 'admin';
  const onClose = () => {
    const element = dialog.current;
    if (element?.open === true && typeof element.close === 'function') element.close();
    closed();
  };
  useEffect(() => {
    const element = dialog.current;
    if (element === null) return;
    // jsdom has no showModal: only set it open there.
    if (typeof element.showModal === 'function') element.showModal();
    else element.setAttribute('open', '');
    return () => {
      if (element.open && typeof element.close === 'function') element.close();
    };
  }, []);
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    const trimmed = name.trim();
    if (trimmed === '') return;
    actions.create.mutate(
      { libraryId, name: trimmed, kind: filter === undefined ? 'manual' : 'smart', shared, ...(filter === undefined ? {} : { filter }) },
      {
        onSuccess: (view) => {
          onClose();
          void navigate({ to: '/collections/$id', params: { id: view.id } });
        },
      },
    );
  };
  return (
    <dialog
      ref={dialog}
      className="collection-dialog"
      aria-labelledby={`${id}-title`}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
    >
      <form onSubmit={submit}>
        <h2 id={`${id}-title`}>{filter === undefined ? t('collections.create.title') : t('collections.create.smartTitle')}</h2>
        {filter !== undefined && (
          <>
            <p className="hint">{t('collections.create.smartHint')}</p>
            <FilterSummary filter={filter} libraryId={libraryId} />
          </>
        )}
        <label htmlFor={`${id}-name`}>{t('collections.create.name')}</label>
        <input id={`${id}-name`} value={name} required maxLength={maxCollectionName} onChange={(e) => { setName(e.target.value); }} />
        {admin && (
          <label className="collection-shared">
            <input type="checkbox" checked={shared} onChange={(e) => { setShared(e.target.checked); }} />
            {t('collections.create.shared')}
          </label>
        )}
        <ErrorText error={actions.create.error} />
        <div className="actions">
          <IconButton icon="plus" tip="below" label={t('collections.create.submit')} disabled={actions.create.isPending || name.trim() === ''} onClick={submit} />
          <IconButton icon="cross" tip="below" label={t('actions.cancel')} onClick={onClose} />
        </div>
      </form>
    </dialog>
  );
}
