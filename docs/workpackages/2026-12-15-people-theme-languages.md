# People photos, dub voice actors and theme music languages

Implementation plan: [2026-12-15-people-theme-languages](../plans/2026-12-15-people-theme-languages.md)

## Goal

Changes to people and theme music, decided with the developer on 2026-12-15 (decision D162 records them as built):

1. **Person photos cached on disk:** photos of library people are stored in the image cache like posters instead of
   being passed through from TMDB on every request (offline, faster, sizes and BlurHash).
2. **User language:** a per-user language setting in the account (`de`, `en` or unset). It drives the WebUI language,
   the dub voice actors and the theme music selection. Unset = the base of the server's `MetadataLanguage` when it is a
   UI language, otherwise `en`. This is the "user language" everywhere below.
3. **Dub voice actors:** for a work whose original language differs from the user language, the detail page shows
   the dub voice actors in the user language as a section of its own, below the cast. Source: Wikidata, in core next to
   TMDB (`Snugshelf.Metadata`). Dub voice actors get person pages and appear in the people search like actors.
4. **Theme music languages:** theme music can exist in several languages per movie or show. Sources: local
   per-language files, a new addon extension point "theme source" (contract 1.1.0; addon sources may serve movies and
   shows, amending D155 (c)) and the existing tvthemes download as a built-in source (shows only) beside the addon
   sources. A user option under theme music chooses the variant: off (default) = original language first, on = user
   language first (Ranma 1/2 on a German account plays the German opening when the option is on and a German variant
   exists).

## Starting point

- D124/D149: `Person.ProfilePath` (TMDB path); photo URLs via `CandidatePosters.ProfileUrlFor` -> `GET /images/tmdb/{name}`
  pass-through with an in-memory `TmdbImageCache`; nothing on disk. `ImageStore` stores item images only. People rows
  are removed by `metadata-orphans` (housekeeping order 90). `PersonService.PageKinds` = Actor, Director, Writer;
  `SearchKinds` = Actor.
- `User.Locale` (default `en`) is never written by any API; the WebUI picks its language from `navigator.languages`
  only (`web/src/i18n/index.ts`). `DecideFlow` uses `User.Locale` as forced-subtitle fallback, the data export carries it.
- `Credit` (`ItemId`, `PersonId`, `Kind` Actor/Director/Writer/Producer, `Role`, `Order`), written by
  `MetadataLinks.SetCreditsAsync` only when the record has credits (delete all, re-add, cap 200; NFO actors win over
  TMDB in `MetadataRecord.FillFrom`). `TmdbClient.GetAsync` reads `external_ids` (imdb, tvdb only) and does not keep
  `original_language`. No Wikidata usage.
- D125/D155 (c): theme music as columns on `Item` (`ThemeSource` Local/Downloaded/Missing, `ThemePath`, `ThemeSize`,
  `ThemeUpdatedAt`); `ThemeFiles.FindLocal`; tvthemes download for shows by TVDB id when `ServerSettings.ThemeDownload`
  is on; movies local only, watched by `Snugshelf.Scanning` (`LibraryScanner.PublishThemeChanges`,
  `ThemeFileDetection`) -> `ThemeFilesChanged`; `ThemeService` serves `GET /items/{id}/theme?st=`; `ThemeCacheStep`
  (order 87). User switch `themeMusic` (`User.ThemeMusicMuted`) in `PUT /users/me`, checked in the client.
- Addon contract 1.0.0 (D159-D161): no metadata, people or theme extension point; no first-party addon projects yet.
  `src/Snugshelf.Server/CLAUDE.md`: own preferences that are not playback prefs get their own `PUT /users/me/<name>`
  endpoint and an own-user client event (D150, D152).

## Scope

