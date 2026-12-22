# M8 wave 2: addon extension points, import and feed sources (contract 1.6.0)

Implementation plan: [2026-12-22-m8-ext-import-feeds](../plans/2026-12-22-m8-ext-import-feeds.md)

## Goal

Import sources and feed sources become extension points of the addon contract (contract 1.6.0, ADDONS.md 1.1, 2.1,
3, 6.3, 9.2), and addon secrets get a user scope, so a third-party addon can import watch history (with watchlists,
invitation profiles and self-import) and offer external channels users follow and watch, without server changes. Plex
becomes the built-in import source on the contract, reached through the same host adapter as addon sources, and every
import consumer (source service, run, self-import, history sync) goes through the contract only. The feed source point
fills the neutral tables `FeedSource`, `FeedFollow`, `FeedEntry` and `FeedEntryState` (D167) with a host-owned flow,
including the export parts D167 (8) deferred. Last of four serial extension point plans (D168 (1)); the later
first-party plan `snugshelf.plex` only moves code into a package.

Decisions (session of 2026-12-22; decisions 1 to 9 and 19 to 22 with the developer, the rest derived from ADDONS.md,
IMPORT.md, D22, D40, D90, D91, D103, D155 (h), (i), (o), (p), D164, D167 (8), the patterns of D169 and D170 and the plan
review of 2026-12-22; recorded as D171 unless a parallel plan took that number first):

1. **Feed flow owned by the host (developer).** An addon contributes one `IFeedSource`: it resolves a user input (URL,
   handle, id) to a feed, fetches a feed's entries and names the playback target of an entry. The host owns the rows
   (`FeedSource`, `FeedFollow`, `FeedEntry`, `FeedEntryState`), the fetch job, the core follow, entry, state and play
   endpoints per library, the export part, user deletion and the 9.2 row. Rejected: the host only stores and the addon
   builds its own endpoints and views.
2. **Core notification kind for new entries (developer).** Core kind `feed-entry`, published by the fetch job
   (decision 8). Rejected: no notifications in 1.6.0.
3. **Prefixed import source types (developer).** An addon import source registered as `AddImportSource<T>(name)` is
   stored and addressed as type `<addonId>:<name>` (like theme sources and notification kinds); the built-in Plex keeps
   `plex`, the E2E test source keeps `test`. Rejected: an `AddonId` column on `ImportSource`.
4. **Migration `WidenImportSourceType` (developer).** `ImportSource.Type` grows from 32 to 200 characters on both
   providers, data unchanged; the unique index `(Type, SourceInstanceKey)` stays. With addon ids of at most 100 and
   source names of at most 32 characters, `<addonId>:<name>` stays at most 133 characters. `Down` refuses before any change
   when a row's type is longer than 32 (Postgres `RAISE EXCEPTION`, SQLite check constraint
   `WidenImportSourceTypeDownGuard`, pattern of D167 (9)). After going live only reversible by a restore.
5. **Full import parity (developer).** Contract 1.6.0 carries the history source and, as optional interfaces an addon
   registers next to it under the same name, watchlists, account profiles (invitation preset) and self-import (sign-in
   PIN, identity, servers, own watchlist, account key, playlists, playlist import key). The routes
   `/self-import/{type}/...` resolve addon sources too (type `<addonId>:<name>`, URL-encoded colon). Rejected: history
   only.
6. **One feed source per addon (developer).** `AddFeedSource<T>(name)` at most once per addon (a second registration
   refuses the addon); `FeedSource.AddonId` names the addon, `FeedEntryState.SourceKind` stays the addon id (D167), no
   migration. A source name column can come later as a minor. The contract states that an addon's entry external ids
   are unique within the addon (states are keyed by addon id and entry external id).
