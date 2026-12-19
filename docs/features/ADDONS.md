# Addons

> Status: 2026-12-14, binding for every M8 plan (decision D159, [OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md)).
> Companion: [VIEWS.md](VIEWS.md) (the view description addons contribute to). Target design: the code follows it in
> the M8 plans "Addon contract and loader", "Addon installation and updates" and "Neutral core tables and first-party
> addons" (ROADMAP M8). **Built (M8 wave 1, D161):** the contract (2.1), the host registries (3), manifest and loading
> (4.1, 4.2), enable and disable (4.3), the addon store (6.2) and the endpoints with the admin API and the restart
> (10); sections marked "as built" describe the code. Installation (7), the extension points of 1.1 and 9.2, views,
> forms and translations (5) follow in the later plans.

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
| Library type | type name, item kinds and hierarchy, path parser, identity impact, settings form and validation, content kind for media managers, playback engine per leaf kind, views of its items and libraries | movies, shows, clips (video), youtube |
| Metadata provider | match and refresh of items of given kinds, images, people, collections, age ratings | TMDB, NFO |
| Catalogue provider | titles outside the libraries: Discover lists, title details, trailers, person titles, catalogue ids for requests, watchlist wishes and recommendations | TMDB (plus the AniList season list) |
| Request backend | sends approved requests, reports state and holdings (D146, D148) | Sonarr/Radarr |
| Media manager | ownership of files by path, unmonitor, file deletion through the manager, a "monitored" rule condition, webhook (D12, D20, D145) | Sonarr/Radarr |
| Import source | `IWatchHistorySource` (D22, D40, D90, D91) and the self-import flow | Plex |
| Notification transport | delivery of notification box entries over another transport (mail, push) | none yet; the box itself is core |
| Feed source | external channels with entries users follow and watch through an embedded engine (D155 (i)); YouTube reads live from each user's linked account instead (D164) and uses no feed-source rows | none yet (podcasts later) |
| Theme source | theme music candidates (URL, ISO 639-1 language or unknown, audio media type) for a movie or show; the host downloads, filters by language and selects per user (contract 1.1.0, D162; amends D155 (c): addon sources may serve movies) | tvthemes (built-in source `snugshelf:tvthemes`, shows only, first in order) |

Per addon, beside its extension points: views and sections (section 5), settings forms, translations, jobs and
timers, home hubs, notification kinds, D63 steps, purge, merge, user deletion and export handling of its data, client
event types, security audit kinds, CSP sources, endpoints, health and metrics (section 3).

### 1.2 Later extension points

Not part of M8, named so the contract leaves room: deletion actions beyond the media manager, rule conditions beyond
"monitored", external sources, subtitle providers, auth (OIDC), scrobbling, home blocks as a kind of their own, Live TV
sources, metadata export.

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
  `IHttpClientFactory` and HealthChecks are not exposed. `INotificationPublisher`, addon translations and the item
  writer for library types come with the first-party addons plan (D161 (7)). Local names (job, timer, lock, event,
  audit kind, setting, hub, health check, meter, client name, notice code) match `^[a-z0-9][a-z0-9-]{0,63}$`; the host
  prefixes them with the addon id. One namespace per folder: `Building`, `Jobs`, `Events`, `Store`, `Settings`,
  `Security`, `Http`, `Items`, `Lifecycle`, `Health`, `Themes` (1.1.0), plus `Views` (1.2.0) of the server views plan.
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
- Layout (D160): the namespace `Snugshelf.Addons.Abstractions.Views` holds the document model of VIEWS.md and is owned
  by the server views code (contract 1.2.0, D163); the rest of the assembly is the addon contract. The assembly carries its own version
  (1.0.0 at the start) and requests Microsoft.Extensions at the baseline 10.0.0 (section 4.2), checked by
  `Snugshelf.Addons.Abstractions.Tests`; an architecture test keeps EF Core, ASP.NET Core, the providers and every
  `Snugshelf.*` project out of it.
- **Compatibility:** an addon names the contract range it was built against (`>=1.3 <2`). The server provides one
  contract version; an addon outside the range is not loaded (section 4.2). Minor versions only add; a major version
  is a break and the server supports the previous major for at least 12 months (like the view format, VIEWS.md 7.1).

### 2.2 Neutral terms in core contracts

The core names no type, provider or source. The current exceptions are replaced in the refactor plan:

