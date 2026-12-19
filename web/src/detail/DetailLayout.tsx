import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { components } from '../api/schema.gen';
import { Gallery } from '../discover/Gallery';
import { Trailers } from '../discover/Trailers';
import type { DiscoverImage, DiscoverVideo } from '../discover/discover';
import { useItemSlots, type ItemSlotProps } from '../item/slots';
import { PageBackdrop, type BackdropSource } from '../ui/PageBackdrop';
import { PersonCard } from '../ui/PersonCard';
import '../item/detail/detail.css';
import '../discover/discover.css';

export interface DetailFact {
  readonly label: string;
  readonly value: ReactNode;
}

export interface DetailPerson {
  readonly personId: string;
  readonly name: string;
  readonly kind: components['schemas']['CreditKind'];
  readonly role: string | null;
  readonly photoUrl: string | null;
}

export interface DetailLayoutProps {
  /** `item` for library items, `discover` for TMDB titles; also the class of the page. */
  readonly variant: 'item' | 'discover';
  readonly slotProps: ItemSlotProps;
  /** Breadcrumbs or the back link. */
  readonly nav: ReactNode;
  readonly backdrop: BackdropSource | null;
  readonly poster: ReactNode;
  readonly eyebrow: string;
  readonly title: string;
  readonly originalTitle: string | null;
  readonly facts: readonly DetailFact[];
  readonly tagline?: string | null | undefined;
  readonly summary: string | null;
  /** Under the summary, before the actions (request status of a Discover title). */
  readonly status?: ReactNode;
  /** Page actions before the slot actions (watchlist of a Discover title). */
  readonly actions?: ReactNode;
  /** Under the actions (error of a page action). */
  readonly afterActions?: ReactNode;
  readonly trailers: readonly DiscoverVideo[];
  readonly trailerThumb: string | null;
  readonly gallery: readonly DiscoverImage[];
  readonly cast: readonly DetailPerson[];
  readonly crew: readonly DetailPerson[];
  readonly seasons?: ReactNode;
  /** Page-specific sections (versions of a library item). */
  readonly sections?: ReactNode;
  readonly footer?: ReactNode;
  /** Registrations without own markup (theme music). */
  readonly extras?: ReactNode;
}

/**
 * One detail page for library items and Discover titles (D155 (11)): hero (backdrop, poster, title, facts, summary,
 * actions), trailers, gallery, cast and crew, seasons and the page sections. Renders the item slots `banner` (above),
 * `actions` (after the page actions) and `panels` (at the end) for both kinds with the same `ItemSlotProps`; a slot that
 * needs a library item renders nothing without one.
 */
export function DetailLayout(props: DetailLayoutProps) {
  const { t } = useTranslation();
  const { actions, panels, banner } = useItemSlots();
  const { slotProps } = props;
  const slotActions = actions.map((entry) => <entry.Component key={entry.order} {...slotProps} />);
  return (
    <>
      {banner.map((entry) => (
        <entry.Component key={entry.order} {...slotProps} />
      ))}
      <article className={props.variant === 'discover' ? 'item-page discover-detail' : 'item-page'}>
        {props.nav}
        <PageBackdrop image={props.backdrop} />
        {props.extras}
        <div className="item-head">
          {props.poster}
          <div className="item-main">
            <p className="eyebrow">{props.eyebrow}</p>
            <h2>{props.title}</h2>
            {props.originalTitle !== null && props.originalTitle !== props.title && <p className="item-original">{props.originalTitle}</p>}
            <Facts facts={props.facts} />
            {props.tagline != null && props.tagline !== '' && <p className="discover-tagline">{props.tagline}</p>}
            {props.summary !== null && props.summary !== '' && <p className="item-summary">{props.summary}</p>}
            {props.status}
            {(props.actions != null || slotActions.length > 0) && (
              <div className="actions">
                {props.actions}
                {slotActions}
              </div>
            )}
            {props.afterActions}
          </div>
        </div>
        {props.trailers.length > 0 && <Trailers trailers={props.trailers} thumbUrl={props.trailerThumb} />}
        <Gallery images={props.gallery} title={props.title} />
        <Credits cast={props.cast} crew={props.crew} label={t('item.credits')} />
        {props.seasons}
        {props.sections}
        {panels.map((entry) => (
          <entry.Component key={entry.order} {...slotProps} />
        ))}
        {props.footer}
      </article>
    </>
  );
}

/** Facts as a description list, only present values. */
function Facts({ facts }: { readonly facts: readonly DetailFact[] }) {
  if (facts.length === 0) return null;
  return (
    <dl className="facts">
      {facts.map(({ label, value }) => (
        <div key={label}>
          <dt>{label}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  );
}

/** Cast as a photo row by relevance, below it the crew with its jobs; every person links to its page (`/person/$id`). */
function Credits({ cast, crew, label }: { readonly cast: readonly DetailPerson[]; readonly crew: readonly DetailPerson[]; readonly label: string }) {
  const { t } = useTranslation();
  if (cast.length === 0 && crew.length === 0) return null;
  return (
    <section className="credits" aria-labelledby="detail-credits">
      <h3 id="detail-credits">{label}</h3>
      {cast.length > 0 && (
        <ul className="person-row" aria-label={t('item.cast')}>
          {cast.map((c, i) => (
            <li key={`${c.personId}-${String(i)}`}>
              <PersonCard id={c.personId} name={c.name} photoUrl={c.photoUrl} detail={c.role} />
            </li>
          ))}
        </ul>
      )}
      {crew.length > 0 && (
        <ul className="crew" aria-label={t('item.crew')}>
          {crew.map((c, i) => (
            <li key={`${c.personId}-${String(i)}`}>
              <Link to="/person/$id" params={{ id: c.personId }}>
                {c.name}
              </Link>{' '}
              ({c.role ?? t(`item.creditKinds.${c.kind}`)})
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
