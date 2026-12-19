# Look E: app-wide backdrop following the home carousel

Implementation plan: [2026-12-09-look-backdrop](../plans/2026-12-09-look-backdrop.md)

## Goal

The blurred page backdrop (D121, D125, D128 stage 4) becomes the background of the whole app: on the home page it
follows the visible carousel slide (as today), every other page inside the app shell keeps showing the last home
backdrop instead of fading it out, detail pages (library item, Discover title) still show their own image, and the
backdrop also shows through a translucent sidebar. It can be switched off per server and per user. The blur drops from
38 px to 20 px everywhere. Developer decisions 2026-12-09 (session of this plan): a new switch pair only for the
app-wide part, `backdropEnabled` stays the master switch; the whole window incl. the sidebar; the last home backdrop
is remembered in the browser for cold starts; one blur value of 20 px for every page.

## Starting point

- `web/src/ui/PageBackdrop.tsx`: pages register an image with `PageBackdrop`, exactly one `PageBackdropHost` in
  `routes/root.tsx` paints it (`position: fixed`, `z-index: -1`) with an 0.8 s cross-fade; the last registration wins;
  without a registration the old image stays `backdropLingerMs` (1.5 s) and then disappears.
- Registrations today: home carousel slide (`browse/HomeBlocks.tsx` `StageSlide`), item detail
  (`item/detail/ItemDetailView.tsx`), Discover detail (`discover/DiscoverDetailPage.tsx`, plain signed URL).
- `web/src/ui/media.css`: `.page-backdrop-image` `filter: blur(38px) saturate(1.2)`, `opacity: 0.45`, gradient to
  `--bg` at 85 %.
- The sidebar column is opaque (`styles.css` `.app-shell::before` with `var(--sidebar)`), so the backdrop only shows
  behind the main area.
- Server: `ServerSettings.BackdropEnabled` (D125, default on) in `GET/PUT /server-settings` and
  `GET /playback/presentation` (`backdropEnabled`); the WebUI asks it in `ui/presentation.ts` `useBackdropEnabled`.
  Per-user preference pattern: `User.ThemeMusicMuted` exposed inverted as `themeMusic` in `GET/PUT /users/me`
  (missing in `PUT` = unchanged).

## Scope

- **Server setting** `ServerSettings.AmbientBackdropEnabled` (default on, column default plus `HasData`/`UpdateData`
  like the D125 columns), optional in `PUT /server-settings` (missing = unchanged), returned by `GET /server-settings`
  and by `GET /playback/presentation` as `ambientBackdropEnabled`.
- **User setting** `User.AmbientBackdropOff` (default false, no DB default `true` needed), API `ambientBackdrop` =
  not `AmbientBackdropOff` in `GET/PUT /users/me` only (missing in `PUT` = unchanged), like `themeMusic`. Not in the
  data export (preferences are not exported, D125).
- One migration `AddAmbientBackdrop` for both providers via `tools/add-migration.sh`; OpenAPI export,
  `schema.gen.ts` regenerated.
