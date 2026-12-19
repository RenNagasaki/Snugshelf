# Home F: random selection in the home carousel

Implementation plan: [2026-12-10-home-random-carousel](../plans/2026-12-10-home-random-carousel.md)

## Goal

The home carousel (hub `featured`, "Neu auf deinem Regal", D121/D125) can show a random selection of movies and
series instead of the newest ones. Every person chooses for themselves between "newest" and "random" and, for random,
which of their libraries the selection is drawn from (the "carousel choice"). A new page load draws a new selection;
within one loaded page (SPA navigation, item events that refetch the home hubs) the same seed is reused, so the
selection only changes when a title enters or leaves the top of the seeded ranking (a scan adding a title that ranks
higher, a title being removed), never as a full reshuffle.
Developer decisions 2026-12-10 (session of this plan): the carousel is the block that changes (not the
"Frisch eingeraeumt" rows); the choice is a per-user server field (synced across devices and later apps, like the
sidebar order of D150), not browser-local; random means one mixed set from all picked libraries.

## Starting point

- `src/Snugshelf.Metadata/Home/FeaturedHub.cs`: the 5 newest movies/series (`Limit`) over the visible libraries,
  restricted to `ServerSettings.FeaturedLibraryIds` when that is not empty (D125), one result without a library.
  Newest per library comes from `RecentlyAddedHub.NewestAsync` (shows count by their newest visible episode). Home hub
  notes live in `src/Snugshelf.Metadata/Items/CLAUDE.md`.
- `src/Snugshelf.Server/Api/HomeEndpoints.cs` `GET /home` builds the viewer from the token
  (`ItemService.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user))`), collects every `IHomeHub` with a
  `HomeContext(Now, Limit)` (`src/Snugshelf.Data/Home/IHomeHub.cs`) and builds the cards, filtered again by
  `VisibleItemsFor`. `tests/.../Cleanup/Candidates/KeepAndHubTests.cs` constructs `HomeContext` positionally.
- There is no random ordering anywhere in the server and no injectable randomness.
- Per-user preferences: `themeMusic` (D125) and `ambientBackdrop` (D151) are fields of `PUT /users/me`; the sidebar
  order (D150, a list) has its own endpoint `PUT /users/me/sidebar-order` and the user-only client event
  `sidebar-order`, because `PUT /users/me` replaces the playback preferences as a whole. The WebUI saves it with a
  delayed, serialized save (`web/src/ui/sidebar/api.ts`).
- WebUI: `pages/browse.tsx` shows `HomeCarousel` from `featuredCards(hubs)` (`browse/home.ts`) only with `homeHero`
  (appearance, server-wide) and the shelf `featured` (browser-local per person, `/sections`, D129). The home query
  (`browse/queries.ts` `homeQuery`, key `itemKeys.home()`) is invalidated by item, item-state, library and cleanup
  events (`ui/items.ts`), so it refetches while the page is open. `home.stageEyebrow` is both the visible eyebrow and
  the region name of the carousel; `backdrop.spec.ts` and `appearance.spec.ts` find the region as "New on your shelf".
- D151: the app-wide backdrop follows the carousel slide (`kind: 'home'`) and `pages/browse.tsx` calls
  `forgetHomeBackdrop()` once home is loaded without a carousel.
- CLS: the home skeleton reserves the carousel by the remembered shape (`homeShape`, fixed height 27.5rem).

## Scope

1. **User fields** (decision D152): `User.HomeCarouselRandom` (bool, default false) and
   `User.HomeCarouselLibraryIds` (`List<Guid>`, stored like `ServerSettings.FeaturedLibraryIds` as comma text,
   `HasMaxLength(2000)`, non-null with default `""` for existing rows, max 50 entries). Migration
   `AddHomeCarouselChoice` for both providers.
