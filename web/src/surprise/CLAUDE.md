# Ueberrasch mich (Feedback I T14, tile since Feedback J T6)

- `SurpriseBlock.tsx`: home section `surprise` (mounted by `pages/browse.tsx`, region "Überrasch mich", its first heading is the
  `h2` title that `pages/browse.test.tsx` asserts) and the library Start tab (prop `libraryId` fixes the shelf and hides the shelf
  select and chip). Renders nothing while libraries load or without a selectable shelf.
- Shape: one tile (`surprise.css`: `width: min(36rem, 90%)`, `min-height: 10rem`, so wider than tall, taller than a row, never
  the full width): title, hint `surprise.hint` ("Ein zufälliger Titel aus deinen Regalen", the same text as the server view
  `view.browse.surprise.hint`), the filter `IconButton` (`filter`, "Filter wählen") and the dice `IconButton` (`dice`, "Los");
  below them the active filters as chips (`surprise.chip` "<field>: <value>", remove button `cross` "<chip> aus den Filtern
  nehmen"; removing hands the focus to the chip now at that place, else to the filter button), then the empty status or error.
- Filter popover (`popover.ts` `usePopover`, non-modal `role="dialog"`): opening focuses the first field; Escape and a click
  outside close it and return the focus to the filter button; a click on another control or tabbing out closes it and leaves
  the focus there. A click on plain text focuses the `tabindex="-1"` `main`, which counts as no choice (focus returns).
  Genres (`/items/facets` of the chosen shelf, `itemKeys.facets`) load only while the popover is open.
- Filters: shelf, genre, length, age rating, minimum rating ("Mindestbewertung", the TMDB/NFO `Item.Rating`), "Nur Ungesehenes".
  Remembered in localStorage per user and place (`snugshelf-surprise-<user>-home` or `-library:<id>`, validated on read,
  `surprise.ts`, unchanged by the tile). A chip removes exactly its filter; the shelf chip also drops the genre, like a shelf change in the
  popover (genres come from the chosen shelf). A hit opens
  `/item/$id`, 204 shows an inline status.
- Texts `locales/<lang>/surprise.json`. Tests `surprise/*.test.ts(x)` (popover open/close and focus, chips, storage, dice query),
  E2E `e2e/surprise.spec.ts` (`<run>-items`, fixtures `e2e/fixtures/media/surprise/movies`: tile geometry, popover focus, chips).
