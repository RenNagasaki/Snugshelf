# Scanning (M1, Plan `m1-scan`)

Ablauf und Entscheidungen: `docs/ARCHITECTURE.md` §5 „Umsetzung (M1 `m1-scan`)“. Hier nur, was beim Arbeiten im Code zählt.

## Aufbau
- `ScanJobHandler` (Job `scan`) → `LibraryScanner.RunAsync(libraryId, ScanJobParameters, progress, ct)`. Tests rufen `LibraryScanner` direkt (Singleton im Host).
- `LibraryScanner.Run`: lädt alle Items/Versionen/Dateien der Bibliothek (getrackt), `Discover` (nur lesen), `CheckMassLossAsync` (vor jedem Schreiben), `ApplyAsync` (Pakete à `BatchSize`, nach jedem Commit `ItemsScanned`).
- `Discovery/`: `FileDiscovery` (Punkt-Ordner/-Dateien fest ignoriert, unlesbare Ordner in `FolderListing.Unreadable`), `ExternalSubtitles`, `NfoDateAdded` (ohne DTD).
- `Probing/`: `IMediaProbe` (Tests: Fake per `AddSingleton` nach dem Modul, das Modul nutzt `TryAdd`), `FfprobeMediaProbe`, `FfprobeOutput` (reine JSON-Abbildung).
- **Backfill `stream-details`** (`Probing/StreamDetailsBackfill.cs`, M3 Nachzug): `StreamDetailsRecovery` (`IModuleJobRecovery`) stellt den Job beim Start ein, solange `StreamDetailsCandidates.Query` Treffer hat (Videospur ohne Profile/Level/BitDepth in vorhandener Datei) und keiner aktiv ist. ffprobe läuft außerhalb jeder Transaktion (SQLite `BEGIN IMMEDIATE`, deshalb kein Housekeeping-Schritt), geschrieben wird je Spur per `ExecuteUpdate` „nur wenn noch leer“, ohne Lock. Ohne Werte → `Level = 0` (fällt aus den Kandidaten, `VideoSupport` wertet es als unbekannt). Geänderte Dateien (Größe/mtime) bleiben für den Scan liegen. Test `IntegrationTests/Scanning/StreamDetailsTests`, `FakeProbe.Override`.
- `AddedAtRules`: Rangfolge D19, rein, Pflichtfälle in `tests/Snugshelf.Scanning.Tests/AddedAtRulesTests.cs`.
- `Triggers/`: `ScanTriggerService` (Hosted Service: Zeitplan + Watcher, liest Bibliotheken jede Minute), `FolderDebouncer`, `ScanSchedule` (Cronos, Zeitzone wie der Host).
- Parser liegen beim Typ-Handler (`src/Snugshelf.LibraryTypes.Video/`: `VideoNames`, `MoviePathParser`, `ShowPathParser`), Vertrag `ILibraryTypeHandler.ParsePath` in Core. Neue Namensform → Zeile in `tests/fixtures/scanning/parser-table.tsv` (Spalten im Kopf der Datei), der Test meldet alle Abweichungen auf einmal.

## Regeln und Stolpersteine
- Items nie über Titel wiederfinden (der Match ändert ihn): oberstes Item über `AnchorKey` (+ Ordner-ID), darunter über (Eltern, Art, Nummer).
- Der Scan schreibt keine `ExternalId` und kein `ItemIdentityChanged` (gehört `m1-metadata`), nur Hinweise in `ParsedItem.ExternalIds` (der Refresh liest die Pfad-Tags selbst über `ParsePath`, D67).
- `TouchWhollyMissing` (M1 Welle 2.2, D67 Punkt 1): Fehlt in einem Lauf die letzte Datei eines obersten Items samt Nachkommen, steht es zusätzlich in `ItemsScanned`, damit sein Refresh den Rückweg des Zusammenführens prüft. Sonst ändert das Zusammenführen am Scanner nichts: Der Anker kommt aus den Dateien, nach dem Zusammenführen trägt das Ziel die neue Datei, der nächste Scan findet es also.
- **Grabsteine** (M2 `m2-versions`, D75): Nach dem letzten Commit ruft `ApplyTombstonesAsync` `Data/Items/MediaVersionTombstones.ApplyAsync` für die Items mit mehr als einer aktiven Version (die Regel selbst nur dort: alle Dateien seit spätestens `now − MissingGraceDays` fehlend, eine andere Version mit vorhandener Datei; die letzte Version wird nie Grabstein, dann bleibt es beim `RemovedAt` am Item). Nicht davor, weil die Regel per `ExecuteDelete` getrackte Dateien löscht. Betroffene Items melden `ItemsChanged`, die Zahl steht in `ScanSummary.VersionsRemoved`. Die Dateizeilen sind danach weg: Kehrt die Datei im selben Ordner zurück, findet der Anker über eine andere Datei das Item (neue Version), sonst entsteht ein neues Item, das der Refresh als Version zurückführt.
- `MTime` wird vor dem Vergleich auf µs gekürzt (`SnugshelfDbContext.TruncateToMicroseconds`), sonst gilt jede Datei als geändert.
- Fehlercodes in `ScanErrors` (`scan.mass_loss`, `scan.folder_unavailable`, `library.*` wie im `LibraryService`), Endpunkt-Code `scan.folder_outside_library` in `Server/Scanning/ScanRequests`.
- Integrationstests (`tests/Snugshelf.IntegrationTests/Scanning/`): `ScanHarness` startet den echten Host mit Fake-Uhr, `FakeProbe`, `FakeArrDates` und `Library:FileWatcher=false` (sonst stellt der Watcher Teil-Scans in fremde Tests ein).
- `JobScheduler` nimmt je Art den zuletzt registrierten Handler: Tests ersetzen so den echten `scan`-Handler durch eine Probe.
