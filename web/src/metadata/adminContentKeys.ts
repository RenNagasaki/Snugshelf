/**
 * Query keys of the admin content overview. Below `items`, so `library-changed` reloads them with the other item
 * queries; the page itself reloads on `item` and `item-merged` (rows carry no user state for the shared item cache).
 */
export const adminContentKeys = {
  all: ['items', 'admin-content'] as const,
  page: (query: object) => ['items', 'admin-content', query] as const,
};