7. **Feed libraries and playback (developer).** `IFeedSource.LibraryTypes` names the library types it serves; only
   types without items and without an own library view (no `AddLibraryView`, no built-in library view) qualify, so the
   built-in `youtube` type refuses the addon (decision 21, load refusal per decision 11). Libraries of such a type get the
   core feed view (decision 14). An entry plays through the engine and the parameters the source returns, the engine one
   of the addon's `contributes.engines` (checked per call, decision 13). Rejected: `ILibraryType.FeedSources`.
8. **Fetch job and notification rule (developer).** Core job `feed-fetch`, enqueued by a host timer every
   `Feeds:FetchInterval` (server setting, default 1 h, 15 min to 24 h, env `SNUGSHELF__Feeds__FetchInterval`, listed in
   ARCHITECTURE section 9, checked in `SettingsValidator`); it fetches only sources with at least one follow whose addon
   is available, one at a time in `LastFetchedAt` ascending order (nulls first). The job has an optional target (one
   `FeedSource` id, enqueued by `followFeed` for a newly created source) and merges while queued per target (no target =
   all sources). Success sets `FailedRuns = 0`, `LastFetchedAt = now` and `FetchState` as returned (null clears), also
   for an incremental result without entries; a failure adds one to `FailedRuns` and keeps everything else. With a
   `complete` result, stored entries missing from it get `UnavailableAt` (cleared when they come back); an incremental
   result marks nothing. `PublishedAt` is stored in UTC; a date more than 1 day after the fetch time is clamped to the
   fetch time. `feed-fetch` is in `JobKinds.RunExclusive` (at most one runs at a time, so a targeted and the timer job
   never fetch the same source at once); an entry insert that hits the unique index counts as existing. A new entry
   notifies once per (user, entry) (dedupe key `feed-entry:<entryId>`, target the follow's
   library) each enabled follower whose `ItemViewer.LibraryIds` contains the follow's library, when the entry was
   published after the follow's `CreatedAt`, within the last 7 days, and is not unavailable (pattern of D164 (4)); the
   detail source hides a row whose entry is gone or unavailable. Rejected: an interval per source.
9. **Server views only for feed libraries (developer).** 1.6.0 delivers the core feed view (server views for native
   clients) and the API; the WebUI renders feed libraries with the WebUI rebuild. WebUI changes are texts only (new
   problem codes, the notification kind, labels). No design canvas change. Until the rebuild the admin import page
   shows an addon source with its raw type (its type list stays `plex`). Rejected: a WebUI feed area now.
