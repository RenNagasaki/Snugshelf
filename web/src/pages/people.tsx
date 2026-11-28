import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { imageUrl } from '../ui/items';
import { PosterCard } from '../ui/PosterCard';
import '../ui/media.css';

/** `/person/$id` (D124): Foto, Name und die sichtbaren Filme und Serien, in denen die Person mitspielt. */
export function PersonPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const { api, baseUrl } = useServices();
  const person = useQuery({
    queryKey: ['people', id],
    queryFn: async () => unwrap(await api.GET('/api/v1/people/{id}', { params: { path: { id } } })),
  });
  if (person.isPending) return <p>{t('app.loading')}</p>;
  if (person.isError) return <ErrorText error={person.error} />;
  const view = person.data;
  return (
    <section className="person-page" aria-labelledby="person-title">
      <div className="person-head">
        {view.photoUrl !== null && <img className="person-photo person-photo-large" src={imageUrl(baseUrl, view.photoUrl)} alt="" />}
        <h2 id="person-title">{view.name}</h2>
      </div>
      <h3 id="person-items">{t('people.appearsIn')}</h3>
      <ul className="person-items" aria-labelledby="person-items">
        {view.items.map((card) => (
          <li key={card.id}>
            <PosterCard card={card} />
          </li>
        ))}
      </ul>
    </section>
  );
}
