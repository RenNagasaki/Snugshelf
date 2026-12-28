# CLAUDE.md: Live TV schedule (`Snugshelf.Streaming/LiveTv/Schedule`, M6 `m6-schedule`)

Read before working on channels, schedules, filler presets, the engine, the `channel-schedule` job, the guide or `now`.
Binding rules: `docs/features/LIVE_TV.md` "Contracts for wave 0" (with D136) and "Engine rules (`m6-schedule`)";
plan `docs/plans/2026-12-02-m6-schedule.md` (archived after the merge). Endpoints: `src/Snugshelf.Server/Api/CLAUDE.md`
"Live TV routes".

## Structure

| Folder / file | Role |
|---|---|
| `LiveTvScheduleModule.cs` | `AddSnugshelfLiveTvSchedule` (last line of `StreamingModule.AddSnugshelfStreaming`) calls one `static partial` hook per area |
| `Engine/` | Pure engine, no DB: `ScheduleEngine` (`Build`, `OccurrenceStart`, `LostUnits`, `Rewind`; resume contract in its remarks), `ScheduleCalendar` (occurrences, fixed and round starts, DST resolve, dead-air grid), `SeededRandom` (SplitMix64, `Mix`, `Permutation`), `Model/` (`EngineInput`, `EngineOutput`, `EngineTime`, `FillerContract` with `IFillerPlanner`) |
| `Engine/Sequencer/` | `EngineRun` (+ `.Decide`, `.Resume`), `EntrySequencer` (orders, positions, random history), `MultiPartUnits` (decision Q2), `OccurrenceTimeline`, `ContentUnit` |
| `Engine/Fillers/` | `FillerPlanner : IFillerPlanner` (layout, post-roll, pad, suffix rule), `ClipPicker` (pick rule), `FillerRules` (`DefaultTitle`, the one title helper) |
| `ChannelScheduleBuilder.cs` | `IChannelSchedule`: `LoadAsync` -> pure `Build` -> `PersistAsync` (one transaction) |
| `ChannelRatingCalculator.cs` | Source closure, clip item source and clips (`ClipQueries.Matching`), rating and `ChannelLibrary`, `AffectedChannelsAsync`, `ProgramItemAsync` (`ResumeState.LastContent`) |
| `Jobs/` | `ChannelScheduleJobHandler` (kind `channel-schedule`, counters), `ChannelScheduleTicker` (hosted, minute rounds) |
| `Triggers/` | `ChannelTriggerQueue` (pending set), `ChannelTriggerService` (event subscriptions, 2 s quiet time), `ChannelTriggerProcessor` (lock, stale flag, requests) |
| `Api/` | `LiveTvChannelService : ILiveTvChannels` (partials `.Schedule`, `.Read`, `.Logo`, `.Editor` = editor options and the editor user directory; `CanEdit` = admin or owner, also per row of `ListAsync`; one active-user predicate `IsActiveUser` for member checks and the directory), `FillerPresetService : IFillerPresets`, `ChannelAudioPinService : IChannelAudioPins` (D143 audio pins: `LiveTvChannelService.Gate` with the edit right, the one channel access check of every API service; items through `VisibleItemsFor` with the guide title `FillerRules.DefaultTitle`, versions and tracks through `MediaParts` and `ChannelAudioRule`; writes under `channel:{id}`, `updated` only when a row changed, never a rebuild), `ScheduleValidator` (field paths), `ProgramGroups` (folding by `GroupId`), `LogoImage`, `ChannelLogoFiles`, `LiveTvFields`; the create right through `Data/LiveTv/CreatorRights` (shared with the clip API) |
| `Audience/` | `ChannelAudienceLoader` (channel plus `ChannelAudience` in one query), `ChannelEvents` (`updated`/`programs`/`removed`, narrowing as `updated` + `removed`) |
| `Maintenance/` | housekeeping `channel-programs` (order 65, 8 days, random history kept; own single-statement batch delete because `HousekeepingDelete.BatchAsync` needs a Guid id and programs have a long identity) and `channel-logos` (order 88, orphans older than 1 h), export parts `channels` (with `audioPins`), `channelMemberships`, `fillerPresets` |

## Rules of the module
- **Module hooks:** each area registers in its own `LiveTvScheduleModule.*.cs`; every hook file declares namespace
  `Snugshelf.Streaming.LiveTv.Schedule`, whatever its folder (a partial in another namespace compiles to a second
  class and the hook silently does nothing). `ScheduleEngine` is registered through a factory so the host's build-time
  validation does not depend on the Fillers hook.
