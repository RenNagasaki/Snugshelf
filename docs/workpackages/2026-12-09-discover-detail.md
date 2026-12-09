# Discover C: detail page, trailers, images, cast and person titles

Implementation plan: [2026-12-09-discover-detail](../plans/2026-12-09-discover-detail.md)

## Goal

A Discover title gets its own page that feels like a library item: backdrop, poster, facts with TMDB rating and age
rating, tagline and overview, embedded trailers, an image gallery, the cast and the key crew, and the request button of
Requests B. Today a Discover card is a dead end unless the title is on the shelf. The cast opens local person pages, so
Discover now writes TMDB people into the local `Person` table, and a person page lists both the person's titles on the
shelf and every other TMDB title of the person as Discover cards (developer, 2026-12-09). Trailers are embedded from
YouTube's privacy-enhanced domain; an admin can switch embedding off per server, then the page links out instead.

## Starting point

- D127 Discover: `GET /discover` lists, `GET /discover/{kind}/{tmdbId}` (D146, request dialog data: title, overview,
  poster, seasons, availability, rights), watchlist wishes. `DiscoverCard` links only titles on the shelf (`/item/$id`).
- `TmdbClient.GetTitleAsync` reads `/movie|tv/{id}` with genres and external ids only; no images, videos, credits,
  release dates or ratings.
- Image pass-through `CandidatePosters` (D120): `api/v1/images/tmdb{path}?st=`, always `w185`, references `tmdb:`,
  `tmdb-profile:`, `tmdb-discover:` signed per user, in-memory cache of at most 200 images for 10 minutes. CSP
  `img-src 'self'`, no `frame-src`, `Referrer-Policy: no-referrer` (`SecurityHeaders.cs`, static string).
- D124 people: `Person` (unique `TmdbId`, `ProfilePath`, details from TMDB on opening), `GET /people/{id}` answers 404
  `person.not_found` unless the person has a visible movie or show. Housekeeping `OrphanMetadataStep` deletes every
  person without a `Credit`.
- `ServerSettings` (D120/D125: `BackdropEnabled`, `ThemeMusicEnabled` ...), read by everyone through
  `GET /playback/presentation`, written by admins through `PUT /server-settings`; WebUI `pages/settings.tsx`.
- Requests B: `web/src/requests/RequestButton.tsx` (`CardRequestButton`, `ItemRequestAction`) with the Standard / 4K /
  Custom menu and the send state.
- Item detail page (`web/src/item/detail/ItemDetailView.tsx`): `PageBackdrop`, poster, `Facts`, cast row of
  `PersonCard`, crew list. Library items have no trailers.

## Scope

1. **TMDB details** (Metadata): one call `/{movie|tv}/{id}` with `append_to_response` for images, videos, credits
   (`aggregate_credits` for shows), release dates (movies) or content ratings (shows) and, on a non-English server,
   translations. Image and video languages `{base language},null,en` (`MetadataLanguages.Base`). Title, overview and
   tagline in the server language, English as fallback (D120). Certification through the existing
   `MovieCertification`/`ShowCertification` helpers (one rule for items and Discover). Cached in memory 30 minutes per
   kind, id and language, at most 300 entries.
2. **`GET /discover/{kind}/{tmdbId}/details`** (all signed-in users): title, original title, year, tagline, overview,
   genres, runtime in minutes (movie `runtime`, show first `episode_run_time`, `null` when missing or empty), content
   rating (raw certification of the Discover region `DiscoverService.RegionOf(server language)`: `xx-YY` -> `YY`,
   otherwise `US`) and the mapped age (`null` when that country has no table or the value is unknown), TMDB rating
   (0-100 like `DiscoverEntry.rating`) and vote count, poster and backdrop URL, gallery (at most 20 backdrops and 10
   posters, each with a thumb and a large URL), trailers (YouTube only, types Trailer and Teaser, key validated,
   official first, then newest, at most 10), cast (at most 20 by order) and crew (movies: directors, then writers;
   shows: `created_by` as kind `writer` with role `Creator` first, then directors and writers from
   `aggregate_credits` by `total_episode_count`; one entry per person with the jobs joined in `role`; at most 10),
   each with the local person id and the existing `CreditKind` values; plus `itemId`, `watchlist`, `availability`
   exactly as the Discover lists compute them. Seasons stay in `GET /discover/{kind}/{tmdbId}`, which the request
   button keeps using. A title TMDB marks `adult` answers 404 like an unknown one. Errors 400 `discover.id_invalid`,
   401, 404 `discover.not_found`, 503 `metadata.provider_unavailable`. Neutral fields only (D147). The OpenAPI
   description of the trailers says that a client embedding them sends a Referer (YouTube requirement).
