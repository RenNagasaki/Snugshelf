import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { GridSearch } from '../browse/gridState';
import { LibraryGrid } from '../browse/LibraryGrid';
import { LibraryRecommendations } from '../social/LibraryRecommendations';
import { LibraryFrame } from './LibraryTabs';

/** Library tab Regal `/library/$id/shelf` (D155): the library's recommendations, below them the grid with its filters. */
export const LibraryShelfTab: (props: { readonly id: string; readonly search: GridSearch }) => ReactNode = ({ id, search }) => {
  const { t } = useTranslation();
  return (
    <LibraryFrame id={id}>
      {(library) => (
        <>
          <LibraryRecommendations libraryId={library.id} />
          <LibraryGrid libraryId={library.id} search={search} path="/library/$id/shelf" label={t('library.tabs.shelf')} />
        </>
      )}
    </LibraryFrame>
  );
};