- **Schema (one migration `AddPeopleThemeLanguages`, both providers):**
  - `Person.PhotoPath` (content-addressed relative path), `Person.PhotoBlurHash`.
  - `CreditKind.Voice`, `Credit.Language` (ISO 639-1, set for `Voice` only).
  - `Item.OriginalLanguage` (ISO 639-1 or null), `Item.WikidataId` (`Q...`), `Item.DubFetchedAt`.
  - `User.Locale` becomes nullable = unset: the entity initializer `= "en"` and the system user seed value go, the
    migration sets every existing value to null (no API ever wrote it), so users created later are unset too; `User.ThemeOwnLanguage` (bool, default false).
  - New table `ItemTheme` (`Id`, `ItemId` FK cascade, `Language` nullable, `State` (enum `ThemeState`
    Local/Downloaded/Missing, renamed from `ThemeSource`), `SourceName` max 200 (`local`, `snugshelf:tvthemes`,
    `<addonId>:<name>`), `Path`, `Size`, `UpdatedAt`) with two filtered unique indexes: (`ItemId`, `SourceName`) where
    `Language IS NULL` and (`ItemId`, `Language`, `SourceName`) where `Language IS NOT NULL`. The migration moves every
    non-null `Item.Theme*` into one row (row id = item id, language null, `local` for Local, `snugshelf:tvthemes` for
    Downloaded/Missing) and drops the old columns; Down restores the null-language row (`local` before tvthemes).
    Purge and merge participants (merge drops the source's rows; the target's refresh decides anew, like D125).
- **User language:** `GET /users/me` returns `language` (stored or null) and `effectiveLanguage`; `PUT /users/me/language`
  `{language: "de"|"en"|null}` with an own-user client event (D150/D152 pattern); invalid value -> 400 `request.invalid`.
  Client event `user-language` to the own user only. `language` and `effectiveLanguage` are absent in `GET /users`
  and `GET /users/{id}`. One pure resolver in Core (`UiLanguages.Effective(stored, serverMetadataLanguage)`) used by
  items, themes and `DecideFlow`; the data export carries the stored value (null = server default). WebUI: after sign-in the i18n language follows `effectiveLanguage` (browser language
  only before sign-in; a changed server `MetadataLanguage` applies to unset users on the next `GET /users/me`); the account page gets a language select (server default, Deutsch, English) that switches the UI
  at once; another device follows through the client event.
- **Photos:** files are content-addressed: `{Paths:Cache}/images/people/{sha256(ProfilePath)[..16]}` (same TMDB path =
  same file for every row) via `ImageStore` (validation, BlurHash, lazy fixed-width `sizes/`). The refresh prefetch
  records a `person-photo` entry for every `ProfilePath` of the movie's or show's own credits (not episode guest
  stars): it downloads TMDB `h632` when the file is missing, else reads the BlurHash from the existing file without a
  network call; the transaction only sets `PhotoPath`/`PhotoBlurHash` from these entries. `GET /people/{id}/photo?st=&w=&format=` (token reference
  `person-photo:<id>`, image window, rate limit `Media`, ETag) serves the stored file; with a `ProfilePath` but no file
  it downloads once (single flight per path, at most 4 lazy downloads at once, conditional update on the unchanged
  `ProfilePath`, failure 502 `metadata.provider_unavailable` remembered 10 min per path); visibility = a credit of any
  kind incl. `Voice` on an item visible to the token's user (admins all), else 404 `person.not_found`; no
  `ProfilePath` and no file -> 404. Library-side `photoUrl` (item credits and dub credits, search hits, library people,
  person page when the person has a visible credit) uses this URL; Discover credits and the person page of a
  Discover-only person keep the D124/D149 pass-through. Housekeeping `person-photos` (order 91) deletes files no
  `Person.PhotoPath` references and that are older than one day. A restore with an empty cache refetches lazily and
  rewrites the BlurHash. Apps refetch the owning resource for fresh URLs (no `POST /images/sign` extension).
