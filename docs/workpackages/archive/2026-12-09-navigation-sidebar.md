# Navigation D: flat sortable sidebar per user

Implementation plan: [2026-12-09-navigation-sidebar](../plans/2026-12-09-navigation-sidebar.md)

## Goal

Package D of the M7 `:edge` feedback (developer, 2026-12-09). The sidebar of the WebUI becomes one flat list that
every user orders by drag and drop; the order is a server setting per user, so it follows the user to every device
and every client of `/api/v1`. "Start" becomes "Für dich" / "For you", Discover sits directly below it, Devices and
"Meine Anfragen" move into the settings sidebar, and "Live TV" opens the guide, which gets "Manage channels" as an
icon button.

## Starting point

- `web/src/routes/root.tsx` (D129) renders the sidebar from the `nav` entries of every area in groups: `main` (Start 5,
  Fächer 6, Live TV 8, Guide 9), `library` under "Regale" (`browse/LibraryNav.tsx`, one link per browsable library),
  `mine` under "Meine Medien" (Stöbern 6, Merkregal 7, Lieblingsregal 8, Playlists 9, Meine Anfragen 10, Geräte 12),
  `account` at the foot (Settings, About, Administration button), `settings` replaces the groups under `/account`
  and `/keeps`, `admin` under `/admin`. The order is fixed in code.
- No per-user navigation setting exists. Per-user preferences live as columns of `User` (`PlaybackPrefs` JSON,
  `ThemeMusicMuted`) and are read through `GET /users/me`; `PUT /users/me` replaces the playback preferences as a
  whole (a body without them resets them), so it is not fit for an independent setting.
- Own-user client events exist (`item-state`, `progress`; visibility in `Server/Events/EventVisibility.cs`).
- `/livetv` is the channel list with a text button "Manage channels" for users who may manage
  (`useCanManage` in `pages/livetv.tsx`); `/livetv/guide` is the guide with paging buttons.
- Icon buttons with tooltip: `Icon` and `iconLabel` in `ui/icons.tsx`, class `icon-button` in `styles.css`
  (selector `button.icon-button` only).

## Scope

1. **Server setting (API-first):** column `User.SidebarOrder` (JSON array of strings, `null` = default order),
   migration `AddUserSidebarOrder` for both providers. `GET /users/me` returns `sidebarOrder` (array, empty =
   default). New `PUT /users/me/sidebar-order` (`setOwnSidebarOrder`, tag Account, every signed-in user including
   guests and API keys) with body `{ "order": string[] }`; empty array resets to the default (stores `null`). Keys
   are opaque to the server (clients define them, a native app may use its own): at most 200 keys, each 1 to 100
   characters of `[a-z0-9:._-]`, starting with `[a-z0-9]`, no duplicates, no `null` or empty key; otherwise (also a
   missing body) 400 `request.invalid`. Answer 200 with `{ "order": string[] }`. The answer of `PUT /users/me` carries
   `sidebarOrder` too. Concurrent saves: last write wins. After a change the server publishes the client event `sidebar-order` (own user
   only, data `{ order }`), so other open tabs and devices follow without a reload. Decision recorded as D150.
