# Look G: icon buttons

Implementation plan: [2026-12-10-look-icon-buttons](../plans/2026-12-10-look-icon-buttons.md)

## Goal

Repeated row and toolbar actions in the WebUI show an icon instead of text. The text moves into the accessible name
(`aria-label`) and into a visible tooltip that appears on hover and at once on keyboard focus. All icon-only buttons
and links use one component, so size (44 px target), tooltip and name are the same everywhere. The rule for when a
button gets an icon and when it keeps its text is written down in `docs/sprache.md`.
Developer decisions 2026-12-10 (session of this plan):
- Scope = repeated actions with an unambiguous symbol. Primary actions (Play, Resume, Request, Play all), form
  submit/Save/Cancel/Create, confirmation steps and actions without an unambiguous icon keep their text.
- One pattern: a new component `ui/IconButton.tsx` that wraps the existing pattern of the detail page. The detail
  page and every other icon-only button move to it.
- New icons are own SVG paths in `ui/icons.tsx`, in the stroke style of the existing ones. No icon library.

## Starting point

- Pattern of the detail page (2026-12-01, `web/src/browse/CLAUDE.md` "Icon buttons"): `ui/icons.tsx` (`iconPaths`
  with 16 paths, `Icon`, `iconLabel(text)` -> `aria-label` + `data-tip`), CSS `.icon-button:is(button, a)` in
  `web/src/styles.css` (44 x 44 px, round, tooltip `::after` from `data-tip` above the button, hover after 0.25 s,
  `:focus-visible` at once), on state `aria-pressed` (toggles) or `.is-on`. Callers set class, icon and
  `iconLabel` by hand: `ItemStateActions`, `CleanupSlots`, `ItemEditor` (open), `AddToPlaylist`, discover detail
  watchlist, `Gallery` previous/next, guide "Manage channels" (a link), `SidebarList` (36 px, tooltip below).
- Other icon-only buttons outside the pattern, without a visible tooltip: home row arrows (`HomeHubs`), card
  watchlist and card play actions, the queue close button, the sidebar grip; the player has its own `IconButton`
  in `player/PlayerControls.tsx` (class `player-icon`, native `title` tooltip that does not show on focus).
  Glyph buttons with an `aria-label`: carousel `‹ ›` (`HomeBlocks`), playlist `↑ ↓`, item editor term `×`.
- Inventory 2026-12-10: 303 clickable buttons and button links in `web/src`, about 20 of them already icon-only.
- `ConfirmButton` (`ui/ConfirmButton.tsx`): first step a `.danger` text button with an optional `label` as name,
  second step question, confirm button, cancel.
- E2E selects buttons by role and accessible name (`web/CLAUDE.md`, `web/e2e/CLAUDE.md`). Where a button has an
  `aria-label` today the name stays as it is; where the visible text is the name today, the same text becomes the
  `aria-label`, so the name stays the same.
- `docs/sprache.md` "Limits" says buttons say in two to four words what happens; nothing about icons yet.
- Axe runs over every page through `expectNoAxeViolations` (`web/e2e/helpers.ts`), used by `a11y.spec.ts` and the
  flow specs.

## Scope

1. **Component** `web/src/ui/IconButton.tsx`: `IconButton` (a `<button type="button">`) and `IconLink` (a router
   `Link`), both with `label` (name and tooltip text, required), `icon` (a key of `iconPaths`), optional `pressed`
   (toggle -> `aria-pressed`), `on` (`.is-on`), `tone="danger"`, `tip="above" | "below"` and the usual button or
   link props (`disabled`, `onClick`, `className`, `aria-expanded`, `aria-controls`, refs), `tipAlign="start" |
   "end"`, `filled` and `size` (passed to `Icon`). `icon` is a key of `iconPaths` (`icon="trash"`); the player
   alone passes a raw path as `d`. The visible tooltip text
   is always the accessible name (`data-tip` = `aria-label`), the `svg` is `aria-hidden`.
