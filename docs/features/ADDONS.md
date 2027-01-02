# Addons

> Status: 2026-12-14, binding for every M8 plan (decision D159, [OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md)).
> Companion: [VIEWS.md](VIEWS.md) (the view description addons contribute to). Target design: the code follows it in
> the M8 plans "Addon contract and loader", "Addon installation and updates" and "Neutral core tables and first-party
> addons" (ROADMAP M8). **Built (M8 wave 1, D161):** the contract (2.1), the host registries (3), manifest and loading
> (4.1, 4.2), enable and disable (4.3), the addon store (6.2) and the endpoints with the admin API and the restart
> (10); sections marked "as built" describe the code. **Built (M8 wave 2, D168, contract 1.3.0):** library types,
> view contributions, notification kinds, translations, named endpoints, the library type rows of 9.2 and the
> built-in video types on the contract (2.1, 3, 4.1, 5, 9.2, 10). **Built (M8 wave 2, D169, contract 1.4.0):** metadata
> and catalogue providers, the built-in NFO and TMDB providers on the contract, their 9.2 rows (2.1, 3, 4.1, 9.2, 11).
> **Built (M8 wave 2, D170, contract 1.5.0):** request backends and media managers, the addon services (`IAddonServices`),
> the addon service webhook, the built-in Sonarr/Radarr code on the contract and their 9.2 rows (1.1, 2.1, 2.2, 3, 4.1,
> 6.3, 9.1, 9.2, 10, 11). **Built (M8 wave 2, D171, contract 1.6.0):** import sources (with watchlists, account
> profiles and self-import) and feed sources, user-scoped addon secrets, the Plex source on the contract, the
> host-owned feed flow (follows, entries, states, fetch job, notification kind `feed-entry`, retention, export part,
> core feed view) and their 9.2 rows (1.1, 2.1, 3, 4.1, 6.2, 6.3, 9.1, 9.2, 11). **Built (M8, D174, plan
> `2026-12-23-m8-addon-install`):** installation and updates from the volume, a URL or a repository (inspect, then
> commit), Ed25519 publisher signatures and trusted keys, the content digest checked at every load, pending versions
> with rollback, the update check, remove and "Delete data", `/config/addons` in backup and restore, and the addon
> admin page (2.1, 4.2, 4.3, 6.1, 6.2, 7, 8, 10, 11). **Built (M8, D175, plan `2026-12-25-m8-first-party-packaging`):**
> the first-party bundle in the image, the signing CLI, the bundle key, install at every start, disable only, the
> backup without first-party folders and the build and CI signing (4.1, 4.2, 4.3, 6.2, 7.3, 7.4, 7.5, 8, 9, 10, 11);
> **Built (M8, D176, plan `2026-12-27-m8-video-addon`, contract 1.7.0):** the first first-party addon
> `snugshelf.video` (library types movies, shows and clips, their item views, theme source `tvthemes`), item sections
> for addons, the shelf as the default library view of every type, first-party addons first in the load order and the
> package version from the server build (1.1, 2.1, 3, 4.2, 5.1, 5.2, 7.5, 9). **Built (M8, D177, plan
> `2026-12-28-m8-addon-host-services`, contract 1.8.0):** the host services `snugshelf.youtube` needs: operations of the
> host's own API answered by a first-party addon, one transaction over the addon's services, feed entry states and own
> notifications, the user deletion callback with an action after the commit, CSP sources while a library exists, the web
> page of an engine action (2.1, 3, 6.2, 6.3, 8, 10). **`snugshelf.youtube` (D178, plan `2026-12-29-m8-youtube-addon`):**
> the YouTube code and its data are an addon, no library type is built in any more. **`snugshelf.tmdb` and `snugshelf.nfo`
> (D179, plan `2026-12-29-m8-tmdb-nfo-addons`, contract 1.9.0):** no metadata or catalogue provider is built in any more
> (2.1, 3, 4.1, 7.5, 9.1, 9.2). **`snugshelf.arr` (D180, plan `2026-12-30-m8-arr-addon`, contract 1.10.0):** no request
> backend or media manager is built in any more (2.1, 2.2, 3, 9.1, 9.2, 10, 11). **`snugshelf.plex` (D181, plan
> `2026-12-30-m8-plex-addon`, contract 1.11.0):** no import source is built in any more but the E2E source `test` (1.1, 2.1,
> 3, 6.3, 9.1, 9.2, 10, 11). Settings forms (5.4) follow in a later plan.

An **addon** is a .NET package that the server loads in-process and that contributes functions through one public
contract. First-party addons ship in the image and use only that contract; third-party addons are installed by the
operator or an admin. An addon never ships code to clients: its UI is described with the view catalogue
([VIEWS.md](VIEWS.md)), so a third-party library type works in every client without an app update as long as the
catalogue and the native engines cover it.

Terms: **addon** (the package and what it contributes), **module** (a src project of this repository), **extension
point** (a contract kind an addon can fill), **core** (everything that is not an addon). Older texts that say
"plugin" mean an addon.

## 1. Kinds and contributions

### 1.1 Extension points of M8

| Extension point | What the addon provides | Today (first-party) |
|---|---|---|
| Library type | type name, item kinds and hierarchy, path parser, identity impact, settings form and validation, content kind for media managers, playback engine per leaf kind, views of its items and libraries | movies, shows, clips (`snugshelf.video`, D176), youtube (`snugshelf.youtube`, D178) |
| Metadata provider | match and refresh of items of given kinds, images, people, collections, age ratings | TMDB, NFO |
| Catalogue provider | titles outside the libraries: Discover lists, title details, trailers, person titles, catalogue ids for requests, watchlist wishes and recommendations | TMDB (plus the AniList season list) |
| Request backend | sends approved requests, reports state and holdings (D146, D148) | Sonarr/Radarr |
| Media manager | ownership of files by path, unmonitor, file deletion through the manager, a "monitored" rule condition, webhook (D12, D20, D145) | Sonarr/Radarr |
| Import source | watch history (`IImportSource`, D22, D40, D90, D91) with the optional watchlists, account profiles (invitation preset) and self-import; stored type `<addonId>:<name>` (built, D171) | Plex (`snugshelf.plex`, reserved bare type `plex`, D181) |
| Feed source | external channels with entries users follow and watch through an embedded engine (D155 (i)): the addon resolves an input, fetches entries and names the play target, the host owns rows, fetch job, endpoints and the core feed view (built, D171); YouTube reads live from each user's linked account instead (D164) and uses no feed-source rows | none yet (podcasts later) |
| Theme source | theme music candidates (URL, ISO 639-1 language or unknown, audio media type) for a movie or show; the host downloads, filters by language and selects per user (contract 1.1.0, D162; amends D155 (c): addon sources may serve movies) | `snugshelf.video:tvthemes` (shows only, first in order; built in as `snugshelf:tvthemes` before D176) |

Per addon, beside its extension points: views and sections (section 5), settings forms, translations, jobs and
timers, home hubs, notification kinds, D63 steps, purge, merge, user deletion and export handling of its data, client
event types, security audit kinds, CSP sources, endpoints, health and metrics (section 3).

**Order (D168 (1)):** four serial plans, one contract minor each: library types and views 1.3.0 (built), metadata and
catalogue providers 1.4.0 (built, D169), request backends and media managers 1.5.0 (built, D170), import and feed sources with
user-scoped secrets 1.6.0 (built, D171). Item sections followed with the video addon as 1.7.0 (built, D176).

### 1.2 Later extension points

Not part of M8, named so the contract leaves room: notification transport (delivery of notification box entries over
mail or push; comes with e-mail and push, D168 (1); the box itself is core), deletion actions beyond the media manager,
rule conditions beyond "monitored", external sources, subtitle providers, auth (OIDC), scrobbling, home blocks as a kind
of their own, Live TV sources, metadata export.

## 2. Contract

### 2.1 Abstractions assembly

- One assembly `Snugshelf.Addons.Abstractions`, versioned with semantic versioning independent of the server, license
  **AGPL-3.0** like the server. Third-party addons must be under an AGPL-3.0-compatible license (section 8).
- Entry point: one public class per addon implementing `IAddon` with
  `void Configure(IAddonBuilder builder)`; the builder registers contributions (section 3) and services into the
  addon's own service collection, which can resolve the host services the contract exposes.
- Exposed: the extension point interfaces, view and form building types (the document model of VIEWS.md), item and
  library read access through query interfaces (`IItemQuery`, `ILibraryQuery`, the viewer and `VisibleItemsFor`
  semantics), an item writer for library types (the scanner's `ParsedMediaPath` contract), the addon store (section
  6), secrets, `TimeProvider`, `IHttpClientFactory`, logging, `IJobScheduler`, `INotificationPublisher`, the problem
  helper with the addon's code prefix, the image result helper that applies the ETag rule.
- Never exposed: `SnugshelfDbContext` and any EF Core type, raw SQL, host internals (auth services, key material,
  session registry, the backup), other addons' services.
- **The addon folder is read-only for addons (as built, D174):** `AddonContext.Folder` (`/config/addons/<id>/<version>/`)
  holds exactly the installed package. Every load recomputes its content digest (7.3), so a file an addon writes,
  changes or deletes there refuses the addon at the next start ("The files changed since the install."). Addon data
  belongs in the addon store and the neutral tables (section 6), temporary files in the system temp folder.