- **Dub voice actors:**
  - `TmdbClient`: `external_ids.wikidata_id` (`^Q[0-9]+$`) and `original_language` (ISO 639-1 list; `xx` and unknown
    codes -> null) as own `MetadataRecord` properties (never in `ExternalIds`, so no `ItemIdentityChanged`), copied in
    `FillFrom`/`Clone`; stored on the item, a refresh without them keeps the old values.
  - `WikidataClient`: named HttpClient `wikidata` (timeout 20 s), User-Agent
    `Snugshelf/<version> (<contact>)` with `<contact>` = setting `Metadata:WikidataContact` (checked by
    `SettingsValidator`: absolute `https://` URL or e-mail, max 200), default the host's `SourceUrl` assembly metadata
    (the public project URL, defined once in the Server csproj); `maxlag=5`; `wbgetentities` with `redirects=yes`, claims of the
    work, then labels (`<lang>|en|mul`) and `P4985` of actor and character ids in batches of at most 50. A 429/503 with
    `Retry-After` or a `maxlag` error blocks every Wikidata call of the process until then (shared gate, injected
    clock); after 3 consecutive timeouts the rest of the run skips Wikidata.
  - Statements `P725` with qualifier `P407` in a UI language (`de` -> `Q188`, `en` -> `Q1860`); role = label of `P453`,
    else `P4633`; statements without `P407` are ignored; at most 50 per language. Queried only on an explicit refresh
    or when `Item.DubFetchedAt` is older than 7 days.
  - Voice credits are passed to `SetCreditsAsync` separately: outside the 200 cap, written whenever the Wikidata step
    succeeded (also with an empty cast or NFO actors), kept unchanged when it failed or was skipped. Voice people are
    matched by TMDB id, otherwise by name key only among people without a TMDB id. Voice people with a TMDB id but no
    `ProfilePath` get it from TMDB person details (at most 20 per item, prefetch).
  - `ItemView.dubCredits` (`ItemCreditView` plus `language`): voice credits in the user language when the item's (for
    seasons and episodes: the show's) original language is known and differs from it, else empty. `credits` excludes
    `Voice`. Person page and people search count `Voice` like `Actor` (`PageKinds`, `SearchKinds`); the person filter
    in item lists stays cast = `Actor`.
  - WebUI: section "Synchronsprecher"/"Voice cast (dub)" below the cast, same heading level, cards link to the person
    page. VIEWS.md item row names the dub `castRow` for other clients.
- **Theme music:**
  - Contract 1.1.0 (ADDONS.md 2.1 minor = additive): `Snugshelf.Addons.Abstractions/Themes/` with `IThemeSource`
    (`FindAsync(ThemeQuery, ct)`), `ThemeQuery(string ContentKind /* movie | series */, string Title, int? Year,
    IReadOnlyDictionary<string, string> ExternalIds, string? OriginalLanguage)`, `ThemeCandidate(Uri Url, string?
    Language, string MediaType)`; `IAddonBuilder.AddThemeSource<T>(string name)`; manifest `contributes` key
    `themeSources`; `ContractInfo.Version` and assembly version 1.1.0.
  - Core contract `IThemeSourceProvider` (ordered entries) mapped 1:1 from the addon types by a Server adapter, so
    `Snugshelf.Metadata` never references the addon assembly. Order: built-in `snugshelf:tvthemes` first, then addons
    by addon id, then registration order. Addon calls through `AddonFailureGuard`, 10 s timeout.
  - Local files: `theme.<ext>` (language null) and `theme.<ll>.<ext>` (`ll` from the ISO 639-1 list,
    case-insensitive), mp3 before m4a before ogg per language, ordinal name order on ties. Scanning detects added,
    changed and removed language files for movies (set comparison) and raises `ThemeFilesChanged`.
  - Downloads only when `ThemeDownload` is on: a source is not queried for a language that already has a local row,
    null-language downloads are skipped when a null local row exists; candidates kept when their language is null,
    the original language or a UI language, at most one per (language, source); `SafeDownloader` 10 MiB, media type
    audio/mpeg, audio/mp4 or audio/ogg; files `{Paths:Cache}/themes/{name}` (tvthemes keeps `{tvdbId}.mp3`, others
    `<sha256(source+url)[..16]>.<ext>`). Per source: success replaces that source's rows; failure or timeout keeps
    them; a source no longer registered (addon disabled or removed) loses its rows on the next refresh;
    `ThemeDownload` off removes all downloaded rows (D125 (4)). `Missing` rows are retried only on an explicit refresh
    and are never selected.
  - Selection (pure function): option off -> original, null, user, any; on -> user, original, null, any; an unknown
    original language skips that step; within a language local before downloaded, then source order.
  - Delivery: the route `GET /items/{id}/theme?st=` stays; the server selects the variant for the token's user at
    request time; `themeUrl` appends `&v=<themeId>-<UpdatedAt unix ms>` of the current selection for cache busting. `themeMusicEnabled`
    off still empties `themeUrl` and gives 404.
  - `PUT /users/me/theme-language` `{ownLanguage: bool}` with the client event `theme-language` to the own user only; `GET /users/me` returns
    `themeOwnLanguage`; absent in `GET /users` and `GET /users/{id}` (like `ambientBackdrop`, D151). Account page:
    switch "Titelmusik in meiner Sprache bevorzugen" under the theme music switch, disabled while theme music is off;
    after saving, item queries are invalidated.