| Today | Target |
|---|---|
| `ItemKind` enum (`Movie`, `Show`, `Season`, `Episode`, `Clip`) | item kinds as strings registered by library types (`movie`, `show`, `season`, `episode`, `clip` by the video addon), each with a neutral **role** from the fixed core list `standalone`, `series`, `series-group`, `series-entry` (container = `series` and `series-group`, playable = `standalone` and `series-entry`, top level = `standalone` and `series`), the **flags** `progress`, `listed` and `filler-capable`, and a **content kind** (`movie`, `series` or none); core features decide by role, flag and content kind, never by kind name (D165) |
| `LibraryTypeNames` constants | names registered by library types; gates are capability checks over the type's kinds (D165), for example "has a kind with role `series`" or "has a `filler-capable` kind" |
| `ILibraryTypeHandler.ArrKind` and `arrKind` on library views | `ContentKind` (`movie`, `series`, or none) per library type; media managers declare which content kinds they serve; built (D167): `LibraryContentKinds.Of` derives the content kind from the type's top-level kinds, only the *arr code maps `movie` to Radarr and `series` to Sonarr (`ArrKinds`), `arrKind` on library views stays in the API, derived through that mapping |
| `ArrKind` in core entities | the media manager's own kind string in its service row (section 6.3); built (D167): `ExternalService.Kind` `sonarr`/`radarr`, `ArrKind` stays a C# enum of the *arr code only |
| `NotificationKinds.YouTubeVideo` | notification kinds registered by addons (`snugshelf.youtube:video`); core kinds stay (`recommendation`, `request-available`, `episode-on-shelf`, `episode-aired`) |
| TMDB ids as identity of Discover titles (`WatchlistWish`, `MediaRequest`, `Recommendation`, `UserNotification` targets, `ArrLibraryEntry`) | catalogue ids: provider id plus id (`tmdb`, `12345`), API `catalogueId` `tmdb:12345`; built (D166; holdings D167: `ExternalHoldingCatalogueId` rows `tmdb` and `tvdb` per `ExternalHolding`) |
| `CollectionKind.Tmdb` | `CollectionKind.Provider` with the provider id (built, D166; NFO sets carry no provider id) |
| `Person.TmdbId`, `Person.DiscoverSeenAt` | `Person.ProviderId` plus `Person.ProviderKey`, `Person.CatalogueSeenAt` (built, D166) |
| `AddedAtSource.Arr`, `AddedAtSource.Nfo` | `AddedAtSource.Provider` plus the providing addon id (built, D166: `AddedAtProvider` `snugshelf.arr`, `snugshelf.nfo`) |
| `CleanupAction.DeleteViaArr`, condition `inArrMonitored`, `ArrUnmonitorKind` | `DeleteViaManager` and condition `managerMonitored` from the media manager extension point; unmonitor kinds as the manager's action kind strings in `ExternalPendingAction`; the API keeps today's values for the *arr addon; built in C# (D167): `CleanupAction.DeleteViaManager` and `CleanupConditionFields.ManagerMonitored`, while the API value (`deleteViaArr`), the stored value and audit and notice texts (`DeleteViaArr`) and the field name `inArrMonitored` stay until the arr addon registers them; `ExternalPendingAction.ActionKind` `unmonitor-movie`, `-episode`, `-season`, `-series` |
| `SecurityAuditKind.ArrWebhookSecretIssued` | the *arr addon's audit kind `snugshelf.arr:webhook-secret-issued` |
| lock key `arr-request:{kind}:{tmdbId}` | `request-send:{serviceId}:{catalogueId}` in the core request workflow; built (D167): `request-send` (rank 34) plus `request-title:{kind}:{catalogueId}` (rank 33) for the duplicate check across services |
| job kinds `youtube-feeds`, `anime-mapping` | addon job kinds `snugshelf.youtube:feeds`, `snugshelf.tmdb:anime-mapping` |
| `SecurityAuditKind.YouTubeAccountLinked`, `YouTubeAccountRelinked`, `YouTubeAccountUnlinked`, lock key `youtube-account:{userId}` (D164) | the YouTube addon's audit kinds `snugshelf.youtube:account-linked`, `...-relinked`, `...-unlinked` and its own lock key |

`FeedSource`, `FeedFollow` and `FeedEntry` (section 6.3) lose their YouTube rows with D164: YouTube stores no
channels, follows or videos any more; the tables stay the target for feed sources that need stored entries (podcasts).
| `RequestBecameAvailable.TmdbId` | catalogue id (built, D166) |
| `IArrClient`, `ArrOwnershipResolver`, `ArrPaths`, `ArrLibraryRules` in `Snugshelf.Core` | move into the *arr addon behind the media manager and request backend interfaces of the contract |

`ItemKind` as strings is a data-only migration of `Item.Kind` (lowercased values, no schema change, both providers); the API keeps today's values, so
`/api/v1` answers do not change.

## 3. Host registries

