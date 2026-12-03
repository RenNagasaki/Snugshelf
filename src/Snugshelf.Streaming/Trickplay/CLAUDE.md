# CLAUDE.md: Trickplay (D126, `Snugshelf.Streaming/Trickplay`)

Part of `src/Snugshelf.Streaming/CLAUDE.md`, moved verbatim from there (2026-12-03, `m6-stitch` and `m6-livehls`, size budget).

## Trickplay (D126, `Trickplay/`)
- `TrickplayModule.AddSnugshelfTrickplay` (last call in `AddSnugshelfStreaming`): `TrickplayOptions` (`TryAdd`, images 10, width 480, `-q:v` 5, 60 s per image), `TrickplayFiles` (`{Paths:Cache}/trickplay/{versionId:D}/{n}.jpg`, temporary `{id}.{zufall}.tmp`, `Complete` checks first and last image), `TrickplayExtractor` (one FFmpeg per image, `-ss` before `-i`, `FfmpegTools.RunAsync(…, lowPriority: true, …)`, first image failed -> abort), `TrickplayJobHandler` (job `trickplay`), `TrickplayScanSubscriber` (`ItemsScanned` -> one job per library, none without FFmpeg), `TrickplayService` (`ListAsync`/`GetAsync`, routes in `Server/Api/ItemEndpoints`), `TrickplayCacheStep` (`trickplay-cache`, order 86).
- Best version and source only via `TrickplayVersions` (`Best` like `DecideFlow`, `SourceOf`, `DurationOf`). State `MediaVersion.TrickplayCount`/`TrickplayAt`/`TrickplaySource` (`Core/Playback/Trickplay.cs`: `TrickplaySources.Of`, `TrickplayJobParameters`, `TrickplayCounters`, `PreviewsView`). The job reads items via `VisibleItemsFor(ItemViewer.Admin(Guid.Empty))`, no row in `ItemVisibilityTests`. No lock (rationale D126 (4)).
- Reference of the tokens `trickplay:{versionId:N}:{n}`, the server resolves the version anew on retrieval: if the best version changes, old URLs become 401.
- Tests `IntegrationTests/Playback/TrickplayTests` (real FFmpeg on `TestMedia`, skips without), `Core.Tests/TrickplayContractsTests`.