- **Direct item readers:** only `ChannelScheduleBuilder` and `ChannelRatingCalculator` may read `db.Items`
  (`ItemVisibilityTests`); every other class uses `db.VisibleItemsFor`. The builder reads items only through the
  calculator's queries; there is no second source closure or clip query.
- **Roles, not kinds (D165):** `ChannelRatingCalculator.KindFits` maps the stored `ScheduleSourceKind` to roles (Movie =
  listed `standalone`, Show/Season/Episode = `series-entry` below the source, Playlist = playable with `progress`); an
  unregistered kind never fits, so it is never scheduled. `SourceItem` carries `Role` (guide title format and
  multi-part grouping only for `series-entry`); filler libraries and clips are those with a `filler-capable` kind
  (`LibraryTypesWith`, `Has`). Role proof: `IntegrationTests/Kinds/RoleLiveTvTests`.
- **One rule each, never a copy:** `ChannelAccess.CanCreate`/`CanSee`, `ClipTags.Normalize`, `MediaParts.DefaultVersion`
  and `Playable`, `ItemViewer.AllowsRating`, `ClipQueries.Matching` on `ChannelRatingCalculator.ClipItemSourceAsync`,
  `VersionChapters` (`Data/Playback`) for chapters on the version axis, `FillerRules.DefaultTitle` for titles.
  One exception, owner-independent by design: the trigger mapping `AffectedChannelsAsync` runs `ClipQueries.Matching`
  on the changed clip ids (it spans every owner); it never picks or rates, the owner's rating is applied in
  `AffectedChannel.CanRaise` and the rebuild then picks through `ClipItemSourceAsync`.
- **Engine composition:** the sequencer (`EngineRun`) walks block occurrences, decides content per entry order and play
  mode with the worst-case fit, and asks `IFillerPlanner` for each group (`Layout`, `PostRoll`, `Pad`); the planner
  never queries, it works on `FillerRule.Clips` the builder loaded. The engine stamps `EntryId`, `GroupId` and
  `CustomTitle`; padding belongs to the group before it, an empty occurrence or a fresh start gets a padding-only group.
- **Determinism:** same `EngineInput` = same programs; a run resumed after any kept program equals a one-shot run
  (suffix rule, stop rule, pick numbers per group). Every random choice is `SeededRandom` over `(seed, stable key)`:
  never `System.Random`, `HashCode`, `GetHashCode` or dictionary order. Clip picks: `ClipPicker` (rule in LIVE_TV
  "Engine rules", chronological `(GroupId * ClipCount + pick) mod n`).
- **Builder:** `LoadAsync` reads channel, owner viewer (`IItemVisibilityCache`; none -> `livetv.ownerMissing`, no
  writes), blocks, entries, positions, fillers, presets, the kept programs for `ResumeState` (whole groups of the
  current occurrence, random history) and sources and clips, in a number of queries independent of the item count.
  `PersistAsync` deletes dropped programs, inserts new ones, upserts positions and calls
  `ChannelRatingCalculator.ApplyAsync` in one transaction; a missing row or an FK failure ends the run as vanished.
  After the commit `ChannelEvents.Programs` (deleted programs or new ones within 24 h) and `ChannelEvents.Updated`
  (rating, stale flag or libraries changed).
- **Job and lock:** `ChannelScheduleJobHandler` holds `channel:{id}` (rank 25) for the whole run; API writes of a
  channel take the same key. Counters `livetv.programs`, `dropped`, `skipped`, `capped`, `vanished`, `ownerMissing`.
- **Load model:** `ChannelScheduleTicker` once per minute (`Task.Delay` on the injected `TimeProvider` per round, no
  `PeriodicTimer`): `Extend` for channels whose materialized end is before `now + HorizonHours - 1 h`, plus every
  channel on the first successful round after start. Requests merge while queued (`MergeWhileQueued`). Channels whose
  owner is disabled or missing are left out of every round (in the same query): their run would end without writes
  (`ownerMissing`), so they would be requested again every minute; enabling the owner makes them due on the next round.
- **Trigger path:** item domain events -> `ChannelTriggerQueue` (set, collapses to libraries above 10,000 ids) ->
  `ChannelTriggerProcessor`: `AffectedChannelsAsync`, `AcquireAllAsync` of the sorted `channel:{id}` keys, only then
  read the stored rating, set `RatingStale` where a rise is possible, commit, release, publish the narrowing, request
  `RebuildFrom(now)`. The pending set is in memory; the ticker's first round covers a restart.