2. **API (D150 pattern, every signed-in user incl. guests and API keys):** `GET /users/me` returns
   `homeCarousel: { mode: "newest" | "random", libraryIds: string[] }` (C# `string Mode`). New endpoint
   `PUT /users/me/home-carousel` with body `{ mode, libraryIds? }` replaces both values and returns the stored choice:
   `mode` other than `newest`/`random` -> 400 `request.invalid`; missing `libraryIds` = `[]`; duplicates removed before
   the limit check; more than 50 distinct ids or an id that is not a library the caller sees -> 400 `request.invalid`.
   Visibility in `GET` and `PUT` uses the same viewer as `/home` (`ItemService.ViewerAsync` from the token, so an admin
   API key without admin rights validates like `/home` filters). `GET` drops stored ids that are not visible right now
   (they stay stored and come back if the library becomes visible again, e.g. after `cancel-delete`; the next save
   removes them). `homeCarousel` is `null` in `GET /users` and `GET /users/{id}`; the data export only carries name and
   locale and stays unchanged. Every `/users/me` response (also of `PUT /users/me` for playback prefs, which the
   account page writes into the `me` cache) carries `homeCarousel`. The new `PUT` accepts an empty body
   (`EmptyBodyBehavior.Allow`) and answers it 400 `request.invalid` (mode missing); a malformed GUID gets the framework
   400 without `code`, stated in the description. The selectable set is exactly `RecentlyAddedHub.VisibleLibrariesAsync`
   (visible, not deleting, no clip libraries), the same set the WebUI lists. After a successful `PUT` the server publishes the client event `home-carousel`
   (`{ mode, libraryIds }`) to the user's own connections only (`EventVisibility` like `sidebar-order`).
3. **Library set** for random: the user's ids intersected with `RecentlyAddedHub.VisibleLibrariesAsync` (visible, not
   deleting, no clip libraries). Empty list, or an intersection that became empty, = the server default set
   (`featuredLibraryIds`, else all visible), the same set the newest mode uses. A non-empty user choice overrides the
   server default set for this user (visibility stays the limit).
4. **Random hub content:** candidates = visible movies and visible series that have at least one visible episode (the
   join rule of `RecentlyAddedHub.NewestAsync`) in the library set. `RandomPick.Take(ids, count, seed)` ranks every
   candidate by a fixed 64-bit key: `lo`/`hi` = the two little-endian `ulong` halves of `Guid.ToByteArray()`,
   `key = Mix(Mix(Mix((ulong)(uint)seed) ^ lo) ^ hi)` with `Mix` = the SplitMix64 finalizer (constants fixed in D152),
   ascending (not `System.Random`, whose seeded sequence is not guaranteed across runtime versions and maps `seed` and
   `-seed` alike), ties by `Guid.CompareTo` in memory (never SQL ordering: `uuid` and SQLite text sort differently), and
   takes the first `FeaturedHub.Limit` (5). Fewer candidates = all of them in rank order; none = no `featured` hub (as
   today). Adding one candidate changes the selected set by at most one id and keeps the relative order of the others;
   removing a selected candidate replaces exactly that one by the next-ranked candidate. Slide positions can shift.
5. **Mode in the hub (API-first):** `HomeHubResult` and the `GET /home` hub view get an optional `mode`, set only for
   the `featured` hub (`newest` or `random`), so every client labels the carousel from the same response as its
   slides.
6. **Seed:** `GET /home?seed=<int32>` (optional, any int32 incl. negatives; a non-integer or out-of-range value gets the
   framework 400 without `code`, stated in the `getHome` description). Without `seed` the server takes one from an
   injected `IHomeSeedSource` (interface + implementation over `Random.Shared`, in `Snugshelf.Data/Home`, registered in
   `MetadataModule`). The newest mode ignores the seed. OpenAPI: "the same seed gives the same selection as long as the
   candidates do not change". `HomeContext(DateTimeOffset Now, int Limit, int Seed = 0)` keeps existing callers
   compiling.
7. **WebUI seed:** one int32 per document load (`browse/homeSeed.ts`, drawn lazily from an injectable source, default
   `crypto.getRandomValues`, which is allowed in an insecure context; set/reset helpers for tests), sent by `homeQuery`
   and the home preload; query key unchanged so event invalidations still hit. A reload draws a new one.
8. **WebUI setting** on `/sections`, inside the `featured` card below its switch: a `fieldset` with `legend` and two
   radios "Neueste"/"Zufällig" (en "Newest"/"Random"), and, in random mode, a second `fieldset` with one checkbox per
   visible browsable library and the hint that none ticked = the libraries the server shows in the carousel (exact
   text per `docs/sprache.md`). Without browsable libraries a hint replaces the checkboxes. The choice stays editable
   while the shelf is off on this device or `homeHero` is off (it is a server setting that other devices use); a hint
   says the carousel is hidden here. The radio group renders from the start (disabled while `me` loads) so the card
   does not jump. Saving follows `ui/sidebar/api.ts`: local draft, one `PUT` in flight, the latest draft wins, `me`
   updated from the last response only, then `itemKeys.home()` invalidated; the event `home-carousel` updates `me` and
   invalidates home on other open tabs and devices; it is bound globally in `web/src/main.tsx` like the D150 event and
   ignored while an own save is in flight. On a 400 the page refetches `me` and `/libraries` and keeps the
   error visible (`ErrorText`). Real umlauts in `de` strings.
