# Admin content and fix match (Feedback I T3)

- `/admin/content` (`AdminContentPage.tsx`, admin nav order 55 "Inhalte"): library select, debounced title search, "Ohne Treffer"
  checkbox; state in the URL (`library`, `q`, `unmatched`, `sort`, `desc`, `page`; parser `adminContentSearch.ts`). Sortable
  column heads with `aria-sort`, pager `IconButton`s `previous`/`next`, a row click opens the detail page (the title is a link
  too), "Korrigieren" per row opens the fix-match dialog. Reloads on the events `item` and `item-merged`; query keys in
  `adminContentKeys.ts` (`['items','admin-content',...]`, `library-changed` hits them).
- `providers.ts` (T4a, D169 (4), (7), (8)): `GET /metadata-providers` query, `effectiveProviders` (stored `MetadataProviders` or the type's `defaultMetadataProviders`, only registered ids serving a kind of the type, in list order; activity does not count), `libraryProviders`, `defaultOrdering`, `orderingOptions` (`file`, then the providers' orderings, a stored value outside them marked unavailable, inactive ones marked), fix-match helpers `providersForKind`, `searchChoice`, `manualMatchKeys`. Used by the library dialog (`LibraryProviderFields.tsx`), fix match, the per-series ordering of `item-edit/ItemEditor.tsx` and the Stoebern rule (`discover/catalogueLists.ts`).
- `FixMatchDialog.tsx`: modal `<dialog>` (search with the first active searching provider of the item's library, a choice when more than one can search; choose a candidate, or apply an id with a key from the providers' identity keys), 409 `metadata.no_provider` and 503 `metadata.provider_unavailable` keep the ID entry; close with `cross`; a match
  invalidates the content queries and `itemKeys.detail`. `CandidatePoster` is exported from here.
- `FixMatchButton.tsx`: item slot `actions` order 45, admins only, library movies and shows only (not seasons, episodes or
  Discover titles), shows the job state after a match.
- `/admin/unmatched` redirects to the overview with `unmatched=true` (route id kept).
- Texts `locales/<lang>/metadata.json` under `admin.content.*`. Tests `metadata/*.test.ts(x)` with their own `testHarness.tsx`,
  E2E in `e2e/admin.spec.ts` (overview and fix match from the detail page; without a TMDB key the search answers 409 `metadata.no_provider`).
- Literal scan (acceptance criterion 11): `tests/provider-literals.test.ts` fails on a TMDB list key (`movies.trending.movie`), `tmdb.aired` or a `tmdb`/`imdb`/`tvdb` list in `web/src` (exempt: `api/schema.gen.ts`, `*.test.*`, files starting with `test`), with a negative control.
