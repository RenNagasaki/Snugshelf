import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { ApiError } from '../api/problem';
import { personQuery } from '../people/person';
import { PersonTitles } from '../people/PersonTitles';
import { PageHeader } from '../ui/blocks';
import { formatCalendarDay, yearsBetween } from '../ui/format';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { imageUrl, useDrawableItems } from '../ui/items';
import { PosterCard } from '../ui/PosterCard';
import '../ui/media.css';
import { DetailBones, PosterRowBones, Skeleton } from '../ui/Skeleton';

type PersonView = components['schemas']['PersonView'];

/** Ab so vielen Zeichen zeigt die Seite die Biografie gekürzt mit „Mehr anzeigen“. */
export const bioPreviewLength = 600;

function today(): string {
  return new Date().toISOString().slice(0, 10);
}

/** Geburt und Tod in einer Zeile, mit Alter (D127). Ohne Geburtstag nur der Ort. */
function LifeLine({ person }: { readonly person: PersonView }) {
  const { t, i18n } = useTranslation();
  const born = person.birthDate ?? null;
  const died = person.deathDate ?? null;
  const place = person.birthPlace ?? null;
  if (born === null && place === null && died === null) return null;
  const parts: string[] = [];
  if (born !== null) {
    parts.push(
      died === null
        ? t('people.bornAge', { date: formatCalendarDay(born, i18n.language), age: yearsBetween(born, today()) })
        : t('people.born', { date: formatCalendarDay(born, i18n.language) }),
    );
  }
  if (place !== null) parts.push(t('people.bornIn', { place }));
  if (died !== null) {
    parts.push(
      born === null
        ? t('people.died', { date: formatCalendarDay(died, i18n.language) })
        : t('people.diedAge', { date: formatCalendarDay(died, i18n.language), age: yearsBetween(born, died) }),
    );
  }
  return <p className="person-life">{parts.join(' · ')}</p>;
}

function Biography({ text }: { readonly text: string }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const long = text.length > bioPreviewLength;
  const shown = long && !open ? `${text.slice(0, bioPreviewLength).trimEnd()}…` : text;
  return (
    <div className="person-bio">
      {shown.split(/\n\s*\n/).map((paragraph, i) => (
        <p key={i}>{paragraph}</p>
      ))}
      {long && (
        <IconButton
          icon={open ? 'chevronUp' : 'chevronDown'}
          label={open ? t('people.less') : t('people.more')}
          tipAlign="start"
          aria-expanded={open}
          onClick={() => { setOpen(!open); }}
        />
      )}
      <p className="person-source">{t('people.source')}</p>
    </div>
  );
}

/**
 * `/person/$id` (D124, D127, D149): Foto, Name, Lebensdaten und Biografie von TMDB, dazu die sichtbaren Filme und Serien
 * und die TMDB-Titel, die noch nicht im Regal stehen.
 */
export function PersonPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const { api, baseUrl } = useServices();
  const person = useQuery(personQuery(api, id));
  const drawable = useDrawableItems(person.data);
  if (person.isPending)
    return (
      <Skeleton>
        <DetailBones />
        <PosterRowBones />
      </Skeleton>
    );
  if (person.isError) {
    const notFound = person.error instanceof ApiError && person.error.problem.status === 404;
    return (
      <section className="person-page">
        <PageHeader title={t(notFound ? 'people.notFound' : 'people.unavailable')} />
        <ErrorText error={person.error} />
      </section>
    );
  }
  const view = drawable ?? person.data;
  const knownFor = view.knownFor ?? null;
  return (
    <section className="person-page" aria-labelledby="person-title">
      <div className="person-head">
        {view.photoUrl !== null && <img className="person-photo person-photo-large" src={imageUrl(baseUrl, view.photoUrl)} alt="" />}
        <div className="person-facts">
          <h2 id="person-title" className="page-title">{view.name}</h2>
          {knownFor !== null && <p className="person-known">{t(`people.knownFor.${knownFor}`, { defaultValue: knownFor })}</p>}
          <LifeLine person={view} />
        </div>
      </div>
      {view.biography != null && <Biography text={view.biography} />}
      {view.items.length > 0 && (
        <>
          <h3 id="person-items">{t('people.appearsIn')}</h3>
          <ul className="person-items" aria-labelledby="person-items">
            {view.items.map((card) => (
              <li key={card.id}>
                <PosterCard card={card} />
              </li>
            ))}
          </ul>
        </>
      )}
      <PersonTitles id={id} />
    </section>
  );
}
