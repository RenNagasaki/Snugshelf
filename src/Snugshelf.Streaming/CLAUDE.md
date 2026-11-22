# CLAUDE.md: Wiedergabe (M3, `Snugshelf.Streaming` und `Data/Playback`)

Vor Arbeit an Sessions, Entscheidung, Transcode, `/files`, `/stream`, `/sessions` lesen. Plan: `docs/ROADMAP.md` › M3 (Welle 0 mit Stufen 0a bis 0c), Entscheidungen D80 (Daten) und D81 (Verträge), Review `docs/reviews/2026-11-22-m3-welle0.md`.

## Daten (Welle 0a, D80)
- **Entities** in `Core/Entities/Playback.cs`: `PlaybackSession` (Entity, `IVersioned`), `PlaybackMode` und `SessionEndReason` (Text), `UserShowPrefs` (Schlüssel `(UserId, ShowId)`), `SubtitleMode` (Text, Werte aus D81). `User.MaxStreams`/`MaxTranscodes`/`MaxRemoteBitrate`/`PlaybackPrefs` (JSON-Text), `PlayEvent.PlaybackSessionId`.
- **Konfiguration** `Data/Configurations/PlaybackConfigurations.cs`: FKs der Session alle `RESTRICT`, partieller Unique-Index `IX_PlaybackSession_OpenPerDevice` (`"EndedAt" IS NULL`), `IX_PlayEvent_PerSession` (in `HistoryConfigurations`, FK `SET NULL`). `UserShowPrefs.ShowId` `CASCADE`, `UserId` `RESTRICT`.
- **`Decision`** ist JSON-Text ohne FK auf `MediaStream` (Spuren fallen mit einem Grabstein weg). Schema legt 0b fest. Keine Client-IP in der DB.
- **Migration `AddPlayback`:** Die SQLite-Fassung hängt `PlayEvent.PlaybackSessionId` per `ALTER TABLE … ADD COLUMN … REFERENCES … ON DELETE SET NULL` an (Raw SQL), weil `AddForeignKey` die Tabelle außerhalb der Transaktion neu aufbaut (DATABASE.md „Migrationen“). Der Snapshot enthält den FK normal. `Down` der SQLite-Fassung baut neu auf (Downgrade nicht unterstützt).

## Aufräumen (Welle 0a)
- `Data/Playback/PlaybackParticipants.cs`, alle Modul-Präfix `streaming`:
  - `PlaybackPurgeParticipant`: `CheckAsync` → `item.in_use` (`PlaybackDataErrors.ItemInUse`, Text in `metadata.json`) bei offener Session, nur `ItemPurge` und Route `LibraryDelete` (leerer Batch = ganze Bibliothek). `ApplyAsync` beendet offene mit `Revoked`, löscht alle Sessions der Batch-Items (Zähler `streaming.revokedSessions`, `streaming.sessions`).
  - `PlaybackMergeParticipant`: hängt Sessions (auch offene) per `ExecuteUpdate` ans Ziel, lehnt nie ab. `UserShowPrefs` der Quelle wandern, sofern am Ziel keine Zeile des Users existiert (Ziel gewinnt).
  - `PlaybackUserDeletionStep` (`Order` 10, in `CoreUserDeletionSteps.All` vor `DevicesStep`): beendet, löscht Sessions und `UserShowPrefs`.
  - `PlaybackSessionCleanup.DeleteAsync` setzt `PlayEvent.PlaybackSessionId` vorher selbst auf `null` (ExecuteDelete geht am Change Tracker vorbei, der FK der DB bleibt die Absicherung).
- Registrierung der Teilnehmer in `AddSnugshelfItemPurge` (`Data/Items/ItemPurgeJobs.cs`).
- `housekeeping`: `PlaybackSessionRetentionStep` `playback-sessions` (Order 35) in `Data/Housekeeping/RetentionSteps.cs`, `devices` und `media-version-tombstones` lassen Zeilen stehen, auf die eine Session zeigt.
- **Gemeldet ans Register wird noch nichts:** `ISessionEndings` (B-4) kommt in 0b, dort auch die Aufrufe nach dem Commit.

## Tests
- `tests/Snugshelf.IntegrationTests/Playback/PlaybackDataTests.cs` (beide Provider): Index je Device und je Session, `SET NULL`, Purge, `library-delete` mit offener Session, Zusammenführen, User löschen, Aufbewahrung.
