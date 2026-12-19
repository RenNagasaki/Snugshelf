# M8 wave 1: server views

Implementation plan: [2026-12-16-m8-server-views](../plans/2026-12-16-m8-server-views.md)

## Goal

The server describes every non-admin view of a client as a view document over `/api/v1` (D158, D159,
`docs/features/VIEWS.md` binding): clients register their client catalogue, fetch root, views and sections, and get
only blocks, actions and engines they reported, with fallbacks resolved, store policy `apple` applied, the admin
capability respected and texts localized on the server. This is the base the Apple app (after M8), the Android app and
the WebUI rebuild draw on, and the base wave 2 plugs `IViewContributor` into. Alongside: the user's home shelves
(Faecher) move to the server, and reviews and recommendation notes get report and block (App Store guideline 1.2).

## Starting point

- Wave 1 schema is merged (D160): tables `ClientCatalogue` (hash, document, `CreatedAt`, `LastUsedAt`), `UserBlock`
  (blocker, blocked, `CreatedAt`, unique pair, not self, part of `SocialUserDeletionStep`), columns `User.Sections`
  (nullable JSON, unused so far, holds the home shelves) and `ServerSettings.AdminContact` (max 500, unused so far).
  This plan adds no migration.
- The addon contract and loader are merged (D161, contract 1.1.0 after D162). `src/Snugshelf.Addons.Abstractions/Views/`
  is reserved for the document model and owned by this plan; the assembly references nothing of the solution.
- Every operation VIEWS.md section 8 names as a source or action exists in `docs/api/openapi.json` (checked 2026-12-16,
  277 operations).
- The server has no text localization yet: `Addons/Http/RequestLanguage` resolves `en`/`de` from `Accept-Language`;
  problem `detail` texts are English; the WebUI holds every text in `web/src/i18n/locales/`. `User.Locale` (D162) and
  `UiLanguages.Effective` exist.
- Home shelves are a browser-only choice (`web/src/browse/shelves.ts`, `localStorage` key `snugshelf-shelves-<userId>`,
  key -> bool, keys `featured`, `continue-watching`, `recommendations`, `recently-added`, `surprise`, `next-up`,
  `watchlist`, `soon-deleted`).
- Store policy D147 shapes raw request answers for the WebUI today; there is no catalogue-driven policy yet. Merged
  items keep no old-id mapping (D67: the mapping exists only in the `item-merged` event).

## Scope

1. **Document model** in `src/Snugshelf.Addons.Abstractions/Views/` (VIEWS.md 4 and 5) with `a11y.decorative`, JSON
   shape exactly as VIEWS.md 4 and 8.4; contract version 1.2.0 (additive minor).
2. **Client catalogue** (VIEWS.md 3, 6.1, 6.2, 7.1): `POST /clients/catalogues` (`registerCatalogue`) with
   normalization, SHA-256 hash, 201/200, limits, refusals; `LastUsedAt` at most once a day per hash; a housekeeping step
   for entries unused for 180 days; `viewFormats` in `GET /system/info`; the `Snugshelf-Catalogue` header: 400
   `view.catalogue_required` on view endpoints, 409 `catalogue.unknown` for an unknown hash on view endpoints and on
   enriched raw operations only (every other operation, `registerCatalogue` included, ignores the header).
3. **Resolver** in the host, pure (document, context) -> document (VIEWS.md 6.4): block versions and fallback chains of
   the block catalogue v1 (6.6) at every block position, binding rules, engines, no web engine, icons, store policy,
   admin capability, empty sections, size limits.
4. **Model enrichment** (VIEWS.md 4.4, 9.2) on JSON: `labels` and `view` on every enriched model in documents and in
   raw operations called with a known catalogue hash, store policy `apple` and the admin-capability field rule on the
   same path, `labels`/`view` documented as optional on the enriched OpenAPI schemas; without the header raw answers
   stay byte-identical.
5. **Localization** (VIEWS.md 9): request language `User.Locale` > `Accept-Language` > server default; server text
   catalogue in German and English as ICU MessageFormat strings with CLDR plural rules through the NuGet package
   **`MessageFormat` 8.0.0** (author Jeff Hansen, repository jeffijoe/messageformat.net, MIT, approved by the developer
   on 2026-12-16; the nuspec carries no license, so `tools/licenses/exceptions.json` records MIT from the repository);
   numbers and dates with the .NET culture; wording per `docs/sprache.md`; server-localized problem `detail` for the
   codes this plan adds (`view.*`, `catalogue.*`, `social.*`).
