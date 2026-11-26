# CLAUDE.md: Regel-Engine (`Snugshelf.Cleanup/Rules`, M4 Welle 1)

Wörtlich aus `src/Snugshelf.Cleanup/CLAUDE.md` verschoben (2026-11-25, Größenbudget). Verträge, Schritt-Schleife und Welle 0 dort.

## m4-rules
- **Auswertung** `Rules/CleanupEvaluator` (rein, dreiwertig: *arr down/Platz unbekannt = kein Treffer, Code in `Reasons`), Eingaben `CleanupSnapshots.cs`, Zählmenge `CleanupUserSetBuilder` (leere Menge: jede `watchedBy` falsch, auch `noUser`). `Reasons` = Felder der tragenden Bedingungen.
- **Matcher** `CleanupMatcher` (einziger `db.Items`-Leser): Batches zu `BatchSize` 500, `EvaluateAsync` für die Vorschau (auch Gehaltene/Unbekannte). Platz über `ILibraryVolumes.FreePercent`. Namen in Vergleichsform über `Core/Items/TextKeys.NameKey` (wie `MetadataLinks.Key`), Auflösungsklassen über `Core/Items/VideoResolutions` (auch `Metadata.Items.ItemResolutions`).
- **Dienst** `CleanupRuleService` (Ergebnis ohne Code: 400 → `request.invalid`, 409 → `item.conflict` im Endpunkt), `arm` mit gesperrtem User der festen Auswahl → 409 `cleanup.rule.user_invalid`. Vorlagen `CleanupRuleTemplates`. `PUT`: `null` = unverändert, Limits entfernen nur über `clearMaxItemsPerRun`/`clearMaxBytesPerRun` (D115, nie zusammen mit einem Wert), `schedule` über `""`, User über `[]`.
- Tests `Cleanup.Tests/Rules`, `IntegrationTests/Cleanup/Rules`.