10. **Contract shape (pattern of D169, D170).** Namespaces `Imports` and `Feeds`; `Security` gains the user scope.
    - `Imports`: `IImportSource` (required `TestAsync`, `GetAccountsAsync`, `GetItemsAsync`, `GetStatesAsync`; default
      `GetActiveSessionsAsync` null = unsupported; `SyncItemsAsync` is not a member: the host's `IHistorySync` builds on
      `GetStatesAsync`), optional `IImportWatchlists`, `IImportAccountProfiles` (account profiles for the invitation
      preset), `IImportSelfImport` (same members as today's `IWatchlistSource`, `ISourceAccountProfiles`,
      `ISelfImportSource` minus `SourceType`; the contract name `IImportSelfImport` keeps it apart from the Core-side
      `Snugshelf.Import.SelfImport.ISelfImportSource`; `AccountKeyOn` and `PlaylistImportKey` stay synchronous pure
      functions, guarded synchronously like `IsOwnershipChange` of D170); records mirroring the Core import records by
      value (`ImportConnection(Url, Token)`, `ImportSourceInfo` with the platform as a string `posix`/`windows`/
      `macos` (1:1 with `SourcePlatform`), `ImportLibrary`, `ImportAccount` with `ImportAccountAccess`,
      `ImportItem` with `ImportItemKinds` `movie`/`show`/`season`/`episode` as strings, `ImportEpisode`, `ImportState`,
      `ImportPlay`, `ImportStateQuery` with `ImportReadCounters`, `ImportActivity`, watchlist, profile and self-import
      records) and `ImportSourceUnavailableException(code, message)` with local codes `^[a-z0-9][a-z0-9_.-]{0,63}$`.
      `ImportRules` (one width per stored key, all without control characters): source name `^[a-z0-9][a-z0-9-]{0,31}$`
      (stricter than `AddonNames.LocalNamePattern`, stated on the builder method); library key 1..256; account key
      1..200 (the narrowest table that stores it, `Invitation.SourceAccountKey`); item key and play key 1..512; source
      instance key 1..256; external id provider `^[a-z0-9][a-z0-9.-]{0,31}$`, value 1..256; playlist import key 1..300;
      titles at most 500. Builder `AddImportSource<T>(name)`, `AddImportWatchlists<T>(name)`,
      `AddImportAccountProfiles<T>(name)`, `AddImportSelfImport<T>(name)` (each optional capability needs the history
      source of the same name in the same addon).
    - `Feeds`: `IFeedSource` (required `LibraryTypes`, `ResolveAsync(FeedResolveQuery(Input, UserId, Language))` to
      `FeedResolution` `Found(ExternalId, Title, ThumbnailUrl?)` / `NotFound` / `Invalid(code)`,
      `FetchAsync(FeedFetchContext(ExternalId, FetchState?, LastFetchedAt?))` to `FeedFetchResult(Title?, ThumbnailUrl?,
      Entries, FetchState?, Complete)` with `FeedEntryData(ExternalId, Title, PublishedAt, ThumbnailUrl?)` (no
      duration, decision 20), `GetPlayTargetAsync(FeedPlayQuery(SourceExternalId, EntryExternalId, UserId))` to
      `FeedPlayTarget(Engine, Parameters JSON)` or null = gone); `FeedRules` with the entity widths (verified: external
      ids of `FeedSource`, `FeedEntry` and `FeedEntryState` 200, `AddonId`/`SourceKind` 100, titles 500, thumbnail URLs
      2048, fetch state 8000): external ids `^[A-Za-z0-9._~:-]{1,200}$`, titles 1..500, thumbnail URLs absolute http(s)
      up to 2048, fetch state JSON up to 8000, at most 500 entries per fetch, no external id twice in one result. The XML
      summary of `FetchAsync` states that a `FeedSource` row is shared by every follower and fetched without a user: a
      feed whose content differs per user must resolve (`ResolveAsync` gets the user id) to an external id unique to that
      user. Builder `AddFeedSource<T>(name)`.
    - `Security`: `IAddonSecrets` gains `GetForUserAsync(userId, name)`, `SetForUserAsync(userId, name, value)` (false
      when the user does not exist) and `DeleteForUserAsync(userId, name)`; host-implemented, so additive for addons.
    - Translations an addon ships in `en`: `importSources.<name>`, `feedSources.<name>`. `ContractInfo.Version` and the
      assembly version 1.6.0; `Fixtures.Full` requires `>=1.6 <2`, `Fixtures.Library` keeps `>=1.4 <2`.
11. **Loader refusals (pattern of D169 (5), D170 (5)).** Refused: an import source or feed source name outside the
    rule; an import source name registered twice; an optional import capability without the history source of its
    name; a second feed source in one addon; a feed source without library types, or naming a type that is not a
    built-in type, a type of an addon earlier in id order or a type of the same addon (the provider validator's rule;
    the library type registry is frozen only after step 8a), a type with items, or a type with an own library view
    (built-in `youtube` included, decision 21); a missing `en` label (`importSources.<name>`, `feedSources.<name>`); a manifest without
    `contributes.importSources`/`contributes.feedSources` for a registered one. Refusal reasons name the name and the
    point. Built-in conflicts stop the start like the other built-in conflicts.