- Docs: D162; DATA_MODEL; ADDONS.md 1.1, 2.1, 4.1 (`themeSources`), 9.1 (Wikidata core), 9.2 (row "Theme source"),
  11; VIEWS.md item row; DEPLOYMENT "External services" (Wikidata) and the new setting; TESTPLAN section 28; unit
  `CLAUDE.md` files; ROADMAP M8 order note (this plan and "Neutral core tables and first-party addons" never claimed
  at the same time, both migrate).

## Out of scope

- First-party addon projects and their packaging (tvthemes stays built-in until the M8 first-party addon plan); any
  new download source beyond tvthemes.
- Dub voice actors from other sources (NFO, Synchronkartei, manual entry), episode-level dub credits, Discover titles.
- Photos for Discover-only people, NFO `<thumb>` or local actor images, Wikidata/Commons photos; extending
  `POST /images/sign` to people.
- Choosing the audio track language by the theme option; the item list person filter for `Voice`.
- UI languages beyond `de` and `en`; the `_DE.md` snapshots.

## Acceptance criteria

- [ ] Migration `AddPeopleThemeLanguages` on Postgres and SQLite: moved theme rows keep source, path, size and time;
  `User.Locale` is null afterwards; a second `(item, null, local)` row is refused; Down restores the columns
  (migration test on both providers, `tools/check-migrations.sh` green).
- [ ] `PUT /users/me/language` stores `de`/`en`/null, 400 on other values, raises the own-user client event;
  `effectiveLanguage` falls back to the base of `MetadataLanguage` (`de-DE` -> `de`, `fr-FR` -> `en`); a user created
  after the upgrade has `language: null`; admin user lists carry no language; the export carries the stored value
  (tests).
- [ ] WebUI: after sign-in the UI language follows `effectiveLanguage` (also after a server `MetadataLanguage` change
  for an unset user on the next `GET /users/me`); the account select switches the UI at once and saves; the E2E suite
  stays green with the D120 admin case (web tests, E2E).
- [ ] A refresh of a title with a never-seen person stores the photo with no network call inside the write transaction;
  a changed `ProfilePath` points to the new file; a second title crediting a path whose file exists sets the BlurHash
  with zero downloads; episode guest stars are not downloaded by the refresh (tests, both
  providers).
- [ ] `GET /people/{id}/photo`: width 300 serves the 320 file, webp default, jpeg on request; a missing file is fetched
  exactly once for two parallel requests; TMDB failure gives 502 and no second download within 10 min; 401 for an
  invalid or expired token; 404 for a person credited only on an invisible item or without photo (tests).
- [ ] Library-side `photoUrl`s point to `people/{id}/photo`; Discover credits and a Discover-only person page keep the
  pass-through (test).