6. **View endpoints** (VIEWS.md 3 as amended, 7.3, 10): `GET /views/root` (`getRootView`), `GET /views?route=<route>`
   (`getView`), `GET /views/sections/{sectionId}?route=<route>` (`getViewSection`); `route` is the whole route string of a `navigate` action including its own query
   (`surprise?seed=1`, `library/<id>/shelf?sort=title`), URL-encoded as one value, any other `getView` or
   `getViewSection` query parameter answers 400 `request.invalid`; a route table, 404
   `view.not_found` for unknown routes and hidden resources (never 403), ETag over the final body, the language and the
   catalogue hash (image window included through the body), 304, `Vary`, `Cache-Control`, a runtime guard on every
   `source`, `call` and `submit` URL, the OpenAPI schema of the document model.
7. **Covered views**: every route of VIEWS.md 8.1, 8.2 and 8.3 (own settings, with the new `settings/languages` row),
   plus the server route `surprise` (answers `redirect: item/<id>` or an empty state). Item views per kind behind an
   internal host `IItemViewBuilder`, library views behind `ILibraryViewBuilder` (core default without video terms;
   video kinds and the YouTube library page as host builders that wave 2 moves into the addons). Admin views
   (`admin/*`) are not built; only the rules that keep admin content away.
8. **Home shelves on the server**: `GET`/`PUT /users/me/home-shelves` (`getOwnHomeShelves`, `setOwnHomeShelves`) on
   `User.Sections`, an ordered list of `{ key, on }` (unknown keys stored and returned, clients ignore them), event
   `home-shelves` to the own user only; the `home` view applies order and switches; the current WebUI moves from
   `localStorage` to the operation with a one-time import and orders the home hubs by it.
9. **Report and block** (VIEWS.md 8.2): report a foreign review or recommendation note (admin notice, own rate limit);
   block, unblock and list own blocks; blocked users' reviews and recommendations hidden for the blocker everywhere;
   blocks in the data export; the admin contact (`ServerSettings.AdminContact`) editable for admins and readable by
   signed-in users (`GET /server/contact`, `getServerContact`); all of it in the API and the current WebUI.
10. **OpenAPI**: every new operation and schema in `docs/api/openapi.json` (exported, `npm run api:check` green), no
    listed break.
11. **Spec amendments** in VIEWS.md decided on 2026-12-16 (D163): view paths with the route as a query value; no server
    `redirect` for merged items (the client follows `item-merged`); `surprise` route; raw 409 scope; admin field rule on
    raw operations with the header; `targetFallback` is `false` under `apple`; no estimated completion field;
    `settings/languages`; `settings/export` as `handoff`; home row with the shelf keys.

## Out of scope

- Wave 2: `IViewContributor`, route and slot registration for addons, addon installation and updates, neutral core
  tables, first-party addons (the video and YouTube builders move there), addon translations and addon problem texts.
- Wave 3: library, item and addon settings forms; admin view routes (`admin/*`, defined by the WebUI rebuild plan).
- The WebUI rebuild on the views; the current WebUI changes only for the home shelves move, report and block, the
  blocked users list, the contact line and the admin contact field.
- Server-localized `detail` for existing core problem codes, including field errors of existing operations that
  described forms submit to (own new M8 roadmap task, added by this plan).
- Migrations of any kind (so no stored old-id mapping for merged items); the open WebKit backlog items.

## Acceptance criteria

- [x] `registerCatalogue` stores a normalized catalogue once per hash (201 then 200 with the same hash for a reordered
      equivalent document), refuses in the order size/entries (400 `request.invalid`, measured on the raw body bytes:
      64 KiB accepted, one byte more refused; 500/501 blocks; 50/51 engines; unknown platform), format (406
      `view.format_unsupported` with `minClientVersion`), primitives (400 `catalogue.primitives_missing`) (test).