12. **Registries outside Core, info registries in Core (pattern of D169 (2), D170 (13)).** Core (no contract reference):
    `IImportSourceRegistry` (`IsFrozen`, `All` as `ImportSourceTypeInfo(AddonId, Type, BuiltIn, Capabilities)`,
    `Available(snapshot)`) and `IFeedSourceRegistry` (`All` as `FeedSourceInfo(AddonId, Name, LibraryTypes)`,
    `ForLibraryType(type, snapshot)`), snapshots from `IAddonAvailability` keys `importSources`/`feedSources` (built-ins
    always). `Snugshelf.Import/Registries/IImportSources` (`TryGet(type)` to a core-shaped `IWatchHistorySource` plus
    the capability adapters, only for available types) replaces `WatchHistorySources` and `SourceCapabilities`;
    `Snugshelf.Integrations/Feeds/Registries/IFeedSources` (`For(addonId)` to a guarded `IFeedSource`). The Core
    `IWatchHistorySource` and its records stay as the consumers' shape; one mapping helper
    (`Snugshelf.Import/Registries/ImportSourceMapping`) converts contract records to Core records and back, nowhere
    else. Host: `ContractImportSources`, `ContractFeedSources` in `Server/Addons/Registries`, built-ins first (`plex`,
    then `test` when `Import:TestSource` is on), then addons by id and registration order, frozen in the step 8a
    `finally` after `ContractServices`.
13. **Guarded calls (pattern of D169 (5), D170 (6)).** Addon calls run in a fresh scope through `AddonFailureGuard`:
    import `TestAsync` 10 s, each `MoveNextAsync` of accounts, items and states 30 s, active sessions 5 s, watchlist
    15 s, profile 5 s, picture download 10 s, self-import calls 10 s; feed resolve 10 s, fetch 30 s, play target 5 s.
    Returned keys, kinds, URLs, lengths, entry counts, duplicate entry ids, fetch state length, addon problem codes
    and the play engine (among the addon's `contributes.engines`) are checked. The import mapping copies
    `ImportReadCounters` back to the run only when the call succeeded. A failure, the limit or an invalid value raises `addon.handler_failed` once per
    addon and hour and maps to: import `SourceUnavailableException` with code `import.source_failed` (a run fails like
    an unreachable source, never silently fewer plays, R-H1); feed fetch counts a failed run (`FailedRuns` + 1, rows
    kept); resolve and play answer 502 `feed.source_failed`. An addon's own `ImportSourceUnavailableException` keeps
    its code as `<addonId>.<code>`. Built-ins run unwrapped and never raise the notice.
14. **Core feed view and API.** Endpoints under `/api/v1` (OpenAPI, `openapi:breaking` additions only; policy `api`):
    - `GET /libraries/{id}/feeds` (`listFeedFollows`): the caller's follows of that library with source title,
      thumbnail, addon id, `available`.
    - `POST /libraries/{id}/feeds` (`followFeed`, rate limiter `search`, body `{ input, source? }`): `input` 1..2048
      characters without control characters, else 400 `feed.input_invalid`; `source` an addon id; without it the
      available sources serving the type in registry order, the first `Found` wins; 201 with the follow, 200 when it
      exists; 400 `feed.input_invalid` also for an addon `Invalid` code (as `<addonId>.<code>` in `detail`; a code
      outside the code pattern counts as a failed call, 502 `feed.source_failed`), 404 `feed.not_found`, 409
      `feature.unavailable` when no available source serves the type. The `FeedSource` row is upserted with title and
      thumbnail from the resolution (one retry on a unique violation of `(AddonId, ExternalId)` and on a foreign key
      failure when retention removed the row in between); a newly created source enqueues `feed-fetch` with its id.
    - `DELETE /libraries/{id}/feeds/{followId}` (`unfollowFeed`): 204; 404 for another user's follow.
    - `GET /libraries/{id}/feeds/entries` (`listFeedEntries`): entries of the caller's followed sources of that library,
      newest first, cursor paging 50 per page, unavailable entries left out, with the caller's watched state and
      position.
    - `PUT /feeds/entries/{entryId}/state` (`setFeedEntryState`, body `{ watched?, positionSeconds? }`, at least one
      member, `positionSeconds` 0..604800, else 400 `request.invalid`): upserts `FeedEntryState` keyed by (user, addon
      id, entry external id) with one retry on the unique index; `watched: false` clears the watched flag; allowed for
      an unavailable entry.
    - `GET /feeds/entries/{entryId}/play` (`getFeedEntryPlayTarget`): engine and parameters; 404 when the source returns
      null or the entry is unavailable, 409 `feature.unavailable` when its addon is not available, 502
      `feed.source_failed` on a failed call.
    - Every route needs the library visible to the caller (`ItemViewer.LibraryIds`) and the entry's source followed by
      the caller in a library the caller sees; otherwise 404. The feed code never reads `db.Items`. Thumbnail URLs pass
      through as stored; the WebUI needs the addon's `AddCspSource` for them (applied with the rebuild).
    - Views (decision 19): the core feed view answers `library/{id}` for decision 7's libraries: follows `hubRow`, new
      entries `posterGrid` with watched toggle, each card navigating to `feed-entry/{entryId}`; an `emptyState` without
      follows. The route `feed-entry/{entryId}` (same visibility rule) asks the play target once while it builds and
      answers a page with `detailHeader` (title, source, thumbnail, published), the watched toggle and a Play `engine`
      action with the returned engine and parameters; without a play target (null, unavailable addon, failure) the page
      shows the entry with an explanatory `emptyState` instead of the action. Golden views in all four catalogues.
15. **Feed retention and user data (D167 (8)).** Housekeeping step `feed-retention`: a `FeedSource` without any
    `FeedFollow` is deleted when `LastFetchedAt`, or the creation time encoded in its GUIDv7 id when it was never
    fetched, is older than 30 days, in one statement with a `NOT EXISTS (FeedFollow)` condition so a concurrent follow
    keeps it (entries cascade); an entry unavailable for 30 days is deleted; per source only the 1000 newest entries (by `PublishedAt`, then id) are
    kept, older ones are deleted (decision 22). `FeedEntryState` rows stay (user data keyed
    by external ids). Export: part `feeds` (scope `full`) with the user's `FeedFollow` rows (library id, addon id,
    external id, title, created) and the `FeedEntryState` rows of every source kind except `snugshelf.youtube` (the
    YouTube part keeps those, D164). User deletion stays in `SocialUserDeletionStep` (already every source kind and
    `FeedFollow`); a test proves it with feed rows of an addon.
