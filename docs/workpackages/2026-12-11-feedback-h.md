# Feedback H: edge findings and a fast random carousel

Implementation plan: [2026-12-11-feedback-h](../plans/2026-12-11-feedback-h.md)

## Goal

Seven findings of the developer on `:edge` (2026-12-11, after Look G) and the missed benchmark of Home F, in one
plan (developer decision 2026-12-11):

1. "Faecher" (`/sections`) is a personal setting: it moves from the main navigation into the settings group; the header
   link "Regal umraeumen" goes away.
2. Discover detail page: trailers become a manual carousel showing one large trailer at a time, at least twice the size
   of today's tiles.
3. A kept keep mark ("Behalten") names how long it holds in its accessible name and tooltip.
4. The home carousel "Details" button becomes an icon link left of the pause button.
5. `/admin/users` becomes readable: a compact list plus a detail page per user.
6. The sections block "Neu auf deinem Regal" is renamed "Auf deinem Regal".
7. In random mode the carousel gets a reshuffle icon button between the details link and pause.
8. The random carousel hub meets its criterion (p95 < 70 ms on both providers in the reference environment): the
   reference run of 2026-12-11 measured SQLite 106 ms, Postgres 32 ms; a candidate cache removes the per-request read
   of all candidate ids.

Developer decisions 2026-12-11 (this session): users page = list + detail page `/admin/users/$id` (not a dialog or an
expandable row); kept keep mark wording = duration plus action ("Behalten bis <date> - nicht mehr behalten",
"Ohne Ende behalten - nicht mehr behalten"; exact punctuation per `docs/sprache.md`), unkept stays "Behalten";
trailers = one large trailer at a time with previous/next, position, swipe, no auto rotation; the header link
"Regal umraeumen" is removed (not kept).

Developer decisions after the plan review (2026-12-11): the users list rows carry no actions, they link to the detail
page; reset code, disable/enable, role change and delete (with the purge-history choice) are text buttons on the
detail page (D153 stays as it is: "Make admin" keeps its text); the English block name is "On your shelf" although
the glossary uses it for "available" (collision accepted); "twice the size" of a trailer means twice the width
(at least 44rem at 1440 px, measured in E2E).

## Starting point

- `web/src/routes/browse.tsx`: nav entry `sections` (group `main`, order 7) and the header slot `RearrangeLink`
  (order 20, "Regal umraeumen"). Settings group (D129 stage 9, D150): entries declare `paths`, today `/account`,
  `/keeps`, `/devices`, `/requests` (`web/src/routes/CLAUDE.md`). The per-user sidebar order (D150,
  `User.SidebarOrder`) may hold the key `sections`; the server accepts free-form keys (`SidebarOrderRules`).
- `web/src/pages/sections.tsx`: switches per shelf (browser-local, D129) and `CarouselChoiceFields` (D152). The block
  label is `sections.items.featured.label` "Neu auf deinem Regal" / "New on your shelf"; `settings.json` and
  `account.json` (de, en) quote that name in hints. The carousel eyebrow `home.stageEyebrow` uses the same words.
- `web/src/browse/HomeBlocks.tsx` `HomeCarousel`: slide actions hold a primary text link "Details"; controls (pause,
  previous, dots, next) render only with more than one card. The seed (`browse/homeSeed.ts`) is drawn once per document
  and sent with every `GET /home` (`browse/queries.ts`).
- `web/src/discover/Trailers.tsx`: a horizontally scrolling row of 16-22rem tiles (`discover.css` `.trailer-row`),
  click embeds `youtube-nocookie`, link-only when embedding is off or blocked by the CSP (D149).
- `web/src/cleanup/CleanupSlots.tsx`: keep icon button; kept -> "Nicht mehr behalten". `CleanupBadge`
  (`src/Snugshelf.Core/Cleanup/ItemCleanupInfo.cs`, built in `src/Snugshelf.Data/Cleanup/ItemCleanupInfo.cs`) carries
  `KeptByMe` but not the expiry of the mark.
- `web/src/pages/users.tsx` (546 lines): one table row per user with age rating, three unlabelled limit fields, keep
  quota, request rights and two quota forms, four Save buttons, the "May create channels" switch with a long hint
  inside the age column, text buttons "Reset code", "Disable", "Make admin" and an icon delete. `GET /users`,
  `GET /users/{id}`, `PATCH /users/{id}` exist.
- `src/Snugshelf.Metadata/Home/FeaturedHub.cs`: random mode reads all visible movie ids and all series with a visible
  episode per request (`CandidatesAsync`), then `RandomPick.Take`. Reference run 2026-12-11 (container 4 CPU/8 GB,
  commit 64888f7): hub p50/p95 SQLite 98/106 ms, Postgres 26/32 ms; movie read p95 SQLite 99 ms. Visibility =
  `VisibleItemsFor` (`src/Snugshelf.Data`), the same rule as `ItemViewer.CanSee`. Item changes publish domain events
  (`ItemsScanned`, `ItemsChanged`, `ItemsRemoved`, `ItemsMerged`, `ItemIdentityChanged`, `FilesDeleted`).