2. **Icons** added to `iconPaths` (24 grid, stroke 1.8, round caps like the existing ones): `trash` (delete for
   good), `plus` (add one entry inline), `refresh` (refresh, retry), `lock`, `unlock`, `restore` (undo arrow),
   `download`, `copy`, `pause`, `stop`, `chevronDown`, `chevronUp`, `menu`, `calendar`. Existing `cross` means
   "take out of a list" or "close", `trash` means "delete for good".
3. **CSS** in `styles.css`: the existing `.icon-button` rules stay the base; additions: `flex: none`, pressed look
   (`[aria-pressed='true']` like `button.toggle`), `[data-tip-pos='below']`, `[data-tip-align]` start/end set by the
   caller, a tooltip box that wraps at 16rem instead of word by word, hover tooltip only on hover-capable devices
   (focus everywhere), no transition with reduced motion, `.icon-button.danger`, disabled dims only the icon. Touch
   target 44 x 44 px for every icon button; the sidebar edit and step buttons grow from 36 to 44 px, card actions
   from 40 to 44 px, the carousel pause from 24 to 44 px (developer OK in this plan).
4. **`ConfirmButton`** gets an optional `icon`: then the first step is an `IconButton` with `tone="danger"`, name
   `label ?? text`; the confirm step and cancel keep text.
5. **Buttons that become icons** (the binding list is the table "Button classification" in the plan): edit,
   delete for good (first step), take out/remove from a list, move up/down, refresh/retry in a row, close (panel,
   dialog, lightbox), show more/less and load more, previous/next (carousel, image, page, guide time), lock/unlock,
   stop playback (admin activity), approve/decline/retry of a request row, download CSV, copy, the mobile menu
   button, live TV channel rows (edit, schedule). One-off controls count when their symbol is universal (close,
   menu, load more, download, copy).
6. **Buttons that keep text:** primary actions (Play, Resume, Request and its menu, Play all), form
   submit, Save, Cancel, Create, Add-X buttons that create a new object (Add library, New rule, Add block ...),
   confirmation steps ("Yes, delete ..."), actions inside a notice or alert (Reload after a conflict, Try again),
   cancel actions (Cancel deletion of a library), single page actions that flip their own text (Delete playlist),
   buttons that are the visible name of their row (filler preset name), disclosure toggles with a changing verb
   (Manage/Close, Match/Close, Open/Close report) unless both states have their own symbol, segmented choices and
   filters, and actions without an unambiguous symbol (Scan, Refresh metadata, Build previews, Arm, Run now, Test
   connection, Renew secret, Revoke, Make admin, Reset code, Enable/Disable, Audio track, Choose ..., Now).
7. **Existing icon-only buttons** move to `IconButton`/`IconLink`, so all of them get the tooltip on focus: detail
   page actions (pressed and filled look kept), home row arrows, card watchlist (library and Discover cards) and
   card play actions, queue close, gallery, guide manage link, sidebar buttons, player controls (the player's own
   `IconButton` becomes a thin use of the shared one and keeps its `player-icon` look, `title` goes away).
   Exceptions that stay as they are: stage dots, rating stars, the big center play button of the player, the
   sidebar drag grip, the accent swatches of the appearance page (color is the content).
8. **Rule** in `docs/sprache.md`: when a button shows an icon, that the tooltip and the name are the same text
   (verb plus object for new names; existing names stay unchanged, e.g. "Delete" in the users table), which symbol means what (`cross`
   versus `trash`), and the list of what keeps text. Decision D153 in `docs/OPEN_QUESTIONS.md`.
9. **Guard on every axe check**: `expectNoAxeViolations` also checks every visible `.icon-button` on the page
   through a pure, unit-tested function `ui/iconButtonProblems.ts`: an `aria-label` equal to `data-tip`, no visible
   text, exactly one `svg[aria-hidden]` with a non-empty path, a box of at least 44 x 44 px.