16. **9.2 rows.** Import (row "Import without its source", as built): a source whose type is not available at this
    start is listed and returned with `typeAvailable: false`; test, `PUT`, reactivate, accounts (read), invite, a
    manual run and a self-import start answer 409 `import.source_type_unavailable`; account mapping (`PUT
    .../accounts`) and archiving (`DELETE`) stay allowed (no source call); scheduled runs skip it
    (`ImportScheduleService` logs and moves on); a queued `import-run` whose type became unavailable fails with
    `import.source_type_unavailable` (developer, 2026-12-22: also after a restart with the addon disabled; `import.source_type_unknown` stays
    for creating a source with an unregistered type and the self-import path); `IHistorySync`
    reports it `Unreachable` (the deletion run treats its items as unknown, D21); archived sources stay archived,
    matched events stay; `GET /import/source-types` (`listImportSourceTypes`, admin, new) lists available types with
    addon id, label key (`importSources.<name>` for addons, the existing WebUI key `types.plex` for Plex) and
    capabilities (the E2E test type, only with `Import:TestSource`, with label key `types.test`). Feed (new row): follows, entries and states of a source whose addon is not available stay; the fetch
    job skips it; `followFeed` without another available source answers 409 `feature.unavailable`, the play target 409
    `feature.unavailable` (the entry page shows no Play action), entries and states stay readable and writable; the
    library itself follows the library type row when its type is gone.
