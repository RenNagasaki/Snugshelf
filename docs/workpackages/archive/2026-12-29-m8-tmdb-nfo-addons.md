# First-party addons snugshelf.tmdb and snugshelf.nfo (M8)

Implementation plan: [2026-12-29-m8-tmdb-nfo-addons](../plans/2026-12-29-m8-tmdb-nfo-addons.md)

## Goal

TMDB (metadata, catalogue, AniList season) and NFO run as the first-party addons `snugshelf.tmdb` and `snugshelf.nfo` on the
addon contract. Clients, stored values and operator settings keep working, each addon can be switched off without harming
the other or stored data, and the image can be rolled back without a restore.

## Starting point

- Both providers implement contract 1.4.0 (`IMetadataProvider`, `ICatalogueProvider`, D169) but live in `Snugshelf.Metadata`
  (`Providers/Nfo`, `Providers/Tmdb`, `Anime`, about 2700 lines) as built-ins without failure guard and time limits.
- `snugshelf.video` (D176) and `snugshelf.youtube` (D178) are live; bundle, load order (first-party first, by id: `nfo`, `tmdb`,
  `video`, `youtube`) and test bundle exist. Contract 1.8.0.
- Nearly nothing is stored by this code: the TMDB key comes only from `Metadata:TmdbApiKey(_FILE)`, the AniList mapping is a file
  below `{Paths:Cache}/anime`. Ids, orderings (`tmdb.aired`) and `AddedAtProvider` `snugshelf.nfo` already have their final form.
- Core code still knows TMDB outside the provider: image pass-through `/images/tmdb/{name}` with its download address, person photo
  size `h632`, the legacy list triple of `GET /discover`, dedupe key and payload of `episode-aired`, `RemoteCalls`.
- What breaks if the code only moves: `nfo` names `tmdb` as key owner, so the loader refuses `nfo` while `snugshelf.tmdb` is
  off; the ids `tmdb` and `nfo` are then free for any addon; the notices `metadata.provider_unavailable` and
  `metadata.ordering_failed` are raised for built-ins only; the default ordering of shows falls to `file` without a
  registered `tmdb`; the current season asks TMDB up to 200 times in one call, which a 15 second limit can cut every time.

## Scope

Points marked (developer) were decided on 2026-12-29, those marked (plan) by this plan.

1. **Two addon projects.** `src/Snugshelf.Addons.Nfo` (metadata provider `nfo`) and `src/Snugshelf.Addons.Tmdb` (metadata and
   catalogue provider `tmdb`, 26 lists, attribution, AniList season, job and timer `anime-mapping`, texts de and en) reference only
   `Snugshelf.Addons.Abstractions`. Provider ids, identity keys, orderings, list keys, labels and image keys do not change.
   `storeSchemaVersion` 0. TMDB declares contract `>=1.9 <2`, NFO `>=1.8 <2`.
2. **Contract 1.9.0 (plan), additive:** `CatalogueListQuery.TimeZone` (IANA id of the server zone, for "airing today");
   `IProviderImages.PhotoSize` (default `null` = first size; TMDB `h632`); `ILibraryQuery.AnyWithSettingAsync(settingKey)` (a library
   not being deleted has the boolean `true`; no viewer, returns no library data). Rejected: library settings in `LibrarySummary` (every
   addon would read all settings), a cache folder for addons (the reduced mapping fits the store).
3. **TMDB key (plan).** The addon registers the setting `api-key` (`Addons:snugshelf.tmdb:api-key`, also `_FILE`). The host passes
   `Metadata:TmdbApiKey(_FILE)` on when the new name is not set, so no operator changes anything; the old name stays the documented one.
   A second setting `retry-delay` (default 1 s) is the first wait between two tries. The key never appears in a log, an answer or an exception text.
4. **Time limits (plan).** Network calls of a refresh (match, data, season) may take 30 seconds instead of 10, for every addon
   provider: a job waits, no user. File reads stay at 10, request calls at 5, lists at 15. The TMDB addon ends its own
   calls shortly before the limit with `ProviderUnavailableException`, so a slow TMDB is an outage, never `addon.handler_failed`.
   Visible changes: title details, search, similar titles, person details and person titles give up after 5 seconds with 503 (up to about
   48 before), lists after 15, aired episodes after 10; images and person photos after 5 seconds and 10 MiB (30 seconds and 20 MiB before).
   Aired episodes load up to 4 seasons at once and keep finished seasons 30 minutes, so a long series succeeds at the latest on a later try.
5. **Current season (plan).** One load per season and language runs on independently of the request that started it, is shared by
   all waiting requests and cached 6 hours. A request that reaches its limit answers 503, the next one finds the finished list.
   The addon keeps a list resolved without a mapping 10 minutes; with the page cache of the core it can show for up to 40 minutes.
