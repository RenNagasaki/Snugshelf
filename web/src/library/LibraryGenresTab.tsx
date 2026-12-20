import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { topKind } from '../browse/gridState';
import { gridFacetsQuery } from '../browse/queries';
import { ErrorText } from '../ui/forms';
import { useLibraryTypes, type LibraryView } from '../ui/libraries';
import { PosterGridBones, Skeleton } from '../ui/Skeleton';
import { decades, genreTiles } from './genres';
import { LibraryFrame } from './LibraryTabs';

function Genres({ library }: { readonly library: LibraryView }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const types = useLibraryTypes();
  const facets = useQuery({ ...gridFacetsQuery(api, library.id, {}, topKind(types.data?.get(library.type))), enabled: !types.isPending });
  if (facets.isError) return <ErrorText error={facets.error} />;
  if (facets.data === undefined)
    return (
      <Skeleton>
        <PosterGridBones />
      </Skeleton>
    );
  const tiles = genreTiles(facets.data.genres, i18n.language);
  const line = decades(facets.data.years);
  return (
    <>
      <section aria-labelledby="library-genres-title">
        <h2 id="library-genres-title">{t('library.genres.title')}</h2>
        {tiles.length === 0 ? (
          <p>{t('library.genres.none')}</p>
        ) : (
          <ul className="genre-tiles">
            {tiles.map((g) => (
              <li key={g.name}>
                <Link to="/library/$id/shelf" params={{ id: library.id }} search={{ genre: g.name }}>
                  <span className="genre-tile-name">{g.name}</span>
                  <span className="genre-tile-count">{t('library.genres.count', { count: g.count })}</span>
                </Link>
              </li>
            ))}
          </ul>
        )}
      </section>
      {line.length > 0 && (
        <section aria-labelledby="library-decades-title">
          <h2 id="library-decades-title">{t('library.genres.decades')}</h2>
          <ol className="decade-line">
            {line.map((d) => (
              <li key={d.from}>
                <Link to="/library/$id/shelf" params={{ id: library.id }} search={{ yearFrom: d.from, yearTo: d.to }}>
                  <span className="genre-tile-name">{t('library.genres.decade', { decade: d.from })}</span>
                  <span className="genre-tile-count">{t('library.genres.count', { count: d.count })}</span>
                </Link>
              </li>
            ))}
          </ol>
        </section>
      )}
    </>
  );
}

/** Library tab Genres `/library/$id/genres` (D155): genre tiles and a decade timeline; a tile opens Regal with its filter. */
export const LibraryGenresTab: (props: { readonly id: string }) => ReactNode = ({ id }) => (
  <LibraryFrame id={id}>{(library) => <Genres library={library} />}</LibraryFrame>
);