3. **Image sizes**: the pass-through `GET /images/tmdb/{name}` (`ItemEndpoints.cs`) serves Discover images in sizes per
   kind (backdrop `w300`, `w780`, `w1280`; poster `w185`, `w780`; profile `w185`); the size is part of the signed
   reference, of the URL and of the cache key, the download URL uses it, an existing `tmdb-discover:<path>` token stays
   valid as `w185`; the fit of a size to its kind is enforced when signing; at request time a size outside
   {`w185`, `w300`, `w780`, `w1280`} is 400 `image.path_invalid` and a token signed for another size is 401
   `image.token_invalid`. The cache is bounded by bytes (32 MiB, thread-safe count, no entry above 4 MiB, on overflow
   expired entries first, then clear) instead of a count. Two simultaneous misses may download twice (accepted).
4. **Discover people**: the details call reads the local ids of the listed people by `TmdbId` (chunked), inserts only
   missing people through the context (name clipped to `Person.MaxNameLength`, name key through the `MetadataLinks` key helper the refresh uses, search key by the context, photo path when valid and within its length), never
   renames an existing row, fills `ProfilePath` only where it is empty, and stamps the new column
   `Person.DiscoverSeenAt` at most once a day per person (no write on a repeat view within a day). A unique-index race
   (two first views at once) clears the tracker, re-reads and inserts what is still missing, once; a stamp that hits a
   row housekeeping just deleted re-inserts it. Housekeeping keeps a person without credits while `DiscoverSeenAt` is
   younger than 30 days (`HousekeepingPeriods`).
5. **Person page**: `GET /people/{id}` also answers for a person with a TMDB id whose `DiscoverSeenAt` is set, even
   without a visible item. Its item list counts actor, director and writer credits of visible movies and shows (one
   entry per item); the person search ranking stays actor-only (D124). New `GET /people/{id}/titles` (with the same
   ETag handling as `getPerson`): the person's TMDB combined credits (cast plus crew in Directing or Writing) as
   `DiscoverEntry` list with `itemId`, `watchlist`, `availability` through the shared Discover annotation, deduplicated
   per kind and TMDB id, adult titles and talk/news shows dropped, newest first (no year last), at most 200 after
   sorting, cached 30 minutes (at most 300 people); empty for a person without a TMDB id; 404 like the person page; 503
   when TMDB is down. Profile photo URLs are signed for Discover people too (amends D124 (1)).
6. **Trailer setting**: `ServerSettings.TrailerEmbedEnabled` (default on, seed value in `HasData`) as
   `trailerEmbedEnabled` in `GET/PUT /server-settings` and `GET /playback/presentation`. When on, the CSP of every
   response, including the WebUI document `/`, gets `frame-src https://www.youtube-nocookie.com`; otherwise none beyond
   `default-src 'self'`. The CSP comes from a new singleton settings snapshot (loaded on first use, set after every
   replace, `true` when no database is registered as in the OpenAPI export), no database read per request. A tab opened
   before a change keeps its CSP; the WebUI falls back to the YouTube link when the frame is blocked.
7. **WebUI**: route `/discover/$kind/$tmdbId` with a loader; page like the item page (backdrop through `PageBackdrop`
   honouring the backdrop setting, poster, facts with rating, votes, age rating, runtime, genres, tagline, overview,
   availability badges, request button with the Requests B menu, watchlist toggle, link to the item when on the shelf;
   trailers: click loads the `youtube-nocookie` player with `referrerpolicy="strict-origin-when-cross-origin"`, nothing
   is loaded from Google before the click; with embedding off or blocked a plain link to YouTube in a new tab; gallery
   row with a large view in a dialog that steps through the images and closes with Escape; cast as `PersonCard` row
   linking to `/person/$id`; crew list; error states keep the page heading). Discover cards without an item link
   poster and title to the new page; cards on the shelf keep `/item/$id`. The person page gets a section
   "Noch nicht im Regal" / "Not on the shelf yet" with Discover cards from `/people/{id}/titles` without the titles that
   have an `itemId`. Admin settings get the trailer toggle. Every string in de and en, wording per `docs/sprache.md`.
   The design canvas is updated by the main session right after each wave that changed UI, in the same message as the
   wave merge.