## Scope

- **Sections into settings:** `/sections` stays the route; its nav entry moves from `main` into the settings group
  (`paths: ['/sections']`, order 15 between `/account`+`/keeps` (10) and `/devices` (20)), the header slot
  `RearrangeLink` and its styles are removed. A stored sidebar order that still holds `sections` keeps working (the key
  is ignored in the main list).
- **Rename:** the block label (`sections.items.featured.label`) becomes "Auf deinem Regal" / "On your shelf"; the
  hints in `settings.json` and `account.json` (de, en) that quote the block by name follow it. The carousel eyebrows
  stay ("Neu auf deinem Regal" is still true in newest mode; random keeps its own eyebrow).
- **Carousel controls:** a details `IconLink` (icon `details`, name and tooltip "{{title}} ansehen" / "View
  {{title}}", glossary-conform, not "Zum Item") first in `.stage-controls`, then in random mode a reshuffle
  `IconButton` (icon `shuffle`, "Neu mischen" / "Shuffle again"), then pause, previous, dots, next. The text link
  "Details" in the slide goes away. The controls row always renders the details link (also with one card); pause,
  arrows and dots only with more than one card. Reshuffle draws a new seed for this document, refetches `GET /home`
  (cancelling an in-flight refetch) and shows slide 1, also when the answer is unchanged; it does not change the
  stored choice and does not affect other devices.
- **Trailers:** one trailer at a time, 16:9, full width of the content column up to 48rem (at least 44rem wide at
  1440 px, full content width at 390 px); previous/next icon buttons (disabled at the ends, like `HubRow`) and
  "n von m" / "n of m" only with two or more trailers; swipe and keyboard via scroll snap; no timer. Embedding rules of
  D149 unchanged (click plays in place; link-only when off or blocked); a playing trailer that is no longer the current
  slide loses its iframe.
- **Keep duration:** `CleanupBadge` gets `KeptByMeUntil` (`DateTimeOffset?`, the expiry of the caller's own unexpired
  non-locked mark; null when without end or not kept); documented in the OpenAPI document only (no other doc names
  the badge); `schema.gen.ts` regenerated. The kept button reads "Behalten bis <day> - nicht mehr behalten" or "Ohne
  Ende behalten - nicht mehr behalten" (en: "Kept until <day> - stop keeping", "Kept without an end - stop keeping";
  punctuation per `docs/sprache.md`), day as a local date.
- **Users:** `/admin/users` = invitation creation plus a compact table (name as a link to the detail page, role,
  status, last sign-in), no actions and no form fields in the rows. `/admin/users/$id` = `PageHeader` with the user
  name and a link back, then the account actions as text buttons (reset code with the code result, disable/enable,
  make admin/make user), labelled fieldsets: age rating, playback limits (three labelled fields, one Save), keep quota
  (one Save), requests (switches with immediate save as today, movie and season quota rows with visible labels, one
  Save for the quotas), Live TV ("May create channels" with its hint), and a danger section "Delete user" with the
  purge-history choice and confirmation. Behaviour of every field and action unchanged (same requests and bodies);
  errors such as "last admin" show next to the action. Unknown id -> a not-found notice with the way back; non-admins
  get the admin guard as on every admin page.
- **Candidate cache:** `IFeaturedCandidateCache` (interface + implementation, singleton, DI) in
  `src/Snugshelf.Metadata/Home/`: per library the movie and series candidates with what visibility needs, loaded on
  demand through `VisibleItemsFor(ItemViewer.Admin(...))`, filtered in memory per viewer with the Core rating rule of
  `ItemViewer` (no second implementation), invalidated per library by every write path that can change the candidate
  set or a rating. Paths without a domain event today get one: a new `LibraryAvailabilityChanged(LibraryId)` from
  `LibraryService` (delete and cancel-delete), and `MetadataRefreshJob` publishes its events also when the job ends by
  cancellation or error. `FeaturedHub` random mode uses the cache.
- **Docs:** decision D154 in `docs/OPEN_QUESTIONS.md` (incl. that the 70 ms target supersedes D152 (7), and the
  measured cold load), `docs/sprache.md` (symbol table rows `details`, `shuffle`; glossary "Faecher" without
  "Regal umraeumen"; the English block name), TESTPLAN section 23, `web/CLAUDE.md`, `web/src/routes/CLAUDE.md`,
  `web/src/browse/CLAUDE.md`, `web/src/cleanup/CLAUDE.md`, `web/src/player/CLAUDE.md`,
  `src/Snugshelf.Metadata/Items/CLAUDE.md`, the Claude Design canvas for every changed screen.

## Out of scope