6. **AniList mapping (plan).** The job `snugshelf.tmdb:anime-mapping` stores only the pairs AniList id to TMDB title in the addon
   store (global rows `anime-mapping/<0..f>` and a row with the load time, written in one transaction); a failed, broken or empty
   download keeps the last good rows. Timer every hour, first run after 2 minutes, only with a library that has `Anime` on
   and rows older than a day. Until the first run the title search answers alone. The old file is neither read nor deleted
   (a rolled back image uses it). Job failure code `snugshelf.tmdb.download_failed`. Measured with the public file on 2026-12-29: 8301 pairs,
   the largest of the 16 rows about 12 KB (limit 256 KiB).
7. **Images (plan).** `/images/tmdb/{name}`, its signed references, sizes, answers and the stored form `/abc.jpg` stay; the bytes come
   from the images of the registered provider `tmdb`, with or without a key. Person photos use `PhotoSize`. No download address of TMDB is
   left in the core. The host gives the client `addon:snugshelf.tmdb:images` no automatic redirects and the address check of
   `SafeDownloader`. While the addon is not loaded, images not in the image cache answer 502; cached photos and item images stay.
8. **Host rules for first-party providers (plan).**
   - The ids `tmdb` and `nfo` and the identity keys `imdb` and `tvdb` are reserved for `snugshelf.tmdb` and `snugshelf.nfo`, also while
     these are off. A third-party addon keeps the existing way to declare `imdb` or `tvdb` as its own identity key.
   - A reserved id counts as a registered key owner for every provider, so `nfo` and a third-party file provider with key owner `tmdb` stay
     registered while `snugshelf.tmdb` is off. Any other unknown key owner is refused as before.
   - An outage of a first-party provider raises the library notices like a built-in one did.
   - The default ordering of a library whose list names a reserved provider that is not registered stays that provider's
     (`tmdb.aired`), so refresh keeps the numbering and the import matches as before.
   - Such a library also keeps that provider's identity keys (`tmdb`, `imdb`, `tvdb`) in refresh (moved files, version merge), unmatched list,
     admin content and watchlist import, and its items keep their catalogue id `tmdb` (item answers, recommending a library title, watchlist
     entries that are not on the shelf).
9. **Stays in the core.** Air check with `EpisodeAirCheckedThrough` and `TrailerEmbedEnabled` (developer: they serve every catalogue
   provider); reading `<dateadded>` in the scanner, also while `snugshelf.nfo` is off (developer); local theme files; the season folder rule
   of the refresh; the legacy list triple as a table of the Discover API; `tmdbId` in the `episode-aired` payload; `TransitionalCatalogue` for the *arr code.
10. **No built-in provider is left.** The built-in interfaces stay for tests, like those of the library types (D176).
    An architecture test keeps "tmdb", "anilist" and the NFO reader inside a grouped file list.
11. **WebUI.** Label of the new job kind and text of its failure code; provider texts come from the server already. The About page keeps logo and notice.
12. **Packaging.** Two more `FirstPartyAddon` items, restore lines in the `Dockerfile`, both ids in `smoke-addons.mjs`.

**Values that change in public answers:** `addonId` of `tmdb` and `nfo` (`null` before) in provider and list answers; `addons-changed` in `staleOn`
of documents with TMDB lists; the job kind `anime-mapping` and its failure code (`metadata.provider_unavailable` before); the limits of (4); 502 for images while the addon is off (7);
`h632` in the `imageSizes` of `tmdb` in `GET /metadata-providers` (approved by the developer on 2026-12-29).

### Old and new

| Situation | What happens | Evidence |
|---|---|---|
| Previous image, then new image | key, ids, items, wishes, requests, orderings and photos work unchanged; no request for known images; the mapping is loaded again within minutes | T11 |
| A queued `anime-mapping` job at the update | fails once with `jobs.no_handler`; the addon's timer queues its own | T11 |
| New image, then previous image | the previous code finds every row it knows; the addon rows are ignored; a queued `snugshelf.tmdb:anime-mapping` fails once | T11 (rows), by hand (real image) |
| New image with only `Addons:snugshelf.tmdb:api-key` set, then previous image | TMDB is inactive until `Metadata:TmdbApiKey` is set; stored data stays. Advice: keep the old name set while a rollback is possible | documented in DEPLOYMENT (T13) |
| Previous image again, then new image | as the first row | T11 |
| Restore of an older backup | nothing special, no data step | none needed |
| Old open WebUI tab, new server | paths, parameters and codes unchanged; the new job kind shows its raw name until a reload | T9d |

## Out of scope