- **WebUI behaviour:**
  - The app-wide backdrop is active when `backdropEnabled`, `ambientBackdropEnabled` and the user's `ambientBackdrop`
    are all known and on and a user is signed in. Off (any of them) = no remembered home image: home and detail pages
    paint their own image and every other page clears it after `backdropLingerMs` as today; blur, scrim and the
    translucent sidebar below apply to every painted backdrop, on or off.
  - Registrations carry a kind: the home carousel registers as `home`, detail pages as `page` (default).
  - The host remembers the last `home` image (in memory and in `localStorage` through `ui/storage.ts`, bound to the
    signed-in user id). While active and no registration exists, it paints the remembered home image instead of
    clearing it; a detail page still wins and on leaving it the host cross-fades back to the home image.
  - Cold start (reload or link straight to a non-home page): the remembered image is painted only once presentation
    and `me` are loaded and the feature is on (no flash for a user who switched it off; the backdrop is fixed, so
    waiting costs no layout shift), and only if it belongs to the signed-in user. The stored entry keeps the whole
    `ItemImage` (id, url, BlurHash).
  - While the feature is known off, `home` registrations are not remembered and the stored entry is removed.
  - Privacy (age ratings, D66, user-bound 24 h image token): the stored entry is deleted whenever auth is `signedOut`
    (not `loading`) and whenever the signed-in user id differs from the stored one; on sign-out or a user id change
    the in-memory home image and all layers are cleared at once (no linger).
  - Failed loads: `Image` and the URL variant report load errors; the host drops a failed layer of any kind and keeps
    the one below (today a failed layer stays at opacity 0 and blocks the hand-over); a failed remembered home image is
    forgotten, in session and on cold start.
  - The home page without a carousel forgets the remembered image once home and libraries are loaded and the
    featured list is empty (none configured, no items, `homeHero` off, the user hid the featured shelf), so no stale or
    newly restricted title stays behind; while home is still loading the image stays. Consequence (accepted): without
    a carousel there is no app-wide backdrop; the account switch description says it follows the home carousel. A
    slide without a backdrop or thumb keeps the previously remembered image.
  - No backdrop on the player pages `/play/$id` and `/livetv/$id` (inside the shell, but their stage does not cover
    the window in page mode) and while signed out (sign-in pages): `routes/root.tsx` passes a suppressed flag from a
    route match; while suppressed the host paints nothing at once (no linger) and sets no attribute.
  - "Painted" means at least one layer, `backdropEnabled` known true and not suppressed. While the host paints, `data-backdrop` is set on `<html>` through the DOM API (never an inline `style`
    attribute, CSP) and the sidebar column (`.app-shell::before`) becomes translucent with `color-mix`, its share
    allowed to differ per mode (light mode may end near-opaque); below 50rem the header row and the overlay panel stay
    opaque.
  - Contrast (project rule >= 4.5:1 for text, >= 3:1 for non-text): the image itself is limited per mode with a CSS
    filter (`contrast()`/`brightness()`: dark mode caps the brightest pixel, light mode lifts the darkest), so it stays
    colourful and clearly visible; a scrim (the `::after` gradient starting from a partly opaque `--bg`) only as far as
    the limited image still needs it (developer decision 2026-12-09 after the first screenshots: a 76/90 % scrim made the
    backdrop nearly invisible, also on detail pages). Values chosen by computation so every text token
    (`--text`, `--text-2`, `--muted`, `--accent-text` of every accent) keeps >= 4.5:1 and the focus ring, sidebar
    icon buttons and drag handles >= 3:1 against the worst-case pixel (white in dark mode, black in light mode), with
    two stacked layers during a cross-fade, in the sidebar and in the main area, in both modes. A unit test computes
    these ratios from the CSS values; the values are recorded in `web/src/appearance/CLAUDE.md`.
  - Blur 20 px for every page (`media.css`, the `inset` margin stays >= 2x the blur radius).
  - Cross-fades only with `prefers-reduced-motion: no-preference` (as today), any new transition on the sidebar
    gated the same way; no layout shift (backdrop fixed, the attribute changes colors only).
- **Settings UI:** admin server settings page gets a switch for `ambientBackdropEnabled`, disabled while the form
  value of `backdropEnabled` is off; the account page gets a user switch in the `#playback` section next to theme
  music (no new section), disabled with a hint while the server has `backdropEnabled` or `ambientBackdropEnabled`
  off, sending the current `playbackPrefs` along (a `PUT /users/me` without them resets them). Labels read as
  master and child (for example "Hintergrundbild auf Detail- und Startseite" / "Hintergrundbild in der ganzen App");
  final wording de and en per `docs/sprache.md`.
- **E2E fixture and project:** `backdrop.spec.ts` runs in its own Playwright project `<run>-backdrop` with
  `dependencies: ['<run>-items']` (not in `itemSpec`, so `appearance.spec.ts` and `age.spec.ts` are done), parallel
  to the browse chain. It creates its own library on a new fixture folder
  `web/e2e/fixtures/media/backdrop/movies/Backdrop Bright (2024)/` (empty `.mkv` and a near-white `fanart.png`) in
  `beforeAll` and deletes it in `afterAll`; scanned last, its movie is slide 1. The spec pauses the carousel and
  reads the slide's image before leaving home. No existing fixture folder changes.
- Design canvas: home, a library page, detail page, account settings and admin settings show the new look and the
  switches.

## Out of scope

- Packages F (random row) and G (icon buttons), splitting `web/CLAUDE.md`.
- E2E flakes not touched by this change (pipeline 2988: `playback-media.spec.ts:211`, `livetv-livehls.spec.ts:454`).
- A sharper or different backdrop per page type; theme music behaviour; native apps (they read the new fields from
  the API later).
- An event that pushes a changed user preference to other open tabs (same as `themeMusic`: the next `me` fetch).

## Acceptance criteria

- [x] `GET /server-settings` and `GET /playback/presentation` return `ambientBackdropEnabled` (true on a fresh
      database and after the migration on an existing one); `PUT /server-settings` with `false` stores it, a `PUT`
      without the field keeps it; a non-admin `PUT` is still 403 (integration tests on SQLite and Postgres).
