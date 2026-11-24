# CLAUDE.md: Modul `Snugshelf.Import`

Import der Wiedergabe-Historie (M3.5, IMPORT.md, D11, D13, D19, D21, D22, D28, D31, D40, D44, D46 bis D49, D90 bis D103). Regeln und Prüfkommando stehen in der Root-`CLAUDE.md`, Tabellen und Teilnehmer in `src/Snugshelf.Data/CLAUDE.md` › „Import“.

## Verträge (Welle 0, nur ergänzen)
- **Core/Import/ImportContracts.cs:** `IWatchHistorySource` (je `SourceType` eine Implementierung per DI) mit `SourceConnection`, `SourceInfo` (`SourcePlatform`), `SourceLibrary`, `SourceAccount` (`SourceAccountAccess`: `Full`, `HistoryOnly` dauerhaft mit Bestätigung, `Unavailable` vorübergehend ohne Baseline und `IHistorySync` → `Unreachable`), `SourceItem` (Quell-Abbild, `AddedAt` + `AddedAtReliable` D92), `SourceEpisode` (`Numbering` der Nummern, `Ordering` der eigenen IDs, D93), `ImportedState`, `SourcePlay`, `StateQuery` (mit `Counters` = `SourceReadCounters` je Aufruf, nie Zustand am Handler), `SourceActivity`, Fehler `SourceUnavailableException(code)` (401 → `import.source_unauthorized`). `GetStatesAsync` bekommt den Account aus `GetAccountsAsync` desselben Laufs, Zugangsdaten je Account hält der Handler nur im Speicher. Er verlässt sich nie auf einen vorherigen `GetItemsAsync`: Fehlende Abbildungen auf `SourceItemKey` holt er selbst, sonst `SourceUnavailableException`, nie still weniger Plays (R-H1). `ImportedSourceState` = Form von `ImportRecord.SourceState` (Sekunden). `IHistorySync.SyncItemsAsync` für den Löschlauf (M4). `ImportRematchJobParameters` (zusammengeführt in `JobKinds.MergeWhileQueued`, ohne Ziel). Client-Event `ImportProgressEvent` (`import-progress`, nur Admins, Phasen nur aus `ImportProgressPhases`, Zähler = Schlüssel von `Job.Result`, D98).
- **Schlüssel der Quelle sind undurchsichtiger Text.** Plex: `SourceItemKey` = `<librarySectionID>:<guid>` außer `local://`, sonst `rk:<ratingKey>` (D91), `SourceKey` = `<historyKey>:<viewedAt>` (D90). Der Plex-Handler übersetzt `ratingKey` der History über die Bibliotheksabfrage desselben Laufs, Einträge ohne `ratingKey` zählt der Handler in `StateQuery.Counters`, der Lauf übernimmt das in den Bericht (`PlaysWithoutSourceItem`).
- **AddedAt:** nur über `Core/Items/AddedAtRules.ApplyImport(current, source, imported, reliable, now)` (D92). Plex setzt `reliable = addedAt >= createdAt der Bibliothek`.
- **`ImportErrors`:** alle Fehlercodes, Texte in `web/src/i18n/locales/<sprache>/import.json` (`errors.import.*`). Braucht ein Server-Plan einen neuen Code, ist das ein Befund für den Nachzug, Texte schreibt nie ein Server-Plan. Quelle: `source_unreachable` (Verbindung), `source_bad_response` (HTTP-Fehler außer 401/403, kaputte Antwort), `source_unauthorized` (D99).
- **Episoden (D93, D97):** Regeln nur über `Core/Libraries/EpisodeOrderingRules` (`Effective`, `FileNumberingOf`, `IdsFollow`, `ProviderOf`, `NumbersComparable`), nie Schlüsselnamen oder Standards aus `Snugshelf.Metadata` kopieren. Plex meldet `Numbering = file`.
- **Zeitplan:** `ImportSource.Schedule` nur über `Core/Scheduling/CronPlan` (`TryParse` beim Speichern → 400 `import.schedule_invalid`, `IsDue`/`Zone` im Zeitplan), wie der Scan.
- **`ImportViews.cs`:** DTOs der Endpunkte (OpenAPI). Tokens nie in einer Antwort (`HasToken`). `ImportRunReport.UnmatchedItems` (gespeichert vollständig, JSON höchstens `MaxUnmatchedInResponse`, CSV alle). Kein Abbrechen eines Laufs (D94).

