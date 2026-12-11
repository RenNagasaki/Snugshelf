import { useMutation, useQueryClient } from '@tanstack/react-query';
import { unwrap, type UserView } from '../api/client';
import { useServices } from '../app/context';
import type { UserPatch } from './patches';

/**
 * One user change with its own error, so a section shows the error next to its action. Every change reloads the user
 * list (`['users']`), list and detail page read the same query.
 */
export function useUserAction() {
  const queries = useQueryClient();
  const mutation = useMutation({
    mutationFn: (action: () => Promise<unknown>) => action(),
    onSettled: () => queries.invalidateQueries({ queryKey: ['users'] }),
  });
  return {
    run: (action: () => Promise<unknown>) => {
      mutation.mutate(action);
    },
    error: mutation.error,
    pending: mutation.isPending,
  };
}

/** `PATCH /users/{id}` with one section's body. */
export function usePatchUser(user: UserView) {
  const { api } = useServices();
  const action = useUserAction();
  return {
    patch: (body: UserPatch) => {
      action.run(async () => unwrap(await api.PATCH('/api/v1/users/{id}', { params: { path: { id: user.id } }, body })));
    },
    error: action.error,
    pending: action.pending,
  };
}