- [x] View requests without the header answer 400 `view.catalogue_required`, with an unknown hash 409
      `catalogue.unknown`, also after a database restore that lacks the hash and after housekeeping removed a cached
      hash; an enriched raw operation with an unknown hash answers 409, while `POST /auth/refresh`, `registerCatalogue`,
      an image and `/events` with the same header answer as without it; `LastUsedAt` is written at most once a day;
      housekeeping removes an entry unused for 181 days and keeps one used 179 days ago (test).
- [x] `GET /system/info` carries `viewFormats: [1]`; with served formats overridden to `[2]`, `getView` for a format-1
      catalogue answers 406 with `minClientVersion` (test).
- [x] Resolver table test: one case per semantic block of VIEWS.md 6.6 with a catalogue that lacks it (resolved tree
      contains only reported pairs and ends in primitives), at every block position (section block, item template,
      children, `empty`, toolbar, form fields); the highest shared version; one case per engine (hand-off with a web URL,
      removal without, section dropped when nothing is left); `webEngine: false`; unknown icon; binding on a
      non-bindable prop; empty data section without `empty` dropped; limits (40 sections, 60 inline entries with
      `source.next` set to null so no entry is unreachable, 512 KiB); annotations never serialized (test).
- [x] Store policy `apple` in documents and on raw `listRequests`/`getRequest` with an `apple` catalogue header:
      `status` neutral with `labels.status` "requested" text for `pending`/`approved`/`sent`; `progress`, `failureCode`,
      `targetId`, `targetName`, `qualityProfileId`, `rootFolderPath`, `tags` null; `targetFallback` false; failed
      requests carry the generic text; QualityState `downloading` -> `requested`, `partial` -> `available` with the
      available seasons; without the header the raw answers equal today's JSON (snapshot) (test).
- [x] No server text of any covered view or labelled raw answer under an `apple` catalogue matches
      `\b(sonarr|radarr|arr)\b` or `download` (case-insensitive, German and English) (test, per route).
- [x] Admin capability: a non-admin with `admin: true` gets no Administration root entry, no admin section and no admin
      action; an admin with `admin: false` gets the user views only, and `requests` (document and raw with the header,
      policy `null`) carries no target, profile, root folder or tag value (test).
- [x] Every covered view of VIEWS.md 8.1, 8.2 and 8.3 and the `surprise` route resolves for a primitive-only catalogue;
      every `source.url`, `source.next`, `call` and `submit` URL in it matches a documented operation of the running
      host's OpenAPI with that `operationId` and method; every actionable or icon-only node has an `a11y.label`, every
      image a label or `decorative`, every `staleOn` type is a known client event type; with the full catalogue the
      resolved document equals the unresolved one (one host test per route, both providers) (test).
- [x] Visibility: a hidden library appears in no root entry, section, count or title; an item of a library the user
      lost access to answers 404 `view.not_found` on `getView` and `getViewSection`; a merged item's old id answers 404
      (test).
- [x] ETag: language and catalogue hash each change the `ETag` even when the resolved documents are equal, a new image
      window changes it, an unchanged request with `If-None-Match` answers 304; on an enriched raw operation a changed
      language or catalogue gives 200 with the new labels, never 304; view responses and enriched raw responses carry
      `Vary: Accept-Language, Snugshelf-Catalogue` and view responses `Cache-Control: private, no-cache` (test).
- [x] Labels: `labels` and `view` appear on every enriched model in documents and in raw answers with the header, and
      never without it; German and English plural forms are correct for 0, 1, 2 and 21; dates (including a DST switch
      day) and numbers follow the language's culture; the de and en catalogues have the same keys, every key constant
      exists in both, and every catalogue key is used (test). The OpenAPI document shows `labels` and `view` as optional
      on every enriched schema and the view document schema validates the VIEWS.md 8.4 examples (test).
- [x] Home shelves: `PUT /users/me/home-shelves` stores an ordered `{ key, on }` list, refuses duplicates, more than
      64 entries and malformed keys with 400 `request.invalid`, `GET` returns unknown keys and appends missing known keys
      in default order with `stored` telling whether a list exists, `home-shelves` reaches the own user only, the `home`
      view follows order and switches (test); the WebUI reads and writes through the operation, imports a
      `localStorage` choice once when nothing is stored, drops the local key without import when something is stored,
      and orders the home hubs by the list (web test and E2E).
