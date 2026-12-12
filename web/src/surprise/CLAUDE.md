# Ueberrasch mich (Feedback I T14)

- `SurpriseBlock.tsx`: home section `surprise` (mounted by `pages/browse.tsx`, region "Überrasch mich") and the library Start tab
  (prop `libraryId` fixes the shelf and hides the shelf select). Renders nothing while libraries load or without a selectable shelf.
- Filters: shelf, genre (`/items/facets` of the chosen shelf, `itemKeys.facets`), length, age rating, minimum rating ("Mindestbewertung",
  the TMDB/NFO `Item.Rating`), "Nur Ungesehenes". Remembered in localStorage per user and place (`snugshelf-surprise-<user>-home` or
  `-library:<id>`, validated on read, `surprise.ts`). "Los" = `IconButton` `dice`; a hit opens `/item/$id`, 204 shows an inline status.
- Texts `locales/<lang>/surprise.json`. Tests `surprise/*.test.ts(x)`, E2E `e2e/surprise.spec.ts` (`<run>-items`, fixtures
  `e2e/fixtures/media/surprise/movies`).
