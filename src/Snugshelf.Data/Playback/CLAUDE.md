# CLAUDE.md: playback data (`Data/Playback`, M3 wave 0a)

Moved verbatim from `src/Snugshelf.Streaming/CLAUDE.md` (2026-12-23, size budget). Playback overview: `src/Snugshelf.Streaming/CLAUDE.md`.

## Data (wave 0a, D80)
- **Entities** in `Core/Entities/Playback.cs`: `PlaybackSession` (entity, `IVersioned`), `PlaybackMode` and `SessionEndReason` (text), `UserShowPrefs` (key `(UserId, ShowId)`), `SubtitleMode` (text, values from D81). `User.MaxStreams`/`MaxTranscodes`/`MaxRemoteBitrate`/`PlaybackPrefs` (JSON text), `PlayEvent.PlaybackSessionId`.
- **Configuration** `Data/Configurations/PlaybackConfigurations.cs`: FKs of the session `RESTRICT` except `ChannelId` (`SET NULL`, M6), partial unique indexes `IX_PlaybackSession_OpenPerDevice` (`"EndedAt" IS NULL AND "Role" <> 'Preloaded'`) and `IX_PlaybackSession_PreloadPerDevice` (`... "Role" = 'Preloaded'`, M6 wave 0, PLAYBACK "Live TV sessions"), `IX_PlayEvent_PerSession` (in `HistoryConfigurations`, FK `SET NULL`). `UserShowPrefs.ShowId` `CASCADE`, `UserId` `RESTRICT`.
- **`Decision`** is JSON text without an FK to `MediaStream` (tracks drop out with a tombstone). 0b fixes the schema. No client IP in the DB.
- **Migration `AddPlayback`:** The SQLite version attaches `PlayEvent.PlaybackSessionId` via `ALTER TABLE … ADD COLUMN … REFERENCES … ON DELETE SET NULL` (raw SQL), because `AddForeignKey` rebuilds the table outside the transaction (DATABASE.md "Migrations"). The snapshot contains the FK normally. `Down` of the SQLite version rebuilds (downgrade not supported).

## Cleanup (wave 0a)
- `Data/Playback/PlaybackParticipants.cs`, all module prefix `streaming`:
  - `PlaybackPurgeParticipant`: `CheckAsync` -> `item.in_use` (`PlaybackDataErrors.ItemInUse`, text in `metadata.json`) on an open session, only `ItemPurge` and route `LibraryDelete` (empty batch = whole library). `ApplyAsync` ends open ones with `Revoked`, deletes all sessions of the batch items (counters `streaming.revokedSessions`, `streaming.sessions`).
  - `PlaybackMergeParticipant`: re-attaches sessions (also open ones) to the target via `ExecuteUpdate`, never refuses. `UserShowPrefs` of the source move over as long as the target has no row of the user (target wins).
  - `PlaybackUserDeletionStep` (`Order` 10, in `CoreUserDeletionSteps.All` before `DevicesStep`): ends, deletes sessions and `UserShowPrefs`.
  - `PlaybackSessionCleanup.DeleteAsync` sets `PlayEvent.PlaybackSessionId` to `null` itself beforehand (ExecuteDelete bypasses the change tracker, the FK of the DB stays the safeguard).
- Registration of the participants in `AddSnugshelfItemPurge` (`Data/Items/ItemPurgeJobs.cs`).
- `housekeeping`: `PlaybackSessionRetentionStep` `playback-sessions` (order 35) in `Data/Housekeeping/RetentionSteps.cs`, `devices` and `media-version-tombstones` leave rows that a session points to.
- All helpers in `PlaybackSessionCleanup` (`CloseOpenAsync`, `RevokeOpenAsync`, `DeleteAsync`) and the merge participant report every affected session in `db.SessionEndings` (0b).
