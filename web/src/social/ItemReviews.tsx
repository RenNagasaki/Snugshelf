import { useId, useState, type ReactNode, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import { UserAvatar } from '../avatars/UserAvatar';
import type { ItemSlotProps } from '../item/slots';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText } from '../ui/forms';
import { formatDay } from '../ui/format';
import { IconButton } from '../ui/IconButton';
import type { ItemDetail } from '../ui/items';
import { useReviewActions, useReviews, type Review } from './api';
import { ContentActions } from './ContentActions';
import { maxReviewLength, reviewStars } from './model';
import './social.css';

/**
 * Reviews of a movie or show on the shelf, slot `panels` (D155 (f)): list newest first, the own editor, deletion, and
 * report and block on foreign reviews (VIEWS.md 8.2).
 */
export const ItemReviews: (props: ItemSlotProps) => ReactNode = ({ item }) => {
  if (item === undefined || (item.kind !== 'movie' && item.kind !== 'show')) return null;
  return <ReviewsPanel item={item} />;
};

function ReviewsPanel({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const auth = useAuth();
  const reviews = useReviews(item.id);
  const [editing, setEditing] = useState(false);
  const headingId = useId();
  if (auth.status !== 'signedIn') return null;
  const items = reviews.data?.items ?? [];
  const own = items.find((r) => r.author.id === auth.userId);
  const canWrite = reviews.data?.canWrite ?? false;
  return (
    <section className="reviews" aria-labelledby={headingId}>
      <div className="reviews-head">
        <h3 id={headingId}>{t('social.reviews.title')}</h3>
        {canWrite && own === undefined && !editing && (
          <IconButton
            icon="plus"
            label={t('social.reviews.write')}
            onClick={() => {
              setEditing(true);
            }}
          />
        )}
      </div>
      <ErrorText error={reviews.error} />
      {editing && (
        <ReviewEditor
          itemId={item.id}
          initial={own?.text ?? ''}
          onDone={() => {
            setEditing(false);
          }}
        />
      )}
      {reviews.isSuccess && items.length === 0 && !editing && <p className="hint">{t('social.reviews.empty')}</p>}
      {items.length > 0 && (
        <ul className="review-list">
          {items.map((review) => (
            <ReviewRow
              key={review.id}
              itemId={item.id}
              review={review}
              mine={review.author.id === auth.userId}
              admin={auth.role === 'admin'}
              hidden={editing && review.author.id === auth.userId}
              onEdit={() => {
                setEditing(true);
              }}
            />
          ))}
        </ul>
      )}
    </section>
  );
}

function ReviewRow({
  itemId,
  review,
  mine,
  admin,
  hidden,
  onEdit,
}: {
  readonly itemId: string;
  readonly review: Review;
  readonly mine: boolean;
  readonly admin: boolean;
  readonly hidden: boolean;
  readonly onEdit: () => void;
}) {
  const { t, i18n } = useTranslation();
  const { removeOwn, removeAny } = useReviewActions(itemId);
  if (hidden) return null;
  const stars = reviewStars(review.rating);
  const edited = review.updatedAt !== review.createdAt;
  return (
    <li className="review">
      <UserAvatar name={review.author.name} avatarUrl={review.author.avatarUrl} className="review-avatar" />
      <div className="review-body">
        <p className="review-meta">
          <span className="review-author">{review.author.name}</span>
          {stars !== null && (
            <span className="review-stars" role="img" aria-label={t('social.reviews.stars', { count: stars })}>
              {'★'.repeat(stars)}
              {'☆'.repeat(5 - stars)}
            </span>
          )}
          <time dateTime={review.createdAt}>{formatDay(review.createdAt, i18n.language)}</time>
          {edited && <span className="hint">{t('social.reviews.edited')}</span>}
        </p>
        <p className="review-text">{review.text}</p>
        {!mine && <ContentActions target={{ kind: 'review', id: review.id }} authorId={review.author.id} authorName={review.author.name} />}
        <ErrorText error={removeOwn.error ?? removeAny.error} />
      </div>
      {(mine || admin) && (
        <div className="review-actions">
          {mine && <IconButton icon="edit" label={t('social.reviews.edit')} tipAlign="end" onClick={onEdit} />}
          <ConfirmButton
            icon="trash"
            text={mine ? t('social.reviews.delete') : t('social.reviews.deleteOther', { name: review.author.name })}
            confirmLabel={t('social.reviews.deleteConfirm')}
            busy={removeOwn.isPending || removeAny.isPending}
            tipAlign="end"
            onConfirm={() => {
              if (mine) removeOwn.mutate();
              else removeAny.mutate(review.id);
            }}
          />
        </div>
      )}
    </li>
  );
}

function ReviewEditor({ itemId, initial, onDone }: { readonly itemId: string; readonly initial: string; readonly onDone: () => void }) {
  const { t } = useTranslation();
  const { save } = useReviewActions(itemId);
  const [text, setText] = useState(initial);
  const fieldId = useId();
  const counterId = useId();
  const length = text.trim().length;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    save.mutate(text, { onSuccess: onDone });
  };
  return (
    <form className="review-editor" onSubmit={submit}>
      <label htmlFor={fieldId}>{t('social.reviews.label')}</label>
      <textarea
        id={fieldId}
        value={text}
        rows={5}
        maxLength={maxReviewLength + 200}
        aria-describedby={counterId}
        onChange={(e) => {
          setText(e.target.value);
        }}
      />
      <p id={counterId} className={length > maxReviewLength ? 'hint is-over' : 'hint'}>
        {t('social.reviews.counter', { count: length, max: maxReviewLength })}
      </p>
      <ErrorText error={save.error} />
      <div className="actions">
        <IconButton icon="save" label={t('social.reviews.save')} submit disabled={save.isPending || length === 0 || length > maxReviewLength} />
        <IconButton icon="cross" label={t('social.reviews.cancel')} onClick={onDone} />
      </div>
    </form>
  );
}
