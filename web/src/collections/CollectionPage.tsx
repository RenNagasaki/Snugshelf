import { Link, useNavigate } from '@tanstack/react-router';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/problem';
import { PageHeader } from '../ui/blocks';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText } from '../ui/forms';
import { IconButton, IconLink } from '../ui/IconButton';
import { useDrawableItems } from '../ui/items';
import { PosterCard } from '../ui/PosterCard';
import { PosterGridBones, Skeleton, TitleBones } from '../ui/Skeleton';
import { maxCollectionName } from './AddToCollectionButton';
import { moveId, useCollection, useCollectionActions, type CollectionView } from './api';
import { CollectionMarks } from './CollectionList';
import { FilterSummary } from './FilterSummary';
import './collections.css';

function Rename({ collection }: { readonly collection: CollectionView }) {
  const { t } = useTranslation();
  const actions = useCollectionActions();
  const [name, setName] = useState(collection.name);
  const save = () => {
    const trimmed = name.trim();
    if (trimmed !== '' && trimmed !== collection.name) actions.rename.mutate({ id: collection.id, name: trimmed });
  };
  return (
    <form
      className="collection-rename"
      onSubmit={(event) => {
        event.preventDefault();
        save();
      }}
    >
      <label htmlFor="collection-rename">{t('collections.page.rename')}</label>
      <input id="collection-rename" value={name} maxLength={maxCollectionName} onChange={(e) => { setName(e.target.value); }} />
      <IconButton icon="save" label={t('collections.page.save')} submit disabled={actions.rename.isPending || name.trim() === ''} />
      <ErrorText error={actions.rename.error} />
    </form>
  );
}

/**
 * One collection `/collections/$id` (D155 (k)): titles the user sees in the collection's order, page by page. Manual
 * collections the user may change get up/down and take-out per title; editable ones a rename form and a two-step
 * delete. TMDB/NFO collections are read-only, smart ones show their saved filter. Unknown or hidden: not-found state.
 */
export const CollectionPage: (props: { readonly id: string }) => ReactNode = ({ id }) => {
  const { t } = useTranslation();
  const collection = useCollection(id);
  const drawable = useDrawableItems(collection.data);
  const actions = useCollectionActions();
  const navigate = useNavigate();
  if (collection.isPending)
    return (
      <Skeleton>
        <TitleBones />
        <PosterGridBones />
      </Skeleton>
    );
  if (collection.isError) {
    const missing = collection.error instanceof ApiError && collection.error.problem.code === 'collection.not_found';
    return missing ? (
      <section className="collection-page" aria-labelledby="collection-title">
        <PageHeader id="collection-title" title={t('collections.page.notFound')} lead={t('collections.page.notFoundLead')} />
        <Link to="/">{t('collections.page.home')}</Link>
      </section>
    ) : (
      <ErrorText error={collection.error} />
    );
  }
  const first = drawable?.pages[0];
  if (first === undefined) return null;
  const view = first.collection;
  const cards = drawable?.pages.flatMap((p) => p.items) ?? [];
  // Moving needs every id of the order; a title of a library this WebUI does not draw is missing from `cards`.
  const arrangeable = view.kind === 'manual' && view.canEdit && drawable === collection.data;
  const complete = !collection.hasNextPage;
  const ids = cards.map((c) => c.id);
  const error = actions.change.error ?? actions.destroy.error;
  return (
    <section className="collection-page" aria-labelledby="collection-title">
      {view.libraryId !== null && (
        <IconLink to="/library/$id" params={{ id: view.libraryId }} className="back-link" icon="back" label={t('collections.page.back')} tipAlign="start" />
      )}
      <PageHeader id="collection-title" title={view.name} lead={t('collections.count', { count: Number(view.itemCount) })} />
      <CollectionMarks collection={view} />
      {view.kind === 'provider' && <p className="hint">{t('collections.page.readOnly')}</p>}
      {view.filter != null && <FilterSummary filter={view.filter} libraryId={view.libraryId} />}
      {view.canEdit && (
        <div className="collection-edit">
          <Rename key={view.name} collection={view} />
          <ConfirmButton
            icon="trash"
            text={t('collections.page.delete')}
            question={t('collections.page.deleteQuestion', { name: view.name })}
            confirmLabel={t('collections.page.deleteConfirm')}
            busy={actions.destroy.isPending}
            onConfirm={() => {
              actions.destroy.mutate(view.id, {
                onSuccess: () => void (view.libraryId === null ? navigate({ to: '/' }) : navigate({ to: '/library/$id', params: { id: view.libraryId } })),
              });
            }}
          />
        </div>
      )}
      <ErrorText error={error} />
      {cards.length === 0 ? (
        <p>{view.kind === 'manual' ? t('collections.page.emptyManual') : t('collections.page.empty')}</p>
      ) : (
        <ol className="collection-items" aria-label={t('collections.page.items', { name: view.name })}>
          {cards.map((card, i) => (
            <li key={card.id} className="collection-item">
              <PosterCard card={card} />
              {arrangeable && (
                <span className="collection-item-actions">
                  <IconButton
                    icon="up"
                    label={t('collections.page.up', { title: card.title })}
                    disabled={i === 0 || !complete || actions.change.isPending}
                    onClick={() => {
                      actions.change.mutate({ id: view.id, order: moveId(ids, card.id, -1) });
                    }}
                  />
                  <IconButton
                    icon="down"
                    label={t('collections.page.down', { title: card.title })}
                    disabled={i === ids.length - 1 || !complete || actions.change.isPending}
                    onClick={() => {
                      actions.change.mutate({ id: view.id, order: moveId(ids, card.id, 1) });
                    }}
                  />
                  <IconButton
                    icon="cross"
                    tipAlign="end"
                    label={t('collections.page.remove', { title: card.title })}
                    disabled={actions.change.isPending}
                    onClick={() => {
                      actions.change.mutate({ id: view.id, remove: [card.id] });
                    }}
                  />
                </span>
              )}
            </li>
          ))}
        </ol>
      )}
      {collection.hasNextPage && (
        <IconButton icon="chevronDown" label={t('collections.page.more')} disabled={collection.isFetchingNextPage} onClick={() => void collection.fetchNextPage()} />
      )}
    </section>
  );
};