An addon contributes to host registries only through the builder. Every contributed key is namespaced with the addon
id (`snugshelf.youtube:...`), so two addons cannot collide; a library type name, route prefix or root navigation key
that another enabled addon already registered refuses the later addon at load (first-party first, then by addon id).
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
| D63 steps | housekeeping, restore follow-up and start-up steps | start-up steps only in the new slot `StartupSlots.Addons`, after the module slots 11 and 12 and before step 13 (setup); inside it by addon id, then step name |
| Home hubs | `IHomeHub` on `IItemQuery` | order values from the addon band 100..199 |
| Health and metrics | readiness contribution (never blocks the server's readiness, shows as degraded) and meters prefixed with the addon id | |

**As built (M8 wave 1, D161 (4)).** The builder has one method group per row. The host validates every registration
after `Configure` returns and commits the addon to the registries only when every check passed (section 4.2); the
registries are sealed before start step 15, so nothing changes while the server runs. Because every name carries the
addon id, a collision can only happen inside one addon (registered twice refuses it); library types, routes and root
navigation keys are not registered in wave 1.

| Registry | As built |
|---|---|
| Jobs | `AddJob<THandler>(name)`, kind `<addonId>:<name>` (`Job.Kind` up to 200 characters); the job context accepts integer counters only for `Job.Result`; `AddonJobFailedException` ends the job with code `<addonId>.<code>` |
| Timers | `AddTimer<THandler>(name, interval)`, interval 1 minute to 24 hours, one host loop per timer on the injected `TimeProvider` from start step 15 (first run one interval after the start, after a clock jump one run, no catching up); no cron |
| Locks | `AddLock(name, rank)` with rank 100..199; key `addon:<rank>:<addonId>:<name>[:<suffix>]`, `JobLockKeys.Rank` reads the rank from the key, `InProcessJobLock` refuses an `addon:` key whose name and rank are not registered |
| Client events | `AddClientEvent(name, rule)` over `AddonSubscriber(UserId, IsAdmin)` and the JSON payload; the loader calls every rule once with an empty payload and refuses the addon when it throws; at runtime a throwing rule counts as false; an unknown type stays invisible |
| Domain events | `OnItemPurged` (once per committed purge batch), `OnLibraryDeleted` (after the final `library-delete` batch), `OnUserDeleted` (after the deletion's commit), `OnItemIdentityChanged`; delivered one after another through a queue, each handler in its own scope; deliveries still queued at shutdown are dropped |
| Security audit kinds | `AddAuditKind(name)`, stored as `<addonId>:<name>` (at most 200 characters); written only through `IAddonAudit` |
| Settings | `AddSetting<T>(name, default, validate)` with `T` one of string, bool, int, long, double, `TimeSpan`; read from the section `Addons:<addonId>` of `settings.json` and `SNUGSHELF__Addons__<addonId>__<name>` (also `_FILE`); the validator also checks the default; an invalid value refuses only this addon. Shells cannot export the dotted names, so the env form works through container env or `_FILE` only. Forms come with wave 3 |
| CSP sources | `AddCspSource(directive, host)` for `frame-src`, `img-src`, `media-src`, `connect-src`, host syntax only (optional `*.` and port, no scheme or path); validated and listed in `GET /addons`, not yet applied (applied with the addon pages of the WebUI rebuild) |
| Export parts | the user's `user` and `user-item` store rows appear under the export key `addons` (scope `full`) as `{ "<addonId>": { "user": {...}, "userItem": [...], "<part>": ... } }`; `AddExportPart<T>()` adds a part, `user` and `userItem` are reserved part names; secrets never appear |
| User deletion, purge, merge | store rows follow section 6.2; `OnStoreUserDeleted`, `OnStoreItemPurge`, `OnStoreItemMerge` run inside the core transaction with a store bound to it (user deletion step order 41, after the store rows went in order 40); `SetMergePolicy(prefix, policy)` per key prefix |
| D63 steps | housekeeping: one host step `addons` (order 1000) runs one batch of one addon step per call inside a savepoint, a failing step is rolled back to the savepoint, reported and skipped, and the run fails at its end; restore follow-up: in start step 9 (section 6.2); start-up: one host step in `StartupSlots.Addons` (20) runs the addon steps by addon id then step name, a failing step is logged, raises a notice and the start continues |
| Home hubs | `AddHomeHub<T>(name, order, titles)`, order 100..199, title per language with `en` required; one host hub (order 100) asks every addon hub in order, keys `<addonId>:<name>`, title from `Accept-Language` (`en`, `de`, fallback `en`); the hub returns item ids, the host filters them by visibility and the request's library and trims them |
| Health and metrics | `AddHealthCheck<T>(name)`: one host check `addons` (ready tag) runs every addon check with a 2 s timeout, an exception or timeout reports degraded, never unhealthy; `AddMeter(name)` returns `<addonId>.<name>` for the addon's own `Meter`, listed in `GET /addons`; there is no metrics export |
| Endpoints | `MapGet`, `MapPost`, `MapPut`, `MapDelete` (section 10) |
| Theme sources | `AddThemeSource<T>(name)` (contract 1.1.0, D162), stored source name `<addonId>:<name>` (`ItemTheme.SourceName`, at most 200 characters); the host adapter `AddonThemeSources` implements the core `IThemeSourceProvider`: built-in `snugshelf:tvthemes` first, then addon sources by addon id and registration order. A metadata refresh run (only with `ThemeDownload` on) asks each source once per movie or show outside core transactions, inside `AddonFailureGuard` with a 10 s limit; an exception or the limit keeps the source's rows, an empty answer removes them. The host keeps per language at most one candidate whose language is `null`, the original language or a UI language and for which no local file of that language exists, downloads it (10 MiB, media type checked) to `{Paths:Cache}/themes/<sha256(source+url)[..16]>.<ext>` and selects the variant per user (D162) |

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

- `id`: reverse-DNS, lowercase, at most 100 characters; `snugshelf.*` is reserved for first-party addons.
- `license`: an SPDX id from the AGPL-compatible list (section 8); others are refused.
- `source`: where the source of exactly this version is available (AGPL-3.0 section 13; shown on About).
- `contributes` is informative for the admin UI and the repository; what counts is what `Configure` registers. A
  registration outside `contributes` refuses the addon (no hidden contributions).
- `engines`: native engines the addon's views need; the admin UI shows which clients can use them.
- **Rules as built (check "manifest valid", D161):** a JSON object; `id` matches `^[a-z0-9]+(\.[a-z0-9-]+)+$`, at most
  100 characters, equal to the `AddonState` row and the folder name, and not `snugshelf.*` for an addon loaded from
  `/config/addons`; `version` equal to `InstalledVersion`; `contract` present (range syntax in 4.2);
  `minServerVersion` a version when present; `entry.assembly` a plain file name present in the folder, `entry.type` a
  public `IAddon` with a public parameterless constructor; `names.en` present; `storeSchemaVersion` an integer of at
  least 0, default 0; `names`, `descriptions` objects of texts by language.
- **`contributes` keys:** every value is an array of strings; unknown keys refuse the addon. Checked keys: `jobs`,
  `timers`, `locks`, `clientEvents`, `auditKinds`, `settings`, `hubs`, `healthChecks`, `themeSources` (contract 1.1.0,
  D162) and `steps` (local names; steps of
  all three D63 kinds by their `Name`), `endpoints` (`"<METHOD> <pattern>"`, for example `"GET items/{id}"`) and `csp`
  (`"<directive> <host>"`, for example `"img-src images.example.org"`). Every registration under a checked key must be
  listed; the manifest may list more. `libraryTypes`, `engines` and `routes` are accepted and shown, but nothing
  registers them in wave 1. Meters, merge policies, the store upgrade, export parts, domain event subscriptions and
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
  backup.
- **Load source in M8 wave 1 (D160):** an addon with an `AddonState` row loads from `/config/addons/<id>/<version>/`
  (the extracted layout of section 7.3, `<version>` = `InstalledVersion`); a folder without a row is ignored and raises
  an admin notice. The signature state check is an interface the installation plan fills; until then a row counts as
  confirmed.
- **Loading as built (start step 8a, D161 (1)):** after the keys are loaded (secrets need them) and before the restore
  follow-up of step 9. The loader reads every `AddonState` row in id order: a disabled row becomes `disabled` (not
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
  9. the own load context resolves the entry assembly and the entry type;
  10. `Configure` without exception;
  11. setting values valid;
  12. contributions valid (section 3 rules, `contributes` of 4.1);
  13. the store upgrade (6.2);
  14. pending restore follow-up steps (6.2), when the row is marked `RestorePending`.

  Registrations collect in a staging registry and reach the host registries only after the last check; a failure
  discards them, disposes the addon's service provider and unloads its load context. A failed addon gets
  `Status = failed`, the readable `Reason` and the admin notice `addon.load_failed` (severity Error, scope = addon id),
  and the server starts without it. A loaded addon gets `Status = loaded` and refreshed `Names`, `Publisher`,
  `License`. A folder below `/config/addons` without a row raises `addon.folder_without_state` (Warning, scope = folder
  name); `packages` and folders starting with `.` are skipped. At shutdown (after the jobs) timers and event
  deliveries stop, then every addon's service provider is disposed and its load context unloaded.
- **Known limit:** a load context is not collected while `System.Text.Json` caches hold addon types (the type info
  cache of `JsonSerializerOptions.Default`). Without unloading at runtime this has no effect in operation; addons
  should use their own `JsonSerializerOptions` instance.

### 4.3 Enable, disable, remove

- Every addon, first-party included, can be disabled by an admin (decision 11). Disabled addons are not loaded; their
  data stays.
- What a disabled addon means for the core is fixed per extension point in section 9.2.
- **As built:** `PUT /api/v1/addons/{id}/enabled` sets `AddonState.Enabled` for the next start (section 10); the addon
  keeps running until then, but `IAddonAvailability` no longer counts it. `GET /api/v1/addons` reports
  `restartPending` while any `Enabled` value differs from this start (a row created after the start counts when it is
  enabled).
- **Remove** deletes the package at the next start and keeps its data (store rows and neutral table rows) marked as
  belonging to a missing addon; the admin deletes the data explicitly ("Delete data", a job, security audit entry).
  Reinstalling the same id finds its data again.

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

### 5.2 Library type views

A library type owns the views of its items and libraries: it answers `item/{id}` for items of its kinds and may add
or replace library tabs. The core provides the default views (detail header, children list, actions from the
playable role, the generic grid tab); a type replaces only what it needs. Clips, movies and shows of the video addon
use exactly this mechanism, so the core views carry no video terms.

**Pre-contract seams (M8 wave 1, D163):** until wave 2 brings `IViewContributor`, the host uses three internal
interfaces in `src/Snugshelf.Server/Views/Engine/`, which wave 2 replaces with the contract:

- `IViewRoute` (`Pattern`, `BuildAsync`, optional `BuildSectionAsync`): one route of the route table (literals,
  `{name}`, `{name:guid}`, a last `{*name}`; more literals win, two routes of the same shape refuse the start).
- `IItemViewBuilder` (`CanBuild(ItemKind)`): answers `item/{id}` for its kinds; the host owns the route and dispatches
  to the first builder that accepts the kind, else to the core default (`DefaultItemViewBuilder`: header over
  `getItem`, play action when the item has a version, children list over `getItemChildren`).
- `ILibraryViewBuilder` (`CanBuild(libraryType)`): answers `library/{id}` and its sub-routes (`SubRoute`, `null` for
  the library itself; an unknown sub-route answers 404); default `DefaultLibraryViewBuilder` (a `posterGrid` over
  `listItems`, no sub-routes).

The video builders (movie, show, season, episode and clip in `Views/Kinds/Video/`, the tabbed shelf builder for movie,
show and clip libraries in `Views/Kinds/Library/`) and the YouTube library builder (`Views/Kinds/YouTube/`, with the
watched toggle over `view.actions.watched`/`unwatched`) are host builders that move into `snugshelf.video` and
`snugshelf.youtube` in wave 2. Because every core library type has a host builder, `DefaultLibraryViewBuilder` is
reached only by addon library types today and has no host test through a real library yet; a test with a fixture
addon library type belongs to wave 2.

### 5.3 Engines

An addon cannot add a native engine; it names the engine its leaf kinds play with (`video-player`, `audio-player`,
`page-reader`, `epub-reader`, `youtube-embed`). A client that lacks the engine gets the fallback of VIEWS.md 6.4; the
admin UI lists which engines an installed addon needs.

### 5.4 Settings forms

Library settings, item settings and addon settings are described as forms (VIEWS.md 4.5) and validated by the
addon's validator (the current `ISettingsValidator` pattern). Addon settings forms appear under
`admin/addons/<addonId>` and are served to admin-capable clients only; library settings forms appear in the library
editor of the same clients. Secret fields are write-only and stored through the contract's secret store (encrypted with
the server's keys like today's API keys of external services).

### 5.5 Translations

`translations/<lang>.json` holds the addon's texts by key; the server resolves them with the request language and
falls back to the addon's English text. Texts follow [sprache.md](../sprache.md); first-party addon texts are checked
by the same tests as core server texts. Addon problem codes carry the addon id as prefix.

## 6. Storage

### 6.1 Rule

Addons store data only in core structures (decision 9): items, versions, files, streams, `Item.ExtraJson`,
`Library.Settings`, the neutral tables of section 6.3 for their extension point, and the addon store. No addon ships
an EF model or a migration; the core's migrations (both providers) are the only schema changes.

### 6.2 Addon store

Core table `AddonData`: addon id, scope (`global`, `library`, `item`, `user`, `user-item`), scope ids, key (at most
200 characters), JSON value (at most 256 KiB), `UpdatedAt`, `Version`. Per addon at most `Addons:StoreLimitMiB`
(default 512) in total; a write over the limit fails with a problem the addon passes on.

- **Purge:** rows with an item scope of a purged item are deleted in the purge transaction; library scope rows with the
  library. The item and library references cascade as well (D160), so an addon store write racing a purge or merge
  never fails the job; a write for an item that is already gone fails for the addon.
- **Merge:** per key the addon declares `keep-target`, `keep-newer` or `custom` (its merge participant decides inside
  the merge transaction); default `keep-target`.
- **User deletion and export:** user-scoped rows are deleted with the user and exported in the addon's export part.
- **Schema versions:** `storeSchemaVersion` in the manifest. Stored data of a higher version than the installed addon
  refuses the addon at load (as an older image refuses a newer schema, D50); a lower version runs the addon's
  `IAddonStoreUpgrade` in one transaction before the start-up slots.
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
  `AddonResult.StoreLimit()`, 409 with the addon id in `detail`), a version mismatch `addon.store_conflict`.
  Optimistic writes: `expectedVersion` `null` writes unconditionally, a version writes only over a row with exactly
  that `Version`, `AddonStoreVersions.Absent` (-1) only creates. An invalid key or target is a programming error.
- **Secrets:** `IAddonSecrets` keeps the ciphertext in a `global` row with key `$secret:<name>`; such rows are never
  listed, exported or counted.
- **Merge as built:** `SetMergePolicy(keyPrefix, policy)` for `item` and `user-item` keys; the longest matching prefix
  wins, keys without one keep the target. The policy decides only for a key present at both items: `KeepTarget`
  (default), `KeepNewer` (later `UpdatedAt`, the target's on a tie), `Custom` (the addon's callback returns the value
  the target keeps). A key only at the source moves to the target.
- **Failures inside core transactions:** an exception of an addon callback, merge policy, export part or store upgrade
  rolls the core operation back. A synchronous request (for example a user deletion) answers 409 `addon.failed` with
  the addon id in `detail`; the jobs `item-purge` and `library-delete` fail with code `addon.failed` (the addon is named in
  the server log and the notice); the admin notice `addon.failed` is scoped to the addon id. `Job.Result` stays counters only.
- **Schema versions as built:** stored equal = nothing; stored 0 without an upgrade = the manifest version is stored;
  stored lower with an upgrade = `IAddonStoreUpgrade` runs in one transaction, then the manifest version is stored;
  stored higher than the manifest, or stored lower but above 0 without an upgrade, refuses the addon and never
  overwrites the stored version.
- **Restore follow-up as built:** start step 9 runs the restore follow-up steps of the addons loaded in step 8a inside
  its transaction and sets `AddonState.RestorePending` on every row not loaded (audit detail `restorePendingAddons`).
  At a later start the loader runs a pending addon's steps right after its load, in one transaction with clearing the
  flag, with the context of the latest `DatabaseRestored` audit entry; a failing step fails that addon's load.
  Archiving `/config/addons` in the backup comes with the installation plan.

### 6.3 Neutral core tables (target of the refactor plan; rows marked built exist)

| Today | Target | Notes |
|---|---|---|
| `ArrInstance` | `ExternalService` (addon id, kind string, name, base URL, encrypted secret, settings JSON incl. path mappings and "remove entry after delete", webhook secret hash, version) | one table for request backends and media managers; built (D167): `ExternalService` with `AddonId` (*arr `snugshelf.arr`), `Kind` (`sonarr`/`radarr`), `SecretEncrypted`, `Settings` (`ArrServiceSettings`), ids kept |
| `ArrRequestTarget` | `ExternalServiceTarget` (service, content kind, name, quality `standard`/`uhd`, default, settings JSON with profile, root folder, tags, anime fields, search on add, user tag) | quality instead of `Is4K`; built (D167): `ExternalServiceTarget` (`ServiceId`, `ContentKind`, `Quality`, `IsDefault`, `Settings` = `ArrTargetSettings`), one default per (content kind, quality) |
| `ArrLibraryEntry` | `ExternalHolding` (service, external entry key, content kind, catalogue ids, quality key, held seasons, `SyncedAt`) | D148 rules unchanged; built (D167): `ExternalHolding` (`ExternalEntryKey`, `QualityKey` as decimal text) with catalogue ids in the child table `ExternalHoldingCatalogueId` (holding, provider, key; index (provider, key)) |
| `ArrUnmonitorPending` | `ExternalPendingAction` (service, action kind string, payload JSON, library, candidate, attempts, last error) | the deletion tables keep their FK semantics; built (D167): `ExternalPendingAction` (`ActionKind`, `Payload` = `ArrUnmonitorIds`; service RESTRICT, library and candidate SET NULL) |
| `MediaRequest` *arr columns (`ArrInstanceId`, `ArrEntryId`, `QualityProfileId`, `RootFolderPath`, `Tags`) and `TmdbId`/`TvdbId` | `ServiceId`, `ExternalEntryKey`, `TargetSettings` JSON, catalogue ids | the request workflow stays core (section 9.1); catalogue ids built (D166: `CatalogueProvider`, `CatalogueKey`, `AlternateIds` with `tvdb`); *arr columns built (D167): `ServiceId`, `ExternalEntryKey`, `TargetSettings` (`ArrRequestOverrides`, `null` without overrides); `Is4K` kept |
| none (YouTube dropped its channel, follow and video tables with D164) | `FeedSource` (addon id, external id, title, thumbnail, fetch state JSON, last fetched, failed runs), `FeedFollow` (user, library, feed source), `FeedEntry` (feed source, external id, title, published, thumbnail, fetched, unavailable) | for feed sources with stored entries (podcasts later); built (D167), empty until the feed source extension point (contract 1.3.0); `FeedFollow` cascades with user, library and source and goes with the user |
| `YouTubeAccountLink` (D164) | user-scoped addon secret: wave 2 extends `IAddonSecrets` with a user scope (deleted with the user, never exported); state, reason and channel title in the addon store, user scope; Data Protection purpose `youtube-account` kept | |
| `YouTubeChannelMute`, `YouTubeSeenVideo` (D164) | addon store, user scope | |
| `YouTubeVideoState` | `FeedEntryState` keyed by (user, source kind, external id), with watched, position and updated | no entry row needed; built (D167): `FeedEntryState` (`UserId`, `SourceKind` = owning addon id, YouTube `snugshelf.youtube`, `ExternalId`), ids kept |
| `ImportSource`, `ImportSourceLibrary`, `ImportAccountMap`, `ImportSourceItem`, `ImportSourceItemKey`, `ImportRecord`, `ImportRun` | unchanged | already source-neutral: source keys are opaque text built by the source (D90, D91) |
| `WatchlistWish`, `Recommendation` (TMDB title ids) | catalogue ids | built (D166) |
| `UserNotification` | target title as catalogue id (`TargetCatalogueProvider`, `TargetCatalogueKey`, built D166), `Kind` from the registered kinds | |
| `ServerSettings.YouTubeOAuthClientId`, `YouTubeOAuthClientSecretEncrypted` | YouTube addon settings (global store, secrets) | the API key went with D164 |
| `ServerSettings.PlexClientIdentifier` | Plex addon global store | |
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

### 7.1 From the volume

The operator puts a package into `/config/addons/packages/`. At the next start the server verifies it like a
download (section 7.3) and installs it. An unsigned package from the volume installs only when the admin confirmed it
in the admin UI once (the addon shows as `waiting for confirmation` until then).

### 7.2 From the WebUI

Admins install from a package URL or from a **repository** the admin added (server setting `Addons:Repositories`, a
list of `https` URLs; there is no built-in repository and no repository URL in the code). A repository is a static
`index.json`:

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

- The admin trusts publisher keys explicitly (shown with their fingerprint); a repository's keys are offered for
  trust when it is added, never trusted silently.
- **Updates:** the job `addon-update-check` runs daily while a repository is configured and raises an admin notice for
  newer compatible versions; the admin applies an update in the WebUI, it is staged and takes effect at the next start.
  No update installs without the admin.

### 7.3 Verification and atomic install

1. Download only over `https`, at most `Addons:MaxPackageMiB` (default 100), from the request policy `admin`
   (`Admin:AllowedNetworks` applies); loopback and link-local targets are refused, private addresses only for a
   repository or URL the admin entered explicitly (SSRF rule).
2. SHA-256 must match the repository entry (or the hash the admin entered for a URL install).
3. Signature: `signature.json` holds an Ed25519 signature over the package hash and the manifest by a key the admin
   trusts. Unsigned or untrusted-key packages need the explicit admin confirmation of 7.1.
4. Extraction into a staging folder with a path check for every entry (no absolute paths, no `..`, no links), total
   size limit, then the manifest checks of 4.2.
5. Atomic switch: the staged folder is renamed to `/config/addons/<id>/<version>/` and `AddonState.PendingVersion` is
   set in one step; the next start loads it. The previous version stays until that start succeeded with the new one
   (rollback when it fails). An interrupted download or extraction leaves only a staging folder, removed by the next
   start.

## 8. Trust, security and license

- An addon runs with the server's full rights inside its process. Only admins install, update, enable or disable
  addons; the WebUI says so before every install of a third-party addon and shows publisher, license, source,
  signature state and contributions.
- Security audit kinds: `AddonInstalled`, `AddonUpdated`, `AddonEnabled`, `AddonDisabled`, `AddonRemoved`,
  `AddonDataDeleted`, `AddonPublisherTrusted`.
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
- CSP sources of an addon apply only to its own WebUI pages; the security headers of the API are unchanged.

## 9. First-party addons and the core

### 9.1 The cut

| Addon | Contributes | From today's module |
|---|---|---|
| `snugshelf.video` | library types movies, shows, clips; kinds `movie`, `show`, `season`, `episode`, `clip`; their views; anime setting | `Snugshelf.LibraryTypes.Video` |
| `snugshelf.youtube` | library type `youtube`, the per-user account link (D164), `youtube-embed` engine use, notification kind, job `youtube-feeds` | `YouTubeHandler`, `Snugshelf.Integrations/YouTube` |
| `snugshelf.tmdb` | metadata provider and catalogue provider (Discover lists, title details, trailers, person titles, TMDB collections, the AniList current season list with its mapping job) | `Snugshelf.Metadata` (TMDB, Discover, anime) |
| `snugshelf.nfo` | metadata provider from NFO files | `Snugshelf.Metadata` (NFO) |
| `snugshelf.arr` | request backend and media manager for Sonarr and Radarr (ownership, unmonitor, deletion, `inArrMonitored`, webhook, path mappings, library sync) | `Snugshelf.Integrations` (*arr), *arr parts of `Snugshelf.Cleanup` |
| `snugshelf.plex` | import source and self-import | `Snugshelf.Import/Plex` |

**Core:** users, auth, devices, libraries and folders, items, versions, files, streams, scanning (calls the library
type), image cache, items API, hard deletion and merge, age ratings, playback and transcoding, sessions, Live TV,
deletion rules engine with direct deletion and trash, jobs and timers, collections (manual, smart), playlists,
watchlist, history, request workflow (rights, quotas, approval, states), reviews, recommendations and the report and
block functions, the notification box, home and views, backup and restore, the addon loader. `Snugshelf.Metadata`
keeps the items API, hard deletion and age rating as core; its TMDB, NFO, Discover and anime parts move into addons.

### 9.2 While an addon is disabled or missing

| Feature | Behaviour |
|---|---|
| Libraries of a disabled library type | stay, are not scanned or refreshed, are hidden from non-admins; admins see them marked "addon disabled"; items, history and states stay |
| Deletion rules on such libraries | armed rules go to DryRun with an admin notice (pattern of D145 (4)) |
| Deletion through a media manager (`DeleteViaArr`) | armed rules that need the manager go to DryRun with notice `cleanup.rule.manager_unavailable`; never a fallback to direct deletion (D12); the rule condition "monitored" counts as unknown, so rules with it do not match |
| Requests without a request backend | creating is refused with 409 `feature.unavailable`; open requests stay and show their last state |
| Discover, requests, recommendations of Discover titles, person titles, TMDB collections without a catalogue provider | off: their views and navigation entries are absent, their operations answer 409 `feature.unavailable`; stored wishes, requests and recommendations stay |
| Metadata without any provider | items keep their metadata; refresh and match report "no provider" |
| Live TV fillers | Live TV asks the capability "filler-capable kinds"; without the video addon no kind is filler-capable: channels run without fillers and an admin notice names them |
| Import without its source | archived sources stay archived; runs are refused; matched events stay (D44) |
| YouTube (D164) | links, mutes, seen ids and watched states stay; nothing is read from YouTube; the library is hidden as above |
| Theme sources (D162, as built) | sources follow `IAddonAvailability` when a refresh run starts, no restart needed: from the next refresh of a movie or show a disabled addon's sources are not asked and their `ItemTheme` rows of that item are removed; local and `snugshelf:tvthemes` rows stay; until then the stored rows keep playing |

## 10. Endpoints

- First-party addons keep their current `/api/v1` paths (for example `/youtube/...`, `/integrations/arr/...`,
  `/import/sources`, `/discover`, `/requests`), registered from the addon; they stay in `docs/api/openapi.json` and
  under `openapi:breaking`, so moving code into an addon changes no client.
- New endpoints of any addon live under `/api/v1/addons/<addonId>/...`. Policies come from the host's set (`api`,
  `admin`, `interactive`) and rate limits from the host's named limiters; an addon cannot define new policies.