## Gemeinsame Fachlogik (Welle 0, Review Restplan H-6)
- **`Sources/SourceInstanceGuard`** (`ISourceInstanceGuard`, Singleton): `CheckNewAsync` → `Ok`/`Exists`/`Archived`, `CheckExistingAsync(…, acceptNewInstance)` → `Ok`/`Mismatch`/`Exists`/`Replaced` (setzt den Schlüssel nur im Kontext). Rufen Anlegen, Test, `PUT`, Reaktivieren (`m35-sources`) und der Lauf (`m35-merge`). Abbildung auf HTTP: `Mismatch` → 409 `import.source_instance_mismatch`, `Exists` → 409 `import.source_exists`, `Archived` → 409 `import.source_archived`; im Lauf `Mismatch` → `Failed` + Admin-Hinweis.
- **`Sources/ImportSourceConnections`** (Singleton): `Protect(SourceConnection)` für `ConfigEncrypted`, `ResolveAsync(db, source)` → Verbindung oder `null` (archiviert, leer, Key-Ring unlesbar), `ReadStored` (gespeichert, ohne Token-Datei), `EffectiveAsync` (Token-Datei auf eine neue Verbindung anwenden), `Import:Plex:Token` ersetzt das gespeicherte Token nur bei genau einer nicht archivierten Plex-Quelle (`UsesTokenFileAsync`). Einzige Stelle für Verbindungen (Quellen-Dienst, Lauf, `IHistorySync`).
- **`Matching/SourcePaths`:** `Normalize` (Trenner `/`, NFC, Windows-Präfix `\\?\` weg, Groß-/Kleinschreibung bleibt; Mappings über `NormalizeMappings`) und `Key` (dazu Großbuchstaben bei Windows/macOS, gespeichert als `ImportSourceItem.SourcePath`). Lauf und Neuabgleich vergleichen rückwärts: lokale Pfade über `IPathMapper.ToForeign`, dann `Key`, einmal je Bibliothek (Review M-1). Tests gegen `tests/fixtures/plex/paths/` (NFD bei macOS/Synology).
- **`Matching/SourceSnapshot`:** Abbild → `SearchKeys()` (`ImportSourceItemKey`: eigene IDs klein, Episoden `show-<provider>` = `<Serien-ID>:<Staffel>:<Episode>:<Ordnung>`, ohne abbildbare Ordnung keine), `IdentityHash()` (SHA-256 über Bibliothek, Art, Schlüssel, Pfad), `ExternalIdsJson()`.
- **`Matching/IImportMatcher`** (Vertrag, Umsetzung `m35-merge`): `MatchAsync(db, snapshot, MatchScope)` → `MatchOutcome` (`Matched`/`Unmatched`/`Conflict`, Kandidaten, Weg). Eine Funktion für Lauf, Neuabgleich und `IHistorySync`.
- `PlayCount` nur über `Data/History/IPlayCountRebuilder` (mit Offsets).
- **`Sources/WatchHistorySources`** (Singleton, Welle 0b): `TryGet(type, out source)`, `Types`, zwei Handler eines Typs → Fehler beim Auflösen. Einzige Auflösung `ImportSource.Type` → `IWatchHistorySource` (Quellen-Dienst, Lauf, `IHistorySync`).
- **Direktleser von `db.Items`** (stehen vorab in `ItemVisibilityTests`): nur `Matching/ImportMatcher`, `Runs/ImportRunJob`, `Sync/HistorySync`, `Export/UserExporter`. Braucht eine andere Klasse Items direkt, in eine dieser Klassen verlegen.
- **Tests:** `tests/Snugshelf.IntegrationTests/Import/ImportHarness.cs`: `SourceId` ist eine Quelle vom Typ `fake` mit Verbindung (`FakeConnection`) und Zuordnung `"1"`, weitere per `AddFakeSourceAsync` (eigene URL `http://fake-<instanceKey>.invalid/`, `FakeWatchHistorySource.InstanceKeys` je URL, damit die Instanz-Prüfung je Quelle stimmt), Accounts per `MapAccountAsync`. Lauf-Tests nie gegen eine Quelle vom Typ `plex` (Ausnahme: das Ausstiegskriterium unten mit dem Fake-Plex).
- **Test-Quelle (D103):** `Testing/TestWatchHistorySource` (Typ `test`, fest: Bibliothek `1` „Test movies“ unter `/test-source/movies`, Filme „Alpha Import“ und „Omega Import“, Account `admin`), sichtbar nur mit `Import:TestSource=true` (Filter in `WatchHistorySources`). Für `web/e2e/import.spec.ts`, nie für Integrationstests (dort `fake`).
- **Ausstiegskriterien M3.5:** zweimal = einmal `IntegrationTests/Import/Runs/ImportRunTests.Importing_twice_…` und mit echtem Plex-Handler `IntegrationTests/Import/Plex/PlexExitCriterionTests` (`PlexScenario(realLibrary: true)`, echter Scan, Quote < 2 % je Bibliothek, zweiter Lauf ohne `Imported`).

## Andockstellen der Pläne
| Plan | Dateien (nur dort) |
|---|---|
| `m35-plex` | `Plex/` (Client, Accounts über plex.tv, Abbildung `SeasonType` → Ordnung, `SourcePlatform` aus `GET /`), Registrierung in `ImportModule`, Tests mit `tests/fixtures/plex/` |
| `m35-merge` | `Runs/` (Job `import-run`, Merge-Regeln als reine Funktion, Offsets, `MissingSince`, `HistoryBaselineAt`, Bericht samt CSV), `Matching/ImportMatcher.cs`, `Sync/` (`IHistorySync`, Zeitplan), Endpunkte `ImportRunEndpoints`, `LibraryHistoryEndpoints` |
| `m35-sources` | `Sources/` außer dem Guard (Quellen-Dienst, Archivieren, `purge`, Reaktivieren, Accounts), Jobs `import-purge`, `cleanup-import-orphans`, `rebuild-playcounts` samt CLI, `Export/`, Endpunkte `ImportSourceEndpoints`, `UserExportEndpoints` |
| `m35-web` | `web/src/routes/import.tsx`, `web/src/pages/import*.tsx`, `web/src/i18n/locales/*/import.json` |
| `m35-rematch` (Welle 2) | `Rematch/` (Job `import-rematch`, Abo `ItemIdentityChanged`), Endpunkte `ImportMatchEndpoints` |

Seit Welle 1 antwortet nur noch `ImportMatchEndpoints` (`m35-rematch`) mit 501 (`ApiProblem.NotImplemented()`).

## Umsetzung der Pläne (vor Arbeit dort lesen)
| Bereich | Datei |
|---|---|
| `Plex/` | `src/Snugshelf.Import/Plex/CLAUDE.md` |
| `Sources/`, `Export/`, Jobs `import-purge`/`cleanup-import-orphans`/`rebuild-playcounts` | `src/Snugshelf.Import/Sources/CLAUDE.md` |
| `Runs/`, `Matching/ImportMatcher`, `Sync/` | `src/Snugshelf.Import/Runs/CLAUDE.md` |
