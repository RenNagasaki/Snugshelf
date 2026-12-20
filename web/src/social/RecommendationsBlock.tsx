import { Link } from '@tanstack/react-router';
import { useId, useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { UserAvatar } from '../avatars/UserAvatar';
import { handleRowKey, rovingLinks } from '../browse/keyboard';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { Image, PosterFallback } from '../ui/Image';
import { imageUrl, useDrawableItems } from '../ui/items';
import { useDismissRecommendation, useRecommendations, type Recommendation } from './api';
import { ContentActions } from './ContentActions';
import '../browse/browse.css';
import './social.css';

/** For you block "Empfohlen für dich" (D155 (g)): open recommendations to the signed-in user, hidden when there are none. */
export function RecommendationsBlock() {
  return <RecommendationRow />;
}

/** The same row for one library (its Regal tab): only titles whose visible item stands in that library. */
export function RecommendationRow({ libraryId }: { readonly libraryId?: string }) {
  const { t } = useTranslation();
  const list = useRecommendations(libraryId);
  const dismiss = useDismissRecommendation();
  const row = useRef<HTMLUListElement>(null);
  const [active, setActive] = useState(0);
  const headingId = useId();
  const items = useDrawableItems(list.data) ?? [];
  const index = Math.min(active, Math.max(0, items.length - 1));
  useLayoutEffect(() => {
    rovingLinks(row.current, index);
  });
  if (list.isError) return <ErrorText error={list.error} />;
  if (items.length === 0) return null;
  return (
    <section className="hub recommendations" aria-labelledby={headingId}>
      <div className="hub-head">
        <h2 id={headingId}>{t('social.recommendations.title')}</h2>
      </div>
      <ErrorText error={dismiss.error} />
      <ul
        ref={row}
        className="hub-row recommendation-row"
        aria-labelledby={headingId}
        onKeyDown={(event) => {
          const next = handleRowKey(event);
          if (next !== null) setActive(next);
        }}
      >
        {items.map((recommendation) => (
          <li key={recommendation.id} className="hub-cell">
            <RecommendationCard
              recommendation={recommendation}
              busy={dismiss.isPending}
              onDismiss={() => {
                dismiss.mutate(recommendation.id);
              }}
            />
          </li>
        ))}
      </ul>
    </section>
  );
}

function RecommendationCard({ recommendation, busy, onDismiss }: { readonly recommendation: Recommendation; readonly busy: boolean; readonly onDismiss: () => void }) {
  const { t } = useTranslation();
  const { baseUrl } = useServices();
  const { item, title: discover, from, note } = recommendation;
  const title = item?.title ?? discover?.title ?? t('social.recommendations.unknownTitle');
  const poster =
    item !== null ? (
      <Image image={item.poster} alt="" fallbackTitle={item.title} />
    ) : discover !== null && discover.posterUrl !== null ? (
      <img className="recommendation-poster" src={imageUrl(baseUrl, discover.posterUrl)} alt="" loading="lazy" />
    ) : (
      <PosterFallback title={title} className="recommendation-poster" />
    );
  const label = (
    <>
      <span className="poster-media">{poster}</span>
      <span className="poster-title">{title}</span>
    </>
  );
  return (
    <article className="poster-card recommendation-card" aria-label={title}>
      {item !== null ? (
        <Link to="/item/$id" params={{ id: item.id }} className="poster-link">
          {label}
        </Link>
      ) : (
        <Link to="/discover/$kind/$catalogueId" params={{ kind: recommendation.kind, catalogueId: recommendation.catalogueId }} className="poster-link">
          {label}
        </Link>
      )}
      <p className="recommendation-from">
        <UserAvatar name={from.name} avatarUrl={from.avatarUrl} className="recommendation-avatar" />
        <span>{t('social.recommendations.from', { name: from.name })}</span>
      </p>
      {note !== null && <p className="recommendation-note">{note}</p>}
      <ContentActions target={{ kind: 'recommendation', id: recommendation.id }} authorId={from.id} authorName={from.name} />
      <IconButton
        icon="cross"
        className="card-action recommendation-dismiss"
        size={20}
        label={t('social.recommendations.dismiss', { title })}
        tipAlign="end"
        disabled={busy}
        onClick={onDismiss}
      />
    </article>
  );
}