- [ ] `person-photos` deletes an unreferenced file older than one day and keeps a referenced or younger one (test).
- [ ] Wikidata parser fixtures: German and English `P725`, missing `P407` ignored, role from `P453` label and from
  `P4633`, label fallback, batching above 50 ids, `redirects` (unit tests).
- [ ] Refresh with a fake Wikidata: a Japanese-original show stores `de` and `en` voice credits; 200 TMDB cast plus
  50 German voice credits keep all 50; NFO actors plus Wikidata keep both; a 503, timeout or malformed answer keeps the
  previous voice credits and the refresh succeeds; a 429 with `Retry-After: 60` makes no further call within 60 s of
  the fake clock; within 7 days a non-explicit refresh makes no Wikidata call; a refresh after the upgrade publishes no
  `ItemIdentityChanged` (tests, both providers).
- [ ] `GET /items/{id}`: a `de` user gets German `dubCredits` for a Japanese-original show, an `en` user English ones,
  a same-language or unknown-original item gives an empty list, episodes and seasons get the show's; `credits` holds
  no `Voice` (tests).
- [ ] A voice-only person has a person page listing the dubbed title and is found by the people search (tests).
- [ ] Contract 1.1.0: `ContractInfo.Version` equals the assembly version, `BaselineTests`/`ArchitectureTests` green; an
  addon registering a theme source without listing `themeSources` is refused; `Fixtures.Full` contributes a theme
  source for movies and shows whose candidate is downloaded and selectable; a throwing source keeps its rows and the
  refresh succeeds; a disabled addon's rows are gone after the next refresh; a 100-character addon id with a
  64-character name fits `SourceName` (tests).
- [ ] Local `theme.mp3` and `theme.de.mp3` give rows null and `de`; `theme.deu.mp3` and `theme.xx.mp3` are ignored;
  adding `theme.de.mp3` next to `theme.mp3` in a movie folder raises `ThemeFilesChanged` and stores a second row; a
  local `de` row suppresses querying sources for `de`; tvthemes gives a null row named `snugshelf:tvthemes` with file
  `{tvdbId}.mp3`; `ThemeDownload` off removes downloaded rows (tests).
- [ ] Selection table: Japanese-original show with rows `ja`, null, `de`: `de` user gets `ja` with option off and `de`
  with it on; rows null and `de`, off -> null; only `ja`, on -> `ja`; unknown original, off, rows null and `de` ->
  null; `Missing` rows are never selected (unit table plus one host test through `GET /items/{id}` and the theme route).
- [ ] `GET /items/{id}/theme` serves the selected variant for the token's user with range support; toggling the option
  changes the served file and the `v` value, a changed local file changes `v`; `themeMusicEnabled` off -> empty `themeUrl` and 404 (tests).
- [ ] `PUT /users/me/theme-language` round-trips and raises the client event; the account switch is disabled while
  theme music is off and saving invalidates item queries (tests).
- [ ] Item detail page shows the dub section only when `dubCredits` is not empty; all new strings exist in `de` and
  `en` (web tests).
- [ ] Purge removes `ItemTheme` rows; merge drops the source's rows and keeps the target's (tests, both providers).
- [ ] OpenAPI regenerated (`docs/api/openapi.json`, `web/src/api/schema.gen.ts`), `npm run api:check` green, no
  breaking change against `main`.
- [ ] D162, DATA_MODEL, ADDONS, VIEWS, DEPLOYMENT, TESTPLAN section 28, ROADMAP order note and the touched unit
  `CLAUDE.md` files updated; `/developer-index check` clean.
- [ ] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final plan tree.

## Post-merge checks

- After the developer's push: the origin/main pipeline is green (qualified CI replaces the local full run), including
  the migration check and `openapi:breaking:main`.
- After `deploy:trigger`: a German and an English test account see dub voice actors on a known dubbed anime, the
  account language switches the UI, and the theme option changes the played variant where local variants exist
  (manual, TESTPLAN section 28).

## Open questions

None.
