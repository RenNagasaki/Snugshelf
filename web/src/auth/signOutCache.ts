import type { QueryClient } from '@tanstack/react-query';
import type { AuthState } from './session';

interface SessionLike {
  getState(): AuthState;
  subscribe(listener: () => void): () => void;
}

/**
 * Clears the query cache when a signed-in user signs out, so no page shows the cache of another user.
 * Not on the first `loading -> signedOut`: clearing cancels running queries, e.g. the invite preview.
 */
export function clearCacheOnSignOut(session: SessionLike, queryClient: QueryClient): () => void {
  let previous = session.getState().status;
  return session.subscribe(() => {
    const status = session.getState().status;
    if (status === 'signedOut' && previous === 'signedIn') queryClient.clear();
    previous = status;
  });
}