9. **Carousel label** follows `hub.mode`: newest keeps `home.stageEyebrow` (en "New on your shelf" stays, two E2E specs
   depend on it), random uses a new key (e.g. "Zufällig aus deinem Regal" / "Picked from your shelf", final wording per
   `docs/sprache.md`); the region name follows the visible eyebrow. The `/sections` label of the shelf stays.
10. **D151 and CLS unchanged in behaviour:** the random carousel registers its slide as the `home` backdrop exactly like
   today (a cold start crossfades from the remembered image to the new first slide, accepted); without candidates
   there is no carousel and `forgetHomeBackdrop()` runs as today. Carousel height and skeleton shape stay, CLS on home
   < 0.1. `prefers-reduced-motion` keeps the current carousel behaviour (no new animation).
11. **Cost:** the random mode candidate query is measured in `BrowseBenchmark` on its 50,000-movie fixture, both
   providers, p50/p95 recorded in `src/Snugshelf.Metadata/Items/CLAUDE.md`; target p95 < 100 ms on the reference
   environment values of the benchmark. The benchmark covers movies and a series library with episodes (the
   show/episode join). A missed target stops the plan and goes to the developer; it is never accepted silently.
   `homeHero` off still computes the hub (appearance is client-side), accepted and noted in D152.
12. Design canvas: the `/sections` screen with the new choice and the home stage label in random mode.

## Out of scope

- Package G (icon buttons), splitting `web/CLAUDE.md`, e2e flakes this change does not touch, more backdrop
  visibility (token changes).
- Random content for the "Frisch eingeraeumt" rows or any other hub; random sorting in library grids.
- Changing the server-wide `featuredLibraryIds` admin setting or `homeHero`.
- Moving the browser-local shelf switches (D129) to the server.
- A "shuffle again" button on the home page; pinning the client-side selection against single-slot changes.

## Acceptance criteria

- [x] `GET /users/me` returns `homeCarousel: { mode: "newest", libraryIds: [] }` for a new user (also a guest);
  `PUT /users/me/home-carousel` with `{ mode: "random", libraryIds: [A, A] }` stores and returns
  `{ mode: "random", libraryIds: [A] }` for that user only (a second user still gets the default); `PUT /users/me`
  (playback prefs) keeps the choice; mode `"shuffle"`, 51 distinct ids or the id of a library the caller cannot see
  -> 400 `request.invalid`; missing `libraryIds` stores `[]`; an id whose library is deleting or deleted is not in the
  `GET`; a clip library id -> 400; an empty body -> 400 `request.invalid`; the response of `PUT /users/me` carries the
  stored `homeCarousel`; `homeCarousel` is `null` in `GET /users` and `GET /users/{id}` (integration tests, both
  providers).
- [x] The event `home-carousel` reaches the user's own subscription with the stored choice and no other user's, not even
  an admin's (integration or server unit test like `sidebar-order`).
- [x] Migration `AddHomeCarouselChoice` exists for both providers, the migrations check of `verify.js` is green.
- [x] `GET /home` in random mode with libraries [A] returns a `featured` hub with `mode: "random"` whose items all lie in
  A and are visible to the user (an age-restricted item, an item of an invisible library and a series without a
  visible episode are never picked), at most 5, no duplicates; `?seed=42` twice gives the same ids in the same order,
  equal to `RandomPick.Take` on the known candidates; two fixed seeds give the asserted, different lists
  (`!SequenceEqual` checked); `?seed=-7` works, `?seed=abc` -> 400; without `seed` the injected `IHomeSeedSource`
  decides (replaced in the test, result equals `?seed=<that value>`); newest mode returns `mode: "newest"`, ignores
  `seed` and `HomeTests` stays green (integration tests, both providers).
- [x] Random mode with an empty list uses the server `featuredLibraryIds` set; a non-empty user list overrides it; a user
  list whose libraries all became invisible falls back to the default set (integration tests).