2. **One flat sidebar list:** the groups `main`, `library` and `mine` merge into one sortable list without group
   labels: For you, Discover, Sections, Live TV, every browsable library, Watchlist, Favorites, Playlists (default
   order in this sequence; libraries in the order of `GET /libraries`). Every link carries a stable key: `home`,
   `discover`, `sections`, `livetv`, `library:<id>`, `watchlist`, `favorites`, `playlists`. The saved order applies
   to the links that exist; a saved key without a link is ignored when rendering;
   a link without a saved key (new library, new area) comes after the saved ones in default order. When the WebUI
   saves, saved keys it has no link for (another client's keys, a library not visible right now) keep their relative
   position. While `/users/me` loads, the last order shown on this browser is used, so the list does not jump. The foot
   (Settings, About, Administration) stays fixed and outside the list; the settings and administration sidebars are
   not sortable.
3. **Reorder mode:** an icon button "Customize sidebar" ("Seitenleiste anpassen", pencil icon, tooltip and accessible
   name) above the list switches the list into a reorder mode: every row shows its label as text (no navigation)
   and a handle button "Move <label>". Pointer and touch drag on the handle moves the row; on the focused handle
   Arrow Up/Down move by one, Home/End to the first/last place; "Move <label> up"/"Move <label> down" buttons per row are the
   single-pointer alternative to dragging (WCAG 2.2 SC 2.5.7); a polite live region announces "<label>, position n
   of m". "Done" ends the mode (Escape too, in the narrow layout without closing the panel), "Reset order" restores the default (keys of other clients stay). Each completed move saves
   (debounced, one request in flight, the last order wins, not lost when the mode is left or the page reloads); a
   failed save shows an error text and restores the
   server state. Works in the narrow layout (below 50rem, panel over the content) as well. No new library.
4. **Rename:** "Start" -> "Für dich" (de) / "Home" -> "For you" (en) for the sidebar link (`docs/sprache.md`
   glossary updated).
5. **Settings sidebar:** "Geräte"/"Devices" (`/devices`) and "Meine Anfragen"/"My requests" (`/requests`, not for
   guests, as today) leave the main list and join the settings sidebar (group "Mein Konto" next to profile,
   playback, data, keeps); the settings sidebar shows on `/devices` and `/requests` too. Which paths open the
   settings sidebar is declared by the settings entries themselves, not hard-coded in `root.tsx`.
6. **Live TV:** one sidebar entry "Live TV" that opens `/livetv/guide` and counts as active on every `/livetv` page
   except the player `/livetv/$id`; the separate "Guide" entry goes. The guide header gets "Manage channels" as an
   icon link with tooltip (same visibility rule as today on the list page, the rule shared, not copied) and a link
   to the channel list `/livetv`, which stays a page. `icon-button` styles apply to links as well.
7. **Docs and design:** DATA_MODEL row, D150 in `docs/OPEN_QUESTIONS.md`, `docs/ARCHITECTURE.md` WebUI navigation
   sentence if it names the groups, OpenAPI export, `docs/sprache.md`, `docs/release/TESTPLAN.md` (migration goes live
   on `:edge`), `web/CLAUDE.md` and `web/src/routes/CLAUDE.md`, and the Claude Design canvas (sidebar, reorder mode,
   settings sidebar, guide header) in the same step as the UI change.

## Out of scope

- Package E (backdrop), F (random row), G (icon buttons everywhere), the e2e flakes in the backlog, splitting
  `web/CLAUDE.md`.
- Hiding sidebar entries, sorting the foot, the settings or the administration sidebar.
- Including the sidebar order in the user data export (the export carries no preferences today).
- Removing the channel list page `/livetv`.

## Acceptance criteria

- [x] `PUT /users/me/sidebar-order` stores the order and `GET /users/me` returns it, on Postgres and SQLite; `[]`
      resets; 200 keys of 100 characters round-trip; 201 keys, a 101-character key, an upper-case or otherwise invalid
      key, a duplicate, `[null]`, `[""]`, a `null` list and a missing body each answer 400 `request.invalid` and leave
      the stored order unchanged; a guest can set its own order; the call never touches the playback preferences and
      the answer of `PUT /users/me` keeps `sidebarOrder` (`tests/Snugshelf.IntegrationTests/Users/SidebarOrderTests.cs`).
- [x] The event `sidebar-order` reaches the own user's event stream with the stored order and neither another user nor
      an admin; a rejected PUT publishes nothing (integration test over `GET /events`, `EventHubTests`,
      `EventFormatTests`).
- [x] Migration `AddUserSidebarOrder` exists for both providers, the quick verify passes its migrations check,
      `docs/api/openapi.json` is exported and `npm run api:check` is green.
- [x] Pure order logic (`web/src/ui/sidebar/order.ts`): apply saved order, ignore unknown keys when rendering, keep
      them in place when saving, cut to 200, reset keeps foreign keys, move by delta and to the ends, drop target from
      row rectangles; unit tests with concrete key lists including empty and boundary cases.
- [x] Saving: debounced, one request in flight, the last order wins, an own event or refetch during a pending save does
      not make the list jump, a failed save restores the server order with an error text (unit tests).
- [x] Sidebar renders one flat list without "Regale"/"Meine Medien" labels in the default order For you, Discover,
      Sections, Live TV, libraries, Watchlist, Favorites, Playlists, the saved order when `sidebarOrder` is set, and
      the remembered order while `/users/me` is pending; the hook count is stable across sign-in (component tests).
- [x] Reorder mode: keyboard (Arrow Up/Down, Home, End), the move buttons and a pointer drag change the order,
      announce the position and send the new order; Reset; Escape and Done leave the mode, Escape keeps the narrow
      panel open (component tests).
- [x] An incoming `sidebar-order` event updates the sidebar without a reload (component test).
- [x] Devices and My requests appear in the settings sidebar (My requests not for guests) and not in the main list;
      the settings sidebar shows on `/devices` and `/requests` but not on `/link` (component tests).
- [x] "Live TV" links to `/livetv/guide` and is current on `/livetv`, `/livetv/guide`, `/livetv/channels` but not on a
      player route; no "Guide" entry; the guide shows "Manage channels" as an icon link only for users who may
      manage, plus a link to the channel list (component tests).
- [x] The sidebar link reads "Für dich" in German and "For you" in English; every new string exists in de and en per
      `docs/sprache.md`; no inline `style` props, no `window.confirm`.
- [x] E2E: specs that click "Home" use "For you"; the Live TV specs reach the guide through "Live TV", the management
      through the guide's icon link and the channel list through "Channel list"; the new `sidebar.spec.ts` reorders by
      keyboard and by the move button, reloads and finds the saved order, resets, opens Devices and My requests from
      the settings sidebar, and runs axe in reorder mode and on the settings sidebar.
- [x] Docs updated (DATA_MODEL, D150, ARCHITECTURE event table, LIVE_TV nav lines, sprache, TESTPLAN item for the
      migration, the area `CLAUDE.md` files listed in the plan); the design canvas shows the flat sidebar, the reorder
      mode, the settings sidebar with Devices and My requests and the guide header.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final tree; `SidebarOrderTests` green on both providers.

## Post-merge checks

- After the developer's push: the origin/main pipeline is green (e2e included), or every red job is one of the known
  flakes in the backlog and green on retry.

## Open questions

None. Decided with the developer on 2026-12-09: one flat list ordered freely, drag and drop in the sidebar with a
reorder mode (pencil button, handles, keyboard), the channel list `/livetv` stays and is linked from the guide. After
the plan review: foreign keys survive WebUI saves and reset, move buttons as the single-pointer alternative.