- **API services:** every channel write runs under `channel:{id}` (preset writes take the keys of every using channel
  with `AcquireAllAsync`, read the users again under the locks and retry with the larger set until it is stable; after
  5 rounds still growing they answer 409 `filler_preset.version_conflict` without changes, never write without a user), reads the channel with its audience before and after (`ChannelAudienceLoader`), publishes
  events after the commit and requests rebuilds through
  `IChannelScheduleRequests`. Schedule `PUT` raises `ScheduleVersion` and sets `RatingStale`; owner transfer sets
  `RatingStale` and requests `RebuildFrom(now)`. `now` reads raw program rows (at most 4 queries); `GET /channels` and
  `GET /guide` fold groups (`ProgramGroups`, group ids grow with time inside a channel).

## Problem texts (D173)

- Defaults of every Live TV code (`channel.*`, `schedule.invalid`, `logo.*`, `livetv.*`, `filler_preset.*`) and the site keys live in `Server/Localization/Texts/<lang>/problems.livetv.json`; codes of other areas get only `livetv_`-prefixed variants (`problems.request.invalid.livetv_*`, `request.not_found.livetv_*`, `server.unavailable.livetv_stream`, `request.not_implemented.livetv_runs`).
- `LiveTvResult<T>` is an `IProblemOutcome` with `Text`/`Fields`; `LiveTvResult<T>.Fail(IProblemOutcome)` copies another failure (a `PlaybackFailure` or another `LiveTvResult`) with its text, so every hand-over keeps it (`LiveViewerActions`, `LiveHlsPlayHandler.Fail`, `StitchPlayHandler`, `IptvGuideReader`).
- `FieldError(Field, Text, Problem)`: every validation error carries its site key; `FieldError.Fail<T>(code)` and `LiveTvFields.Fail` keep the message `path: text` (so `ChannelEndpoints.Problem` still writes the extension `field` with the bracket path) and add `errors[LiveTvFields.FormPath(path)]` (the form field name, a dot path: `blocks.0.entries.1.count`) with the same text as `detail`.
- Tests: `IntegrationTests/LiveTv/LiveTvProblemTextTests` (site key and default by locale and header, `errors` of `createChannel`, `updateChannel`, `replaceChannelSchedule`, stream limit of a live play), `Iptv/IptvProblemTextTests`.

## Pitfalls
- **Whole milliseconds:** every program boundary and in/out point is a whole ms (`EngineTime`); Postgres stores us,
  SQLite ticks, so anything finer would read back differently and break resume equality.
- **Name collision:** `Snugshelf.Core.Entities.Channel` vs `System.Threading.Channels.Channel`: qualify the entity
  wherever `System.Threading.Channels` is imported.
- **Chunking:** every id list in a query is chunked at 500 (SQLite parameter limit); query budgets are tested with
  `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ScheduleQueryCounter.cs`.
- **Rating writes:** rating fields via `ExecuteUpdate` without raising `Version` or `ScheduleVersion`;
  `ApplyAsync` also saves the caller's pending changes.
- **Schema and Core contracts:** the M6 freeze ended with the M6 acceptance (2026-12-04, D143). A model or contract change
  still goes through its own plan with migrations for both providers (`tools/add-migration.sh`), never as a side edit.

## Tests
- Pure: `tests/Snugshelf.Streaming.Tests/LiveTv/` (`Engine/` calendar and SplitMix64 golden values, `Sequencer/` orders,
  rounds, play modes, resume and one-shot vs incremental vs rebuild, `Fillers/` conditions, mid-roll, padding, picks,
  suffix rule, `Schedule/ChannelTriggerServiceTests` a second stop during unsubscribing).
- Hosted services that subscribe to the bus must stand two concurrent stops (`WebApplicationFactory` dispose next to
  `Program`'s shutdown): swap the subscription array atomically, never enumerate a `List` another stop clears.
- Both providers: `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/` (`ScheduleRig`/`ScheduleScene` seed items, clips
  and channels directly; `DeterminismTests` is the M6 exit criterion; `ScheduleJobTests`, `TickerTests`, API, rating,
  trigger, maintenance and export classes), `LiveTv/AudioPins/` (pin API), `LiveTv/LiveTvApiTests` (route table), benchmarks
  `Benchmarks/LiveTvNowBenchmark`, `LiveTvBuildBenchmark` (DEPLOYMENT B9/B10).
- **Fillers of an unavailable library type (ADDONS.md 9.2, D168):** `Maintenance/FillersUnavailableStep` (start slot 12, `livetv-fillers`) raises `livetv.fillers_unavailable` (scope = channel id, `LiveTvNotices`) for each channel whose every filler preset draws from a library whose type is not registered at this start or names only a clip tag while no registered type has a filler-capable kind; the clip filter skips such clips by itself (only filler-capable kinds of registered types).