- [x] Unit tests of `RandomPick` (`tests/Snugshelf.Metadata.Tests/Home/RandomPickTests.cs`): golden vector (12 fixed
  GUIDs, seed 42 -> literal expected list), count `min(limit, n)`, no duplicates, only candidates, input order does
  not matter, empty input -> empty, `seed` and `-seed` differ; with literal lists: adding one candidate changes the
  selected set by at most one id and keeps the others' relative order, removing a selected candidate replaces exactly
  it by the next-ranked one.
- [x] `BrowseBenchmark` measures the random mode (movies and a series library with episodes) on both providers;
  hub p95 < 70 ms on both (developer decision 2026-12-10 after the first run, 98/77 ms: optimize first, leaving room
  for the slower reference environment), split into movie query, series query and pick; values recorded in
  `Metadata/Items/CLAUDE.md`. Series candidates via an `EXISTS` (visible season with a visible episode) instead of the
  episode join, top-5 selection instead of a full sort (same result, golden vector unchanged).
- [x] `docs/api/openapi.json` and `web/src/api/schema.gen.ts` contain `homeCarousel`, `PUT /users/me/home-carousel`, the
  hub `mode`, the `seed` parameter and the event; `npm run api:check` green.
- [x] WebUI unit tests: the seed is drawn once per module load and sent with every `GET /home` (also after an
  invalidation); `/sections` shows the mode choice (rendered disabled while `me` loads), shows checkboxes only in
  random mode with the exact hint text, two quick clicks end in one stored state containing both (serialized save),
  a 400 refetches `me` and libraries and shows the error, the event `home-carousel` updates `me` and is ignored while an
  own save is in flight, saving playback prefs on `/account` keeps the choice in the `me` cache; the carousel label and
  region name follow `hub.mode`; WebUI code tolerates a `me` without `homeCarousel`.
- [x] E2E `web/e2e/home-random.spec.ts` (own user with access to two own libraries A and B from
  `web/e2e/fixtures/media/home-random/{a,b}`, at least 2 titles each, setting reset at the end): random mode with only A
  ticked shows the random label and only titles of A, never of B; a reload still shows only titles of A; switching back
  to newest shows the newest label; axe clean on `/sections`; user and libraries A and B removed in `afterAll`; `expectStable` (CLS < 0.1) on home in random mode. Its own
  Playwright project after `<run>-items`, regex added to `otherSpecs`.
- [x] `browse.spec.ts` "Skelette (D128)", `backdrop.spec.ts` and `appearance.spec.ts` stay green.
- [x] Strings de (real umlauts) and en for every new key, wording per `docs/sprache.md`; no inline style attribute (CSP).
- [x] Docs updated: D152 in `docs/OPEN_QUESTIONS.md`, rows in `docs/features/DATA_MODEL.md`, `src/Snugshelf.Server/CLAUDE.md`
  (user prefs and the `featuredLibraryIds` line: default set of the carousel in both modes, a user choice overrides
  it), `src/Snugshelf.Metadata/Items/CLAUDE.md` (home: random mode, `RandomPick`, seed, library set, benchmark value),
  `web/e2e/CLAUDE.md` (section for the new project and fixtures), `web/src/browse/CLAUDE.md` (D121 line: newest or random per D152, `homeSeed.ts`, sections choice, label by
  `hub.mode`), `docs/ARCHITECTURE.md` home row (`featured` with `?seed`), `docs/release/TESTPLAN.md` (migration item;
  manual check; mixed state: an old WebUI tab sends no seed and reshuffles on refetch until reload, accepted; old
  clients never send `homeCarousel`, so nothing is reset), code doc comments of `FeaturedHub` and `HomeCarousel`.
- [x] Design canvas updated (`/sections` screen and home stage label); `design-cli synced`.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` on the final plan tree; the new integration tests green on
  SQLite and on a manual `postgres:18` on the Docker host.
- [x] Roadmap task "Home F, random carousel" ticked in M7.

## Post-merge checks

- After the developer's push: the origin/main pipeline is green (incl. `test:server:pg18` and `e2e`).

## Open questions

None. (Developer decisions 2026-12-10: carousel, per-user server field, one mixed set. Choices taken in the plan after
the review and shown for the OK: own endpoint and event like D150, mode in the hub response, hash ranking instead of
a shuffle, choice editable while the carousel is hidden on this device.)