17. **User-scoped secrets.** Stored by `Data/Addons/AddonSecretStore` as `user`-scope `AddonData` rows with key
    `$secret:<name>` under the addon's Data Protection purpose `addon-secret:<addonId>`. Verified in the code: the store
    export filters `$` keys (`AddonStoreExportPart`), the limit does not count them (`AddonStoreService.TotalCharsAsync`)
    and the user deletion removes every `AddonData` row of the user (order 40), so only the secret store changes.
    `SetForUserAsync` checks that the user exists in the same context before the insert and returns false without
    writing; the existing insert-then-update retry must not hide a foreign key failure (a user deleted in between makes
    the call return false). User secrets do not count against the store limit (like global secrets; ADDONS.md 6.2 says
    so).
18. **Plex on the contract, neutral self-import.** `PlexSource` and `PlexCapabilities` implement the contract
    interfaces; `IBuiltInImportSource` (in `Snugshelf.Import/Registries`) exposes the addon id (`snugshelf.plex`), the
    `IImportSource` and the nullable contract capabilities (`Watchlists`, `AccountProfiles`, `SelfImport`); the host
    builds the handle from them. The
    error constants generic code uses (`SelfImportService`, `ImportRunJob`, `ImportRunJob.Self`) move to
    `SelfImport/SelfImportErrors` with unchanged values (`plex.*` codes are API values; renaming them is the first-party
    plan's business). `WatchlistApplier` picks a title's catalogue id through `ICatalogueProviderRegistry` (the first
    external id whose provider is a registered catalogue provider, in registry order) instead of `TransitionalCatalogue`,
    and matches local items through `IMetadataProviderRegistry.IdentityKeys` instead of the literals `tmdb`, `tvdb`,
    `imdb`. An architecture test `ImportLiterals` (negative control `ImportLiterals.fixture.txt`) scans `src/**/*.cs`
    except `Migrations/` and forbids the literal `"plex"`, the namespace `Snugshelf.Import.Plex` and the `Plex*` types
    outside `Snugshelf.Import/Plex/**` and `ImportModule.cs`, with the listed exceptions that wait for the first-party
    plan: `SnugshelfSettings.Plex` with the type `PlexImportSettings` (`Import:Plex:Token`) and its reader
    `ImportSourceConnections`, `ServerSettings.PlexClientIdentifier` and `MaxPlexClientIdentifierLength` with
    `ServerSettingsConfiguration`, the settings view route `SettingsSelfImportViewRoute` and `WebUiPages.PlexSelfImport`. `ManagerLiterals` drops the import from
    its `TransitionalCatalogue` allow-list.
19. **Playing an entry from the views (developer).** Through the entry route `feed-entry/{entryId}` of decision 14: one
    addon call per opened entry, one extra tap. Rejected: a play target call per card while the list builds (up to 50
    addon calls per page); storing the play target per entry (needs a column, parameters such as expiring URLs go
    stale).
20. **No duration in 1.6.0 (developer).** `FeedEntryData` carries no duration; it comes later as a minor with its column.
    Rejected: a `FeedEntry.DurationSeconds` column now.
21. **Feed sources only on feed-view types (developer).** A feed source may name only types that get the core feed view
    (decision 7); the built-in `youtube` type refuses the addon. Rejected: accepting it with follows the YouTube view
    never shows.
22. **Feed entry cap (developer).** At most the 1000 newest entries per source stay (decision 15), so sources that never
    return a complete fetch do not grow without bound. Rejected: deleting entries after 365 days; accepting the growth.

## Starting point

- `main` at `10f73ae3` (contract 1.5.0, D170). Import contracts in `Core/Import/ImportContracts.cs`
  (`IWatchHistorySource`, records, `IHistorySync`); optional capabilities in `Snugshelf.Import/Watchlists` and
  `SelfImport`; resolution by `Sources/WatchHistorySources` and `Watchlists/SourceCapabilities`; Plex in
  `Snugshelf.Import/Plex`; E2E test source `Testing/TestWatchHistorySource` (D103).
- `FeedSource`, `FeedFollow`, `FeedEntry` exist empty (D167); `FeedEntryState` holds YouTube rows (`snugshelf.youtube`).
- `IAddonSecrets` has the global scope only; `AddonData` already supports the `user` scope.
- `ImportSource.Type` is 32 characters wide.

## Scope

1. Contract 1.6.0 (decision 10) with tests and the builder staging; `Snugshelf.Import` references the abstractions.
2. User-scoped secrets (decision 17).
3. Migration `WidenImportSourceType` (decision 4).
4. Loader validation, registries, snapshots, guarded calls for both points (decisions 11 to 13).
5. Plex and the E2E test source on the contract; every import consumer through `IImportSources`; neutral self-import
   errors; watchlist catalogue ids through the registry; the import 9.2 row and `listImportSourceTypes` (decisions 5,
   16, 18).
6. Feed flow: service and endpoints, fetch job and timer, notification kind, retention, export part, core feed view,
   the feed 9.2 row (decisions 1, 2, 7, 8, 14 to 16, 19 to 21).
7. Fixture addon `Fixtures.Full`: import source `fullimport` with every capability, library type `casts` without items,
   feed source `fullfeed` serving `casts`, switchable failure modes; host tests end to end.
8. Architecture test `ImportLiterals`; WebUI texts and web contract; docs, D171, test plan, roadmap tick.

## Out of scope

- The first-party addon plans (moving Plex, YouTube, TMDB, NFO, *arr into packages), renaming `plex.*` API codes,
  moving `Import:Plex:Token` and `PlexClientIdentifier` out of the core settings.
- Addon installation and updates, addon settings forms (wave 3), the notification transport, server-localized problem
  details.
- A WebUI area for feed libraries or addon import sources (decision 9); a self-import entry for addon sources in the
  settings view (the WebUI rebuild).
- YouTube's own storage (it stays on its account link, D164); re-encrypting YouTube secrets into the user scope (the
  YouTube first-party plan).
