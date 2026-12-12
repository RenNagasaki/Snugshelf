# Admin content and fix match (Feedback I T3)

- `/admin/content` (`AdminContentPage.tsx`, admin nav order 55 "Inhalte"): library select, debounced title search, "Ohne Treffer"
  checkbox; state in the URL (`library`, `q`, `unmatched`, `sort`, `desc`, `page`; parser `adminContentSearch.ts`). Sortable
  column heads with `aria-sort`, pager `IconButton`s `previous`/`next`, a row click opens the detail page (the title is a link
  too), "Korrigieren" per row opens the fix-match dialog. Reloads on the events `item` and `item-merged`; query keys in
  `adminContentKeys.ts` (`['items','admin-content',...]`, `library-changed` hits them).
- `FixMatchDialog.tsx`: modal `<dialog>` (search TMDB, choose a candidate, or apply an id), close with `cross`; a match
  invalidates the content queries and `itemKeys.detail`. `CandidatePoster` is exported from here.
- `FixMatchButton.tsx`: item slot `actions` order 45, admins only, library movies and shows only (not seasons, episodes or
  Discover titles), shows the job state after a match.
- `/admin/unmatched` redirects to the overview with `unmatched=true` (route id kept).
- Texts `locales/<lang>/metadata.json` under `admin.content.*`. Tests `metadata/*.test.ts(x)` with their own `testHarness.tsx`,
  E2E in `e2e/admin.spec.ts` (overview and fix match from the detail page).