- [x] `GET /users/me` returns `ambientBackdrop: true` by default; `PUT /users/me` with `false` stores it for this
      user only (another user still reads `true`), a `PUT` without the field keeps it; `GET /users` and
      `GET /users/{id}` do not carry it (integration tests on both providers).
- [x] Migration `AddAmbientBackdrop` exists for both providers, the migrations check of `verify.js` is green.
- [x] `docs/api/openapi.json` and `web/src/api/schema.gen.ts` contain both fields; `npm run api:check` green.
- [x] Unit tests (`ui/backdrop.test.tsx`, root test): with the app-wide backdrop on, the home image stays after the
      home registration is gone (no clearing after `backdropLingerMs`); a `page` registration wins and on its
      removal the home image comes back; `kind` defaults to `page`; with any of the three switches off the image
      clears after `backdropLingerMs` as before and nothing is stored; on a cold start the stored entry of the same
      user is painted only after presentation and `me` are loaded and on, one of another user id is not and is
      deleted; `signedOut` deletes the entry and clears the layers at once; a failed `page` layer is dropped and the
      layer below stays visible; a failed remembered image forgets the entry; home without a carousel forgets it once loaded, home still
      loading keeps it; a slide without image keeps the previous one; master off: no `data-backdrop` on a detail page;
      suppressed (player routes) paints nothing at once; `data-backdrop` is set exactly while a layer is painted;
      no storage available -> no throw, memory still works.
- [x] Contrast unit test (`web/src/ui/backdropContrast.test.ts`, reads `styles.css` and `media.css` raw and parses
      the custom properties per mode and accent, the `color-mix` shares, the scrim and the layer opacity; a missing
      value fails): computes the WCAG ratios of every sidebar and main-area text token (>= 4.5) and of focus
      ring, sidebar icon buttons and drag handle (>= 3) against the worst-case composite (two stacked layers, white
      pixel in dark, black in light mode, after the per-mode image filter) from the values used in the CSS, for both modes and every accent.
- [x] Unit tests for both switches: the admin settings page sends `ambientBackdropEnabled` and disables it while
      `backdropEnabled` is off; the account page sends `ambientBackdrop` and disables it with the hint while the server
      has it off.
- [x] E2E (`web/e2e/backdrop.spec.ts`, own restricted user via `createUser` with access to the spec's library only, settings reset at the end): after the home page,
      a library page and the search page show the home backdrop image (same image id as the visible slide);
      `data-backdrop` is set and, in dark mode, the computed `::before` background of the sidebar column has alpha < 1; after a
      reload on the library page the remembered image shows again; the player page shows none; after switching the
      user setting off the library page shows no backdrop after the linger time; CLS on the library page < 0.1
      (`expectStable` moved from `browse.spec.ts` to `e2e/helpers.ts` and used by both).
- [x] `browse.spec.ts` "Skelette (D128)" stays green: CLS < 0.1 on home and detail page.
- [x] a11y E2E (`a11y.spec.ts`), `age.spec.ts` and `browse.spec.ts` green with the new fixture (regression guard;
      axe reports text over images only as incomplete, the contrast test above is the real check); the computed
      values are recorded in `web/src/appearance/CLAUDE.md`.
- [x] Blur is 20 px for every backdrop (`media.css`), no inline style attribute anywhere (CSP), cross-fade only
      without reduced motion.
- [x] Strings de and en for every new key, wording per `docs/sprache.md`.
- [x] Docs updated: D151 in `docs/OPEN_QUESTIONS.md`, `docs/features/DATA_MODEL.md` rows, `web/src/ui/CLAUDE.md`
      (stage 4 paragraph), `web/CLAUDE.md` (the one line saying `ui/PageBackdrop` queries `backdropEnabled` only
      with an image, replaced without growth), `web/src/routes/CLAUDE.md` (pointer at the translucent column),
      `src/Snugshelf.Server/CLAUDE.md` (server settings line), OpenAPI description of `/server-settings`, release
      test plan items for the migration and a manual check (real library with bright artwork, dark and light mode,
      sidebar and page title readable, player pages without backdrop, switch off per user and per server).
- [x] Design canvas updated for home, a library page, detail page, account and admin settings; `design-cli synced`.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` on the final plan tree; integration tests of the new tests
      green against a manual `postgres:18` on the Docker host (`SNUGSHELF_TEST_PG`).
- [x] Roadmap task "Look E, backdrop" ticked in M7.

## Post-merge checks

- The origin/main pipeline after the developer's push is green (qualified CI replaces the local full run), incl.
  `e2e` and `test:server:pg18`.

## Open questions

None.