10. **Tests and E2E**: component tests of `IconButton`, `IconLink`, `ConfirmButton` with `icon`; component tests and
    E2E specs that read the visible text of a converted button switch to the accessible name in the same task.
11. **Design canvas**: the screens with converted buttons show the icons and the tooltip state.

## Out of scope

- Splitting `web/CLAUDE.md` (size budget), E2E flakes that this change does not touch, more backdrop visibility,
  a candidate cache for the random carousel.
- New wording of existing button texts beyond what the rule needs (names stay as they are, E2E unchanged).
- Icons next to text on buttons that keep their text (only icon-only buttons change).
- Native apps (they follow `/api/v1`, nothing here changes the API).

## Acceptance criteria

- [ ] `ui/IconButton.tsx` with `IconButton` and `IconLink`; every icon-only button and button link in `web/src`
  renders through them: `rg -n 'className=\{?["`][^"`]*(icon-button|player-icon)' web/src --glob '*.tsx' --glob '!*.test.tsx'` hits only `ui/IconButton.tsx` and the player wrapper; `rg -n "iconLabel\(" web/src`
  finds nothing; no `title=` attribute is left on a `<button>` or button link (checked by hand on the hits of
  `rg -n "<button[^>]*title=" web/src --glob '*.tsx'`), except the exceptions of scope 7.
- [ ] Every button in the plan table "Button classification" with the verdict "icon" is an icon button with the
  listed icon; every button with the verdict "text" still shows its text.
- [ ] Accessible names of all converted buttons are unchanged: no E2E selector changed its name string; specs or
  component tests that read visible text of a converted button now read the name.
- [ ] Component tests: `IconButton` (name = tooltip text, icon path, `aria-pressed` only for toggles, `.is-on`,
  `filled`, `size`, danger tone, `data-tip-pos`, `data-tip-align`, disabled, click, forwarded props and ref),
  `IconLink` (exact href and name), `ConfirmButton` with `icon` (first step icon-only with the name `label ?? text`,
  confirm step with text, cancel returns focus to the icon), `iconButtonProblems` (one case per problem); every
  converted component asserts its listed icon. Concrete expected values throughout.
- [ ] `expectNoAxeViolations` runs the icon-button guard and is green in every spec that calls it.
- [ ] Pressed toggles (watched, favorites, to-watch shelf on detail page and cards) still show their on state.
- [ ] Tooltip shows on hover (after 0.25 s, hover devices only) and at once on keyboard focus, placed by
  `tip`/`tipAlign`, not clipped, at most 2 lines for a 40-character label; no tooltip widens the page (by hand at
  390 and 1440 px on home, detail page, player, sidebar, gallery, metadata dialog, libraries, users, playlist,
  schedule editor).
- [ ] Rule in `docs/sprache.md` (German section and English section), decision D153 in `docs/OPEN_QUESTIONS.md`.
- [ ] No new UI string without both locales; no inline style; `npm run lint`, `typecheck`, `test` green.
- [ ] Design canvas updated (home, detail page, admin libraries, schedule editor, player: icons and one tooltip
  state); `design-cli synced`.
- [ ] Docs per the plan's "Doc artifacts to update" (area `CLAUDE.md` files, `web/CLAUDE.md` pointer,
  `web/e2e/CLAUDE.md` guard).
- [ ] Local E2E run of every `prefix-*` Playwright project green (`npm run e2e`, one run after wave 2; the `lan-*`
  chain only runs with `E2E_LAN_FULL=1` and is covered by CI), with the known flakes
  of `docs/ROADMAP.md` Backlog named if they occur.
- [ ] Green `VERIFY_LEVEL=quick node .claude/verify.js` on the final plan tree.
- [ ] Roadmap task "Look G, icon buttons" ticked in M7.

## Post-merge checks

- After the developer's push: origin/main pipeline green (incl. `e2e`), watched with ci-watch.
- TESTPLAN: a manual pass over the converted screens on the reference instance (`:edge`), touch device included.

## Open questions

None.