- The TMDB key in the WebUI and the database (own open task of M2), settings forms, `snugshelf.arr`, `snugshelf.plex`.
- `requestable` on Discover cards, a provider in the item rating label, an attribution per list (left open by D169).
- Dropping the YouTube tables, the notification gap after disabling an addon, the notification retention deadlock.

## Acceptance criteria

- [x] `Snugshelf.Addons.Tmdb` and `Snugshelf.Addons.Nfo` reference only `Snugshelf.Addons.Abstractions` (`Layering` green); `src/Snugshelf.Metadata`
  has no `Providers/Tmdb`, `Providers/Nfo` or `Anime`. The architecture test of scope 10 is green with a negative control; an entry outside
  the groups of scope 7 and 9, API descriptions, texts, entities, migrations and the *arr and Plex code is reported to the developer.
- [x] Contract 1.9.0 is additive: `BaselineTests` pin the 1.8 signatures; an addon built for 1.8 loads and its images and lists work.
- [x] The TMDB, Discover, NFO and anime host tests, rewritten to HTTP and stored data only, are green against the built-in code
  before the cut and against the addons after it with the same expectations, except the changes listed in the scope; both providers.
- [x] `openapi.json` differs only in descriptions; `openapi:breaking` needs no allowlist entry; `npm run api:check` is green.
- [x] With only `Metadata:TmdbApiKey` or its `_FILE` set, TMDB is active; with both names set the new one wins; without a key TMDB is
  inactive as before. A test finds the key in no log line, problem or notice, also after a failed call.
- [x] A TMDB that never answers gives 503 within 6 seconds on details and search, and a refresh keeps ids and values,
  raises `metadata.provider_unavailable` for the library and no `addon.handler_failed`.
- [x] A current season whose first load takes longer than 15 seconds answers 503 first and 200 with all titles later, with one load only.
- [x] Mapping: the stored pairs equal those of the fixture file, `movie` and `tv` forms included; a failed, broken or empty download changes no
  row; no download without an anime library; the largest real file fits the row limit (sizes in the report).
- [x] `snugshelf.tmdb` off at the start (both providers): `nfo` is registered and a refresh applies NFO values; no value, id, credit, collection,
  episode number or image that came from TMDB is lost; an import run matches the same episodes as before; the Discover, request
  and recommendation rows of ADDONS.md 9.2 hold; the air check only moves its date; a file moved in this time keeps its history through its
  NFO id; a watchlist entry of a title on the shelf marks that title and the sync deletes nothing; the unmatched list and the `catalogueId` of items are the same as before; a library title can still be recommended. Enabled again, the next refresh has the state of before.
- [x] Another addon with provider id `tmdb` or `nfo` is refused, also while the owner is off; `imdb` and `tvdb` follow scope 8.
- [x] A series with 40 seasons of 1.5 seconds each shows its aired episodes at the latest on the second request.
- [x] A redirect answer of the image host is an outage and is not followed; a TMDB body that is not the expected JSON is an outage too.
- [x] `snugshelf.nfo` off: TMDB refresh works, no stored value becomes empty, locked fields stay, the scanner still sets the added date from NFO.
- [x] Both off: a refresh succeeds with counter `noProvider` and changes nothing; match and candidates answer 409 `metadata.no_provider`.
- [x] Every signed image URL form of before still answers with the same bytes, type and cache headers; person photos are fetched as `h632`.
- [x] The matrix rows that name T11 are host tests on both providers.
- [x] Golden documents change only by `addons-changed` and addon ids; each changed file is listed with its reason in the commit.
- [x] Reading the catalogue ids of 500 items and a refresh of 200 items with a fake TMDB take at most 1.2 times as long as before the cut
  (median of 5 runs, before and after in the report).
- [x] A server with an empty bundle starts. The server build writes four packages; the image builds for amd64 and arm64 on the Docker host;
  `smoke:image` fails without the TMDB package (shown once); `first-party-pack.test.mjs` is green, run on its own.
- [x] By hand before the merge: an image of the plan branch on a copy of a real `/config` with the TMDB key shows Discover with posters, title
  details, a person page, the current season of an anime library and a refresh without open notices; the previous image on the same copy too.
- [x] D179, ADDONS.md, VIEWS.md, DATA_MODEL.md, ARCHITECTURE.md, DEPLOYMENT.md, TESTPLAN section 43 and the CLAUDE.md files are updated.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the plan branch, all IntegrationTests green in six parts.

## Post-merge checks

- The origin/main pipeline of the merge commit is green, including `smoke:image`, `license:check` and `e2e`.
- On the first `:edge`: `/admin/addons` shows four built-in addons as loaded, no open notice; Discover, one refresh per library type and
  the first `snugshelf.tmdb:anime-mapping` run succeed.

## Open questions

None that block. The developer confirms the (plan) points with the OK, above all the time limits (4), images from the addon only (7) and the
reserved ids (8).