- Problem codes are prefixed with the addon id; error texts are server-localized (VIEWS.md 9.3).
- Third-party endpoints are not in the committed `openapi.json`; the server serves the OpenAPI of each loaded
  third-party addon at `GET /api/v1/addons/<addonId>/openapi.json` (admin), and the addon's semantic version is its
  compatibility promise.
- A `GET` that returns signed image URLs must answer through the contract's image result helper (ETag rule of D157
  (6)); first-party endpoints are covered by the existing table test.

**As built (M8 wave 1, D161 (2), (3)):**

- **Addon endpoints:** `MapGet`, `MapPost`, `MapPut`, `MapDelete` with a relative pattern (route parameters in
  braces) under `/api/v1/addons/<addonId>/`, a policy (`Api`, `Admin`, `Interactive`) and a named rate limiter (`Api`,
  `Auth`, `Media`, `Hooks`, `Search`, limits from `Http:RateLimits`). A first segment `openapi.json` or `enabled` is
  reserved for the host (those host routes also take precedence in routing); two patterns that match the same
  requests refuse the addon. The handler gets an `AddonRequest` and returns an `AddonResult`: JSON with a status,
  a bare status, 204, a problem with a local code (answered as `<addonId>.<code>`, status 400 to 599),
  `StoreLimit()` (409 `addon.store_limit`, `detail` = addon id) or an image whose ETag the host computes from the
  given inputs (a hash over the addon id and the length-prefixed inputs; a matching `If-None-Match` answers 304). A
  handler that throws answers 500 `server.internal_error` with the addon id in `detail`; an invalid JSON body answers
  400 `request.invalid`. Endpoints exist only after the registries are sealed and are left out of the host's
  `openapi.json`; how first-party addons keep their legacy paths in it is designed in wave 2. Problem texts are not
  localized yet (wave 2).