8. **Docs**: decision D149 in `OPEN_QUESTIONS.md` (amends D120 (4), D124 (1) and (5), corrects the region wording of
   D127 (3); notes that Discover people and bios are not age-filtered, like Discover; no extra lock for the person
   upsert), DATA_MODEL (`Person.DiscoverSeenAt` with its retention, `ServerSettings.TrailerEmbedEnabled`), ARCHITECTURE
   section 11 (CSP), TESTPLAN items, CLAUDE.md files of the touched units, OpenAPI document and `schema.gen.ts`.

## Out of scope

- Trailers or extra images for library items (`ItemDetailView`), local trailer files.
- Ratings from other sources (IMDb, Rotten Tomatoes): TMDB has none.
- Age filtering of Discover for users with an age limit (Discover lists do not filter today; unchanged).
- Person search (`SearchAsync`) for people that only Discover knows: search stays limited to people with visible items.
- Server-side request logic, request dialog behaviour, packages D-G of the backlog, the jellyfin-ffmpeg cache item,
  backlog flakes, splitting `web/CLAUDE.md`.

## Acceptance criteria

Integration tests count only when they ran: the main session runs the named classes with
`dotnet test --project tests/Snugshelf.IntegrationTests -- --filter-class <class>` on the final tree before ticking.

- [ ] `DiscoverDetailsTests` (both providers): a movie and a show from a fake TMDB give the fields of scope 2, including
  the age for `de-DE` (DE), `en-US` (US) and `fr-FR` (raw value), the English fallback, the trailer filter and order, the
  image and crew limits, creators as `writer`/`Creator`, local person ids; adult -> 404; 400/404/503.
- [ ] Two parallel first views of a title with the same new cast create each person exactly once and both answer 200; a
  repeat view within a day writes nothing (both providers).
- [ ] Housekeeping deletes a credit-less person whose `DiscoverSeenAt` is older than 30 days and keeps one seen within
  30 days and one with a credit.
- [ ] `PersonTitlesTests` and the person page cases (both providers): `GET /people/{id}` 200 for a Discover-only
  person, 404 for a person without TMDB id and without visible items, a director's visible movie in the item list (this intentionally changes the existing `CastTests` expectation that a director-only person is 404);
  `GET /people/{id}/titles` deduplicated, filtered, sorted, capped, with `itemId` for a title on the shelf, empty without
  TMDB id, 503 when TMDB is down.
- [ ] The image pass-through serves each allowed size with the bytes of that size (also after a cache hit), keeps old
  `tmdb-discover:` tokens as `w185`, answers 400 for a size outside the list and 401 for a token signed for another size, and stays under the
  byte bound.
- [ ] With `trailerEmbedEnabled` on, `/` and an API response carry `frame-src https://www.youtube-nocookie.com`; after
  `PUT /server-settings` with it off, the next responses carry none and `GET /playback/presentation` says
  `trailerEmbedEnabled: false` (`SecurityHeaderTests` and the Appearance integration test).
- [ ] WebUI (Vitest): the Discover detail page renders facts, gallery (opens, steps, Escape), trailers (player only after
  the click; link when embedding is off or blocked), cast links to `/person/$id` and the request button; a Discover card
  without an item links to the page; the person page shows the "not on the shelf" section without titles that have an
  `itemId`; the settings toggle saves.
- [ ] `web/e2e/a11y.spec.ts` lists `discover/movie/603` and a person path; both render their heading in the error state.
- [ ] Every new string exists in `de` and `en`; new terms in `docs/sprache.md`.
- [ ] One migration `AddDiscoverDetails` created with `tools/add-migration.sh` for both providers; `npm run api:check`
  green on the final tree.
- [ ] Design canvas has the Discover detail artboard, the person page section and the settings toggle.
- [ ] D149, DATA_MODEL, ARCHITECTURE, TESTPLAN and the CLAUDE.md files of the touched units updated; roadmap task ticked.
- [ ] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final tree.

## Post-merge checks

- The origin/main pipeline after the developer's push is green, including `e2e` with the new a11y paths (qualified CI
  replaces the local full run).
- On `:edge` (TESTPLAN items): a Discover title opens its page; a trailer plays embedded in Chromium, Firefox and Safari,
  also under a plain-HTTP LAN address; with the setting off and the tab reloaded it is a link; a cast photo opens the
  person page with titles not on the shelf.

## Open questions

None. Decided with the developer on 2026-12-09: trailers embedded from `youtube-nocookie.com`, switchable off per
server (then links); gallery, TMDB rating with votes, age rating and cast on the page; the cast opens local person
pages and Discover writes local people; person pages also list titles not on the shelf; a card on the shelf keeps
linking to the item; the shelf section of a person page counts actor, director and writer credits; show creators are
writers with the role "Creator" (no new credit kind).