- Backlog items.

## Acceptance criteria

- [x] Contract 1.6.0: `ContractInfo.Version` and the assembly version are 1.6.0; rule boundaries tested (source name 32
      characters accepted, 33 and `Full`, `-a`, `a b` refused; library key 256/257, account key 200/201, item and play
      key 512/513, source instance key and external id value 256/257, playlist import key 300/301, title 500/501; feed
      external id 200/201, title 500/501, thumbnail 2048/2049, fetch state 8000/8001, 500/501 entries, a duplicate entry
      id) and documented defaults tested; a 1.5 addon implementing neither point binds (`Addons.Abstractions.Tests`).
- [x] Every refusal of decision 11 refuses exactly that addon with a reason naming name and point, the server starts;
      a feed source naming a type of a later addon and one naming `youtube` refuse; `GET /addons` lists
      `importSources` and `feedSources` (`ImportFeedLoaderTests`).
- [x] Registries list built-ins first then addons by id and registration order; access before the freeze throws; a
      disabled addon's sources are absent; throwing, slow and invalid-value fakes (a 201-character account key among
      them) map per decision 13 and raise one `addon.handler_failed` per addon and hour; an enumeration aborted midway
      throws and copies no counters; built-ins never raise the notice (`ImportRegistryTests`, `FeedRegistryTests`).
- [x] Migration `WidenImportSourceType` on both providers: a 200-character type stores; `Down` refuses with a longer
      row and leaves the data unchanged, succeeds without one (`ImportSourceTypeMigrationTests`).
- [x] User secrets: set, get, delete per user; two users apart; another addon cannot read them; never in
      `GET /users/me/export`, never counted against the store limit; gone after the user's deletion; unknown user
      returns false and writes nothing (`UserSecretTests`).
- [x] `fullimport` end to end (both fixtures loaded, so `bookdb` is a catalogue provider): create a source of type
      `org.example.full:fullimport`, test, accounts, a run against scanned local libraries whose files match the
      fixture paths, report `matched 5` (2 movies, 3 episodes), `unmatched 1`, `imported plays 4`, a second run
      without new imports, the watchlist step creating a wish with the `bookdb` catalogue id, the invitation preset, the
      history sync, and a self-import (PIN, servers, watchlist, playlists) through
      `/self-import/org.example.full%3Afullimport/...` (`ImportSourceTests`).