- **As built (contract 1.0.0, D161 (2)):** `IAddon.Configure(IAddonBuilder)` on a public class with a public
  parameterless constructor; `AddonContext` (id, version, folder, logger factory, `TimeProvider`). The addon's own
  service provider resolves these host services: `IAddonStore`, `IAddonSecrets` (encrypted with the server's Data
  Protection keys under a purpose per addon), `IAddonSettings`, `IAddonJobScheduler` (only the addon's own job kinds),
  `IAddonLocks`, `IAddonClientEvents`, `IAddonAudit`, `IAddonNotices` (local code, stored as `<addonId>.<code>`,
  severity Warning, scope = addon id), `IAddonHttpClients` (framework `HttpClient` from the host's pooled handlers,
  one logical name per client, kept apart per addon), `IItemQuery` and `ILibraryQuery` (viewer semantics of
  `VisibleItemsFor`, never removed items, at most 500 per result), `TimeProvider` and logging. Health uses the own
  types `IAddonHealthCheck` and `AddonHealthResult` (`Healthy` or `Degraded`), HTTP the own endpoint abstraction of
  section 10 (`AddonRequest`, `AddonResult`, no ASP.NET type), so the shared list stays the measured one of 4.2.
  `IHttpClientFactory` and HealthChecks are not exposed. Addon notification kinds (published through
  `IAddonNotifications`), addon translations and the parse result that feeds the scanner as the item writer of library
  types came with contract 1.3.0 (D161 (7), amended by D168 (1)). Local names (job, timer, lock, event,
  audit kind, setting, hub, health check, meter, client name, notice code) match `^[a-z0-9][a-z0-9-]{0,63}$`; the host
  prefixes them with the addon id. One namespace per folder: `Building`, `Jobs`, `Events`, `Store`, `Settings`,
  `Security`, `Http`, `Items`, `Lifecycle`, `Health`, `Themes` (1.1.0), plus `Views` (1.2.0) of the server views plan
  and `LibraryTypes`, `ViewContributions`, `Notifications`, `Texts` (1.3.0), `Providers`, `Metadata`, `Catalogue`
  (1.4.0), `Services`, `Requests`, `Managers` (1.5.0), `Imports`, `Feeds` (1.6.0).
- **As built (contract 1.1.0, D162, minor = additive):** namespace `Themes` with `IThemeSource.FindAsync(ThemeQuery,
  CancellationToken)`, `ThemeQuery(ContentKind, Title, Year, ExternalIds, OriginalLanguage)` (`ThemeContentKind.Movie`
  `movie` or `Series` `series`; external ids such as `tmdb`, `tvdb`, `imdb`; original language ISO 639-1 or `null`),
  `ThemeCandidate(Url, Language, MediaType)` (absolute http(s) URL, ISO 639-1 or `null`, `audio/mpeg`, `audio/mp4` or
  `audio/ogg`) and `IAddonBuilder.AddThemeSource<T>(name)`. `ContractInfo.Version` and the assembly version are
  1.1.0; the fixture `Snugshelf.Addons.Fixtures.Full` requires `>=1.1`.
- **As built (contract 1.2.0, M8 server views, D163, minor = additive):** namespace `Views` with the document model of
  VIEWS.md 4 and 5 as immutable records: `ViewDocument` (`ViewKind` `page`/`tabs`/`form`/`sheet`, `ViewAppearance`,
  `ViewImage`), `ViewSection` (`SectionA11y`, `SectionFocus`), `SectionData` (`Items` as a JSON array or `Item` as a
  JSON object, never both) with `DataSource`, `Block` (`BlockA11y` with `Decorative`), `ValueMap` (ordered props,
  params and body; unknown members kept), `PropValue` = literal or `Binding` (`{ "$bind": path }`; a literal object
  with `$bind` is refused), `BindingPath` (1 to 8 segments of `[A-Za-z0-9_]+`), the sealed action set with the
  discriminator `type` and `CallThen` (`refresh`, `navigate`, `replace`, `back`, `toast`), `FieldProps` and
  `FormBlocks` (fields as `children`, values as prop `values`, submit as `action`), and `ViewJson` (the
  `JsonSerializerOptions`: camelCase, nulls omitted except `redirect`, `appearance.backdrop`, `source.next` and
  `source.etag`). System.Text.Json only, no new package. `ContractInfo.Version` and the assembly version are 1.2.0;
  the fixture `Snugshelf.Addons.Fixtures.Full` still requires `>=1.1`. The resolver, the block catalogue v1 and the
  binding-position rules stay in the host (`src/Snugshelf.Server/Views/Resolution/`); an addon builds unresolved
  documents and the host resolves them (VIEWS.md 6.4).
- **As built (contract 1.3.0, D168, minor = additive):** `ContractInfo.Version` and the assembly version are 1.3.0;
  the fixture `Snugshelf.Addons.Fixtures.Library` (`org.example.books`) requires `>=1.3 <2`.
  - `LibraryTypes`: `ILibraryType` (`Name`, `Kinds`, `HasFolders`, `HasItems`, `ParsePath` to `ParsedPath`,
    `LibrarySettingsImpact`/`ItemSettingsImpact` to `SettingsImpact` `None`/`Rematch`/`RefreshThenRematch`,
    `ValidateLibrarySettings`/`ValidateItemSettings` to `SettingsProblem(code, field, detail)` or `null`);
    `KindDescriptor(name, role, flags, content, engine)` with `KindRole` (`Standalone`, `Series`, `SeriesGroup`,
    `SeriesEntry`), `KindFlags` (`Progress`, `Listed`, `FillerCapable`), `KindContent` (`Movie`, `Series`) and the
    engine (required for a playable role, refused for a container); `ParsedPath`/`ParsedLevel` compared by value (a
    double episode's end in `ParsedLevel.IndexNumberEnd`); `KindRoles.FormChain`; `LibraryTypeRules`
    (`^[a-z0-9][a-z0-9-]{0,31}$`); `Engines` (the five native engines
    of 5.3). A type without items has no kinds.
  - `ViewContributions`: `IViewContributor` (`BuildAsync`; default `BuildSectionAsync` takes a section of the built
    document; default `BuildNavigationEntryAsync` returns `null`), `AddonViewRequest` (viewer, user id, `AdminView` =
    admin user in an admin-capable catalogue, language, format, route, values, query, slot, and the `getItem`/
    `getLibrary` JSON the host already loaded), `AddonNavigationEntry(label, route, icon, badge)`, `ViewSlots`
    (`item.after-header`, `item.after-actions`, `item.after-children`, `item.end`, `search.results`).
  - `Notifications`: `IAddonNotifications.PublishAsync(AddonNotificationDraft)` (local kind, dedupe key, payload,
    item, library or `AddonCatalogueTarget`), `IAddonNotificationDetails.ResolveAsync` per kind (title, details,
    line).
  - `Texts`: `IAddonTexts` over `translations/<lang>.json` (5.5).
  - Builder: `AddLibraryType<T>(name)`, `AddItemView<T>(kinds)`, `AddLibraryView<T>(type)`, `AddLibraryTab<T>(type,
    key)`, `AddViewRoute<T>(pattern)`, `AddSlotSection<T>(slot, name)`, `AddNavigationEntry<T>(key)`,
    `AddSettingsTab<T>(key)`, `AddNotificationKind<T>(name)`; named endpoints are extra `Map*` overloads with a
    trailing `name` (overloads, not an optional parameter, so 1.2 binaries keep binding).
- **As built (contract 1.4.0, D169, minor = additive):** `ContractInfo.Version` and the assembly version are 1.4.0;
  the fixtures `Snugshelf.Addons.Fixtures.Library` and `Snugshelf.Addons.Fixtures.Full` require `>=1.4 <2`.
  - `Providers`: `ProviderRules` (provider id `^[a-z0-9][a-z0-9.-]{0,31}$`, `file` reserved; list and label key
    `^[a-z0-9][a-z0-9.-]{0,63}$`; ordering and image size name `^[a-z0-9][a-z0-9-]{0,31}$`, no dot, so a stored ordering
    `<providerId>.<name>` splits at the last dot; image key `^[A-Za-z0-9._~-]{1,200}$`, one path segment; external id
    and catalogue key `^[A-Za-z0-9._~:-]{1,200}$`), `IProviderImages` (`Sizes`, the first is the default;
    `GetAsync(key, size)`), `ProviderUnavailableException` (a temporary outage: stored values kept, 503 on request
    paths, 502 on image routes, never reported as an addon failure).
  - `Metadata`: `IMetadataProvider` (required `Kinds`, `MatchAsync`, `GetAsync`; defaults `IsActive` true,
    `IdentityKeys` empty, `IsValidId` by the external id rule, `Orderings` empty, `SupportsSearch` false, `Images`
    null, `GetSeasonAsync` null, `SearchAsync` empty; file-reading members, decision 17 of the plan: `ReadsFiles` false,
    `KeyOwner` null = the provider's own id, `GetSeasonFromFilesAsync(query, seasonNumber)` null) with `MetadataQuery`,
    `MetadataMatch(Key, BySearch)`, `MetadataResult` (fields, images, credits, collections, raw age rating, external ids, series status, original
    language), `MetadataImage` (exactly one of an absolute local path, a provider image key or an http(s) URL),
    `MetadataCredit` (person key and photo key), `MetadataCollection`, `MetadataOrdering(Name, LabelKey)`,
    `MetadataSeasonQuery`, `MetadataSeason`, `MetadataEpisode`, `MetadataSearch`, `MetadataCandidate` and the value sets
    `MetadataImageKinds`, `MetadataCreditKinds`, `MetadataSeriesStatuses`. A provider with `ReadsFiles` reads the
    library's own files: it is asked for shows, seasons (`GetSeasonFromFilesAsync`, folders = show folder and season
    folder) and episodes, runs in both refresh passes outside the network memo, and its external ids are safe ids that
    replace stored ones (D67). `KeyOwner` names the provider whose person, collection, photo and image keys the results
    carry (`nfo` names `tmdb`). `IBuiltInMetadataProvider` adds only `Id` and is used by tests alone (D179).
  - `Catalogue`: `ICatalogueProvider` (required `Lists`, `ListAsync`, `GetTitleAsync`, `GetTitleDetailsAsync`,
    `GetPersonAsync`, `GetPersonTitlesAsync`, `GetSimilarAsync`, `GetAiredEpisodesAsync`, `SearchExactAsync`;
    defaults `IsActive` true, `AttributionLabelKey` null, `Images` null, `IsValidKey` by the external id rule) with
    `CatalogueList(Key, LabelKey, ContentKind, Places, GroupKey?, LibraryFilter?)` (content kind `movie`/`series`,
    places `discover`/`library`, `CatalogueLibraryFilter(SettingKey, Value)`), list page, title, title info with
    alternate ids and seasons, details with trailers (`CatalogueVideo`) and gallery, person, aired episode and exact
    search records.
  - `LibraryTypes`: `ILibraryType.DefaultMetadataProviders` (default member, empty), so a 1.3 type binds unchanged.
  - Builder: `AddMetadataProvider<T>(id)`, `AddCatalogueProvider<T>(id)`; one addon may use one id for both points.
  - Translations an addon ships in `en`: `metadataProviders.<id>`, `metadataProviders.<id>.<orderingLabelKey>`,
    `catalogueProviders.<id>` (and `.<attributionKey>`), `catalogueLists.<id>.<labelKey>`,
    `catalogueGroups.<id>.<groupKey>`. There are no server texts for provider labels any more (D179).
  - First-party providers (D179): `snugshelf.nfo` (`nfo`: NFO files and local artwork, no search, ordering or identity
    key) and `snugshelf.tmdb` (`tmdb` in both points: identity keys `tmdb`, `imdb`, `tvdb`, ordering `aired`, search,
    lists, AniList current season, details, people, similar, aired episodes, `AttributionLabelKey`; image sizes `w185`,
    `w300`, `w780`, `w1280`, person photos `h632`), inactive without a TMDB key.
- **As built (contract 1.5.0, D170, minor = additive):** `ContractInfo.Version` and the assembly version are 1.5.0;
  the fixture `Snugshelf.Addons.Fixtures.Full` requires `>=1.5 <2` (`Fixtures.Library` keeps `>=1.4 <2`).
  - `Services`: `ServiceRules` (service kind and action kind `^[a-z0-9][a-z0-9-]{0,31}$`; entry, file and quality key
    `^[A-Za-z0-9._~:-]{1,200}$`; audit detail name `^[A-Za-z][A-Za-z0-9]{0,31}$`; backend failure code
    `^[a-z0-9][a-z0-9_.-]{0,63}$`; content kinds `movie`, `series`; qualities `standard`, `uhd`; points
    `request-backend`, `media-manager`), `IAddonServices` (the calling addon's service rows and their targets: list, get,
    create, update with an expected version, delete, read the secret, issue the webhook secret, target CRUD; failures as
    `AddonServiceException` with `service.not_found`, `service.conflict`, `service.kind_unknown`, `service.busy`,
    `service.invalid`), `ServiceRecord` (never the secrets, only whether they exist; `Points`), `ServiceInput`,
    `ServiceTargetRecord`, `ServiceTargetInput`, `ServiceWebhook(Body, ContentType)`.
  - `Requests`: `IRequestBackend` (required `ContentKinds`, `CatalogueSupport`, `ValidateTargetSettings`,
    `ValidateOverrides`, `SendAsync`, `GetEntryStatesAsync`, `GetQueueAsync`, `ListHoldingsAsync`, `HoldingQuality`;
    defaults `SupportsAdvancedOptions` false, `GetAdvancedOptionsAsync` null, `IsActive` = at least one service has a
    target, `HandleWebhookAsync` ignores the call) with `RequestCatalogueSupport(ContentKind, ProviderIds,
    AlternateProviderIds, RequiredAlternateProviderIds)`, `RequestValidation` (normalized JSON or a local code),
    `RequestCallResult<T>`, `RequestAdvancedOptions`, `RequestServiceState` (service and target counts per content kind),
    `RequestSendContext` (request id, content kind, catalogue id with alternate ids, seasons with aired episodes,
    quality, service, target settings, overrides, the anime hint, user id and name), `RequestSendOutcome` (`Sent(entryKey)`
    or `Failed(code, message)`), `RequestEntryQuery(EntryKey, ContentKind, SeasonsKey)` with `RequestEntryState`
    `Gone`/`Incomplete`/`Complete` (a movie has its file; every requested season is fully held), `RequestQueueEntry`
    (progress 0 to 1, ETA), `RequestHolding` (entry key, content kind, catalogue ids, quality key, held seasons),
    `HoldingQualityInput`; `IRequestBackendEvents` (`QueueChanged`, `HoldingsChanged`).
  - `Managers`: `IMediaManager` (required `ContentKinds`, `ActionKinds` (`ManagerActionKind(Kind, AuditDetailName)`),
    `GetCoverageAsync`, `LoadSnapshotAsync`, `GetEntryFilesAsync`, `DeleteFileAsync`, `RunActionAsync`,
    `RemoveEntryAfterDeleteAsync`; defaults `IsOwnershipChange` = parsed JSON inequality, `GetDateAddedAsync` null,
    `HandleWebhookAsync` ignores the call) with `IOwnershipSnapshot` (`Complete`, service states, `ResolveAsync` of
    `OwnershipQuery(LocalPath, ExternalIds)` to `OwnershipResult` `Owned`/`None`/`Ambiguous`/`Unknown`, `IsMonitored`,
    `GetMonitoredAsync` of `ManagerMonitorRef`s), `ManagerLibrary`, `ManagerCoverage`, `ManagerScope` (entry, season,
    episode), `ManagerFile`, `ManagerEntryFiles` with the `ManagerPendingAction` that fits the scope,
    `ManagerEntryRemoval`, `ManagerCallResult<T>` (`Ok`, `EntryNotFound`, `Unavailable`); `IMediaManagerEvents`
    (`FoldersChanged`).
  - Builder: `AddRequestBackend<T>(kind)`, `AddMediaManager<T>(kind)`; one addon may register one kind for both points
    (its service rows then carry both). Kinds are not prefixed and not global: two addons may register the same kind.
  - Translations an addon ships in `en`: `requestBackends.<kind>`, `mediaManagers.<kind>`.
  - Built-ins: `Snugshelf.Integrations` and `Snugshelf.Cleanup` reference the abstractions (layering rule). None is left since
    D180: `ArrRequestBackend` and `ArrMediaManager` are in the addon `snugshelf.arr` (kinds and keys unchanged: `sonarr` and
    `radarr` for both points; Radarr `movie` with catalogue `tmdb`, Sonarr `series` with catalogue `tmdb` and required
    alternate `tvdb`; action kinds `unmonitor-movie`, `-episode`, `-season`, `-series` with detail names `Movie`,
    `Episode`, `Season`, `Series`) all as before.
- **As built (contract 1.6.0, D171, minor = additive):** `ContractInfo.Version` and the assembly version are 1.6.0;
  the fixture `Snugshelf.Addons.Fixtures.Full` requires `>=1.6 <2` (`Fixtures.Library` keeps `>=1.4 <2`).
  - `Imports`: `IImportSource` (required `TestAsync`, `GetAccountsAsync`, `GetItemsAsync`, `GetStatesAsync`; default
    `GetActiveSessionsAsync` null = unsupported; no sync member, the host's `IHistorySync` builds on the states) and the
    optional capabilities an addon registers under the source's name: `IImportWatchlists` (`ReadAsync` per account),
    `IImportAccountProfiles` (`GetAsync` per account, `DownloadPictureAsync`; the invitation preset) and
    `IImportSelfImport` (sign-in PIN create and check, identity, servers, own watchlist, playlists; `AccountKeyOn` and
    `PlaylistImportKey` are synchronous pure functions). Records in `ImportRecords.cs` mirror the Core import records by
    value with the `Import` prefix (`ImportConnection(Url, Token)`, `ImportSourceInfo` with the platform as a string
    `posix`/`windows`/`macos`, `ImportLibrary`, `ImportAccount`/`ImportAccountAccess`, `ImportItem` with
    `ImportItemKinds` `movie`/`show`/`season`/`episode`, `ImportEpisode`, `ImportState`, `ImportPlay`,
    `ImportStateQuery` with the thread-safe `ImportReadCounters`, `ImportActivity`, `ImportExternalId`,
    `ImportWatchlistEntry` with `ImportWatchlistKinds` `movie`/`series`, `ImportWatchlistRead`, `ImportAccountProfile`,
    `ImportPin`, `ImportPinCheck`, `ImportIdentity`, `ImportServer`, `ImportPlaylist`); records carrying a token keep it
    out of `ToString`. `ImportSourceUnavailableException(code, message)` (code `^[a-z0-9][a-z0-9_.-]{0,63}$`, default
    `unreachable`). `ImportRules`: source name `^[a-z0-9][a-z0-9-]{0,31}$` (stricter than the local name rule, so
    `<addonId>:<name>` stays within `ImportSource.Type`); widths without control characters: library key 1..256, account
    key 1..200 (`Invitation.SourceAccountKey`), item and play key 1..512, source instance key 1..256, external id
    provider `^[a-z0-9][a-z0-9.-]{0,31}$` and value 1..256, playlist import key 1..300, titles 0..500 (null refused).
  - `Feeds`: `IFeedSource` (required `LibraryTypes`, `ResolveAsync(FeedResolveQuery(Input, UserId, Language))` to
    `FeedResolution` `Found(externalId, title, thumbnailUrl?)`/`NotFound()`/`Invalid(code)` (the host answers 400
    `feed.input_invalid` with the localized core `detail` and `<addonId>.<code>` in the extension `addonCode`, D173),
    `FetchAsync(FeedFetchContext(ExternalId, FetchState?, LastFetchedAt?))` to `FeedFetchResult(Title?, ThumbnailUrl?,
    Entries, FetchState?, Complete)` with `FeedEntryData(ExternalId, Title, PublishedAt, ThumbnailUrl?)` (no duration),
    `GetPlayTargetAsync(FeedPlayQuery(SourceExternalId, EntryExternalId, UserId))` to `FeedPlayTarget(Engine,
    ParametersJson)` or null = gone). `FeedRules` with the entity widths: source name = the import rule, external ids
    `^[A-Za-z0-9._~:-]{1,200}$`, titles 1..500, absolute http(s) thumbnail URLs up to 2048, fetch state JSON up to 8000,
    at most 500 entries per fetch, no external id twice in one result, play parameters a JSON object; `Problem(...)`
    returns the first broken rule. A `FeedSource` row is shared by every follower and fetched without a user: a feed
    whose content differs per user must resolve to an external id unique to that user; an addon's entry external ids
    are unique within the addon (states are keyed by addon id and entry external id).
  - `Security`: `IAddonSecrets` gains the user scope `GetForUserAsync(userId, name)`, `SetForUserAsync(userId, name,
    value)` (false and nothing written when the user does not exist) and `DeleteForUserAsync(userId, name)`;
    host-implemented, so additive for addons.
  - Builder: `AddImportSource<T>(name)`, `AddImportWatchlists<T>(name)`, `AddImportAccountProfiles<T>(name)`,
    `AddImportSelfImport<T>(name)` (each capability needs the history source of the same name in the same addon),
    `AddFeedSource<T>(name)` (at most one per addon).
  - Translations an addon ships in `en`: `importSources.<name>`, `feedSources.<name>`.
  - Built-ins: `Snugshelf.Import` references the abstractions; since D181 the only `IBuiltInImportSource` left is the E2E source;
    Plex is the addon `snugshelf.plex`. The E2E source `TestImportSource` (type `test`, addon id `snugshelf`) is registered in DI always
    and taken into the registry only with `Import:TestSource` (`IBuiltInImportSource.Enabled`). There are no built-in feed sources.
- **As built (contract 1.7.0, D176, minor = additive):** `ContractInfo.Version` and the assembly version are 1.7.0; the
  addon `snugshelf.video` requires `>=1.7 <2`, the fixtures keep their ranges.
  - `ViewContributions`: the host service `IItemSections.OpenAsync(AddonViewRequest)` opens the page of the item the host
    handed to an item view or item slot section, for its viewer and language; `null` for any other request, a changed copy
    included. `IItemPage` offers `Item`, `GetPlayTargetAsync` (`ItemPlayTarget`: item, resume, the child a series page opens,
    group and entry number), `GetChildrenAsync` and the ready sections `HeaderAsync` (`ItemHeaderOptions`: subtitle, caption),
    `ActionsAsync` (`ItemActionOptions`: play, trailer, favorite, watchlist, recommend, review; the watched toggle always, keep
    when deletion rules concern the item), `VersionsAsync`, `CastAsync`, `GalleryAsync`, `ReviewsAsync`, `SimilarAsync`
    (`ItemSectionOptions`: id and title) and `ChildrenAsync` (`ItemChildrenOptions`: parent, section id, title, list block, card
    style), each `null` or empty when it does not apply, plus `DocumentAsync` (the item's title and backdrop with the given
    sections in order). No member names a video term. Behaviour: 5.1 "Item sections".
  - No new builder member and no new manifest key.
- **As built (contract 1.11.0, D181, minor = additive):** what `snugshelf.plex` needs from the host.
  - `ImportFailureReason` (`Unreachable`, `Unauthorized`, `BadResponse`, `RateLimited`), a constructor of
    `ImportSourceUnavailableException` with it and the nullable `Reason`. With a reason the host reports
    `import.source_unreachable`, `import.source_unauthorized`, `import.source_bad_response` or `import.source_rate_limited`
    with its own texts, without one `<addonId>.<code>` as before. An undefined value counts as a refused value.
  - `ImportRules.MaxPathLength` (1024) and `MaxOpaqueLength` (4096), the values the host already checked.
  - The time limits of import sources rose for every addon (section 3).
  - `BaselineTests` pins the 1.10 signatures; an addon built for 1.10 loads and its outage keeps its own code
    (`OlderContractAddonTests`).
- **As built (contract 1.10.0, D180, minor = additive):** what `snugshelf.arr` needs from the host.
  - `IAddonServices`: `ListLibrariesAsync` (every library not being deleted as `ServiceLibrary(Id, ContentKind, Folders)`,
    content kind `null` for a type without one or not registered); overloads `CreateAsync(input, ServiceSecretAudit)` to
    `ServiceCreated` (service, webhook secret and audit entry in one transaction) and
    `IssueWebhookSecretAsync(id, ServiceSecretAudit)`. The host adds `serviceId`, `renewed` and the client address to the
    entry; the kind must be one the addon registered.
  - `CreatedAt` on `ServiceRecord` and `ServiceTargetRecord`.
  - `AddonServiceException.RefusedCode` and `PendingActions`; host values in `AddonServiceRefusals`:
    `cleanup.run_in_progress`, `service.actions_pending`, `service.target_name_taken`, `service.target_default_conflict`; a
    core module that refuses adds its own code (`arr.instance_busy`). `Code` keeps its values.
  - `RequestValidation.Invalid(code, message, field, variant, arguments)`: the host answers the addon's text
    `problems.<code>[.<variant>]` in the request language, as detail and at the field.
  - `AddonResult.Created(path, value)`: 201 with `Location`, a server path by the rule of `AddonServerPath`; the host adds
    the base path.
  - The time limits of request backends and media managers rose for every addon (section 3).
  - `BaselineTests` pins the 1.9 signatures; an addon built for 1.9 loads and its backend and manager work
    (`OlderContractAddonTests`).
- **As built (contract 1.9.0, D179, minor = additive):** `CatalogueListQuery.TimeZone` (IANA id of the server zone, for
  lists such as "airing today"); `IProviderImages.PhotoSize` (the size person photos are stored in, default `null` = the
  first of `Sizes`); `ILibraryQuery.AnyWithSettingAsync(settingKey)` (whether a library that is not being deleted has the
  boolean `true`; names no library). `BaselineTests` pins the 1.8 signatures; an addon built for 1.8 loads and works
  (`OlderContractAddonTests`).
- **As built (contract 1.8.0, D177, minor = additive):** `ContractInfo.Version` and the assembly version are 1.8.0; the
  fixture `snugshelf.fixture` requires `>=1.8 <2`, every other range stays. New members of existing types are overloads or
  members of interfaces only the host implements, so an addon built for 1.7 or earlier binds unchanged.
  - `Building`: `IFirstPartyBuilder` (the host's builder implements it; only ids `snugshelf.*`) with `HandleLegacy(operationId,
    handler)` and `AddLibraryCspSource(libraryType, directive, host)`; `IAddonBuilder.AddTimer` with `firstRunAfter` and
    `OnUserDeleting`. Manifest key `legacyOperations`; library CSP sources are listed under `csp`.
  - `Http`: `AddonLegacyRequest` (an `AddonRequest` with `CallerId`, `BasePath`, `GetAbsoluteUrl(path)`; `UserId` and `Viewer`
    throw for an anonymous caller), `AddonResult.Redirect(path)`, `AddonResult.Problem(code, status, variant, arguments)`,
    `AddonServerPath.IsValid` (one leading `/`, no `//`, backslash or control character anywhere, a query included).
  - `Store`: `IAddonTransactions.RunAsync` with `AddonTransaction` (store, secrets, audit, feed entry states,
    notifications), `IAddonStore.ListUsersAsync`, `AddonUserDeleting`, `AddonAfterCommitAction`.
  - `Feeds`: `IAddonFeedStates` (get up to 500, list, set, delete of a user, delete older than). `Notifications`:
    `IAddonNotifications.ListAsync`, `DeleteAsync`, `DeleteForUserAsync`. `Lifecycle`: `AddonHousekeepingContext.FeedStates`
    and `.Notifications`, valid only during the call like `Store`.
  - `Items`: `IAddonUsers.GetViewerAsync`. `Events`: `IAddonClientEvents.PublishLibraryChangedAsync`. `Jobs`:
    `IAddonJobScheduler.EnqueueIfIdleAsync`. `ViewContributions`: `IViewLinks` (`GetWebUiUrl`, `WithWebPage`, VIEWS.md 6.4).
- Layout (D160): the namespace `Snugshelf.Addons.Abstractions.Views` holds the document model of VIEWS.md and is owned
  by the server views code (contract 1.2.0, D163); the rest of the assembly is the addon contract. The assembly carries its own version
  (1.0.0 at the start) and requests Microsoft.Extensions at the baseline 10.0.0 (section 4.2), checked by
  `Snugshelf.Addons.Abstractions.Tests`; an architecture test keeps EF Core, ASP.NET Core, the providers and every
  `Snugshelf.*` project out of it.
- **Compatibility:** an addon names the contract range it was built against (`>=1.3 <2`). The server provides one
  contract version; an addon outside the range is not loaded (section 4.2). Minor versions only add; a major version
  is a break and the server supports the previous major for at least 12 months (like the view format, VIEWS.md 7.1).

**Core and contract (as built, 1.3.0, D168 (2)).** Built-in and addon contributions meet the core through one host
adapter each, so the first-party addon plans only move code into packages:

| Core side | Contract side | Host adapter |
|---|---|---|
| `ILibraryTypeHandler` (Core), reached only through the frozen `ILibraryTypeRegistry` | `ILibraryType` (addon types only since D178: `snugshelf.video`, `snugshelf.youtube`, other addons) | `Server/Addons/Registries/ContractLibraryTypes` (types of first-party addons, then built-ins, of which none is left, then types of other addons, in load order (4.2); frozen after start step 8a) |
| `ItemKindDescriptor`, `ItemKindRole`, `ItemKindFlags`, `ContentKind`; `IItemKinds` (`RegisteredItemKinds` over the registry) | `KindDescriptor`, `KindRole`, `KindFlags`, `KindContent` (same values) | the same adapter |
| `ParsedMediaPath`/`ParsedItem`; `LibraryPathParseException` (a scan error of one file) | `ParsedPath`/`ParsedLevel` | the same adapter checks the chain |
| type-owned settings checks (`ValidateLibrarySettings`, `ValidateItemSettings`; core `ISettingsValidator`s run after them) | `SettingsProblem` | the same adapter; an addon code answers 400 `<addonId>.<code>`, a named field adds `errors` (5.4, D173) |
| view routes (`IViewRoute`) for `item/{id}`, `library/{id}`, `addon/{addonId}/{*path}`; built-in `ItemViewContributor`, `LibraryViewContributor` | `IViewContributor`, `AddonViewRequest` | `Server/Addons/Registries/ContractViews` and `Server/Views/Engine/ViewDispatch` |
| `INotificationKinds`, `INotificationPublisher`, `INotificationKindDetails` | `IAddonNotifications`, `IAddonNotificationDetails` | `Server/Addons/Registries/AddonNotificationKinds`, `Server/Addons/Hosting/AddonNotifications` |
| server texts (`IServerTexts`), localized problem details | `IAddonTexts` | `Server/Addons/Hosting/AddonTexts`, `Server/Addons/Http/AddonProblemTexts` |
| `IMetadataProviderRegistry` (Core: `EffectiveList`, `IdentityKeys`, `DefaultOrdering`, `Active(snapshot)`), `IProviderSnapshots`; Metadata reaches the provider through `MetadataProviderAccess` (1.4.0, D169) | `IMetadataProvider` (addon providers only since D179: `nfo`, `tmdb` and others) | `Server/Addons/Registries/ContractMetadataProviders` (addons in load order, first-party addons first; built-ins only in tests; frozen with the library types after start step 8a; addon calls through `AddonProviderCalls`), `ContractProviderSnapshots` |
| `ICatalogueProviderRegistry` (Core: `CheckTitle`, `ServesTitle`, `CatalogueIdOf`, `AnyActive`); Metadata reaches the provider through `CatalogueProviderAccess` (1.4.0, D169) | `ICatalogueProvider` (addon providers only since D179: `tmdb` and others) | `Server/Addons/Registries/ContractCatalogueProviders` (same order and freeze) |
| `IRequestBackendRegistry`, `IMediaManagerRegistry` (Core: `All` as `ServicePointInfo`, `Find`, `Available(snapshot)`, `AvailableFor`), `IServiceSnapshots`, `IHeldTitles`, `RequestableTitles`, `IManagerDateAdded`; Integrations reaches a backend through `IRequestBackends`, Cleanup a manager through `IMediaManagers` (1.5.0, D170) | `IRequestBackend`, `IMediaManager` (addon points; `sonarr` and `radarr` from `snugshelf.arr` since D180) | `Server/Addons/Registries/ContractServices` (addons in load and registration order; frozen after the catalogue providers in step 8a; addon calls through `AddonServiceCalls` in `GuardedRequestBackend`/`GuardedMediaManager`), `ContractServiceSnapshots`, `ServicePointReconciliation` |
| `IImportSourceRegistry` (Core: `IsFrozen`, `All` as `ImportSourceTypeInfo(AddonId, Type, BuiltIn, Capabilities)`, `Find`, `Available(snapshot)`, `AvailableFor`), `ImportSourceSnapshot`; the Core `IWatchHistorySource` and its records stay the consumers' shape; Import reaches a source through `Snugshelf.Import/Registries/IImportSources` (`Types(snapshot)`, `TryGet(type, snapshot, out handle)`), one mapping helper `ImportSourceMapping` (1.6.0, D171) | `IImportSource`, `IImportWatchlists`, `IImportAccountProfiles`, `IImportSelfImport` (addon sources, `plex` from `snugshelf.plex` since D181; built in only the E2E source `test` through `IBuiltInImportSource`) | `Server/Addons/Registries/ContractImportSources` (built-ins first, then addons in load and registration order; frozen after `ContractServices` in step 8a; addon calls through `AddonImportCalls` in `GuardedImportSource`), `ContractImportSourceSnapshots` |
| `IFeedSourceRegistry` (Core: `All` as `FeedSourceInfo(AddonId, Name, LibraryTypes)`, `Find`, `AvailableFor`, `ForLibraryType(type, snapshot)`), `FeedSourceSnapshot`; Integrations reaches a source through `Feeds/Registries/IFeedSources.For(addonId)` (1.6.0, D171) | `IFeedSource` (addon sources only) | `Server/Addons/Registries/ContractFeedSources` (addons in load order; frozen right after the import sources; addon calls in `GuardedFeedSource`), `ContractFeedSourceSnapshots` |

### 2.2 Neutral terms in core contracts

The core names no type, provider or source. The current exceptions are replaced in the refactor plan:

| Today | Target |
|---|---|
| `ItemKind` enum (`Movie`, `Show`, `Season`, `Episode`, `Clip`) | item kinds as strings registered by library types (`movie`, `show`, `season`, `episode`, `clip` by the video addon), each with a neutral **role** from the fixed core list `standalone`, `series`, `series-group`, `series-entry` (container = `series` and `series-group`, playable = `standalone` and `series-entry`, top level = `standalone` and `series`), the **flags** `progress`, `listed` and `filler-capable`, and a **content kind** (`movie`, `series` or none); core features decide by role, flag and content kind, never by kind name (D165) |
| `LibraryTypeNames` constants (gone, D178) | names registered by library types; gates are capability checks over the type's kinds (D165), for example "has a kind with role `series`" or "has a `filler-capable` kind" |
| `ILibraryTypeHandler.ArrKind` and `arrKind` on library views | `ContentKind` (`movie`, `series`, or none) per library type; media managers declare which content kinds they serve; built (D167): `LibraryContentKinds.Of` derives the content kind from the type's top-level kinds, only the *arr code maps `movie` to Radarr and `series` to Sonarr (`ArrKinds`), `arrKind` on library views stays in the API, derived through that mapping; built (D170): media managers and request backends declare `ContentKinds` |
| `ArrKind` in core entities | the media manager's own kind string in its service row (section 6.3); built (D167): `ExternalService.Kind` `sonarr`/`radarr`, `ArrKind` stays a C# enum of the *arr code only |
| `NotificationKinds.YouTubeVideo` (gone, D178) | notification kinds registered by addons (`snugshelf.youtube:video`); core kinds stay (`recommendation`, `request-available`, `episode-on-shelf`, `episode-aired`, and `feed-entry` of the host-owned feed flow, D171) |
| TMDB ids as identity of Discover titles (`WatchlistWish`, `MediaRequest`, `Recommendation`, `UserNotification` targets, `ArrLibraryEntry`) | catalogue ids: provider id plus id (`tmdb`, `12345`), API `catalogueId` `tmdb:12345`; built (D166; holdings D167: `ExternalHoldingCatalogueId` rows `tmdb` and `tvdb` per `ExternalHolding`) |
| `CollectionKind.Tmdb` | `CollectionKind.Provider` with the provider id (built, D166; NFO sets carry no provider id) |
| `Person.TmdbId`, `Person.DiscoverSeenAt` | `Person.ProviderId` plus `Person.ProviderKey`, `Person.CatalogueSeenAt` (built, D166) |
| `AddedAtSource.Arr`, `AddedAtSource.Nfo` | `AddedAtSource.Provider` plus the providing addon id (built, D166: `AddedAtProvider` `snugshelf.arr`, `snugshelf.nfo`; D170: a manager date carries the reporting manager's addon id) |
| `CleanupAction.DeleteViaArr`, condition `inArrMonitored`, `ArrUnmonitorKind` | `DeleteViaManager` and condition `managerMonitored` from the media manager extension point; unmonitor kinds as the manager's action kind strings in `ExternalPendingAction`; the API keeps today's values for the *arr addon; built in C# (D167): `CleanupAction.DeleteViaManager` and `CleanupConditionFields.ManagerMonitored`, while the API value (`deleteViaArr`), the stored value and audit and notice texts (`DeleteViaArr`) and the field name `inArrMonitored` stay for good (D180); `ExternalPendingAction.ActionKind` `unmonitor-movie`, `-episode`, `-season`, `-series` |
| `SecurityAuditKind.ArrWebhookSecretIssued` | the *arr addon's audit kind `snugshelf.arr:webhook-secret-issued` (built, D180; the old name stays readable); addon services without an own audit kind write the core kind `ServiceWebhookSecretIssued` (D170) |
| lock key `arr-request:{kind}:{tmdbId}` | `request-send:{serviceId}:{catalogueId}` in the core request workflow; built (D167): `request-send` (rank 34) plus `request-title:{kind}:{catalogueId}` (rank 33) for the duplicate check across services |
| job kinds `youtube-feeds` (gone, D178), `anime-mapping` (gone, D179) | addon job kinds `snugshelf.youtube:feeds` and `snugshelf.youtube:notification-check`, `snugshelf.tmdb:anime-mapping` (built) |
| `SecurityAuditKind.YouTubeAccountLinked`, `YouTubeAccountRelinked`, `YouTubeAccountUnlinked`, lock key `youtube-account:{userId}` (D164) | the YouTube addon's audit kinds `snugshelf.youtube:account-linked`, `...-relinked`, `...-unlinked` and its own lock `account` (built, D178); the old audit names stay in the enum so stored entries can be read, nothing writes them |

`FeedSource`, `FeedFollow` and `FeedEntry` (section 6.3) lose their YouTube rows with D164: YouTube stores no
channels, follows or videos any more; the tables stay the target for feed sources that need stored entries (podcasts),
filled by the host-owned feed flow since contract 1.6.0 (D171).
| `RequestBecameAvailable.TmdbId` | catalogue id (built, D166) |
| `IArrClient`, `ArrOwnershipResolver`, `ArrPaths`, `ArrLibraryRules` in `Snugshelf.Core` | move into the *arr addon behind the media manager and request backend interfaces of the contract; built (D170): every *arr type lives in `Snugshelf.Integrations/Arr` behind the contract, the generic path helpers are `Core/Paths/LocalPaths`; since D180 they are in the addon `snugshelf.arr`, architecture test `ManagerMentions` |

`ItemKind` as strings is a data-only migration of `Item.Kind` (lowercased values, no schema change, both providers); the API keeps today's values, so
`/api/v1` answers do not change.

## 3. Host registries

An addon contributes to host registries only through the builder. Every contributed key is namespaced with the addon
id (`snugshelf.youtube:...`), so two addons cannot collide; a library type name, route prefix or root navigation key
that another enabled addon already registered refuses the later addon at load (load order, section 4.2: first-party first, then by addon id).
Item kinds are not namespaced (D165): the API values stay `movie` and so on. The same kind with the same descriptor
from two library types is accepted; with different descriptors it is a start error while only built-in handlers
exist, and refuses the later addon once addons register kinds.

| Registry | Contribution | Rule and check |
|---|---|---|
| Jobs | job kinds and `IJobHandler` | kind `<addonId>:<name>`; long or deleting work is a job (D54) |
| Timers | timer with interval | short, repeatable work only (D54) |
| Locks | lock keys with a rank from the addon band (ranks 100..199, above every core lock) | `InProcessJobLock` accepts registered keys only; an addon may take core locks only through the contract's documented operations |
| Client events | event type plus a visibility rule | type `<addonId>:<name>`; a type without a rule refuses the addon; the visibility test table covers first-party types, the loader self-check calls every rule once |
| Domain events | subscriptions to core domain events (`ItemIdentityChanged`, `ItemPurged`, `LibraryDeleted`, user deleted) | read-only reactions, in their own transaction |
| Security audit kinds | kinds `<addonId>:<name>` | written through the contract's audit service only |
| Settings | addon settings with a form (section 5.4) and optional `SNUGSHELF__Addons__<addonId>__<name>` env overrides | listed in ARCHITECTURE section 9 for first-party addons; third-party settings are listed in the admin UI only |
| CSP sources | `frame-src`, `img-src`, `media-src`, `connect-src` hosts | applied only to the WebUI pages that show the addon's views |
| Export parts | rows of the addon store with user scope go into `GET /users/me/export` automatically; extra parts through `IUserExportPart` | the export lists each addon as its own part |
| User deletion | user-scoped store rows are deleted automatically; extra steps through `IUserDeletionStep` | the deletion table of ARCHITECTURE section 7 gets one row per first-party addon |
| Item purge and merge | item-scoped store rows follow the core rule (section 6.2); extra participants through `IItemPurgeParticipant`/`IItemMergeParticipant` working on the addon store and neutral tables | first-party participants keep their tests |
| D63 steps | housekeeping, restore follow-up and start-up steps | start-up steps only in the new slot `StartupSlots.Addons`, after the module slots 11 and 12 and before step 13 (setup); inside it in load order (4.2), then step name |
| Home hubs | `IHomeHub` on `IItemQuery` | order values from the addon band 100..199 |
| Health and metrics | readiness contribution (never blocks the server's readiness, shows as degraded) and meters prefixed with the addon id | |

**As built (M8 wave 1, D161 (4)).** The builder has one method group per row. The host validates every registration
after `Configure` returns and commits the addon to the registries only when every check passed (section 4.2); the
registries are sealed before start step 15, so nothing changes while the server runs. Because every name carries the
addon id, a collision can only happen inside one addon (registered twice refuses it). Library types and item kinds
(not prefixed), view routes, navigation and settings tab keys can collide with built-ins and earlier addons since
contract 1.3.0 (rows below, D168 (4)).

| Registry | As built |
|---|---|
| Jobs | `AddJob<THandler>(name)`, kind `<addonId>:<name>` (`Job.Kind` up to 200 characters); the job context accepts integer counters only for `Job.Result`; `AddonJobFailedException` ends the job with code `<addonId>.<code>`; `EnqueueIfIdleAsync(name)` (1.8.0) answers null while a job of that kind is queued or running (two calls at the same moment may queue two) |
| Timers | `AddTimer<THandler>(name, interval)`, interval 1 minute to 24 hours, one host loop per timer on the injected `TimeProvider` from start step 15 (first run one interval after the start, after a clock jump one run, no catching up); no cron; since 1.8.0 an overload with the delay of the first run (0 to the interval; 0 = right after the start is complete) |
| Locks | `AddLock(name, rank)` with rank 100..199; key `addon:<rank>:<addonId>:<name>[:<suffix>]`, `JobLockKeys.Rank` reads the rank from the key, `InProcessJobLock` refuses an `addon:` key whose name and rank are not registered |
| Client events | `AddClientEvent(name, rule)` over `AddonSubscriber(UserId, IsAdmin)` and the JSON payload; the loader calls every rule once with an empty payload and refuses the addon when it throws; at runtime a throwing rule counts as false; an unknown type stays invisible; since 1.8.0 `IAddonClientEvents.PublishLibraryChangedAsync(libraryId, userId)` sends the core event `library-changed` to one user, only for a library of a type the addon registered (else `ArgumentException`; an unknown library sends nothing) |
| Domain events | `OnItemPurged` (once per committed purge batch), `OnLibraryDeleted` (after the final `library-delete` batch), `OnUserDeleted` (after the deletion's commit), `OnItemIdentityChanged`; delivered one after another through a queue, each handler in its own scope; deliveries still queued at shutdown are dropped |
| Security audit kinds | `AddAuditKind(name)`, stored as `<addonId>:<name>` (at most 200 characters); written only through `IAddonAudit`; an entry written during a request carries the client address in `SecurityAudit.Ip` like core entries (D177), one written in a job or timer none; the contract never shows it |
| Settings | `AddSetting<T>(name, default, validate)` with `T` one of string, bool, int, long, double, `TimeSpan`; read from the section `Addons:<addonId>` of `settings.json` and `SNUGSHELF__Addons__<addonId>__<name>` (also `_FILE`); the validator also checks the default; an invalid value refuses only this addon. Shells cannot export the dotted names, so the env form works through container env or `_FILE` only. Forms come with wave 3 |
| CSP sources | `AddCspSource(directive, host)` for `frame-src`, `img-src`, `media-src`, `connect-src`, host syntax only (optional `*.` and port, no scheme or path); validated and listed in `GET /addons`, not yet applied (applied with the addon pages of the WebUI rebuild). First-party addons since 1.8.0: `AddLibraryCspSource(libraryType, directive, host)`, applied to every response while a library of that own type exists that is not being deleted and the addon is loaded and enabled (section 8); same host syntax, refused for a foreign type and the same type, directive and host twice |
| Export parts | the user's `user` and `user-item` store rows appear under the export key `addons` (scope `full`) as `{ "<addonId>": { "user": {...}, "userItem": [...], "<part>": ... } }`; `AddExportPart<T>()` adds a part, `user` and `userItem` are reserved part names; secrets never appear |
| User deletion, purge, merge | store rows follow section 6.2; `OnStoreUserDeleted`, `OnStoreItemPurge`, `OnStoreItemMerge` run inside the core transaction with a store bound to it (user deletion step order 41, after the store rows went in order 39); `SetMergePolicy(prefix, policy)` per key prefix; `OnUserDeleting` (1.8.0) runs as the very first step of the deletion with bound store and secrets (6.2) |
| D63 steps | housekeeping: one host step `addons` (order 1000) runs one batch of one addon step per call inside a savepoint, a failing step is rolled back to the savepoint, reported (the notice after the commit, D177) and skipped, and the run fails at its end; restore follow-up: in start step 9 (section 6.2); start-up: one host step in `StartupSlots.Addons` (20) runs the addon steps in load order, then by step name, a failing step is logged, raises a notice and the start continues; since 1.8.0 the context also has the feed entry states and own notifications of the addon bound to the transaction; all bound services end with the call |
| Home hubs | `AddHomeHub<T>(name, order, titles)`, order 100..199, title per language with `en` required; one host hub (order 100) asks every addon hub in order (equal order values in load order), keys `<addonId>:<name>`, title from `Accept-Language` (`en`, `de`, fallback `en`); the hub returns item ids, the host filters them by visibility and the request's library and trims them |
| Health and metrics | `AddHealthCheck<T>(name)`: one host check `addons` (ready tag) runs every addon check with a 2 s timeout, an exception or timeout reports degraded, never unhealthy; `AddMeter(name)` returns `<addonId>.<name>` for the addon's own `Meter`, listed in `GET /addons`; there is no metrics export |
| Endpoints | `MapGet`, `MapPost`, `MapPut`, `MapDelete` (section 10); since 1.3.0 an overload with a trailing `name` per method gives the operation id `<addonId>:<name>` in the addon's OpenAPI (`AddonRegistry.FindOperation` maps it back); only named endpoints may appear in the addon's views; first-party addons since 1.8.0 also `HandleLegacy(operationId, handler)` for an operation the host declares for them in its own API, listed in `contributes.legacyOperations` (section 10) |
| Library types (1.3.0, D168) | `AddLibraryType<T>(name)`, listed in `contributes.libraryTypes`, resolved once as a singleton. Refused: a name outside `^[a-z0-9][a-z0-9-]{0,31}$` or already registered by a built-in type or an addon earlier in load order; a kind with a different descriptor than the same kind elsewhere (an equal descriptor is accepted); kinds that cannot form a chain (`standalone`, or `series` + `series-group` + `series-entry`); a type without items that registers kinds; a playable kind without an engine or with one missing from `contributes.engines`, a container with an engine; no `en` translation `libraryTypes.<name>`. Built-in conflicts end the start with exit code 79 (`LibraryTypesInvalid`). The registry is frozen right after start step 8a; types and kinds change only at the next start |
| View contributions (1.3.0, D168) | `AddItemView<T>(kinds)` (own kinds only), `AddLibraryView<T>(type)` and `AddLibraryTab<T>(type, key)` (own types only; tab at `library/{id}/addon/<addonId>/<key>`), `AddViewRoute<T>(pattern)` (`addon/<addonId>/<pattern>`, listed in `contributes.routes`), `AddSlotSection<T>(slot, name)` (`contributes.slots` as `<slot>:<name>`, section id `<addonId>:<name>`), `AddNavigationEntry<T>(key)` (`contributes.navigation`, key `addon:<addonId>:<key>`), `AddSettingsTab<T>(key)` (`contributes.settingsTabs`, key `addon:<addonId>:<key>`, route `addon/<addonId>/settings/<key>`). Refused: an unknown slot, a key a built-in uses, two routes of the same shape (also against built-in routes). Served per section 5.1 |
| Notification kinds (1.3.0, D168) | `AddNotificationKind<T>(name)` (`contributes.notificationKinds`), kind `<addonId>:<name>` (`UserNotification.Kind` up to 200 characters); published through `IAddonNotifications` (the host prefixes the kind, the publisher refuses a kind outside the registry), displayed through `T` (`IAddonNotificationDetails`, inside `AddonFailureGuard`; a failure lists the rows without details). The kind registry `INotificationKinds` lists the core kinds, then the kinds of addons `IAddonAvailability` counts for `notificationKinds`, in load and registration order, asked per call |
| Translations (1.3.0, D168) | `translations/<lang>.json` loaded before `Configure` (section 4.2) and exposed as `IAddonTexts` (5.5) |
| Metadata providers (1.4.0, D169) | `AddMetadataProvider<T>(id)`, listed in `contributes.metadataProviders`; read once from a scope at load (a throwing read refuses the addon). Refused: an id outside `^[a-z0-9][a-z0-9.-]{0,31}$`, `file`, an id a built-in or an earlier addon registered in either point (the same addon may use one id for both points), an id equal to an earlier provider's identity key the addon does not declare as its own, no kind, a kind name that is not well formed, an invalid identity key, ordering name (dot) or label key, an invalid image size, a missing `en` label (`metadataProviders.<id>`, each ordering label). **Reserved (D179):** the ids `nfo` and `tmdb` and the identity keys `imdb` and `tvdb` belong to `snugshelf.nfo` and `snugshelf.tmdb`, also while these are off; another addon is refused with such an id, and declares `imdb` or `tvdb` only as its own identity key. The registry `IMetadataProviderRegistry` lists the addon providers in load and registration order (first-party addons first), frozen with the library types after start step 8a; a well-formed kind no library type provides at this start (its addon disabled, D176) is logged as a warning and left out, the provider stays loaded and is inert for it; a type's default list naming a missing provider or one serving none of its kinds is logged and dropped. A provider counts while `IAddonAvailability` lists `metadataProviders` for its addon and `IsActive` is true (one snapshot per request or refresh item). `ReadsFiles` and the effective `KeyOwner` are read once at load; once every addon of the start is loaded (end of step 8a, before the freeze) an addon provider whose `KeyOwner` names no provider id registered at this start and no reserved one (built-in in either point, a metadata or catalogue provider of this or another addon; a refused provider's id no longer counts) is left out of the registry, the rest of the addon stays loaded, logged and raised as one `addon.load_failed` notice per addon naming id and owner; a built-in with such an owner stops the start like the other built-in conflicts. Addon calls run in a fresh scope through `AddonFailureGuard`: 30 s for match, data and season over the network (D179, a job waits), 10 s for file reads, 5 s for search and images; a failing file read is that provider's failure for the item (`addon.handler_failed`, stored values kept, the refresh continues); an outage of a first-party provider raises the library notice `metadata.provider_unavailable` instead. Exposed through `GET /metadata-providers` (`listMetadataProviders`) and `defaultMetadataProviders` on `listLibraryTypes` |
| Catalogue providers (1.4.0, D169) | `AddCatalogueProvider<T>(id)`, listed in `contributes.catalogueProviders`. Refused like metadata providers (id rules and owners, an identity key id only through the addon's metadata provider of the same id) plus an invalid list key, label, content kind, place, group key or library condition key and a missing `en` label (`catalogueProviders.<id>`, the attribution, `catalogueLists.<id>.<labelKey>`, `catalogueGroups.<id>.<groupKey>`). The registry `ICatalogueProviderRegistry` lists `tmdb`, then addon providers in load order; same freeze, availability and failure rules; limits 15 s per list page, 10 s for aired episodes, 5 s otherwise. Exposed through `GET /discover/lists` (`listDiscoverLists`) and `GET /discover?provider=&list=`; images of both kinds of providers through `GET /images/provider/{providerId}/{key}` (`getProviderImage`) |
| Request backends (1.5.0, D170) | `AddRequestBackend<T>(kind)`, listed in `contributes.requestBackends`; static members (`ContentKinds`, `CatalogueSupport`, `SupportsAdvancedOptions`) read once from a scope at load. Refused: a kind outside `^[a-z0-9][a-z0-9-]{0,31}$` or registered twice as a request backend by the addon, no content kind, a content kind other than `movie`/`series` or listed twice, a catalogue support for a content kind not served or twice for one, a served content kind without catalogue support, a catalogue provider id outside the provider id rule (a declared provider need not be registered), a required alternate provider not among the alternates, a missing `en` label `requestBackends.<kind>`. The registry `IRequestBackendRegistry` lists addon backends in load and registration order (first-party addons first; no built-in since D180), frozen with the library types after start step 8a. A service counts while its row has the point, `IAddonAvailability` lists `requestBackends` for its addon (built-ins always), its kind is registered at this start and the backend's `IsActive` holds (one snapshot per operation). Addon calls run in a fresh scope through `AddonFailureGuard`: 2 min for a send, entry states, the queue and the holdings list, 15 s for the advanced options, 10 s for a webhook, none for synchronous members (D180, `ServiceCallLimits`); returned keys, enum values, progress, catalogue ids, failure codes (stored as `<addonId>.<code>`) and normalized JSON (target settings 16000, overrides 8000 characters) are checked; a failure, the limit or an invalid value counts as the service not answering (send failed with `addon.handler_failed`, holdings kept, `IsActive` false) and raises `addon.handler_failed` once per addon and hour; built-ins run unwrapped and never raise it |
| Media managers (1.5.0, D170) | `AddMediaManager<T>(kind)`, listed in `contributes.mediaManagers`; `ContentKinds` and `ActionKinds` read once at load. Refused: the kind rules of request backends, an action kind outside `^[a-z0-9][a-z0-9-]{0,31}$` or declared twice, an audit detail name outside `^[A-Za-z][A-Za-z0-9]{0,31}$`, a missing `en` label `mediaManagers.<kind>`. The same addon may register one kind for both points. The registry `IMediaManagerRegistry` has the same order, freeze and availability rules (key `mediaManagers`). Addon calls (D180): 2 min for a snapshot load, `ResolveAsync`, `GetMonitoredAsync`, a file list, a delete, an action and an entry removal, 15 min for the added dates of a scan, 15 s for the coverage, 10 s for a webhook; a manager ends its own calls shortly before, so a slow service is an outage; `IsOwnershipChange` and `IsMonitored` guarded synchronously; returned keys, declared action kinds, payloads up to 20000 characters and snapshot owners among the snapshot's services are checked; a failure counts as the service not answering (`Unknown` ownership and monitored state, `cleanup.arr_unavailable` for a step, no dates) |
| Service rows (1.5.0, D170) | `IAddonServices` (section 2.1) on `ExternalService` and `ExternalServiceTarget` (section 6.3): rows of the calling addon only, an id of another addon's row behaves as unknown; `CreateAsync` only for a kind the addon registers at this start and stores the points it registers for that kind; at every start (step 8a, after the freeze) the points of rows of loaded addons and built-ins are reconciled to the kinds registered now (`ServicePointReconciliation`; a kind no longer registered gets none), rows of a disabled or missing addon keep theirs. Create, delete and an update that changes the base URL or (by the media manager's `IsOwnershipChange`) the ownership run the change protocol (`ExternalServiceChanges`). Targets only on a row with the request-backend point, content kind among the backend's, settings normalized by the backend, at most one default per (content kind, quality) across every service (a new default clears the others). The webhook secret (256 bits, stored as SHA-256) is returned once in plain text and audited as `ServiceWebhookSecretIssued`, or as the addon's own kind with a `ServiceSecretAudit` (1.10.0). Events through `IMediaManagerEvents` and `IRequestBackendEvents`, bound to the addon id by `IServiceEventsFactory.For(addonId)`; an event counts only for a row of that addon with the point and a kind it registers |
| Import sources (1.6.0, D171) | `AddImportSource<T>(name)` plus the optional `AddImportWatchlists<T>(name)`, `AddImportAccountProfiles<T>(name)`, `AddImportSelfImport<T>(name)`, listed in `contributes.importSources`; stored and addressed as type `<addonId>:<name>` (`ImportSource.Type` up to 200 characters; two addons may both use one name; a source in the Core table `ReservedImportSources` keeps its bare type, today only `plex` of `snugshelf.plex`, D181). Refused: a name outside `ImportRules.SourceNamePattern` or registered twice by the addon, a capability without the history source of its name or registered twice for one name, a missing `en` label `importSources.<name>`. The registry `IImportSourceRegistry` lists the built-in `test` (only with `Import:TestSource`) with its bare type, then addon types in load and registration order, frozen after the service points in step 8a; a type twice stops the start. A type counts while `IAddonAvailability` lists `importSources` for its addon (built-ins always; one `ImportSourceSnapshot` per request, run or sync pass). Addon calls run in a fresh scope (one per enumeration for accounts, items, states) through `AddonFailureGuard` with a limit by who waits (`ImportCallLimits`, D181): 15 min for each step of items or states, a watchlist and playlists, 2 min for each step of accounts, the test and active sessions, 15 s for a profile, PIN, PIN check, identity and servers, 10 s for a picture; `AccountKeyOn` and `PlaylistImportKey` guarded synchronously. Returned keys, kinds, titles, URLs (absolute http(s)), ratings (0..100), counts, item paths (`ImportRules.MaxPathLength`) and opaque values (PIN id and code, tokens: no control characters, at most 4096) are checked. A failure, the limit or an invalid value raises `addon.handler_failed` once per addon and hour and throws `SourceUnavailableException` `import.source_failed` (a run fails like an unreachable source, never silently fewer plays); the read counters are copied back to the run only when the call succeeded; an addon's own `ImportSourceUnavailableException` becomes the host's `import.source_*` code of its `Reason` (429 for a self-import that is rate limited), without a reason it keeps its code as `<addonId>.<code>` (a code off the pattern or an undefined reason counts as an invalid value). Built-ins run unwrapped and never raise the notice. Exposed through `GET /import/source-types` (`listImportSourceTypes`, admin) |
| Feed sources (1.6.0, D171) | `AddFeedSource<T>(name)`, at most once per addon, listed in `contributes.feedSources`; `FeedSource.AddonId` names the addon, `FeedEntryState.SourceKind` is the addon id. `LibraryTypes` is read once at load. Refused: a second feed source, a name outside `FeedRules.SourceNamePattern`, a throwing `LibraryTypes` read, no or a duplicate library type, a type that is not built-in, of an addon earlier in load order or of the same addon, a type with items, a type with an own library view (an addon `AddLibraryView` or a built-in library view, so `youtube` refuses), a missing `en` label `feedSources.<name>`. The registry `IFeedSourceRegistry` lists addon sources in load order (no built-ins), frozen right after the import sources; several sources may serve one type and are asked in registry order. Availability through `IAddonAvailability` key `feedSources`. Addon calls run in a fresh scope through `AddonFailureGuard`: resolve 10 s, fetch 30 s, play target 5 s; resolutions, fetch results and play targets are checked by `FeedRules`, an `Invalid` code must match the code pattern and comes back as `<addonId>.<code>`, the play engine must be one of the addon's `contributes.engines`. A failure, the limit or an invalid value raises `addon.handler_failed` once per addon and hour: a fetch counts a failed run (`FailedRuns` + 1, rows kept), resolve and play answer 502 `feed.source_failed`. The host owns rows, the `feed-fetch` job, endpoints, views, export, retention and user deletion (section 6.3) |
| Theme sources | `AddThemeSource<T>(name)` (contract 1.1.0, D162), stored source name `<addonId>:<name>` (`ItemTheme.SourceName`, at most 200 characters); the host adapter `AddonThemeSources` implements the core `IThemeSourceProvider`: the sources of the addons in load and registration order, so `snugshelf.video:tvthemes` comes first; there is no built-in source (D176). A metadata refresh run (only with `ThemeDownload` on) asks each source once per movie or show outside core transactions, inside `AddonFailureGuard` with a 10 s limit; an exception or the limit keeps the source's rows, an empty answer removes them. The host keeps per language at most one candidate whose language is `null`, the original language or a UI language and for which no local file of that language exists, downloads it (10 MiB, media type checked) to `{Paths:Cache}/themes/<sha256(source+url)[..16]>.<ext>` (tvthemes keeps `{tvdbId}.mp3`) and selects the variant per user (D162) |

Failures of addon code outside core transactions (event handlers, rules, timers, steps) are caught, logged with the
addon id and raise at most one notice `addon.handler_failed` per addon and hour (scope = addon id). Failures inside core
transactions follow section 6.2. `IAddonAvailability.ForAsync(<contributes key>)` (host-only) lists the addons loaded in
this start that are still enabled in the database and list the key; the rules of section 9.2 build on it.

## 4. Package, manifest and loading

### 4.1 Package and manifest

A package is a zip file `<addonId>-<version>.snugaddon` with `addon.json`, the addon's assemblies and their private
dependencies, `translations/<lang>.json` and an optional `signature.json`.

```json
{
  "id": "org.example.audiobooks",
  "version": "1.4.0",
  "contract": ">=1.2 <2",
  "minServerVersion": "1.8.0",
  "entry": { "assembly": "Example.Audiobooks.dll", "type": "Example.Audiobooks.AudiobooksAddon" },
  "publisher": "Example",
  "license": "AGPL-3.0-or-later",
  "source": "https://example.org/audiobooks",
  "names": { "en": "Audiobooks", "de": "Hoerbuecher" },
  "descriptions": { "en": "Audiobook libraries with chapters and progress.", "de": "Hoerbuch-Bibliotheken mit Kapiteln und Fortschritt." },
  "contributes": { "libraryTypes": ["audiobooks"], "engines": ["audio-player"], "routes": ["audiobooks"] },
  "storeSchemaVersion": 3
}
```

- `id`: reverse-DNS, lowercase, at most 100 characters; `snugshelf.*` is reserved for first-party addons, which reach
  a server only through the first-party bundle of its image (7.5, D175).
- `license`: an SPDX id from the AGPL-compatible list (section 8); others are refused.
- `source`: where the source of exactly this version is available (AGPL-3.0 section 13; shown on About).
- `contributes` is informative for the admin UI and the repository; what counts is what `Configure` registers. A
  registration outside `contributes` refuses the addon (no hidden contributions).
- `engines`: native engines the addon's views need; the admin UI shows which clients can use them.
- **Rules as built (check "manifest valid", D161):** a JSON object; `id` matches `^[a-z0-9]+(\.[a-z0-9-]+)+$`, at most
  100 characters, equal to the `AddonState` row and the folder name, and not `snugshelf.*` for an addon loaded from
  `/config/addons` unless the row is first-party (`AddonManifestParser.Read(..., firstParty)`, D175; the loader rule of
  4.2 then requires the bundled package); `version` equal to `InstalledVersion`; `contract` present (range syntax in 4.2);
  `minServerVersion` a version when present; `entry.assembly` a plain file name present in the folder, `entry.type` a
  public `IAddon` with a public parameterless constructor; `names.en` present; `storeSchemaVersion` an integer of at
  least 0, default 0; `names`, `descriptions` objects of texts by language.
- **`contributes` keys:** every value is an array of strings; unknown keys refuse the addon. Checked keys: `jobs`,
  `timers`, `locks`, `clientEvents`, `auditKinds`, `settings`, `hubs`, `healthChecks`, `themeSources` (contract 1.1.0,
  D162) and `steps` (local names; steps of
  all three D63 kinds by their `Name`), `endpoints` (`"<METHOD> <pattern>"`, for example `"GET items/{id}"`) and `csp`
  (`"<directive> <host>"`, for example `"img-src images.example.org"`); since contract 1.3.0 (D168) also
  `libraryTypes` (type names), `engines` (every engine of the addon's playable kinds), `routes` (route patterns relative
  to `addon/<addonId>/`), `slots` (`"<slot>:<name>"`, for example `"item.end:notes"`), `navigation`, `settingsTabs`
  (local keys) and `notificationKinds` (local names); since contract 1.4.0 (D169) also `metadataProviders` and
  `catalogueProviders` (provider ids); since contract 1.5.0 (D170) also `requestBackends` and `mediaManagers` (service
  kinds); since contract 1.6.0 (D171) also `importSources` and `feedSources` (source names). Every registration under a checked key must be listed; the
  manifest may list more. Item and library views and library tabs need no entry (they follow the library type). Meters, merge policies, the store upgrade, export parts, domain event subscriptions and
  store callbacks need no entry.

### 4.2 Loading

- Addons load at server start, after migrations and before the start-up slots (ARCHITECTURE section 9 order). There
  is no loading or unloading at runtime: install, update, enable, disable and removal take effect at the next start
  (one instance per database, D26; the admin UI offers the restart where the operator allows it, otherwise it says so).
- Each addon gets its own `AssemblyLoadContext`. Shared with the host (resolved from the default context): the
  framework, `Snugshelf.Addons.Abstractions`, `Microsoft.Extensions.*` abstractions and `System.Text.Json`. Everything
  else resolves privately per addon, so two addons may carry different versions of a library. A spike (M8, before the
  loader) proves this with a conflicting package version.
- **Spike result (2026-12-14, `tools/spikes/m8-addon-load-context.md`): every claim above holds on .NET 10.** With a
  stand-in abstractions assembly, an `AssemblyLoadContext` per addon and an `AssemblyDependencyResolver` on the
  addon's main dll, one addon ran Newtonsoft.Json 12.0.0.0 and another its own 13.0.0.0 next to the host's 13.0.0.0;
  the contract types stayed the host's (one abstractions instance). An addon built against Microsoft.Extensions 9.0.0
  ran on the host's 10.0.0.0 with `IOptions<T>` and `JsonSerializerOptions` keeping their type identity. Two addons
  read items through a query interface implemented by the host with `VisibleItemsFor` on `SnugshelfDbContext`, and no
  EF or `Snugshelf.Data` type crossed the contract (transitive reference scan, public signature scan, load log; a
  leaky fixture was caught). Consequences for the loader plan:
  - The shared list is a fixed name list, measured: `Snugshelf.Addons.Abstractions`,
    `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Options`,
    `Microsoft.Extensions.Primitives`, `Microsoft.Extensions.Logging.Abstractions` (listed, not exercised) and
    `System.Text.Json`, plus the framework. Options and Primitives are not named `*.Abstractions` but carry contract
    types (`IOptions<T>`, `StringValues`), so "`Microsoft.Extensions.*` abstractions" means this list.
  - Without its own context an addon silently gets the host's higher version of a private library (12.0.0.0 reference,
    13.0.0.0 loaded, no error), so the own context is mandatory for every addon, first-party included.
  - Shared assemblies unify upward (9.0 reference, 10.0 loaded); a newer reference than the host's fails (next item,
    measured for the abstractions assembly). So `Snugshelf.Addons.Abstractions` declares the lowest supported
    Microsoft.Extensions version, never the server's current one, so addons built against it run on newer servers.
  - An addon built against a newer shared assembly than the host carries fails when its types load
    (`ReflectionTypeLoadException` with a `FileNotFoundException` for the requested version), before `Configure`, and
    leaves the other addons intact, but the error names neither the addon nor the version gap in a readable way (the
    requested version is only inside the exception's file name). Measured for the abstractions
    assembly; for `Microsoft.Extensions.*` it is a conclusion from the same default-context rule. The loader plan
    decides whether a load check compares the addon's referenced shared versions (assembly metadata) with the host's
    and refuses with a readable reason.
  - Each addon loads its own copy of a private library even when the host has the same version (measured with
    Newtonsoft.Json; memory per addon).
  - The scan shape (transitive metadata references, public signatures, load log, with a leaky fixture as negative
    control) is the template for the architecture test of section 11.
- Load checks, in order: manifest valid, id unique, contract range, `minServerVersion`, license, signature state
  (section 7), store schema (section 6.2), `Configure` without exception, no collision (section 3). A failing check
  marks the addon `failed` with the reason in the core table `AddonState`, raises an admin notice and the server starts
  without it. A first-party addon that fails stops the start only when a core feature cannot run without it; none can
  (section 9.2).
- `AddonState` (core table, since the M8 wave 1 schema step, D160): addon id, installed version, pending version,
  enabled, status (`loaded`, `failed`, `disabled`, `missing`), reason, trusted publisher key, installed by, the schema
  version of the stored `AddonData` (`StoreSchemaVersion`, section 6.2), display data of the last loaded manifest
  (`names`, publisher, license, so a missing addon still shows its name), timestamps. Both providers, part of the
  backup. D174 (migration `AddonInstallation`) adds the statuses `installed` (committed, loads at the next start) and
  `awaiting-confirmation` (unsigned or its key lost trust, not confirmed; never loads), the content digests, trust and
  pending columns, `RemovePending`, `Contributes` and the update columns (DATA_MODEL "Addons").
- **Load source in M8 wave 1 (D160):** an addon with an `AddonState` row loads from `/config/addons/<id>/<version>/`
  (the extracted layout of section 7.3, `<version>` = `InstalledVersion`); a folder without a row is ignored and raises
  an admin notice. The signature state check is an interface the installation plan fills; until then a row counts as
  confirmed. **Since D174** the check is `ContentSignatureCheck` (7.3) and the rows come from the installer (7).
- **Loading as built (start step 8a, D161 (1)):** after the keys are loaded (secrets need them) and before the restore
  follow-up of step 9. The loader reads every `AddonState` row in load order: a disabled row becomes `disabled` (not
  loaded), a row without its folder `missing` (no notice), and every enabled row runs these checks in this order,
  each refusing exactly that addon:
  1. signature state (`IAddonSignatureCheck`);
  2. manifest valid (4.1);
  3. id not loaded already;
  4. contract range: space separated bounds `>=a.b[.c]` (inclusive) and `<a[.b[.c]]` (exclusive), each at most once,
     against `ContractInfo.Version`; versions compare by semantic version precedence (`0.1.0-dev` < `0.1.0`);
  5. `minServerVersion` against the server version;
  6. license on the allowlist of section 8;
  7. stored store schema version not higher than the manifest's;
  8. shared assembly versions: no assembly of the addon references a shared assembly in a higher version than the
     host carries; read from metadata before anything loads, the reason names the assembly, the referenced and the
     host version;
  9. translations (5.5, contract 1.3.0): every `translations/<lang>.json` parses and every pattern formats ("Invalid
     translations: ...");
  10. the own load context resolves the entry assembly and the entry type;
  11. `Configure` without exception;
  12. setting values valid;
  13. contributions valid (section 3 rules, `contributes` of 4.1), checked against the built-in names and the addons
      loaded earlier in load order;
  14. the store upgrade (6.2);
  15. pending restore follow-up steps (6.2), when the row is marked `RestorePending`.

  After the last addon the library type registry is frozen (start step 8a ends in a `finally`, so a loader that throws
  still freezes the built-in types); a built-in conflict ends the start with exit code 79 (D168 (5)).

  Registrations collect in a staging registry and reach the host registries only after the last check; a failure
  discards them, disposes the addon's service provider and unloads its load context. A failed addon gets
  `Status = failed`, the readable `Reason` and the admin notice `addon.load_failed` (severity Error, scope = addon id),
  and the server starts without it. A loaded addon gets `Status = loaded` and refreshed `Names`, `Publisher`,
  `License`. A folder below `/config/addons` without a row raises `addon.folder_without_state` (Warning, scope = folder
  name); `packages` and folders starting with `.` are skipped. At shutdown (after the jobs) timers and event
  deliveries stop, then every addon's service provider is disposed and its load context unloaded.
- **Load order (D176, `Addons/Loading/AddonLoadOrder`):** first-party addons (`snugshelf.*`) before all others, each group by
  addon id (ordinal). `AddonRegistry` keeps it, so every registry, slot, tab, theme source, notification kind, hub and step
  list follows it. A name two addons claim therefore goes to the first-party one: a third-party addon that registers a type
  of `snugshelf.video`, or one of its kinds with another descriptor, is refused.
- **First-party library types (D176):** a problem code of their settings checks with a core text (`problems.<code>`, for example
  `item.setting_invalid`) stays without the addon prefix and keeps that text, and every settings key is stored in PascalCase
  like those of built-in types. Types of other addons keep the prefix and their keys as sent (core keys excepted).
- **Start step 8a as built since D174 (order):** (a) the start steps before the loader (`Addons/Startup/AddonPreLoad`):
  forget every inspection and empty `/config/addons/.staging/`; apply `RemovePending` (delete `/config/addons/<id>/`,
  status `missing`, reason "The addon was removed.", pending values cleared, data kept); delete the version folders of
  a row that are neither its installed nor its pending version; then inspect and commit every `*.snugaddon` in
  `/config/addons/packages/` in ordinal name order as a volume package (7.1). (b) The loader, per row in load order: a
  disabled row becomes `disabled` and keeps its pending version; an enabled row with a pending version runs the
  pending branch of 7.4 first (the pending version loads first and falls back to the installed one in the same
  start); then the installed version: no folder = `missing` (a row already `missing` keeps its reason), otherwise the
  checks of the list above. Check 1 refuses a changed folder (`failed`, "The files changed since the install.") and
  makes an unsigned unconfirmed version or one whose key lost trust `awaiting-confirmation` with the notice
  `addon.awaiting_confirmation` (Warning, scope = addon id) instead of `addon.load_failed`. A successful load stores
  `Contributes` of the manifest next to the display data and clears `addon.update_failed` of that addon (except in the
  start that raised it). A folder of an id without a row stays and keeps raising `addon.folder_without_state`.
- **First-party rows as built (D175):** the first-party bundle (7.5) is read and validated once after the
  configuration preflight and before the database step (a broken bundle = exit code 78 before migrations) and cached
  for step 8a. Pre-load step (a) commits the bundle between deleting stale version folders and the volume packages
  (`FirstPartyPreLoad`). In (b), a `snugshelf.*` row runs before the checks: no bundled file names its id = `missing`
  with the reason "The image no longer ships this addon." (also when disabled; folders and data stay); only a skipped
  bundled file names it = `failed` with "The bundled package of this addon is invalid.". Otherwise check 1 also
  requires that the version is the bundled package of this start (same content digest, signature by the bundle key),
  else "Version <v> is not the bundled package <file> of this image."; the installed version may load while the
  bundled package is held back after it failed (7.4). A successful load clears `addon.update_failed` of a
  `snugshelf.*` addon only when the notice names another digest than the current bundled package.
- **Known limit:** a load context is not collected while `System.Text.Json` caches hold addon types (the type info
  cache of `JsonSerializerOptions.Default`). Without unloading at runtime this has no effect in operation; addons
  should use their own `JsonSerializerOptions` instance.

### 4.3 Enable, disable, remove

- Every addon, first-party included, can be disabled by an admin (decision 11). Disabled addons are not loaded; their
  data stays.
- **First-party addons are disable-only (D175, as built):** for a `snugshelf.*` row, remove, undo removal and confirm
  answer 409 `addon.first_party` (checked before the password, so no counted attempt, no audit, no state change);
  "Delete data" answers it too, except for a **retired** row: status `missing` and no bundled file of this start names
  its id (valid or skipped). For a retired row the precondition `addon.not_removed` accepts the existing
  `/config/addons/<id>/` folder, and the job deletes that folder after step 1 and before the row transaction of
  step 2 (only for a `snugshelf.*` id); a failure there ends the job with `jobs.unexpected_error` and leaves every
  row, so a rerun continues. An image that ships the addon again reinstalls it (7.5).
- What a disabled addon means for the core is fixed per extension point in section 9.2.
- **As built:** `PUT /api/v1/addons/{id}/enabled` sets `AddonState.Enabled` for the next start (section 10); the addon
  keeps running until then, but `IAddonAvailability` no longer counts it. `GET /api/v1/addons` reports
  `restartPending` while any `Enabled` value differs from this start (a row created after the start counts when it is
  enabled).
- **What follows at once and what at the next start (D168 (5), as built):** library types and item kinds are fixed per
  start: a type whose addon is disabled while the server runs stays registered (scanned, listed in
  `listLibraryTypes`) until the restart. Everything that reads `IAddonAvailability` follows at once: the addon's view
  routes answer 404, its slot sections, navigation entries, settings tabs and library tabs are left out, its item and
  library views give way to the core default views, its notification kinds drop out of the registry (rows hidden,
  prefs kept) and its theme sources are not asked. `setAddonEnabled` publishes the client event `addons-changed`
  (`addonId`, `enabled`, every signed-in user) after the commit, so clients reload the views stale on it.
- **Known gap, to be fixed (roadmap M8, "No lost notifications between disabling an addon and the restart"):** timers and
  jobs of an addon disabled while the server runs go on until the restart, but publishing a notification of its kinds is
  refused at once. The job `snugshelf.youtube:feeds` stores sightings before it publishes, so videos first seen in that
  time are never notified, also not after the addon is enabled again; the run counts the user under `failed` and logs a
  warning. The videos themselves appear in the library. The addon cannot see that it is disabled (contract 1.8.0).
- **Remove** deletes the package at the next start and keeps its data (store rows and neutral table rows) marked as
  belonging to a missing addon; the admin deletes the data explicitly ("Delete data", a job, security audit entry).
  Reinstalling the same id finds its data again. "Delete data" deletes an addon's `FeedFollow` rows before its
  `FeedSource` rows (the source key of a follow is NO ACTION, D172). "Delete data" includes the addon's
  `ExternalService` rows: a media-manager row of a disabled or missing addon keeps its stored points and keeps
  halting manager-dependent deletion rules (9.2, D12) until the addon is back or its data is deleted (D170 (14)).
- **Remove as built (D174):** `DELETE /api/v1/addons/{id}` (`removeAddon`, admin) sets `RemovePending` under the lock
  `addon-install:{id}` and drops a pending version (its pending columns cleared, audit `AddonRemoved`); 409
  `addon.remove_pending` when marked already. `DELETE /api/v1/addons/{id}/removal` (`undoAddonRemoval`) clears the mark
  before the restart (409 `addon.not_remove_pending` without one). The start steps of the next start delete
  `/config/addons/<id>/` and leave the row `missing` with the reason "The addon was removed."; every `AddonData` row and
  every neutral table row stays. Enable and disable take the same lock (409 `addon.busy`). Reinstalling the id (7.3,
  version rule) finds the row with its data and `RestorePending` again.
- **Delete data as built (D174):** `POST /api/v1/addons/{id}/delete-data` (`deleteAddonData`, admin, body
  `{ password }`, rate limit `auth`) refuses a non-retired `snugshelf.*` row with 409 `addon.first_party` first (D175),
  then checks the password (section 8), then the preconditions, probes the lock
  `addon-install:{id}` (taken = 409 `addon.busy`) and enqueues the job `addon-delete-data` (target type `Addon`, target
  id = the `AddonState` row, one job per target), 202 with the job id. Refusals: 404 `addon.not_found`; 409
  `addon.not_removed` unless the status is `missing` and `/config/addons/<id>/` is gone (a retired first-party row
  passes with its folder, D175); 409 `addon.data_in_use` while
  libraries of the addon's library types exist (the `libraryTypes` of the stored `Contributes` that no loaded addon or
  built-in registers at this start; a row without `Contributes` counts every library whose type is not registered at
  this start) or import sources of type `<addonId>:*` that are not archived; its site text names the library count,
  the types and the source count. The job holds only `addon-install:{id}` (taken = it fails with `addon.busy`,
  retryable), checks again, and never touches files except the folder of a retired first-party row (4.3 above,
  D175):
  - **Step 1, services:** each `ExternalService` row of the addon, oldest first, through `ExternalServiceChanges`
    (change kind deleted, the stored points, every content kind) in its own transaction on a fresh context; inside it
    the addon's `ExternalPendingAction` rows and the service row are deleted, and its `Sent` requests become `Failed`
    with `FailureCode` `addon.data_deleted` (event `request-changed` after the commit). The protocol's participants
    move armed manager-dependent deletion rules to DryRun (D145). A refusal (an `Executing` `DeleteViaManager`
    candidate names the service) or a held `cleanup-run` fails the job with `addon.deletion_running` (retryable; the
    remaining rows stay, a rerun continues). Targets, holdings and their catalogue ids cascade; requests not sent yet
    lose their target by the foreign key and use the default target.
  - **Step 2, the rest:** first the switched-off kinds `<addonId>:*` in `User.NotificationPrefs` per user (stale
    `Version` reads again, event `notification-prefs`), then in one transaction `FeedFollow` and `FeedSource` rows of
    the addon (entries cascade), `FeedEntryState` with `SourceKind` = id, `UserNotification` of kinds `<addonId>:*`,
    `ItemTheme` of sources `<addonId>:*`, admin notices scoped to the id or with codes `<addonId>.*`, queued jobs of
    kinds `<addonId>:*` set to `Interrupted` with `Error` `addon.job_data_deleted` (there is no cancelled job state; own
    code since the developer decision of 2026-12-24, the request text of `addon.data_deleted` does not fit a job), every
    `AddonData` row (secrets included) and the `AddonState` row, with the audit `AddonDataDeleted` (`Detail.addonId`,
    `complete`, `counts`). A run that fails after step 1 deleted a service audits `complete: false` in its own context.
  - `Job.Result`: `services`, `pending-actions`, `requests-failed`, `notification-prefs`, `feed-follows`,
    `feed-sources`, `feed-entry-states`, `user-notifications`, `item-themes`, `admin-notices`, `jobs-cancelled`,
    `addon-data`, `addon-state`. Kept: archived import sources with their history (D44), security audit rows, provider
    ids in library settings and item external ids. A later install of the id starts fresh.

## 5. Views, forms and translations

### 5.1 View contributions

An addon contributes through `IViewContributor`:

- **Routes** under its own prefix (`addon/<addonId>/...`) for its own pages (for example the YouTube library page).
- **Sections** into core views at named **slots**: `home` (as a hub), `item/{id}` (`after-header`, `after-actions`,
  `after-children`, `end`), `library/{id}` (extra tab), `search` (result section of its kinds), `settings` (own tab),
  `notifications` (its kinds), `root` (navigation entries).
- Documents and sections are built with the contract's document model; the server resolves fallbacks, store policy
  and capabilities for addon content exactly as for core content (VIEWS.md 6.4), and validates every `call` and
  `submit` URL against the routes the server and the addon registered.

**As built (contract 1.3.0, D168).** One dispatch serves built-in and addon contributions (`ContractViews`,
`ViewDispatch`); the slots map to builder methods:

| Slot | Contribution | Placement |
|---|---|---|
| `home` | `AddHomeHub` (contract 1.0.0, section 3), not a view contribution | the host hub, order 100..199 |
| `item/{id}` `after-header`, `after-actions`, `after-children`, `end` | `AddSlotSection` with `item.after-header`, `item.after-actions`, `item.after-children`, `item.end` | behind the sections `header`, `actions`, `children`/`seasons`/`episodes` (each falling back to the slot before when the document lacks it), `item.end` last |
| `library/{id}` tab | `AddLibraryTab` (own types only) | `library/{id}/addon/<addonId>/<key>`; each tab labelled with its document's title: after the shelf's own tabs in its one switcher, else in a host `tabs` switcher (Start, then each tab) |
| `search` | `AddSlotSection` with `search.results` | appended after the core result sections |
| `settings` | `AddSettingsTab` | key `addon:<addonId>:<key>`, route `addon/<addonId>/settings/<key>`, after the built-in tabs in every settings switcher |
| `notifications` | `AddNotificationKind` (section 3) | the rows of the kind in `notifications` and a switch in `settings/notifications` |
| `root` | `AddNavigationEntry` (`BuildNavigationEntryAsync`) | key `addon:<addonId>:<key>` to `addon/<addonId>/<route>`, after the core entries in the default order and by `User.SidebarOrder` like every entry; an icon outside the icon list (VIEWS.md 6.5) is dropped |

- **Order:** core sections first, then addon sections in load order (4.2) and registration order. Slot section ids are
  `<addonId>:<name>`.
- **Availability:** one `IAddonAvailability` snapshot per view request; only contributions of available addons are
  asked. `addon/{addonId}/{*path}` of an unknown or unavailable addon, or a path none of its routes matches, is 404
  `view.not_found`.
- **Limits and failures:** every addon call runs in `AddonFailureGuard` with 5 s. A slot section, tab label or
  navigation entry that throws, is late or is `null` is left out; an addon document (route, item, library or tab view)
  that throws or is late answers 500 `server.internal_error` with the addon id in the extension `addonId` and the
  localized core `detail` (D173).
- **URL guard:** a `call`, `submit` or `source` URL in addon content may name a documented host operation or a named
  endpoint of the addon that owns the section or toolbar block (`ViewAnnotation.AddonOwner`, set by the dispatch);
  anything else, also another addon's endpoint, is removed like an unknown host URL. Host content never names an addon
  operation.
- **Admin content:** `AddonViewRequest.AdminView` is true only for an admin whose catalogue reports `admin: true`; an
  admin with `admin: false` gets no admin section (VIEWS.md 11).
- **Staleness:** a view carries `addons-changed` in `staleOn` only where a loaded addon has a contribution of the
  matching key (slot sections, navigation, settings tabs) or the item or library is of a type that is not built in;
  documents without addon content stay as before (golden fixtures, `tests/Snugshelf.IntegrationTests/Views/Golden`).
- **Item sections (contract 1.7.0, D176):** `IItemSections` (2.1) gives an item view or item slot section the host's own
  sections (`Views/Sections/`).
  - **Host content:** a section the addon returns as the same object keeps the host's marks and is judged by the URL guard
    like a core section. A copy (`with`), or a section built from its blocks, is addon content: it loses the marks (for
    example the web page of a trailer) and falls under the URL guard for addon content. Id and title are therefore
    parameters of the service.
  - **Catalogue budget:** gallery, trailer and similar titles share 3 seconds from `OpenAsync` on, inside the 5-second limit
    of the view call. Ask for them first and await them last, so they run beside the database reads. After the budget
    the page answers 200 without them and a later request finds the answer.
  - **Shared provider calls** (`SharedProviderCalls`): one running call per cache key of the title details and of the similar
    titles, shared by every request that waits. A call nobody waits for runs on so its answer is cached, at most 8 of
    them; further ones are cancelled, all end with the host. Ranking, visibility and signed image URLs are computed per viewer.
  - **Visibility:** the page and `ChildrenAsync` answer only for items the viewer sees.

### 5.2 Library type views

A library type owns the views of its items and libraries: it answers `item/{id}` for items of its kinds and may add
or replace library tabs. The core provides the default views (detail header, children list, actions from the
playable role, the generic grid tab); a type replaces only what it needs. Clips, movies and shows of the video addon
use exactly this mechanism, so the core views carry no video terms.

**As built (contract 1.3.0, D168 (2), (5)).** `IItemViewBuilder` and `ILibraryViewBuilder` (the pre-contract seams of
D163) are gone. `item/{id}` loads the item for the viewer (a hidden, unknown or merged-away id answers 404 before any
contribution runs) and dispatches by its kind (no built-in item views since D176): `AddItemView` of the
kind's addon while it is available (movie, show, season, episode and clip: `snugshelf.video`), else the core default (`DefaultItemViewBuilder`: header over `getItem`, play with
the engine of the kind's descriptor for a playable role with a version, children list over `getItemChildren` for a
container role). `library/{id}` and its sub-routes load the library for the user (hidden, unknown or a library without
views answers 404) and dispatch by its type: a library view of the type's own first (an
addon's `AddLibraryView` while that addon is available, for example YouTube's, D178), else the shelf view for every registered type
with a listed top-level kind; any other type, one not registered at this start and one whose own view's addon is
unavailable included, gets
`DefaultLibraryViewBuilder` (a `posterGrid` over `listItems`, no sub-routes). Since contract 1.6.0
(D171) an available type without items and without a library view of its own that a feed source registered at this
start serves gets the core feed view instead (`Views/Kinds/Feeds/FeedLibraryViewBuilder`, chosen in
`LibraryViewRouteBase`; follows, entries, entry page `feed-entry/{entryId}`, VIEWS.md 8.2). The built-in views are
`ItemViewContributor` and `LibraryViewContributor` subclasses that keep their names and documents (D168 (3)). A library
view has no sub-routes, so the YouTube sub-pages are routes of the addon (`addon/snugshelf.youtube/library/...`, D178 (6)).

**Shelf view (D176, `Views/Kinds/Library/ShelfLibraryViewBuilder`):** a core view, not part of the video addon. It answers
`library/{id}` and the sub-routes `start`, `browse`, `shelf`, `collections` and `genres` for built-in and addon types alike.

- Library tabs an addon adds to such a type follow the shelf's own tabs in the same switcher.
- Shelf and genre rows show every listed top-level kind of the type: `kind=<k>` in the source URLs for a type with one,
  `topLevel=true` for a type with several (VIEWS.md 8.2).
- While the addon of the type is disabled and the server not restarted, the type is still registered: the shelf stays, only
  tabs of the disabled addon drop out, and `item/{id}` of its kinds is the core default. After the restart the type is not
  registered (9.2): admins get the plain core grid, the sub-routes answer 404.

### 5.3 Engines

An addon cannot add a native engine; it names the engine its leaf kinds play with (`video-player`, `audio-player`,
`page-reader`, `epub-reader`, `youtube-embed`). A client that lacks the engine gets the fallback of VIEWS.md 6.4; the
admin UI lists which engines an installed addon needs.

### 5.4 Settings forms

Library settings, item settings and addon settings are described as forms (VIEWS.md 4.5) and validated by the
addon's validator (the current `ISettingsValidator` pattern). Addon settings forms appear under
`admin/addons/<addonId>` and are served to admin-capable clients only; library settings forms appear in the library
editor of the same clients. Secret fields are write-only and stored through the contract's secret store (encrypted with
the server's keys like today's API keys of external services). The library settings of an addon type are stored and handed
to the type with their keys exactly as the client sent them; built-in types keep the upper-case first letter their
handlers read (`episodeOrdering` -> `EpisodeOrdering`, DATA_MODEL `Library`).
As built (D173): a refused library setting answers 400 with the addon-prefixed code (`<addonId>.<code>`); a
`SettingsProblem` with a `Field` adds `errors["settings.<field>"]` (the key as the addon validated it) with the addon's
`problems.<code>` translation in the request language, else the problem's literal `Detail` (VIEWS.md 4.5). A built-in
type's field answers the `item.setting_invalid` default; an item setting's field is `errors["episodeOrdering"]`.

### 5.5 Translations

`translations/<lang>.json` holds the addon's texts by key; the server resolves them with the request language and
falls back to the addon's English text. Texts follow [sprache.md](../sprache.md); first-party addon texts are checked
by the same tests as core server texts. Addon problem codes carry the addon id as prefix.

**As built (contract 1.3.0, D168):** one file per language below `translations/` (lowercase tag, a flat JSON object of
strings), each value an ICU MessageFormat pattern (the server's `MessageFormat` package); a file that does not parse or
a pattern that does not format refuses the addon at load. `IAddonTexts.Format(language, key, arguments)` takes the language, else
its primary subtag (`de` for `de-AT`), else `en`, else the key itself (CLDR plural rules of the language). Keys the host reads: `libraryTypes.<name>` (the
type's label in `listLibraryTypes`, `en` required), `notificationKinds.<name>` (the switch label, else the kind) and
`problems.<code>`: a problem of the addon without `detail` gets this translation in the request language (else `en`);
without one `detail` stays absent. Since D173 the same translation is the `errors` text of a `SettingsProblem.Field`
(5.4); core problems about an addon carry the core text and name the addon in the extension `addonId`, never in
`detail` (VIEWS.md 9.3).

## 6. Storage

### 6.1 Rule

Addons store data only in core structures (decision 9): items, versions, files, streams, `Item.ExtraJson`,
`Library.Settings`, the neutral tables of section 6.3 for their extension point, and the addon store. No addon ships
an EF model or a migration; the core's migrations (both providers) are the only schema changes. The addon's own
folder below `/config/addons` is read-only for it (2.1, D174): the load check compares its content digest.

### 6.2 Addon store

Core table `AddonData`: addon id, scope (`global`, `library`, `item`, `user`, `user-item`), scope ids, key (at most
200 characters), JSON value (at most 256 KiB), `UpdatedAt`, `Version`. Per addon at most `Addons:StoreLimitMiB`
(default 512) in total; a write over the limit fails with a problem the addon passes on.

- **Purge:** rows with an item scope of a purged item are deleted in the purge transaction; library scope rows with the
  library. The item and library references cascade as well (D160), so an addon store write racing a purge or merge
  never fails the job; a write for an item that is already gone fails for the addon.
- **Merge:** per key the addon declares `keep-target`, `keep-newer` or `custom` (its merge participant decides inside
  the merge transaction); default `keep-target`.
- **User deletion and export:** user-scoped rows are deleted with the user and exported in the addon's export part
  (YouTube: `link`, `mutes` and `seen/*` under `addons.snugshelf.youtube`, watched states under `feeds.states`, D178).
- **Schema versions:** `storeSchemaVersion` in the manifest. Stored data of a higher version than the installed addon
  refuses the addon at load (as an older image refuses a newer schema, D50); a lower version runs the addon's
  `IAddonStoreUpgrade` in one transaction before the start-up slots.
- **Data of the former built-in code (D178, `Server/Addons/FirstPartyData`):** an `IFirstPartyDataCopy` of the host is the
  step from schema version 0 to 1 of a first-party addon, run by `AddonStoreUpgradeRunner` after `Configure` and before the
  addon's own upgrade. Version 1 is the marker: once, in one transaction, again after a failure or a restored older
  database. A failing copy leaves the addon `failed` for this start. When a later own upgrade fails, the store stays at 1.
- **Deletes by different conditions (D178 (9)):** host code that deletes an addon's rows by user in one place and by age in
  another takes `AddonRowLock` before the first of these deletes, else both can deadlock on Postgres. `IAddonFeedStates`
  does it inside. Order inside one transaction: the addon's store rows, the lock, everything else. The deletion of a user
  takes the lock of every addon. An addon keeps the same order in `IAddonTransactions.RunAsync`: store rows and secrets of a
  user first, then `FeedStates` deletes and notifications.
- **Backup and restore:** `AddonData`, `AddonState` and the neutral tables are in the database dump. The nightly backup
  also archives `/config/addons` (installed packages) like `/config/keys` and `/config/avatars`, and `db restore` swaps
  it the same way (D55 `pre-restore` included), so a restore brings back the addon set of its time. An addon present
  in the archive's state but missing as a package is marked `missing`; its restore follow-up steps run when it is
  installed again.

**As built (M8 wave 1, D161):**

- **Keys and values:** keys 1 to 200 characters; keys starting with `$` are reserved for the host and refused for
  addons. A value is at most 256 KiB in UTF-8 bytes. `ListAsync` lists by literal key prefix in key order, at most 500
  per page, continued after a key.
- **Total limit:** `Addons:StoreLimitMiB` (default 512, 1 to 1,048,576) counts the **characters** of the stored JSON
  values, not UTF-8 bytes (no provider measures bytes without raw SQL), summed inside the write transaction; under
  concurrent writes one value of overshoot is possible. Secrets do not count.
- **Results, not exceptions:** a write over a limit returns `addon.store_limit` (an endpoint passes it on with
  `AddonResult.StoreLimit()`, 409 with the addon id in the extension `addonId`, D173), a version mismatch
  `addon.store_conflict`.
  Optimistic writes: `expectedVersion` `null` writes unconditionally, a version writes only over a row with exactly
  that `Version`, `AddonStoreVersions.Absent` (-1) only creates. An invalid key or target is a programming error.
- **Secrets:** `IAddonSecrets` keeps the ciphertext in a `global` row with key `$secret:<name>`; such rows are never
  listed, exported or counted.
- **User secrets (contract 1.6.0, D171):** `GetForUserAsync`, `SetForUserAsync`, `DeleteForUserAsync` store the
  ciphertext in a `user`-scope row of that user with key `$secret:<name>` under the same Data Protection purpose
  `addon-secret:<addonId>`. Like global secrets they are never listed, never exported (`AddonStoreExportPart` filters
  `$` keys) and never counted against the store limit; the user deletion removes them with every `AddonData` row of
  the user (order 39). `SetForUserAsync` checks in the same context that the user exists and returns false without
  writing; a user deleted between the check and the insert also returns false (the insert-then-update retry does not
  hide the foreign key failure).
- **Merge as built:** `SetMergePolicy(keyPrefix, policy)` for `item` and `user-item` keys; the longest matching prefix
  wins, keys without one keep the target. The policy decides only for a key present at both items: `KeepTarget`
  (default), `KeepNewer` (later `UpdatedAt`, the target's on a tie), `Custom` (the addon's callback returns the value
  the target keeps). A key only at the source moves to the target.
- **Failures inside core transactions:** an exception of an addon callback, merge policy, export part or store upgrade
  rolls the core operation back. A synchronous request (for example a user deletion) answers 409 `addon.failed` with
  the addon id in the extension `addonId` (D173); the jobs `item-purge` and `library-delete` fail with code `addon.failed` (the addon is named in
  the server log and the notice); the admin notice `addon.failed` is scoped to the addon id. `Job.Result` stays counters only.
  Exception: a failing `OnUserDeleting` (1.8.0) does not stop the deletion.
- **One transaction (contract 1.8.0, D177):** `IAddonTransactions.RunAsync(callback)` opens one database transaction and
  hands over store, secrets, audit, feed entry states and own notifications bound to it. `true` commits; `false`, an
  exception, 10 seconds (`TimeoutException`) or a cancelled caller roll everything back. Inside the callback every other host
  service of the addon that writes (also jobs, notices, services and a nested transaction) throws
  `InvalidOperationException`, because on SQLite it would wait for this very transaction; reads outside it are allowed and
  see the state before it. Bound calls run one after another, must not nest and throw after the callback ended. A refused
  row (unique or foreign key) leaves the transaction usable; a database error the callback hides never becomes a commit.
  Publishing a notification throws on a bound instance: publish after the commit. Keep network calls outside.
- **Store across users (1.8.0):** `ListUsersAsync(key, afterUserId, limit)` pages the `user` rows of one exact key over all
  users in user id order (at most 500). Secrets are never listed.
- **Feed entry states and own notifications (1.8.0):** only rows whose `SourceKind` is the addon's id, only kinds
  `<addonId>:...`. A set keeps the first watched time; deletes work in batches (`DeleteOlderThanAsync`) or per user.
  Deleting a notification removes the row, one the user removed included, without a client event, so its dedupe key can
  create a row again.
- **User deletion with a side effect (1.8.0):** `OnUserDeleting` runs before any row of the user goes, so data and secrets
  are still readable, with 10 seconds and the rules of a transaction callback. It may return an action (30 seconds, own
  scope) that runs once in the background after the commit, never after a rollback: this is where a token is revoked at its
  provider. A failing callback is rolled back to a savepoint and reported after the commit, the deletion goes on. While the
  addon is not loaded (disabled at the start, failed) the rows go without the callback, so nothing is revoked; after a
  disable at runtime it is called until the restart, like `OnStoreUserDeleted`.
- **Schema versions as built:** stored equal = nothing; stored 0 without an upgrade = the manifest version is stored;
  stored lower with an upgrade = `IAddonStoreUpgrade` runs in one transaction, then the manifest version is stored;
  stored higher than the manifest, or stored lower but above 0 without an upgrade, refuses the addon and never
  overwrites the stored version.
- **Restore follow-up as built:** start step 9 runs the restore follow-up steps of the addons loaded in step 8a inside
  its transaction and sets `AddonState.RestorePending` on every row not loaded (audit detail `restorePendingAddons`).
  At a later start the loader runs a pending addon's steps right after its load, in one transaction with clearing the
  flag, with the context of the latest `DatabaseRestored` audit entry; a failing step fails that addon's load.
- **Backup and restore of `/config/addons` as built (D174):** the archive manifest carries the flag `addons` (absent in
  archives written before D174 = `false`) and the entries `addons/<id>/<version>/<path>` (nested paths, streamed from
  the folder) for every file below `/config/addons` except `packages/`, top-level `.`-folders (`.staging`) and stray
  top-level files; extraction accepts an `addons/` entry only when it is relative, `/`-separated, without an empty,
  `.` or `..` segment, a backslash or a colon. The flag is set only when the database has applied the migration
  `AddonInstallation`: the backup before that migration (start step 7, old schema) leaves `addons/` out, so the
  previous image can still restore it for a rollback; every later archive needs this image or a newer one (D50).
  `db restore` of an archive with the flag swaps `/config/addons` like the avatars (an archive with the flag and no
  entries restores an empty folder) and moves the current `packages/` into the restored tree (an interrupted swap
  leaves the old tree in `addons.restore-old`, whose `packages/` the next swap picks up); an archive without the flag
  keeps the current folder. `FormatVersion` stays 1. The backup job holds the lock `backup` for its whole run and the
  install commit takes `backup` first, so dump and folder copy never see a half-done switch. An addon of the restored
  state without its folder loads as `missing`; its restore follow-up steps run when it is installed again (7.3,
  reinstall). Backup size: up to 4 x `Addons:MaxPackageMiB` per installed or pending version folder.
- **First-party folders (D175, as built):** the archive leaves out `/config/addons/snugshelf.*/` (write side only);
  rows and addon store data stay in the dump. After a restore the rows point at absent folders and the start
  reinstalls them from the image (7.5); an archive that still contains such folders restores them, and the start
  replaces them when they differ from the bundle.

### 6.3 Neutral core tables (target of the refactor plan; rows marked built exist)

| Today | Target | Notes |
|---|---|---|
| `ArrInstance` | `ExternalService` (addon id, kind string, name, base URL, encrypted secret, settings JSON incl. path mappings and "remove entry after delete", webhook secret hash, version) | one table for request backends and media managers; built (D167): `ExternalService` with `AddonId` (*arr `snugshelf.arr`), `Kind` (`sonarr`/`radarr`), `SecretEncrypted`, `Settings` (`ArrServiceSettings`), ids kept; D170: `Points` (`request-backend`, `media-manager`, comma-separated, existing rows both), settings JSON the addon's point validates (16000 characters), rows of other addons through `IAddonServices` |
| `ArrRequestTarget` | `ExternalServiceTarget` (service, content kind, name, quality `standard`/`uhd`, default, settings JSON with profile, root folder, tags, anime fields, search on add, user tag) | quality instead of `Is4K`; built (D167): `ExternalServiceTarget` (`ServiceId`, `ContentKind`, `Quality`, `IsDefault`, `Settings` = `ArrTargetSettings`), one default per (content kind, quality); D170: settings validated and normalized by the service's request backend, the one default per (content kind, quality) holds across every service and addon |
| `ArrLibraryEntry` | `ExternalHolding` (service, external entry key, content kind, catalogue ids, quality key, held seasons, `SyncedAt`) | D148 rules unchanged; built (D167): `ExternalHolding` (`ExternalEntryKey`, `QualityKey` as decimal text) with catalogue ids in the child table `ExternalHoldingCatalogueId` (holding, provider, key; index (provider, key)); D170: written by the holdings sync from `ListHoldingsAsync` of every active request backend, read by (provider, key) of the title's catalogue id and the alternate ids the backend declares, quality from the backend on read |
| `ArrUnmonitorPending` | `ExternalPendingAction` (service, action kind string, payload JSON, library, candidate, attempts, last error) | the deletion tables keep their FK semantics; built (D167): `ExternalPendingAction` (`ActionKind`, `Payload` = `ArrUnmonitorIds`; service RESTRICT, library and candidate SET NULL); D170: `ActionKind` an action kind the service's manager declares, `Payload` its own JSON (20000 characters) |
| `MediaRequest` *arr columns (`ArrInstanceId`, `ArrEntryId`, `QualityProfileId`, `RootFolderPath`, `Tags`) and `TmdbId`/`TvdbId` | `ServiceId`, `ExternalEntryKey`, `TargetSettings` JSON, catalogue ids | the request workflow stays core (section 9.1); catalogue ids built (D166: `CatalogueProvider`, `CatalogueKey`, `AlternateIds` with `tvdb`); *arr columns built (D167): `ServiceId`, `ExternalEntryKey`, `TargetSettings` (`ArrRequestOverrides`, `null` without overrides); `Is4K` kept; D170: `TargetSettings` = the overrides the backend normalized (8000 characters), `FailureCode` up to 200 characters (`<addonId>.<code>` for addon backends) |
| none (YouTube dropped its channel, follow and video tables with D164) | `FeedSource` (addon id, external id, title, thumbnail, fetch state JSON, last fetched, failed runs), `FeedFollow` (user, library, feed source), `FeedEntry` (feed source, external id, title, published, thumbnail, fetched, unavailable) | for feed sources with stored entries (podcasts later); built (D167); `FeedFollow` cascades with user and library and goes with the user; the source key is NO ACTION (D172); built with 1.6.0 (D171): filled by the host-owned feed flow (`followFeed` upserts the source row shared by every follower, job `feed-fetch` writes entries, `UnavailableAt` on a complete fetch, `PublishedAt` in UTC and clamped to the fetch time when more than 1 day ahead); housekeeping step `feed-retention` deletes a source without follows 30 days after `LastFetchedAt` (or its GUIDv7 creation time when never fetched), entries unavailable for 30 days and all but the 1000 newest entries per source; export part `feeds` |
| `YouTubeAccountLink` (D164; this and the next two rows are copied at the first start of the YouTube addon, the old tables stay for a rollback of the image, D178) | user-scoped addon secret: `IAddonSecrets` has the user scope since contract 1.6.0 (D171; deleted with the user, never exported); secret `refresh-token`; row `link` (state, reason, channel title, id of the old row) in the addon store, user scope | built (D178); the copy re-encrypts the token, an unreadable one gives a link in `needs-relink` |
| `YouTubeChannelMute`, `YouTubeSeenVideo` (D164) | addon store, user scope: `mutes`, `seen/0` to `seen/f` | built (D178) |
| `YouTubeVideoState` | `FeedEntryState` keyed by (user, source kind, external id), with watched, position and updated | no entry row needed; built (D167): `FeedEntryState` (`UserId`, `SourceKind` = owning addon id, YouTube `snugshelf.youtube`, `ExternalId`), ids kept |
| `ImportSource`, `ImportSourceLibrary`, `ImportAccountMap`, `ImportSourceItem`, `ImportSourceItemKey`, `ImportRecord`, `ImportRun` | unchanged | already source-neutral: source keys are opaque text built by the source (D90, D91); D171: `ImportSource.Type` widened from 32 to 200 characters (migration `WidenImportSourceType`, both providers) for addon types `<addonId>:<name>`, the unique index `(Type, SourceInstanceKey)` stays |
| `WatchlistWish`, `Recommendation` (TMDB title ids) | catalogue ids | built (D166) |
| `UserNotification` | target title as catalogue id (`TargetCatalogueProvider`, `TargetCatalogueKey`, built D166), `Kind` from the registered kinds | |
| `ServerSettings.YouTubeOAuthClientId`, `YouTubeOAuthClientSecretEncrypted` | YouTube addon settings: global row `oauth-client`, global secret `oauth-client-secret` | built (D178); the columns stay for a rollback; the API key went with D164 |
| `ServerSettings.PlexClientIdentifier` | Plex addon global store | built (D181): key `client-identifier` of `snugshelf.plex`, copied by the host at the first load (store schema 0 to 1); the column stays unchanged for an image rollback and is dropped later |
| `ServerSettings.TrailerEmbedEnabled`, `EpisodeAirCheckedThrough` | TMDB addon settings and global store | |
| `ServerSettings.ArrOwnershipCheckedAt` | *arr addon global store | |
| `User.CanRequest`, `CanRequest4K`, `CanRequestAdvanced`, `AutoApprove`, `AutoApprove4K`, quotas | unchanged (core request rights; "4K" reads as quality `uhd`) | |
| `Item` series status and match key from TMDB | neutral names (`SeriesStatus`, `MatchKey`) filled by the metadata provider | built (D166) |
| `Person.TmdbId`, `Person.DiscoverSeenAt` | `ProviderId`/`ProviderKey`, `CatalogueSeenAt` | built (D166) |
| `Collection.Kind = Tmdb`, `Collection.TmdbId` | `Provider` kind plus provider key | built (D166); NFO sets without provider id and key |
| `ItemKind` | registered kind strings with role, flags and content kind (section 2.2, D165); `Item.Kind` stores the lowercase kind, an item of an unregistered kind is inert | `ImportSourceItem.Kind` keeps the import vocabulary `ImportItemKind` (D165) |
| Library setting `Anime` | video addon library setting (already validated by it) | |

Every neutral table names the addon id that owns a row where more than one addon can fill it; rows of a disabled or
missing addon stay and are ignored by the core until it is back.

## 7. Installation and updates

**As built (D174, plan `2026-12-23-m8-addon-install`).** Every install, from any source, is an **inspection** followed
by a **commit** (`Addons/Install/AddonInstaller`): the inspection stages and checks the package and answers what it
is, the commit switches it in. Nothing loads before the next start (4.2).

### 7.1 From the volume

The operator puts a `*.snugaddon` file into `/config/addons/packages/`; placing it there is the operator's consent to
install it. The start steps of the next start (4.2, step 8a order) run inspect and commit for each file in ordinal name
order (no expected hash, no password, user null):

- installed or staged as a pending version, signed by a trusted key = the file is deleted;
- refused = the file stays with the notice `addon.package_refused` (Warning, scope = the file name, a name longer than
  200 characters is cut and gets a hash suffix), cleared at the first start where the file is gone;
- unsigned (no `signature.json`, or a key that is not trusted) = committed without confirmation: a new id gets status
  `awaiting-confirmation`, an installed id a pending version that waits; notice `addon.awaiting_confirmation`
  (Warning, scope = addon id). The file stays until the confirmation; a file whose content digest is already installed
  or pending and still waits is skipped, one that no longer waits is deleted. A `failed` row or a missing version
  folder takes the file again (repair, reinstall).

The admin confirms with `POST /api/v1/addons/{id}/confirm` (section 8 password): the installed version becomes
`installed` with `UnsignedConfirmed` (a fingerprint it carried is cleared and named in the audit
`AddonUnsignedConfirmed`), and/or the pending version gets `PendingUnsignedConfirmed`; the notice
`addon.awaiting_confirmation` of the addon is deleted. 409 `addon.not_awaiting_confirmation` when nothing waits. The
term in the API is `awaitingConfirmation` (status `AddonStatus.AwaitingConfirmation`), stored as
`awaiting-confirmation`.

### 7.2 From the WebUI: URL and repositories

Admins install from a package URL with its SHA-256, or from a **repository** an admin added in the admin page
(`/admin/addons`); there is no built-in repository and no repository URL in the code. Repositories and trusted keys
are core tables (`AddonRepository`, `AddonPublisherKey`, DATA_MODEL "Addons"), part of the database dump; the setting
`Addons:Repositories` of the original design does not exist. A repository is a static `index.json`:

```json
{
  "name": "Example addons",
  "publisherKeys": [ { "id": "example-2026", "ed25519": "MCowBQYDK2VwAyEA..." } ],
  "addons": [
    { "id": "org.example.audiobooks", "version": "1.4.0", "contract": ">=1.2 <2", "minServerVersion": "1.8.0",
      "url": "https://example.org/addons/org.example.audiobooks-1.4.0.snugaddon",
      "sha256": "9f2c...", "size": 1840211, "signatureKey": "example-2026" }
  ]
}
```

- **Index schema (validated at every read):** `name` 1 to 200 characters; `publisherKeys` optional, unique `id` (at
  most 200 characters), `ed25519` = the key's SubjectPublicKeyInfo DER in base64; `addons` entries with a lowercase
  reverse-DNS `id`, a `version` (semantic version, at most 64 characters), a `contract` range, an optional
  `minServerVersion`, an `https` `url`, a 64-hex `sha256` (stored lowercase), a positive `size` and an optional
  `signatureKey` naming a listed key; an id and version appear once. An index is read live at every use (no cache), at
  most 1 MiB within 30 s. A key's `id` and an entry's `signatureKey` are only labels inside the index; what counts is
  the key's **fingerprint** (7.3).
- **Add** (`POST /addons/repositories`, `{ url }`): reads the index first; 201 with the row and the index's keys, each
  with its fingerprint and whether it is trusted. Keys are offered for trust one by one, never trusted silently
  (`POST /addons/keys` with the password). 400 `addon.url_not_allowed` or `addon.repository_invalid`, 409
  `addon.repository_exists`, 502 `addon.download_failed`; audit `AddonRepositoryAdded`. **Remove**
  (`DELETE /addons/repositories/{id}`) clears `UpdateVersion` and `UpdateRepositoryId` of the rows pointing to it
  (foreign key SET NULL as well) and their `addon.update_available` and `addon.repository_unreachable` notices; audit
  `AddonRepositoryRemoved`. **Entries** (`GET /addons/repositories/{id}/addons`) lists the live entries with
  compatibility (`incompatibleReason` `contract` or `server_version`), installed and pending version, the key's
  fingerprint and trust.
- **Inspect from a repository** (`POST /addons/install/inspect`, `{ repositoryId, addonId, version }`): the live
  index must list the entry (404 `addon.not_found` with the site key `repository_entry`), the package is fetched from
  the entry's URL and checked against the entry's `sha256`; a manifest whose id or version differs from the entry is
  refused (400 `addon.package_invalid`, reason `repository_entry`, developer decision 2026-12-24).
- **Inspect from a URL** (`{ url, sha256 }`): both are required (400 `request.invalid`, site keys
  `addon_inspect_source`, `addon_sha256`).
- **Downloads (SSRF rule):** only `https`, also after redirects (followed by the server, at most 5), 5 minutes for a
  package, the system proxy is used, each request closes its connection. The address of every hop is resolved and
  checked before the request, and the address actually connected to is checked again in the `ConnectCallback`:
  loopback, link-local, cloud metadata, unspecified and multicast are always refused (`AddressPolicy`). Private and
  shared ranges (10/8, 172.16/12, 192.168/16, 100.64/10, fc00::/7, IPv4-mapped forms) are allowed for a URL the admin
  entered (URL install, repository index) and for a package URL listed in an index only when its host equals the index
  host; any other target is public only. A refused address = 400 `addon.url_not_allowed` (site key `address`), a failed
  or oversize transfer = 502 `addon.download_failed` or 413 `addon.package_too_large`. The admin network policy
  `Admin:AllowedNetworks` applies to the endpoints.

### 7.3 Verification and atomic install

1. **Package file:** at most `Addons:MaxPackageMiB` (default 100, 1 to 2048), counted while it streams into
   `/config/addons/.staging/<token>/package.snugaddon` (else 413 `addon.package_too_large`); its SHA-256 must equal the
   expected hash (the repository entry's or the admin's; none for a volume package), else 400 `addon.hash_mismatch`.
2. **Extraction** into `.staging/<token>/content/`, refusing with 400 `addon.package_invalid` and a reason (a site text
   key per reason, D173): `archive` (not a zip or a damaged zip, developer decision 2026-12-23), `path` (an absolute
   path, a `..` segment, a backslash, a drive letter), `link` (a link entry by its zip external attributes, also a
   Windows reparse point), `duplicate` (two names equal ignoring case), `entries` (more than 10000), `extracted_size`
   (more than 4 x `Addons:MaxPackageMiB`, counted while streaming), `manifest_missing`, `manifest` (the rules of 4.1;
   `AddonManifestParser` also refuses a publisher above 200, a license above 64 and `names` above 4000 characters as
   stored JSON, developer decision 2026-12-23), `contributes_size` (`contributes` above 16000 characters as stored
   JSON; the parser refuses it for install and load alike, so a loaded addon never fails on the column), `repository_entry` (7.2). An id `snugshelf.*` = 400 `addon.id_reserved` from a volume package, a URL or a
   repository, also when signed by the bundle key; only the first-party bundle installs it (7.5, D175); the compatibility checks of 4.2 = 400 `addon.incompatible` with the reason `contract`, `server_version` or
   `license`. For an install the manifest's `version` must also be a semantic version of `[0-9A-Za-z.+-]` with at most
   64 characters (it names the folder; else reason `manifest`). A refusal deletes the staging folder.
3. **Signature format and content digest:** `signature.json` at the package root is
   `{ "key": "<fingerprint>", "signature": "<base64 of 64 bytes>" }` (exactly these two members). The **signed text**
   (UTF-8, every line ending with `\n`) is `snugshelf-addon-v1`, then `manifest <sha256 hex of addon.json>`, then one
   line `<sha256 hex> <path>` per file in ordinal path order with `/` separators; every file counts (`addon.json` too,
   and a nested `x/signature.json`) except the root `signature.json`. The **content digest** is the lowercase SHA-256
   hex of the signed text; the signature is Ed25519 over the signed text's bytes. A key **fingerprint** is the
   lowercase SHA-256 hex of the key's SubjectPublicKeyInfo DER. Golden values (test
   `Server.Tests/Addons/Packages/AddonContentDigestTests`, `AddonSignatureTests`): the package with `addon.json` =
   `{"id":"org.example.golden","version":"1.0.0"}` and `lib/Golden.dll` = `golden` has the signed text

   ```
   snugshelf-addon-v1
   manifest eaeae63172595dae67292cb517a525e7a27c14fc8f14c8b93e48bb0530c65e66
   eaeae63172595dae67292cb517a525e7a27c14fc8f14c8b93e48bb0530c65e66 addon.json
   dd56de4137951d9c92681b03416ec15f886b4482a27e3a517d32f085244cbe5d lib/Golden.dll
   ```

   and the content digest `677090a19de4cfde7f6379a927388a86f5a5f8ec42cda63adb38019a777c5b56`; RFC 8032 test key 1 has
   the SPKI `MCowBQYDK2VwAyEA11qYAYKxCrfVS/7TyWQHOg7hcvPapiMlrwIaaPcHURo=` and the fingerprint
   `06e3fd8fda29bb60ab59557de61edb0aecdb231134be30e75b455f8e1b792fa9`. Verification uses `BouncyCastle.Cryptography`
   (.NET 10 has no Ed25519), referenced by `Snugshelf.Server` only.
4. **Trust states:** `signed` = the signature verifies with a trusted key; `unsigned` = no `signature.json`, or a
   `key` that is not trusted (not verified; shown as "signed by an unknown key <fingerprint>", the inspection names
   the fingerprint). A malformed `signature.json`, or a signature that fails with the trusted key it names, refuses
   the package (400 `addon.signature_invalid`) and can never be confirmed. An `unsigned` package from a URL or a
   repository commits only with `confirmUnsigned: true` (else 400 `addon.unsigned_needs_confirmation`); from the
   volume it commits and waits (7.1). A key that loses trust makes its addon `awaiting-confirmation` at the next start
   with a reason naming the fingerprint; the admin confirms it as unsigned (7.1) or trusts the key again.
5. **Version rule** (against the row of now, at inspect and again at commit): no row = new install (`installed`,
   enabled); a row with `RemovePending` = 409 `addon.remove_pending`; a row whose installed folder is missing
   (`missing` after a removal or a restore) = **reinstall**: any version becomes the installed version, the row keeps
   its data and `RestorePending` (the loader's store schema check still refuses a version older than its stored
   data); a `failed` row whose folder exists accepts the same version as a **repair** (folder replaced, digest
   recomputed); otherwise the version must be newer than the installed one by semantic version precedence and becomes
   the **pending** version (a second one replaces the first, its folder goes at the next start); anything else = 409
   `addon.version_not_newer`.
6. **Inspection answer** (`AddonInspection`): `token` (32 lowercase hex), `addonId`, `version`, `names`,
   `descriptions`, `publisher`, `license`, `source`, `contributes`, `trust`, `keyFingerprint`, `keyName` (the trusted
   key's name), `installedVersion`, `pendingVersion`, `kind` (`new`, `reinstall`, `repair`, `pending`),
   `packageSource` (`volume`, `url`, `repository`), `sourceLabel`, `contentDigest`, `expiresAt`. Inspections live in
   memory, at most 3 (a fourth evicts the oldest), 30 minutes; every start forgets them and empties `.staging`.
   Inspect takes no lock (its download may take minutes).
7. **Commit** (`POST /addons/install`, `{ token, confirmUnsigned, password }`): an unknown, malformed or expired
   token = 404 `addon.inspection_not_found`. Then the lock `backup` without waiting (taken = 409 `server.busy`; two
   commits within milliseconds can refuse each other, retry), the lock `addon-install:{id}` (taken = 409
   `addon.busy`), the staged folder's digest against the inspection's (changed = 400 `addon.hash_mismatch`), the
   signature against the keys trusted now and the version rule again. **Atomic switch:** the staged folder is renamed
   to `/config/addons/<id>/<version>/` (a folder there already, for a repair, moves aside first) and the row with the
   audit is written in one transaction; a failed write moves the folders back (a stale row `Version` = 409
   `addon.busy`). Audit `AddonInstalled` (new, reinstall, repair) or `AddonUpdated` (pending, with
   `previousVersion`), `Detail` with `addonId`, `version`, `source`, `sourceLabel`, `trust`, `fingerprint`, `kind`.
   Answer `AddonCommitted` (`addonId`, `version`, `kind`, `trust`, `keyFingerprint`, `awaitingConfirmation`).
8. **At every load** (check 1 of 4.2, `ContentSignatureCheck`): the folder's content digest is recomputed (new,
   removed and changed files all count) and compared with the stored one; `signed` needs its key still trusted,
   `unsigned` needs the confirmation. A row from before D174 (`ContentDigest` null, `UnsignedConfirmed` true from the
   migration) gets its digest computed and stored at its next load.
9. An interrupted download or extraction leaves only a staging folder, removed at the next start; a commit stopped
   before the switch leaves no version folder.

### 7.4 Updates and rollback

- **Update check:** job `addon-update-check` (`RunExclusive`: a second request returns the queued job; `Job.Result`
  `repositories`, `failed`, `updates`), started by the timer `addon-update-check` daily at 05:00 in `Server:TimeZone`
  while at least one repository exists, and by `POST /addons/update-check` (202 with the job id). It reads every
  repository live; an unreachable or invalid one records `LastCheckedAt` and `LastError` and raises
  `addon.repository_unreachable` (Warning, scope = repository id), cleared by its next successful read. Per row with
  an installed folder, without `RemovePending` and not `snugshelf.*` (first-party versions come only from the image,
  7.5), the newest entry of all read repositories with a
  version above the pending (else the installed) version and a matching contract range and `minServerVersion` sets
  `UpdateVersion`, `UpdateRepositoryId`, `UpdateCheckedAt` and raises `addon.update_available` (Info, scope = addon
  id) when the found version changed; none clears both columns and the notice; a row whose update came from a
  repository that failed this run keeps its values.
- **Apply:** `POST /addons/{id}/update` resolves `UpdateVersion` in its repository's live index (404
  `addon.not_found`, 409 `addon.no_update` without an update or when the index no longer lists it) and answers the
  inspection of that entry (7.2 rules, including `repository_entry`); the admin commits it like any install. Nothing
  installs without the admin.
- **Pending version at the next start (rollback):** a pending version of a disabled addon stays pending and is not
  counted by `restartPending`. A pending version whose folder is missing (for example after a restore) is discarded
  with `addon.update_failed`. An unconfirmed pending version (unsigned, or its key no longer trusted) is skipped: the
  installed version loads and `addon.awaiting_confirmation` names the pending version. Otherwise the loader sets
  `PendingAttempts` to 1 and loads the pending version first. A failure before its store upgrade committed discards
  the pending folder and values, loads the installed version in the same start and raises `addon.update_failed`
  (Warning, scope = addon id, with the reason); a failure after the store upgrade committed keeps the new version as
  installed with status `failed` (the old version would refuse the higher store schema). After a successful load the
  promotion (pending values become the installed ones, `PendingAttempts` 0; the old folder goes at the next start)
  commits once the host started (`IHostedLifecycleService.StartedAsync`: every start step done and the port open; a
  failed write is only logged). A start that ends earlier counts as a failed attempt: the next start finds
  `PendingAttempts` 1 and discards that version with "The new version did not complete the start.", unless its
  store upgrade already committed (the stored store schema is higher than the installed manifest's
  `storeSchemaVersion`): then the pending values are promoted and the new version loads. `addon.update_failed`
  clears on the next successful load of that addon in a later start.
- **First-party pending versions (D175):** never wait for a confirmation. A failed one is not retried: its
  `addon.update_failed` message ends with `; content digest <hex>`, and the start does not commit a bundled package
  whose digest an unacknowledged notice of that addon names (a new image or acknowledging the notice retries it).
  A lower bundled version below the stored store schema is refused before its store upgrade; the installed newer
  version keeps running, and an image rollback across a store upgrade needs a restore (D50).

### 7.5 First-party bundle (D175, as built)

- **Bundle:** `addons/first-party/` next to the server assembly (`/app/addons/first-party/` in the image) holds every
  `*.snugaddon` of the image plus `first-party-key.pub` (the **bundle key**, `PublisherKey` format). Read once per
  start through `IFirstPartyBundle` (`Addons/FirstParty`), no setting. No folder, or no packages and no key = empty
  bundle; a key and no packages = a valid bundle without packages (images before D176); packages without a key or an
  unparsable key = exit code 78 before migrations. A package that is not a valid zip with an `addon.json` that passes the manifest rules of 4.1, is
  not `snugshelf.*`, or shares its id with another bundled package is skipped with the admin notice
  `addon.first_party_invalid` (Error, scope = file name, cleared at the first start where the file is fine or gone);
  the start continues. An installer refusal of a bundled package raises the same notice.
- **Trust:** the bundle key counts only for `snugshelf.*` rows and packages; keys in `AddonPublisherKeys` never count
  for `snugshelf.*`; the bundle key is never such a row. One source `IAddonTrust` answers for installer, signature
  check, pending confirmation and admin list.
- **Install at every start (the image version always wins):** `FirstPartyPreLoad` commits each valid bundled package
  in ordinal file name order through `AddonInstaller` (internal `AddonInspectRequest.IsFirstParty`; audit source
  `firstParty`, user null; default package limits, independent of `Addons:MaxPackageMiB`). The installer's
  first-party version rule: no row = install (enabled, `AddonInstalled`); another version than installed and pending
  = pending with the rollback of 7.4, higher or lower (`AddonUpdated`); the pending version with another digest or key
  = replaces it; back at the installed version = drops the pending one; the installed version with another digest or
  key, an absent folder or a changed folder digest = repair in place; the pending version with an absent or changed
  pending folder = replaces it; a `missing` row, or an absent installed folder with another bundled version, = reinstall
  (no rollback: there is no folder to return to); a stray `RemovePending` is cleared (the start's removal step skips
  `snugshelf.*` rows). Nothing to change =
  409 `addon.version_not_newer`, which the step reads as "up to date" (no audit, `UpdatedAt` unchanged). A disabled
  first-party addon still gets its pending version.
- **Signing:** the server CLI `snugshelf addons keygen --private <file> --public <file>`, `addons public-key <private>
  --out <file>`, `addons pack <folder> --key <private> --out <file> [--version <version>]` (writes the root `signature.json` of 7.3 (3) and
  re-reads the package with the extraction rules) and `addons fingerprint <public file>`; private key = PKCS#8 DER in
  base64 (mode 0600), exit codes 64 (usage), 65 (invalid manifest, key or folder), 73 (output exists). Signing lives
  in `Addons/Packages` next to verification.
- **Build:** `Snugshelf.Server.csproj` lists first-party addon projects as `FirstPartyAddon` items
  (`src/Snugshelf.Addons.Nfo`, `.Tmdb`, `.Video`, `.YouTube`; projects live under `src/`). The target `SnugshelfFirstPartyBundle` (after `Build`) publishes each into
  `obj/first-party/<project>/`, packs it with the freshly built server and writes `addons/first-party/` into the
  server's own output; `SnugshelfPublishFirstPartyBundle` copies it into the publish folder. The private key comes
  from `SnugshelfAddonSigningKeyFile` (read in place), else from `obj/first-party-key/`, created when missing (an
  ephemeral key, kept by `dotnet clean`). Two projects with the same addon id fail the build. Image and CI signing:
  DEPLOYMENT.md.
- **Package version (D176):** the build packs every first-party addon with `--version` = the server version; the `version`
  in the source `addon.json` is a placeholder and only the packed manifest changes.
  - A version ending in `dev` or `local` (self-built images, local builds) names no single build, so it gets
    `.c<first 8 hex digits of the content digest before stamping>`, for example `0.1.0-dev.c1a2b3c4`. Changed content is then
    another version: pending with the rollback of 7.4, never a repair in place.
  - A build without a version must stay at or above the `minServerVersion` of the bundled addons (0.0.1), otherwise the server
    refuses all of them; the `Dockerfile` default is `0.1.0-local` (D179, before it `0.0.0-local`).
  - Any other version stays as it is, `0.1.0-dev.1` and `0.1.0-dev+abc` included. Who builds images with such a fixed version
    raises it per build, otherwise changed content is repaired in place without a rollback.
  - The stamped manifest passes the install rules (semantic version, at most 64 characters with the suffix); a refused version
    exits with 64 and writes nothing.
  - The addon build is reproducible for one SDK and configuration (no commit, no source paths). Another SDK may give another
    suffix, which only leads to a pending version.

## 8. Trust, security and license

- An addon runs with the server's full rights inside its process. Only admins install, update, enable or disable
  addons; the WebUI says so before every install of a third-party addon and shows publisher, license, source,
  signature state and contributions.
- Security audit kinds: `AddonInstalled`, `AddonUpdated`, `AddonEnabled`, `AddonDisabled`, `AddonRemoved`,
  `AddonDataDeleted`, `AddonPublisherTrusted`.
- **As built (D174):** the admin page shows the inspection (7.3 (6)) with the full-rights warning, publisher, license,
  source, trust ("signed by <key name>", "signed by an unknown key <fingerprint>", "unsigned") and contributions before
  every commit from a URL or a repository; an unsigned package needs the explicit checkbox (`confirmUnsigned`). A
  signed volume package by a trusted key installs without an inspection screen: placing the file in `packages/` is the
  operator's consent (7.1). **Password:** the install commit, `confirm`, trusting a key (`POST /addons/keys`) and
  `delete-data` take the caller's `password` (an update is an inspection and needs it at its commit), checked through
  the shared `AdminConfirmation.ConfirmAsync` of `POST /admin/restart` in this order: missing = 400 `request.invalid`
  (site key `problems.request.invalid.addon_password_required`), the caller no longer an active admin = 401
  `auth.token_revoked`, wrong = 403 `auth.invalid_credentials` (throttled, then 429 `auth.too_many_attempts`); rate
  limit `auth`. **Audit kinds as built** (core kinds, `ActorId` = the admin): `AddonInstalled`, `AddonUpdated` (7.3
  (7)), `AddonRemoved` (`addonId`, `version`, the dropped `pendingVersion`), `AddonDataDeleted` (`addonId`, `complete`, `counts`; the actor only while
  the user exists), `AddonPublisherTrusted` and `AddonPublisherUntrusted` (`fingerprint`, `name`),
  `AddonRepositoryAdded` and `AddonRepositoryRemoved` (`repositoryId`, `url`, `name`), `AddonUnsignedConfirmed` (`addonId`,
  `version`, `pendingVersion`, `fingerprint` and `pendingFingerprint` the confirmation cleared), next to the existing
  `AddonEnabled` and `AddonDisabled`. First-party addons (D175, 7.5) are trusted through the bundle key of the image,
  installed without an inspection screen (the image is the operator's consent) and disable-only (4.3, 409
  `addon.first_party`). Untrusting a key (`DELETE /addons/keys/{fingerprint}`, no password) takes effect
  at the next start: its addons wait for a confirmation (7.3 (4)).
- **License:** the server and the abstractions are AGPL-3.0; addons must be under an AGPL-3.0-compatible license:
  `AGPL-3.0-only`, `AGPL-3.0-or-later`, `GPL-3.0-only`, `GPL-3.0-or-later`, `LGPL-3.0-*`, `LGPL-2.1-or-later`,
  `MIT`, `Apache-2.0`, `BSD-2-Clause`, `BSD-3-Clause`, `MPL-2.0`, `ISC`, `Zlib`. The manifest's `source` is shown on
  About next to the server's source offer.
- **Product promise (D16):** Snugshelf checks integrity, signature, license and contract of an addon and isolates
  failures at load; it does not review or sandbox third-party code. An operator who installs one trusts its publisher.
- **Failures at runtime:** an exception of an addon inside a core transaction (purge, merge, user deletion, library
  deletion) rolls the core operation back; the problem names the addon, an admin notice says which addon failed, and
  the admin can disable it to let the operation run. Outside transactions an addon failure ends only the addon's job,
  request or event handling.
- CSP sources of an addon apply only to its own WebUI pages; the security headers of the API are unchanged. Library CSP
  sources of a first-party addon (1.8.0, D177) are the exception: the WebUI is one page, so they are in the header of every
  response while such a library exists; disabling the addon takes them away with the next response, enabling an addon that
  is still loaded brings them back. Each host appears once per directive, after the hosts of the core. The finished header
  is read once and kept (`Settings/ServerSettingsSnapshot`); when a read fails, the last policy stays (at first the base
  policy) and the next response reads again. `cspSources` of `GET /addons` lists both kinds of sources.

## 9. First-party addons and the core

First-party addons ship in the image as signed packages of the first-party bundle and reach the server through the
install path of section 7 (7.5, D175); `snugshelf.video` is built (D176), the plans of the other rows add their projects to the
bundle list.

### 9.1 The cut

| Addon | Contributes | From today's module |
|---|---|---|
| `snugshelf.video` | library types movies, shows, clips; kinds `movie`, `show`, `season`, `episode`, `clip`; their item views; the settings `Anime` and `DefaultAgeRating`; theme source `tvthemes` | built (D176): `src/Snugshelf.Addons.Video`; the shelf view stays core (5.2) |
| `snugshelf.youtube` | library type `youtube`, the per-user account link (D164), `youtube-embed` engine use, views, notification kind `video`, jobs `feeds` and `notification-check`, the handlers of the 16 `/youtube` operations | built (D178): `src/Snugshelf.Addons.YouTube` |
| `snugshelf.tmdb` | metadata provider (with TMDB collections, D169 (15)) and catalogue provider (Discover lists, title details, trailers, person titles, the AniList current season list with its mapping job); settings `api-key`, `retry-delay` | built (D179): `src/Snugshelf.Addons.Tmdb`; the Discover operations, the legacy list triple, the air check and the trailer switch stay core |
| `snugshelf.nfo` | metadata provider from NFO files and local artwork | built (D179): `src/Snugshelf.Addons.Nfo`; the scanner reads `<dateadded>` itself, also while the addon is off |
| `snugshelf.arr` | request backend and media manager for Sonarr and Radarr (ownership, unmonitor, deletion, `inArrMonitored`, webhook, path mappings, library sync) | built (D180): `src/Snugshelf.Addons.Arr`; the 12 *arr operations are declared by the host, the path mapper, `arrKind`, the API names `deleteViaArr` and `inArrMonitored`, the codes `cleanup.arr_*` and the timer `arr-library-sync` stay core |
| `snugshelf.plex` | import source and self-import (with watchlists and account profiles) | built (D181): `src/Snugshelf.Addons.Plex`; `Import:Plex:Token(_FILE)`, the reserved type `plex`, the page `/account/plex` and the stored playlist keys stay core (architecture test `PlexMentions`) |

**Core:** users, auth, devices, libraries and folders, items, versions, files, streams, scanning (calls the library
type), image cache, items API, hard deletion and merge, age ratings, playback and transcoding, sessions, Live TV,
deletion rules engine with direct deletion and trash, jobs and timers, collections (manual, smart), playlists,
watchlist, history, request workflow (rights, quotas, approval, states), reviews, recommendations and the report and
block functions, the notification box, home and views, backup and restore, the addon loader. `Snugshelf.Metadata`
keeps the refresh, Discover over the catalogue registry, images, the items API, hard deletion and age rating as core; its
TMDB, NFO and anime code moved into addons (D179).

### 9.2 While an addon is disabled or missing

| Feature | Behaviour |
|---|---|
| Libraries of a disabled library type | stay, are not scanned or refreshed, are hidden from non-admins; admins see them marked "addon disabled"; items, history and states stay. **As built (D168), for a type not registered at this start:** non-admin viewers lose the library from `ItemViewer.LibraryIds` (`AvailableTypeVisibility`), so every list, root entry, view and event leaves it out and `getLibrary` and its items answer 404; items of kinds no registered type provides are inert for admins too (`getItem` 404, D165 (7)); admins see the library in `listLibraries` with `typeAvailable: false` (WebUI marker "addon disabled"); manual scan, refresh and trickplay, a job start with its `libraryId` and `PUT /libraries/{id}` answer 409 `library.type_unavailable`; scheduled, watcher, nightly and queued `scan`, `metadata-refresh` and `trickplay` jobs on it succeed without work with the result counter `typeUnavailable` 1; the scan schedule and the watcher skip it. A type disabled while the server runs stays registered until the next start (4.3): library pages stay, item pages are the core default (5.2). After that start an admin's `library/{id}` is the plain core grid and its sub-routes answer 404. Once the addon is enabled and the server restarted, libraries, items and states are back |
| Deletion rules on such libraries | armed rules go to DryRun with an admin notice (pattern of D145 (4)). **As built (D168):** start step `cleanup-library-type` (slot 12, every start) puts every armed rule with a library whose type is not registered at this start into DryRun with reason and notice `cleanup.rule.library_type_unavailable`; the rule stays in DryRun after the addon is back and must be armed again by hand (D145 (4)) |
| Deletion through a media manager (`DeleteViaArr`) | armed rules that need the manager go to DryRun with notice `cleanup.rule.manager_unavailable`; never a fallback to direct deletion (D12); the rule condition "monitored" counts as unknown, so rules with it do not match. **As built (D170):** a media manager service counts while its row has the point, its addon is available for `mediaManagers` (built-ins always) and its kind is registered at this start. A row with the media-manager point whose manager is not available counts as a service that does not answer for every content kind (it also halts *arr deletion of the other kind): every ownership snapshot is incomplete, a file without an exact owned match by an available service resolves `Unknown`, `managerMonitored` counts as unknown. Start step `cleanup-manager-unavailable` (slot 12, every start, after `cleanup-arr-ownership`, before `cleanup-runs`) puts every armed rule whose action is `DeleteViaManager` or whose conditions use `managerMonitored` into DryRun with reason and notice `cleanup.rule.manager_unavailable` (scope = rule id) while such a row exists or one of its libraries has a content kind no available manager serves; the rule stays in DryRun when the addon is back (D145 (4)); arming answers `cleanup.rule.manager_unavailable` in that case; an `Executing` candidate whose service is not available fails its step with `cleanup.arr_unavailable` (retryable); pending actions of an unavailable service are skipped without counting an attempt; the scanner's date added skips unavailable managers. **`snugshelf.arr` (D180, as built):** nothing is deleted through or instead of it, the *arr operations answer 404 `addon.not_found`, its webhook 401 for a wrong and 404 for the right secret (Sonarr and Radarr show the connection as failing until the addon is back), libraries keep `arrKind`, the import maps its paths, instances and targets stay. A candidate an armed direct rule matches too is still deleted by that rule, as before |
| Requests without a request backend | creating is refused with 409 `feature.unavailable`; open requests stay and show their last state. **As built (D170):** a request backend service counts while its row has the point, its addon is available for `requestBackends` (built-ins always), its kind is registered at this start and the backend's `IsActive` holds (`snugshelf.arr`: at least one `sonarr`/`radarr` service with a target of the content kind). Without any active backend `createRequest` answers 409 `feature.unavailable` and titles carry `requestable: false`; with backends but none serving the title's catalogue provider and content kind, `requestable: false` and 409 `media_request.no_target`; an explicit target on a service that is not active answers 409 `feature.unavailable`; `RequestRightsView.HasDefaultTarget`/`HasDefault4KTarget` count only targets of active backends serving the kind; approve, retry and resend of a request whose service (the stored `ServiceId` once sent, before that the explicit target's service or the default target resolved among active backends) is not active answer 409 `feature.unavailable` and change nothing (checked after the D169 (5) rule; an unsent request whose target was deleted belongs to no service and answers 409 `media_request.no_target`, also without writing, D180); the request and holdings syncs skip inactive services and their holdings are ignored on read |
| Discover, requests, recommendations of Discover titles, person titles without a catalogue provider | off: their views and navigation entries are absent, their operations answer 409 `feature.unavailable`; stored wishes, requests and recommendations stay. Collections are metadata (D169 (15)): provider collections stay as stored rows when their provider is gone. **As built (D169 (5)), also without a TMDB key and without addon catalogue providers:** a provider counts only while its addon is available and it reports itself active; without any active catalogue provider the root view has no `discover` entry, the Stoebern tab is absent (`library/{id}/browse` redirects), `discover`, `discoverTitle`, `discoverTitleDetails`, `addWish`, `getPersonTitles`, `getSimilarItems`, `createRequest` and `sendRecommendation` of a Discover title answer 409 `feature.unavailable` (an unconfigured TMDB answered 503 before), `listDiscoverLists` answers an empty list, `getItemExtras` answers empty trailers and gallery, `getPerson` answers without bio and without a provider call; approve and retry continue from the stored request data, the request sync skips its title lookups, the air check only moves its date; a library item can still be recommended (its catalogue id comes from the registry, independent of activity). A catalogue id of a provider that is not active answers 404 `discover.not_found` (409 is checked first); a failing active provider answers 503 `metadata.provider_unavailable`. Titles of a provider no active request backend serves answer 409 `media_request.no_target` on `createRequest` and carry `requestable: false` (request backends row) |
| Metadata without any provider | items keep their metadata; refresh and match report "no provider". **As built (D169 (5)):** providers of a disabled addon or that report themselves inactive drop out of the library's effective list; with no active provider serving a kind the refresh succeeds with the result counter `noProvider` and leaves the items unchanged, `listMatchCandidates` and `matchItem` answer 409 `metadata.no_provider` (for video libraries when `snugshelf.nfo` and `snugshelf.tmdb` are both off, or with an emptied list); a stored list or ordering naming a missing provider stays and is skipped; a provider for a kind no type provides at this start stays loaded and is inert for it (D176); an ordering of an inactive provider keeps the stored numbering |
| `snugshelf.tmdb` (D179, as built) | the rows "Discover" and "Metadata" above apply. Items keep every value, id, credit, collection, episode number and image that came from TMDB, their `catalogueId` and their place outside the unmatched list; a refresh applies NFO values only; the import matches the same episodes; the watchlist sync still marks titles on the shelf; a moved file keeps its history through its NFO id; the air check only moves its date. An unchanged stored provider list or ordering passes the settings check, a changed list naming `tmdb` answers 400 `library.settings_invalid`, newly choosing `tmdb.aired` 400 `item.ordering_unavailable`. Images not in the image cache answer 502; cached posters and person photos stay. The start warns that the default list names an absent provider. Enabled again, the next refresh has the state of before |
| `snugshelf.nfo` (D179, as built) | a refresh takes TMDB values where the NFO file decided before (a title may change), no value becomes empty, locked fields stay, the scanner still sets the added date. An id without a stored search term can come from an NFO file, so it is not searched again while the addon is off; a title matched by a search follows a renamed folder as always |
| Live TV fillers | Live TV asks the capability "filler-capable kinds"; without the video addon no kind is filler-capable: channels run without fillers and an admin notice names them. **As built (D168):** the clip filter takes only filler-capable kinds of registered types, so fillers of an unregistered type drop out by themselves; start step `livetv-fillers` (slot 12, every start) raises `livetv.fillers_unavailable` (scope = channel id) for each channel whose every filler preset draws from a library of a type not registered at this start or names only a clip tag while no registered type has a filler-capable kind (D176); the notice stays open after the addon is back until an admin acknowledges it |
| Notifications of an addon kind (D168 (9), as built) | rows of a kind outside the registry (addon disabled or missing) stay stored, are not listed and do not count as unread; stored prefs keep the kind; both are back when the addon is available again, without a restart |
| Import without its source | archived sources stay archived; runs are refused; matched events stay (D44). **As built (D171), for a type not available now (its addon disabled or missing):** the source is listed and returned with `typeAvailable: false`; test, `PUT` (always, also archived and without a source call), reactivate, accounts (read), invite, a manual run and a self-import start answer 409 `import.source_type_unavailable`; `PUT .../accounts` stays allowed without a source call and accepts only already mapped accounts (others 400 `request.invalid`), archiving (`DELETE`) stays allowed; creating a source of that type answers 409 between disabling and the restart and 400 `import.source_type_unknown` afterwards; scheduled runs skip it (`ImportScheduleService` logs and moves on); a queued `import-run` checks the type once from one snapshot before its backup and scan waits and fails with `import.source_type_unavailable`, also after a restart with the addon disabled (a stored source never gets `import.source_type_unknown`; that code stays for creating a source with an unregistered type and the self-import PIN, PIN check and server routes, 404); `IHistorySync` checks availability before its "current" shortcut and reports `Unreachable` (the deletion run treats its items as unknown, D21); stored records and matched events stay. A deletion candidate that needs the history stays pending and its file on disk (D181). **Self-import (D181):** `GET /self-import/types` (`listSelfImportTypes`, signed in) lists the available types with that capability, an empty list hides the link and the settings tab in the WebUI, both pages opened directly explain it; the start answers 409 for a type registered at this start and always for a reserved type (`plex`), a third-party type whose addon did not load is unknown (404); a job that waited over the restart fails with `import.sign_in_expired`; `DELETE .../sessions/{session}` answers 204. Enabled again after a start without it, the addon is back only after a restart; a refused queued run does not start again by itself. `GET /import/source-types` (`listImportSourceTypes`, admin) lists only available types with addon id, label key (`types.<type>` for built-ins and reserved types, `importSources.<name>` for other addon sources) and capabilities (`watchlists`, `accountProfiles`, `selfImport`); the E2E type `test` only with `Import:TestSource` |
| Feed sources without their addon (D171, as built) | follows, entries and states of a source whose addon is not available stay; the `feed-fetch` job skips it; `followFeed` without another available source serving the type answers 409 `feature.unavailable`, the play target 409 `feature.unavailable` (the entry page shows no Play action but an explanatory empty state); entries and states stay readable and writable; the library itself follows the library type row when its type goes with the addon (non-admin followers then get 404 on every feed route of that library) |
| YouTube (D164) | links, mutes, seen ids and watched states stay; nothing is read from YouTube; the library is hidden as above. **As built (D178), from the restart on:** the operations answer 404 `addon.not_found`, the OAuth callback redirects to the account page; the addon's retention pauses and catches up; a feed job queued before the restart fails with `jobs.no_handler`; its notifications are hidden, the switch is kept; the export still holds the account rows and states; deleting a user removes all rows but revokes no token; the old rows are still checked every night. Enabled again everything is back without a new consent. Between disabling and the restart operations and jobs still call YouTube and new videos are not notified (known gap, 4.3) |
| Theme sources (D162, as built) | sources follow `IAddonAvailability` when a refresh run starts, no restart needed: from the next refresh of a movie or show a disabled addon's sources are not asked and their `ItemTheme` rows of that item are removed; local rows stay; until then the stored rows keep playing. **tvthemes (D176):** it belongs to `snugshelf.video`, so a refresh between disabling that addon and the restart removes the tvthemes row of that show; after the restart its libraries are not refreshed and the rows stay. Rows stored as `snugshelf:tvthemes` before D176 play on and take the name `snugshelf.video:tvthemes` at the next refresh of the show, without a request and without a migration. "Delete data" of `snugshelf.video` (possible only while no image ships it, 7.5) also deletes its theme rows; they come back at the next refresh |

## 10. Endpoints

- First-party addons keep their current `/api/v1` paths (for example `/youtube/...`, `/integrations/arr/...`,
  `/import/sources`, `/discover`, `/requests`): the host declares the operation, the addon answers it ("Operations of the
  host's API" below). They stay in `docs/api/openapi.json` and under `openapi:breaking`, so moving code into an addon
  changes no client.
- New endpoints of any addon live under `/api/v1/addons/<addonId>/...`. Policies come from the host's set (`api`,
  `admin`, `interactive`) and rate limits from the host's named limiters; an addon cannot define new policies.
- Problem codes are prefixed with the addon id; error texts are server-localized (VIEWS.md 9.3). Exception: in an operation
  of the host's API a first-party addon's code with an English core text `problems.<code>` stays without prefix.
- Third-party endpoints are not in the committed `openapi.json`; the server serves the OpenAPI of each loaded
  third-party addon at `GET /api/v1/addons/<addonId>/openapi.json` (admin), and the addon's semantic version is its
  compatibility promise.
- A `GET` that returns signed image URLs must answer through the contract's image result helper (ETag rule of D157
  (6)); first-party endpoints are covered by the existing table test.

**Operations of the host's API (contract 1.8.0, D177, `Server/Addons/Legacy`):** the export of `openapi.json` runs before
the first-party bundle exists, so an operation can never come from a package.

- An `ILegacyEndpoints` of the host names its addon and operations and maps them as normal endpoints into `/api/v1`: route,
  operation id, parameters, schemas, statuses, authorization, rate limit and enriched model (`WithEnrichedModel`) stay with
  the host. The endpoint binds its body and calls `ILegacyDispatcher`, which finds the handler the addon registered with
  `HandleLegacy`. In production: `Api/YouTubeLegacyEndpoints`, the 16 operations under `/youtube` (D178), and `Api/Arr/ArrLegacyEndpoints`, the 11 operations under
  `/integrations/arr` and `arrWebhook` (D180); that webhook checks throttle, secret and size and parses the JSON in the
  host, so a wrong secret is 401 in every state of the addon.
- The handler reads the bound body through `ReadJsonAsync` (an empty body or `null` is null; invalid JSON is refused by the
  binding as for core operations). An operation declared anonymous reaches it with `CallerId` null.
- An operation nobody answers (addon disabled at the start, failed, missing or without this handler) answers 404
  `addon.not_found` or the answer the host declared for that case (a browser callback redirects). The start logs a warning
  when a loaded addon leaves one out. After a disable the handler answers until the restart, like other addon endpoints.
- `Redirect` answers 302 to a path of this server with the base path in front; a path with a character outside ASCII is an
  addon failure (percent-encode it). A problem with a text variant uses `problems.<code>.<variant>`, then `problems.<code>`.

**As built (M8 wave 1, D161 (2), (3)):**

- **Addon endpoints:** `MapGet`, `MapPost`, `MapPut`, `MapDelete` with a relative pattern (route parameters in
  braces) under `/api/v1/addons/<addonId>/`, a policy (`Api`, `Admin`, `Interactive`) and a named rate limiter (`Api`,
  `Auth`, `Media`, `Hooks`, `Search`, limits from `Http:RateLimits`). A first segment `openapi.json` or `enabled` is
  reserved for the host (those host routes also take precedence in routing); two patterns that match the same
  requests refuse the addon. The handler gets an `AddonRequest` and returns an `AddonResult`: JSON with a status,
  a bare status, 204, a problem with a local code (answered as `<addonId>.<code>`, status 400 to 599),
  `StoreLimit()` (409 `addon.store_limit`, extension `addonId`) or an image whose ETag the host computes from the
  given inputs (a hash over the addon id and the length-prefixed inputs; a matching `If-None-Match` answers 304). A
  handler that throws answers 500 `server.internal_error` with the addon id in the extension `addonId` (D173); an invalid JSON body answers
  400 `request.invalid`. Endpoints exist only after the registries are sealed and are left out of the host's
  `openapi.json`; first-party addons keep their legacy paths in it with the video/youtube first-party addon plan
  (D168 (1)). Since contract 1.3.0 a named endpoint (`Map*` overload with a trailing `name`) carries the operation id
  `<addonId>:<name>` in the addon's OpenAPI and may appear in the addon's views (5.1); a problem without `detail` gets
  the addon's `problems.<code>` translation (5.5).
- **Addon service webhook (D170 (9)):** `POST /api/v1/hooks/addon/{serviceId}` (`addonServiceWebhook`, anonymous,
  rate limit `hooks`): HTTP Basic with any user name and the service's webhook secret as password, throttled per IP like
  `/hooks/arr/{id}` (429 `auth.too_many_attempts`); an unknown service, a service without webhook secret, a wrong
  secret and a service none of whose points is available answer the same 401 `service.webhook_unauthorized`; only then
  the body is read (at most 1 MiB, else 413 `service.webhook_payload_too_large`) and handed as raw bytes with its content
  type to `HandleWebhookAsync` of the row's media manager, then of its request backend (each point the row has and that
  is available); 204, also when an addon handler fails (it raises `addon.handler_failed`). The route is in the host's
  `openapi.json`; the *arr webhook keeps `/hooks/arr/{instanceId}` as an operation of the
  host's API (D180), and this route stays without effect for *arr services.
- **`GET /api/v1/addons`** (`listAddons`, admin): `{ restartAllowed, restartPending, addons[] }`; per addon id,
  version, status, reason, enabled, `restartPending`, names, publisher, license, source, contributes, contract range,
  CSP sources, engines and meters. An addon that is not loaded shows the manifest data when its folder is readable;
  meters only for loaded addons.
- **`PUT /api/v1/addons/{id}/enabled`** (`setAddonEnabled`, admin, body `{ enabled }`): 200 with the addon view;
  takes effect at the next start; audit `AddonEnabled` or `AddonDisabled`, the same value again writes no audit;
  404 `addon.not_found` for an unknown id (the id in the extension `addonId`).
- **`GET /api/v1/addons/{id}/openapi.json`** (`getAddonOpenApi`, admin): OpenAPI 3.1.1 built from the addon's endpoint
  descriptors with the host's JSON options, paths from the server root, `x-snugshelf-policy` and
  `x-snugshelf-rate-limit` per operation, `operationId` `<addonId>:<name>` only for named endpoints, a `default` response when the addon declared none; 404
  `addon.not_found` for an unknown or not loaded addon (extension `addonId`).
- **`POST /api/v1/admin/restart`** (`restartServer`, admin, rate limit `auth`, body `{ password }`): checks in this
  order: password present (400), `Server:AllowRestart` (409 `feature.unavailable`), the caller still an active admin
  (401 `auth.token_revoked`) and the password (403 `auth.invalid_credentials`, throttled with 429
  `auth.too_many_attempts`), no running `backup` job (409
  `server.busy`); then audit `ServerRestarted`, 202, and after the response an ordered stop with exit code 0. The
  container's restart policy starts the server again (DEPLOYMENT.md "Restart policy").

**As built (D174, plan `2026-12-23-m8-addon-install`; all admin, under `/api/v1/addons`, tag `Addons`):**

- **Reserved first segments** of addon endpoint patterns: `openapi.json`, `enabled`, `update`, `confirm`, `removal`,
  `delete-data` (the host routes below an addon id run ahead of the addon endpoints). The host routes `install`,
  `update-check`, `repositories` and `keys` sit directly under `/addons`, beside the addon ids (an addon id always
  contains a dot).
- **`GET /addons`** (`listAddons`) adds per addon `trust` (`signed`/`unsigned`), `keyFingerprint`, `pendingVersion`,
  `pendingTrust`, `pendingAwaitingConfirmation` (the pending version waits for `confirm`: unsigned and not confirmed,
  or its key is no longer trusted; developer decision 2026-12-24, so a client offers "confirm" only then),
  `removePending` and `update` (`{ version, repositoryId }` or null); `status` also `installed` and
  `awaitingConfirmation`. `restartPending` per addon: `Enabled` differs from this start, status `installed`, a pending
  removal, or a confirmed pending version of an enabled addon; the list's `restartPending` is any of them. Since D175
  also `firstParty` (required bool, true for `snugshelf.*`); the WebUI shows such an addon with the marker "Built-in"
  / "Eingebaut" and without remove, undo and confirm, "Delete data" only when retired (4.3). For a `snugshelf.*`
  row `removeAddon`, `undoAddonRemoval`, `confirmAddon` and `deleteAddonData` (except retired) answer 409
  `addon.first_party`.
- **`POST install/inspect`** (`inspectAddonPackage`): `{ url, sha256 }` or `{ repositoryId, addonId, version }`, 200
  with the inspection (7.3 (6)); refusals of 7.2 and 7.3.
- **`POST install`** (`installAddon`, rate limit `auth`): `{ token, confirmUnsigned, password }`, 200 `AddonCommitted`;
  400 without `token` (site key `addon_token_required`), the password answers of section 8, then 7.3 (7).
- **`POST {id}/update`** (`inspectAddonUpdate`): the inspection of the found update (7.4).
- **`POST {id}/confirm`** (`confirmAddon`, rate limit `auth`, `{ password }`): 200 `AddonConfirmed` (`addonId`,
  `installedVersion`, `pendingVersion`, `lostFingerprint`); 404 `addon.not_found`, 409 `addon.not_awaiting_confirmation`,
  409 `addon.busy`.
- **`DELETE {id}`** (`removeAddon`) and **`DELETE {id}/removal`** (`undoAddonRemoval`): 200 with the addon view (4.3).
- **`POST {id}/delete-data`** (`deleteAddonData`, rate limit `auth`, `{ password }`): 202 with the job id (4.3).
- **`POST update-check`** (`checkAddonUpdates`): 202 with the job id of `addon-update-check` (the queued one when it
  exists).
- **Repositories:** `GET repositories` (`listAddonRepositories`), `POST repositories` (`addAddonRepository`, 201),
  `DELETE repositories/{id}` (`removeAddonRepository`, 204), `GET repositories/{id}/addons`
  (`listAddonRepositoryEntries`); 7.2.
- **Keys:** `GET keys` (`listAddonKeys`), `POST keys` (`trustAddonKey`, rate limit `auth`,
  `{ publicKey, name, password }`, 201; 400 `addon.key_invalid` also for a name above 200 characters, 409
  `addon.key_exists`), `DELETE keys/{fingerprint}` (`untrustAddonKey`, 204, any case of the hex; 404
  `addon.key_not_found`).
- Every refusal names the addon id in the extension `addonId` where an id is in the route (D173); problem texts of the
  `addon.*` codes and their site keys are in `Localization/Texts/<lang>/problems.addons.json`, `addon.data_deleted` in
  `problems.requests.json`.

## 11. Required tests (for the M8 plans)

- Loader: contract range, server version, license, signature states, store schema higher and lower, `Configure`
  exception, collision of type name, route and key: each refuses exactly that addon and the server starts.
- Load context: two addons with conflicting versions of the same library both work (spike, then a test).
- Disabled addon: every row of 9.2 as a host-level test with the first-party addon disabled.
- Store: purge, merge per policy, user deletion and export of every scope; limit; upgrade step; restore with a missing
  addon.
- Install: hash mismatch, bad signature, untrusted key, zip slip entry, oversize, interrupted extraction, rollback after
  a failing start.
- Transactions: an addon participant that throws rolls the purge back and names the addon.
- View document model (contract 1.2.0, D163, `Addons.Abstractions.Tests/Views`, `BaselineTests`): the VIEWS.md 8.4
  examples round trip, every action type keeps its discriminator, binding path rules (8 segments accepted, 9, `a-b` and
  empty refused), unknown props preserved, `decorative` round trip; contract 1.2.0 equals the assembly version.
- Theme sources (D162, as built in `IntegrationTests/Addons/ThemeSourceTests`, `LoaderContributionTests`,
  `Addons.Abstractions.Tests/BaselineTests`): contract 1.1.0 equals the assembly version; a theme source registered
  without `themeSources` in the manifest refuses the addon; the `Fixtures.Full` source serves a movie and a show whose
  candidate is downloaded and selectable; a throwing source keeps its rows and the refresh succeeds; a disabled addon's
  rows are gone after the next refresh; a 100-character addon id with a 64-character name fits `SourceName`.
- First-party addons: the existing test suites keep passing through the contract only (architecture test: no
  first-party addon project references `Snugshelf.Data` or `SnugshelfDbContext`).
- Library types, views and notifications (D168, as built): `Addons.Abstractions.Tests` (name and engine rules, parse
  result round trips, `BaselineTests` 1.3.0); `IntegrationTests/Addons/LoaderContributionTests` (every refusal of
  section 3 names the colliding name and owner), `LibraryFixtureLoadTests` (`Fixtures.Library` next to
  `Fixtures.Old`), `LibraryTypeTests` (scan of the books fixture, invalid chain, `shelf_color_invalid`,
  `listLibraryTypes`), `LibraryTypeUnavailableTests` (the 9.2 rows), `AddonViewTests` (slots, tabs, routes, navigation,
  settings, URL guard, runtime disable, 500 with the addon id in `addonId`, the 5 s limit), `AddonNotificationTests`,
  `AddonProblemTextTests`, `Kinds/RegistryStartTests` (exit code 79), `Core.Tests/Items/Kinds/LibraryTypeRegistryTests`
  (access before the freeze throws),
  Problem texts (D173): `AddonProblemDetailTests` (default and site texts by locale and header, the id in `addonId`),
  `AddonStoreHostTests` (`addonId` of `addon.store_limit` and `addon.failed`), `AddonViewTests` (`addonId` of an addon
  document's 500),
  `Libraries/LibrarySettingsFieldErrorTests` (an addon `SettingsProblem.Field` in `errors["settings.<key>"]` with the
  addon's translation, a built-in field with the `item.setting_invalid` default), `FeedSourceTests` (`addonCode`),
  `Database/WiderAddonKeysTests`; golden views of every built-in route in all four catalogues
  (`Views/Golden/GoldenViewTests`); `ArchitectureTests/RegistrySourceScans` (no `IEnumerable<ILibraryTypeHandler>`,
  no `NotificationKinds.Core` outside the registries, each with a negative control).
- Metadata and catalogue providers (D169, D179, as built): `ArchitectureTests/MetadataProviderMentions` (TMDB, NFO and
  AniList are named only in a grouped file list, with a negative control); `Addons/TmdbNfoUpgrade` (upgrade, rollback, upgrade
  again), `Addons/TmdbNfoUnavailable` (each addon and both off, and the time until the restart), `Addons/Loading/ReservedProviderTests`;
  `Addons.Abstractions.Tests/Providers/ProviderContractTests` (id,
  key, name and image key rules, exactly one image source, documented defaults, a 1.3 type without default providers)
  and `BaselineTests` 1.4.0; `Core.Tests/Items/Kinds/MetadataProviderRegistryTests` and
  `Core.Tests/Catalogue/CatalogueProviderRegistryTests` (access before the freeze throws, effective list, identity
  keys, default ordering, core key canonicalization, item catalogue id); `IntegrationTests/Addons/ProviderLoaderTests`
  (each refusal names id and owner, one id for both points loads, an unknown key owner refuses the provider and one
  naming it at the freeze while the addon stays loaded, a key owner may name a built-in, a later addon or a catalogue
  provider), `ProviderRegistryTests` (order, inactive and
  disabled providers absent, dropped defaults, default ordering independent of activity), `MetadataProviderTests` (the
  `bookdb` refresh, list order and fill rule with `fullmeta`, locked fields, throwing, outage and late providers, the
  file-reading `fullfiles` filling show, season and episode from sidecars with ids replacing stored ones and failing
  alone, no
  call inside the refresh transaction, `noProvider` and 409 `metadata.no_provider`, local paths outside the library
  refused, photo cache per provider), `Libraries/MetadataProviderSettingsTests`
  (`listMetadataProviders`, `defaultMetadataProviders`, settings checks, refresh and rematch impact, stored values of a
  missing provider kept), `Images/ProviderImageRouteTests` (ETag, 304, headers, 401, 404, 502 for a failure and an SVG),
  `Catalogue/CatalogueProviderTests` (`listDiscoverLists` with labels and the legacy triple, `bookdb` lists, titles,
  details, wishes, person titles and similar, provider groups, the Stoebern tab, the 9.2 row with 409),
  `Notifications/EpisodeAirCheckTests` (`bookdb` dedupe key and payload), `Server.Tests/Addons/CatalogueErrorCodeTests`;
  golden catalogue views (`Views/Golden/Fixtures/Catalogue`); WebUI `web/tests/provider-literals.test.ts` (no
  hard-coded provider, list or ordering, with a negative control).
- Request backends and media managers (D170, as built): `ArchitectureTests/ManagerMentions` (since D180: *arr names outside the addon
  only in a grouped file list, with a negative control); `Addons.Abstractions.Tests/Services/ServiceContractTests` (kind, key, action
  kind, audit detail name and failure code rules, documented defaults, a 1.4 addon without the new points) and
  `BaselineTests` 1.5.0; `Core.Tests/Integrations/Registries/ServicePointRegistryTests`; `IntegrationTests/Addons/ServiceLoaderTests`
  (each refusal names kind and point, the same kind in two addons), `ServiceRegistryTests` (order, frozen access,
  disabled addon absent, throwing, slow and invalid-key fakes unavailable with one notice, built-ins never raise it),
  `AddonServicesTests` (isolation, points, change protocol per point, webhook secret once, default targets across
  services), `AddonWebhookTests` (refusals identical, throttle, 413, handler failure, debounced partial scan),
  `RequestBackendTests` and `MediaManagerTests` (the `bookshop` and `vault` flows end to end), `ServiceUnavailableTests`
  (the 9.2 rows with `Fixtures.Full` disabled, points cleared for a kind no longer registered); `Cleanup/ManagerUnavailableStepTests`,
  `Cleanup/ArrDelete/DeleteViaManagerAvailabilityTests`, `Cleanup.Tests/Rules/ManagerAvailabilityTests`,
  `Cleanup.Tests/ArrDelete/DeleteViaManagerUnitTests`; `Migrations/ManagerEntryKeysMigrationTests` (both providers);
  `Requests/HoldingQueriesTests`; `Integrations.Tests/HoldingsSyncTests`, `ManagerScanDebouncerTests`, `RequestAdvancedFieldsTests`; the existing *arr suites unchanged in
  behaviour (expectations changed on purpose: D170).
- Import and feed sources (D171, as built): `ArchitectureTests/PlexMentions` (since D181: Plex names outside the addon only in
  a grouped file list, with a negative control), `ManagerMentions`;
  `Addons.Abstractions.Tests/Imports/ImportContractTests` and `Feeds/FeedContractTests` (rule boundaries, documented
  defaults, a 1.5 addon without the new points) and `BaselineTests` 1.6.0; `Core.Tests/Import/Registry/ImportSourceRegistryTests`,
  `Core.Tests/Feeds/FeedSourceRegistryTests`, `FeedFetchJobParametersTests`; `Import.Tests/Registries/ImportSourceMappingTests`,
  `ContractImportSourceAdapterTests`; `Integrations.Tests/Feeds/FeedFetchRulesTests`; `Server.Tests/FeedSettingsValidationTests`;
  `IntegrationTests/Addons/ImportFeedLoaderTests` (each refusal names name and point), `ImportRegistryTests` and
  `FeedRegistryTests` (order, frozen access, disabled addon absent, throwing, slow and invalid-value fakes mapped with
  one notice, built-ins never raise it), `UserSecretTests`, `ImportSourceTests` (`fullimport` end to end: run, watchlist
  wish with the `bookdb` catalogue id, invitation preset, history sync, self-import through the encoded type),
  `FeedSourceTests` (`fullfeed` end to end), `ImportFeedUnavailableTests` (both 9.2 rows with `Fixtures.Full` disabled);
  `Import/ImportSourcesTests`, `SourceTypeUnavailableTests`, `SelfImportAddonTypeTests`; `Feeds/FeedFollowTests`,
  `FeedFetchTests`, `FeedUserDataTests`; `Views/FeedViewTests` (golden files in all four catalogues);
  `Migrations/ImportSourceTypeMigrationTests` (both providers); the existing Plex and import suites unchanged in
  behaviour (expectations changed on purpose: D171).
- Installation and updates (D174, as built): `Server.Tests/Addons/Packages` (`AddonPackageReaderTests`: every
  extraction refusal, limits counted while streaming; `AddonContentDigestTests`: the golden digest of 7.3, zip, staged
  and folder digest equal, root versus nested `signature.json`; `AddonSignatureTests`: the RFC 8032 key 1 fingerprint,
  signed, untrusted key, none, flipped byte and bit, malformed), `Addons/Downloads` (the SSRF matrix with the index host
  rule, scheme, redirects, size limits through a fake address check and HTTP handler), `Addons/Settings/MaxPackageSettingTests`,
  `Data.Tests/JobLockKeysTests` (rank 15), `Core.Tests/Addons/AddonInstallContractsTests`;
  `IntegrationTests/Migrations/AddonInstallationMigrationTests` (both providers: existing rows confirmed, a new row
  keeps `false`, `awaiting-confirmation` round trip); `Addons/Install` (`InspectRefusalTests` with code and reason key
  per refusal and no folder left, `InstallCommitTests` for every version rule branch, unsigned confirmation, expiry,
  eviction, both locks, failed writes and the interrupted install, `ConfirmTests`); `Addons/Startup/PreLoadTests`
  (volume packages, staging, removals, stale folders); `Addons/Loading` (`SignatureCheckTests`, `PendingVersionTests`
  for every rollback branch, `MissingStateTests`); `Addons/Repositories` (index schema, repository and key services,
  update check and timer); `Addons/DataDeletion` (checks and the job's exact rows on both providers);
  `Requests/AddonDataDeletedTests`; `Backup/AddonBackupTests`, `Backup/BackupArchiveTests`; `Addons/Api` (every
  endpoint with its refusals, password order, audits, the non-admin 403); WebUI `web/e2e/addons.spec.ts` and
  `addons-install.spec.ts` against `page.route` stubs (the real install path is covered by the host tests).
- **First-party bundle as built (D175):** `Server.Tests/Addons/Packages` (`AddonPackageSignerTests`,
  `AddonsCommandTests`); `Server.Tests/Addons/FirstParty` (`FirstPartyBundleTests`, `FirstPartyBundleStartupTests`:
  bundle states, exit code 78, skipped files); `IntegrationTests/Addons/Install/FirstPartyInstallTests` (version rule,
  trust split, refusals from volume, URL and repository); `IntegrationTests/Addons/FirstParty` (both providers,
  `FirstPartyHost`: `FirstPartyVersionTests`, `FirstPartyRepairTests`, `FirstPartyFailureTests`,
  `FirstPartySeparationTests`); `Addons/Api/FirstPartyApiTests`; `Addons/DataDeletion/FirstPartyDataDeletionTests`;
  `Backup/AddonBackupTests`; fixture `tests/Snugshelf.Addons.Fixtures.FirstParty`; WebUI vitest and
  `web/e2e/addons.spec.ts`; build `tools/verify/first-party-pack.test.mjs`, `ci-rules.test.mjs`,
  `dockerfile-cache.test.mjs`.
- `snugshelf.arr` (D180, as built): `Addons.Arr.Tests` (client, budget on a fake clock, ownership, dates, sender,
  operations); `IntegrationTests/Arr` over HTTP and stored data only, with `Recorded/` (every request to Sonarr and Radarr
  of the write scenarios equal to the ones recorded from the built-in code); `Cleanup/ArrDelete`; `Addons/ArrUpgrade`
  (upgrade, rollback, upgrade again, "Delete data" after a rollback); `Addons/ArrUnavailable` (the 9.2 rows, off by hand and
  by a failed load, both providers); `Benchmarks/HeldTitlesBenchmark`.
- `snugshelf.plex` (D181, as built): `Addons.Plex.Tests` (client, budget on a fake clock, values, history, accounts,
  self-import); `IntegrationTests/Import/Plex` over HTTP and stored data only, with `Recorded/` (every request to Plex and
  plex.tv equal to the ones recorded from the built-in code), `PlexBadEntriesTests`, `PlexTokenFailureTests`;
  `Addons/PlexUpgrade` (upgrade, rollback, restore, "Delete data"); `Addons/PlexUnavailable` (the 9.2 row and the deletion
  safety); `Addons/FirstPartyData/PlexDataCopyTests`; `ArchitectureTests/FirstPartyAddonReferences` (every first-party addon
  project, project file and lock file); `Benchmarks/PlexImportBenchmark`.
