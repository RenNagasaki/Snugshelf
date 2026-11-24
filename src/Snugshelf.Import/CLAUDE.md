# CLAUDE.md: Modul `Snugshelf.Import`

Import der Wiedergabe-Historie (M3.5, IMPORT.md, D11, D13, D19, D21, D22, D28, D31, D40, D44, D46 bis D49, D90 bis D92). Regeln und Prüfkommando stehen in der Root-`CLAUDE.md`, Tabellen und Teilnehmer in `src/Snugshelf.Data/CLAUDE.md` › „Import“.

## Verträge (Welle 0, nur ergänzen)
- **Core/Import/ImportContracts.cs:** `IWatchHistorySource` (je `SourceType` eine Implementierung per DI) mit `SourceConnection`, `SourceInfo` (`SourcePlatform`), `SourceLibrary`, `SourceAccount` (`SourceAccountAccess`), `SourceItem` (Quell-Abbild, `AddedAt` + `AddedAtReliable` D92), `ImportedState`, `SourcePlay`, `StateQuery`, `SourceActivity`, Fehler `SourceUnavailableException(code)`. `ImportedSourceState` = Form von `ImportRecord.SourceState` (Sekunden). `IHistorySync.SyncItemsAsync` für den Löschlauf (M4). `ImportRematchJobParameters` (zusammengeführt in `JobKinds.MergeWhileQueued`, ohne Ziel). Client-Event `ImportProgressEvent` (`import-progress`, nur Admins).
- **Schlüssel der Quelle sind undurchsichtiger Text.** Plex: `SourceItemKey` = `<librarySectionID>:<guid>` außer `local://`, sonst `rk:<ratingKey>` (D91), `SourceKey` = `<historyKey>:<viewedAt>` (D90). Der Plex-Handler übersetzt `ratingKey` der History über die Bibliotheksabfrage desselben Laufs, Einträge ohne `ratingKey` zählt der Bericht (`PlaysWithoutSourceItem`).
- **AddedAt:** nur über `Core/Items/AddedAtRules.ApplyImport(current, source, imported, reliable, now)` (D92). Plex setzt `reliable = addedAt >= createdAt der Bibliothek`.
- **`ImportErrors`:** alle Fehlercodes, Texte in `web/src/i18n/locales/<sprache>/import.json` (`errors.import.*`).
- **`ImportViews.cs`:** DTOs der Endpunkte (OpenAPI). Tokens nie in einer Antwort (`HasToken`).

## Gemeinsame Fachlogik (Welle 0, Review Restplan H-6)
- **`Sources/SourceInstanceGuard`** (`ISourceInstanceGuard`, Singleton): `CheckNewAsync` → `Ok`/`Exists`/`Archived`, `CheckExistingAsync(…, acceptNewInstance)` → `Ok`/`Mismatch`/`Exists`/`Replaced` (setzt den Schlüssel nur im Kontext). Rufen Anlegen, Test, `PUT`, Reaktivieren (`m35-sources`) und der Lauf (`m35-merge`). Abbildung auf HTTP: `Mismatch` → 409 `import.source_instance_mismatch`, `Exists` → 409 `import.source_exists`, `Archived` → 409 `import.source_archived`; im Lauf `Mismatch` → `Failed` + Admin-Hinweis.
- **`Sources/ImportSourceConnections`** (Singleton): `Protect(SourceConnection)` für `ConfigEncrypted`, `ResolveAsync(db, source)` → Verbindung oder `null` (archiviert, leer, Key-Ring unlesbar), `Import:Plex:Token` ersetzt das gespeicherte Token nur bei genau einer nicht archivierten Plex-Quelle (`UsesTokenFileAsync`). Einzige Stelle für Verbindungen (Quellen-Dienst, Lauf, `IHistorySync`).
- **`Matching/SourcePaths`:** `Normalize` (Trenner `/`, NFC, Windows-Präfix `\\?\` weg, Groß-/Kleinschreibung bleibt; für die Vorwärts-Abbildung im Lauf, Mappings über `NormalizeMappings`) und `Key` (dazu Großbuchstaben bei Windows/macOS, gespeichert als `ImportSourceItem.SourcePath`, Vergleich im Neuabgleich nach `IPathMapper.ToForeign`). Tests gegen `tests/fixtures/plex/paths/` (NFD bei macOS/Synology).
- **`Matching/SourceSnapshot`:** Abbild → `SearchKeys()` (`ImportSourceItemKey`: eigene IDs klein, Episoden `show-<provider>` = `<Serien-ID>:<Staffel>:<Episode>:<Ordnung>`, ohne abbildbare Ordnung keine), `IdentityHash()` (SHA-256 über Bibliothek, Art, Schlüssel, Pfad), `ExternalIdsJson()`.
- **`Matching/IImportMatcher`** (Vertrag, Umsetzung `m35-merge`): `MatchAsync(db, snapshot, MatchScope)` → `MatchOutcome` (`Matched`/`Unmatched`/`Conflict`, Kandidaten, Weg). Eine Funktion für Lauf, Neuabgleich und `IHistorySync`.
- `PlayCount` nur über `Data/History/IPlayCountRebuilder` (mit Offsets).

## Andockstellen der Pläne
| Plan | Dateien (nur dort) |
|---|---|
| `m35-plex` | `Plex/` (Client, Accounts über plex.tv, Abbildung `SeasonType` → Ordnung, `SourcePlatform` aus `GET /`), Registrierung in `ImportModule`, Tests mit `tests/fixtures/plex/` |
| `m35-merge` | `Runs/` (Job `import-run`, Merge-Regeln als reine Funktion, Offsets, `MissingSince`, `HistoryBaselineAt`, Bericht samt CSV), `Matching/ImportMatcher.cs`, `Sync/` (`IHistorySync`, Zeitplan), Endpunkte `ImportRunEndpoints`, `LibraryHistoryEndpoints` |
| `m35-sources` | `Sources/` außer dem Guard (Quellen-Dienst, Archivieren, `purge`, Reaktivieren, Accounts), Jobs `import-purge`, `cleanup-import-orphans`, `rebuild-playcounts` samt CLI, `Export/`, Endpunkte `ImportSourceEndpoints`, `UserExportEndpoints` |
| `m35-web` | `web/src/routes/import.tsx`, `web/src/pages/import*.tsx`, `web/src/i18n/locales/*/import.json` |
| `m35-rematch` (Welle 2) | `Rematch/` (Job `import-rematch`, Abo `ItemIdentityChanged`), Endpunkte `ImportMatchEndpoints` |

Bis zur Umsetzung antworten die Endpunkte mit 501 (`ApiProblem.NotImplemented()`).