- **`GET /api/v1/addons`** (`listAddons`, admin): `{ restartAllowed, restartPending, addons[] }`; per addon id,
  version, status, reason, enabled, `restartPending`, names, publisher, license, source, contributes, contract range,
  CSP sources, engines and meters. An addon that is not loaded shows the manifest data when its folder is readable;
  meters only for loaded addons.
- **`PUT /api/v1/addons/{id}/enabled`** (`setAddonEnabled`, admin, body `{ enabled }`): 200 with the addon view;
  takes effect at the next start; audit `AddonEnabled` or `AddonDisabled`, the same value again writes no audit;
  404 `addon.not_found` for an unknown id.
- **`GET /api/v1/addons/{id}/openapi.json`** (`getAddonOpenApi`, admin): OpenAPI 3.1.1 built from the addon's endpoint
  descriptors with the host's JSON options, paths from the server root, `x-snugshelf-policy` and
  `x-snugshelf-rate-limit` per operation, no `operationId`, a `default` response when the addon declared none; 404
  `addon.not_found` for an unknown or not loaded addon.
- **`POST /api/v1/admin/restart`** (`restartServer`, admin, rate limit `auth`, body `{ password }`): checks in this
  order: password present (400), `Server:AllowRestart` (409 `feature.unavailable`), the caller still an active admin
  (401 `auth.token_revoked`) and the password (403 `auth.invalid_credentials`, throttled with 429
  `auth.too_many_attempts`), no running `backup` job (409
  `server.busy`); then audit `ServerRestarted`, 202, and after the response an ordered stop with exit code 0. The
  container's restart policy starts the server again (DEPLOYMENT.md "Restart policy").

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