- [x] Report: reporting a foreign review or recommendation note raises one admin notice `content.reported` with
      content and reporter, own content answers 400 `social.report_own`, a repeated report counts up the same notice,
      the 11th report within an hour answers 429 (test).
- [x] Block: after blocking, the blocked user's reviews (and their share of review counts and averages) and
      recommendations, including notifications created before the block, are absent for the blocker in
      `listItemReviews`, `listRecommendations`, `listNotifications` with its unread count, home and every covered view;
      a new recommendation from them creates no notification; unblock restores visibility; blocking oneself answers
      400, an unknown user 404; blocks appear in the data export (other user's id only) and disappear with either user's deletion;
      `settings/blocked` lists them (test).
- [x] Per-entry actions (decision 2026-12-16): enriched models carry `view.actions` (`cancel`, `report`, `blockAuthor`,
  `dismiss`, `blockSender`, `markRead`, `delete`, `remove`, `unkeep`, `removeFromCollection`, YouTube `watched`/`unwatched`)
  only where the caller may perform them, in raw answers with the header and in documents; no view section carries
  extra entry objects, and `requests`, `collection/{id}`, reviews, notifications, recommendations, playlists and keeps
  use their public operations as sources (kit check per route).
- [x] `getSimilarItems` answers visible library titles of the TMDB recommendations of the item (same kind, without the
  item, at most 20, TMDB order), 404 for an invisible item, an empty list without TMDB id, 503 without TMDB, ETag/304;
  the movie view shows the similar titles section and leaves it out when empty.
- [x] Clip libraries are not browsable in views (no root entry, `library/{id}` 404); "change password" in
  `settings/account` is a `handoff` for every catalogue; YouTube videos offer the watched toggle and hand off to the
  video page without the engine; playlist entries in documents carry `moveUp`/`moveDown`.
- [x] No view builds per-entry action rows with literal URLs: devices, API keys, blocked users, managed channels and
  followed YouTube channels use their list operations as sources and bind `view.actions`; every server text key is used
  (test).
- [x] `docs/api/openapi.json` is exported from the code, `npm run api:check` and `tools/check-licenses.sh` are green,
      `openapi:breaking` lists no break, `Snugshelf.Addons.Abstractions` is 1.2.0 with `BaselineTests` and the
      architecture tests green.
- [x] VIEWS.md, ADDONS.md, REQUESTS.md, ARCHITECTURE.md, ROADMAP.md and OPEN_QUESTIONS.md (D163) carry the amendments
      and as-built notes of the plan's doc artifact list.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` is green for the final plan tree, and every new
      `Snugshelf.IntegrationTests` class is green on SQLite and Postgres against docker-host.

## Post-merge checks

- The origin/main pipeline after the developer's push is green (qualified CI covers the full run, incl. both database
  providers and E2E).

## Open questions

None. Decisions of 2026-12-16 go into D163 (`docs/OPEN_QUESTIONS.md`): the developer's answers (package, problem text
scope, home shelves format and WebUI move, host item and library builders, view paths, merged-item handling, raw 409
scope, `surprise` route, admin field rule on raw operations) and these plan defaults:

- The resolver lives in the host (`src/Snugshelf.Server/Views/Resolution/`), only the document model in the
  abstractions (the developer's prompt of 2026-12-16; the M8 waves line of the roadmap is corrected).
- Block semantics: hiding is per blocker; a blocked user can still send a recommendation, it is stored, but no
  notification reaches the blocker and it stays hidden until an unblock.
- Report: one admin notice per reported entry (code `content.reported`, scope `review:<id>` or `recommendation:<id>`),
  message with the reporter's name and id and the content cut to 500 characters; the notice keeps the text when the
  entry is deleted later (admin notices have their own retention); rate-limit policy `report` with 10 permits per user
  per hour.
- Raw `getHome` stays unchanged by home shelves; the `home` view and the WebUI apply them.
- The `route` query value carries the whole route including its own query, URL-encoded; other query parameters on
  the view endpoints are refused.
- Hand-off URLs to WebUI pages are absolute, built from the request origin and path base like the device-code
  verification URL (`DeviceCodeEndpoints`).
- The block export carries the other user's id and `createdAt` only, like the recommendation export (never other users'
  names).
- `capabilities.languages` of a catalogue does not influence the request language (VIEWS.md 9.1).