- [x] Plex unchanged in behaviour: the existing Plex and import suites pass through the contract (expectations changed
      on purpose are listed in D171).
- [x] Import 9.2 row with `Fixtures.Full` disabled: `typeAvailable: false`, 409 `import.source_type_unavailable` on each
      listed operation, mapping and archiving allowed, scheduled run skipped, a queued run failing with
      `import.source_type_unavailable`, history sync `Unreachable`, stored records and events unchanged;
      `listImportSourceTypes` lists `plex` and, when enabled, the fixture type with its capabilities, 403 for a non-admin.
- [x] `fullfeed` end to end: follow by input in a `casts` library (201 with a `feed-fetch` job for the new source, then
      200), 400 (input over 2048 characters, addon `Invalid`), 502 for an addon code outside the
      code pattern, 404, 409 cases; the fetch job stores entries with exact
      titles and UTC dates, clamps a far-future date, treats an existing entry as existing, marks a missing entry unavailable on a complete fetch and clears it
      when back, leaves entries on an incremental fetch, counts a failed run and resets it on success; one `feed-entry`
      notification per user and entry within decision 8 (boundaries: published exactly at the follow gives none, one
      minute after gives one; 7 days minus one minute gives one, plus one minute none; none for a user without access to the library; one across two libraries); entries list paging and
      states (bounds, `watched: false`); play target with engine `audio-player`; an undeclared engine answers 502
      `feed.source_failed`; another user's follow and an invisible library answer 404 (`FeedSourceTests`,
      `FeedFollowTests`, `FeedFetchTests`).
- [x] `Feeds:FetchInterval`: 15 min and 24 h accepted, 14 min 59 s and 24 h 1 s refused at start; the timer enqueues
      one job per interval and never a second queued one.
- [x] Feed retention at 30 days minus and plus one minute (fetched and never fetched sources on both providers, a
      follow added concurrently keeps the source), the 1000-entry cap (1001 entries leave the 1000 newest), export part `feeds` (follows and non-YouTube states, YouTube states only in the
      YouTube part) and user deletion with fixture rows (`FeedFetchTests`, `FeedUserDataTests`).
- [x] Feed 9.2 row with `Fixtures.Full` disabled, checked as an admin (the `casts` type goes with the addon, so
      non-admins lose the library): rows kept, fetch skipped, follow and play 409 `feature.unavailable`, the entry page
      without a Play action, entries and states readable and writable; a non-admin follower gets 404 on every feed route
      of that library (`ImportFeedUnavailableTests`).
- [x] Core feed view and entry page golden files in all four catalogues; the `casts` library answers the feed view and
      the entry page carries the Play `engine` action; a YouTube library keeps its own view (`FeedViewTests`).
- [x] `ImportLiterals` passes and fails on its negative control; `ManagerLiterals` without the import exception.
- [x] WebUI texts for every new problem code and the notification kind in every locale; server texts for the
      notification kind and the feed views in de and en; `npm run api:check` green; breaking report against `10f73ae3`
      lists additions only.
- [x] Docs of the plan's "Doc artifacts" updated, D171 recorded, TESTPLAN section for 1.6.0, roadmap task ticked.

## Post-merge checks

- The origin/main pipeline after the developer's push is green, `test:server:pg18` included (`test:server:pg19` stays
  manual), with the new suites `Addons/ImportFeedLoaderTests`, `ImportRegistryTests`, `FeedRegistryTests`,
  `ImportSourceTests`, `FeedSourceTests`, `ImportFeedUnavailableTests`, `UserSecretTests`,
  `Import/SourceTypeUnavailableTests`, `Feeds/FeedFollowTests`, `FeedFetchTests`, `FeedUserDataTests`,
  `Views/FeedViewTests`, `Migrations/ImportSourceTypeMigrationTests`; `openapi:breaking:main` reports no breaking change.

## Open questions

None.
