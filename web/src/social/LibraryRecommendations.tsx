import type { ReactNode } from 'react';
import { RecommendationRow } from './RecommendationsBlock';

/** Recommendations of one library on its Regal tab (D155 (g)), hidden when there are none. */
export const LibraryRecommendations: (props: { readonly libraryId: string }) => ReactNode = ({ libraryId }) => <RecommendationRow libraryId={libraryId} />;
