import type { ReactNode } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { discoverLibraryType, libraryDiscoverArea, type DiscoverLibraryType, type DiscoverList } from '../discover/discover';
import { DiscoverResults } from '../discover/DiscoverResults';
import { useLibraryTypes, type LibraryView } from '../ui/libraries';
import { keepScroll } from '../ui/scroll';
import { isAnimeLibrary } from './anime';
import { LibraryFrame } from './LibraryTabs';

function LibraryDiscover({
  library,
  type,
  chosen,
}: {
  readonly library: LibraryView;
  readonly type: DiscoverLibraryType;
  readonly chosen: DiscoverList | undefined;
}) {
  const { t } = useTranslation();
  const area = libraryDiscoverArea(type, isAnimeLibrary(library));
  const navigate = useNavigate();
  const list = chosen !== undefined && area.lists.includes(chosen) ? chosen : 'trending';
  return (
    <section aria-label={t('library.tabs.browse')}>
      <div className="discover-filters library-discover-filters">
        <div className="segmented" role="group" aria-label={t('discover.list')}>
          {area.lists.map((l) => (
            <button
              key={l}
              type="button"
              aria-pressed={l === list}
              onClick={() => {
                void navigate({ to: '/library/$id/browse', params: { id: library.id }, search: l === 'trending' ? {} : { list: l }, ...keepScroll });
              }}
            >
              {t(`discover.lists.${l}.${area.kind}`)}
            </button>
          ))}
        </div>
      </div>
      <DiscoverResults category={area.category} list={list} kind={area.kind} />
    </section>
  );
}

/** Library tab Stoebern `/library/$id/browse` (D155): the Discover lists of the library's area, the chosen list in `?list=`. */
export const LibraryBrowseTab: (props: { readonly id: string; readonly list?: DiscoverList | undefined }) => ReactNode = ({ id, list }) => {
  const { t } = useTranslation();
  const types = useLibraryTypes();
  return (
    <LibraryFrame id={id}>
      {(library) => {
        if (types.isPending) return <p className="sr-only" role="status" />;
        const type = discoverLibraryType(types.data?.get(library.type)?.contentKind);
        return type === null ? <p>{t('library.noDiscover')}</p> : <LibraryDiscover library={library} type={type} chosen={list} />;
      }}
    </LibraryFrame>
  );
};