- Changing keep or protect semantics, quotas or the keep form.
- New user settings or API endpoints for users (the detail page uses the existing users data and endpoints);
  per-user library access stays on the libraries page; the D153 rule for text buttons.
- Changing the stored carousel choice from the carousel, syncing a reshuffle across devices, a newest-mode reshuffle.
- Trailer sources, embedding policy (D149), the gallery.
- Converting the remaining design canvas screens not touched here; splitting `web/CLAUDE.md`.
- Fixing the shared Docker host (handed to the infra repo on 2026-12-11).

## Acceptance criteria

- [ ] `/sections` is reached from the settings navigation (order 15) and no longer from the main navigation; the
  header link "Regal umraeumen" and its styles are gone; a stored sidebar order containing `sections` renders the main
  list without it and without an error (unit tests, `sidebar.spec.ts` and `browse.spec.ts` updated).
- [ ] In `web/src/i18n/locales/` the block label reads "Auf deinem Regal" / "On your shelf" and the hints in
  `settings.json`/`account.json` name the block that way; "Neu auf deinem Regal" remains only as
  `home.stageEyebrow` (grep over `web/src/i18n/locales/`).
- [ ] Home carousel: the details icon link (name = tooltip "<title> ansehen" / "View <title>", 44 px) is the first
  control and points to `/item/<id>` of the current slide, with one and with three cards; in random mode the reshuffle
  button sits between it and pause, a click sends `GET /home` with a different seed and shows slide 1 even when the
  answer is unchanged; in newest mode there is no reshuffle button (unit tests); `home-random.spec.ts` covers reshuffle
  on prefix and lan.
- [ ] Discover detail: one trailer at a time; measured in E2E with a mocked detail answer: the slide is at least 44rem
  wide at 1440 px and spans the content width at 390 px without horizontal page scroll; previous/next (disabled at
  the ends) and "n of m" only with two or more trailers; no automatic change after 60 s (fake timers); link-only mode
  unchanged; a playing trailer that is no longer current has no iframe (unit tests).
- [ ] Kept keep mark: name and tooltip are "Behalten bis <day> - nicht mehr behalten" with an expiry and "Ohne Ende
  behalten - nicht mehr behalten" without (en accordingly); `keptByMeUntil` equals the caller's own unexpired mark's
  expiry, null without end, null when only another user keeps the item, null after expiry (integration test on both
  providers, web unit test independent of the runner's time zone); `npm run api:check` green.
- [ ] `/admin/users` rows hold no buttons and no form fields, the name links to `/admin/users/<id>`; the detail page
  shows the account actions and the labelled sections, each limit or quota form has exactly one Save, delete with the
  purge-history choice works from there, every former behaviour works (unit tests per section incl. the 409 "last
  admin" error, unknown id notice); `admin.spec.ts`, `onboarding.spec.ts`, `playback-admin.spec.ts`,
  `item-state.spec.ts` updated through one shared helper; no horizontal scroll at 390 px.
- [ ] Candidate cache: for admin, a user without age limit, `MaxAge` 12 with unrated shown and hidden, a user with one
  of two libraries and a user without libraries, the cached candidates equal `FeaturedHub.CandidatesAsync` from the
  database, including a series whose visible season holds only a too-high episode and whose visible episode sits in a
  too-high season (not a candidate) (integration test on both providers). After each write path the next hub call
  reflects it without a restart: scan add, scan remove, scan reactivate, metadata refresh rating change, refresh
  merge, editor rating change, fix-match identity change, library delete, cancel-delete (also after a partial purge),
  a refresh job cancelled after a committed rating change, library access change (integration tests). A load that
  overlaps an invalidation is returned to its waiting callers but never stored; the next call loads again (unit test
  with a gated loader).
- [ ] `BrowseBenchmark` random carousel hub p95 < 70 ms (warm) on SQLite and on Postgres in the reference environment
  (container 4 CPU/8 GB, `DOTNET_PROCESSOR_COUNT=4`, `tools/bench.sh --filter-class "*BrowseBenchmark"`); the line
  also reports the first call after an invalidation (cold), recorded with the warm values in
  `src/Snugshelf.Metadata/Items/CLAUDE.md` and D154; TESTPLAN section 21 benchmark ticked.
- [ ] Every changed screen is in the Claude Design canvas (design-cli synced); every new string exists in de and en;
  `expectNoAxeViolations` covers `/sections`, `/admin/users` and a user detail page; `VERIFY_LEVEL=quick node
  .claude/verify.js` green.
- [ ] D154 recorded, `docs/sprache.md` updated, TESTPLAN section 23 added, the touched CLAUDE.md files updated.

## Post-merge checks

- origin/main pipeline after the developer's push green, including `e2e` (prefix and lan) and `test:server:pg18`.
- On `:edge`: the manual items of TESTPLAN section 23.

## Open questions

None.
