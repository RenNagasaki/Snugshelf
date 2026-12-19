import type { ReactNode } from 'react';
import { CollectionList } from '../collections/CollectionList';
import { LibraryFrame } from './LibraryTabs';

/** Library tab Kollektionen `/library/$id/collections` (D155): the library's collections and creating one. */
export const LibraryCollectionsTab: (props: { readonly id: string }) => ReactNode = ({ id }) => (
  <LibraryFrame id={id}>{(library) => <CollectionList libraryId={library.id} />}</LibraryFrame>
);
