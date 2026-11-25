# CLAUDE.md: Aktionen der Lösch-Regeln (`Snugshelf.Cleanup/Actions`, M4 Welle 1)

Wörtlich aus `src/Snugshelf.Cleanup/CLAUDE.md` verschoben (2026-11-25, Größenbudget). Verträge, Schritt-Schleife und Welle 0 dort.

## m4-arr-delete
- `Actions/DeleteViaArr/DeleteViaArrAction` (in `ArrDeleteModule`): `None` → `Verified` → `FilesDeleting` (leer gespeichert vor dem ersten `DELETE`, R-H3) → je Schritt eine Datei, vorher frisch abgeglichen (404 → noch einmal) → `FilesDeleted` → Unmonitor aus der gespeicherten Pflicht (fehlt sie, hat der Prozessor sie erledigt) → `Unmonitored` → `EntryRemoved` (nur Film/Serie, nur ohne *arr-Dateien) → `Done`. Jeder Löschschritt meldet die Pflicht für den ganzen Scope. `PrepareAsync` ab `FilesDeleted` gleicht nicht mehr ab. Fehl-Match, Pfad/Größe, unbekannte Datei auf der Platte → `cleanup.arr_mismatch`; keine Instanz oder *arr-Fehler → `cleanup.arr_unavailable`.
- `ArrUnmonitor` ist die eine Stelle für Schritt und `ArrUnmonitorProcessor`, IDs als `ArrUnmonitorIds`-JSON; unbekannter Eintrag zählt als erledigt (`ArrCallResult.IsEntryNotFound`, Code `ArrCallCodes.EntryNotFound` in Core, `ArrErrors.EntryNotFound` verweist darauf).
- Tests: `IntegrationTests/Cleanup/ArrDelete/` (`ArrDeleteHost` mit Scan aus, Prüfung `ArrD20`), `Cleanup.Tests/ArrDelete/`.

## m4-actions
- `Actions/Files`: `ILibraryFileSystem` (einzige Stelle zum Löschen/Verschieben, `RenameNoReplace` = `renameat2`/`renamex_np`, Rückfall `lstat`+`rename`, nie `File.Move`, Architekturtest `CleanupFileMoveTests`; Tests ersetzen es per DI), `CleanupFileSet` (Dateien ohne `FilesDeleted`, `path_outside`/`mount_missing`), `DeleteFilesAction`, `CleanupArmChecks` (Ordner da + Schreibtest über `ILibraryVolumes`; `ILibraryFileSystem` prüft seit dem Nachzug keine Ordner mehr).
- `Actions/Trash`: `TrashLayout` (`.snugshelf-trash/<Tag>/<CandidateId:N>-<MediaFileId:N>/<Datei>`, Retry sucht in allen Tagen), `MoveToTrashAction` (`StepLockKeys` `trash`, `diskFreePercent` über `CleanupConditions.UsesField` → `action_invalid`, Quelle weg und nicht im Papierkorb → Hinweis `cleanup.trash_lost`), `TrashService` (Restore, `DELETE` → Job), `TrashPurgeJobHandler` (fehlender Ordner wird übersprungen, Datei ohne Zeile → `cleanup.trash_orphaned`; `cleanup.trash_left` bleibt der Hinweis des Purge-Teilnehmers für entfernte Ordner).
- Tests: `Cleanup.Tests/Actions`, `IntegrationTests/Cleanup/Actions` (`ActionFixture` mit `FaultyFileSystem`, Scan ohne Wirkung).
