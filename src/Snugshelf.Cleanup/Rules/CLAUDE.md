# CLAUDE.md: Rule engine (`Snugshelf.Cleanup/Rules`, M4 wave 1)

Moved verbatim from `src/Snugshelf.Cleanup/CLAUDE.md` (2026-11-25, size budget). Contracts, step loop and wave 0 there.

## m4-rules
- **Evaluation** `Rules/CleanupEvaluator` (pure, three-valued: *arr down/free space unknown = no hit, code in `Reasons`), inputs `CleanupSnapshots.cs`, counting set `CleanupUserSetBuilder` (empty set: every `watchedBy` false, also `noUser`). `Reasons` = fields of the deciding conditions.
- **Matcher** `CleanupMatcher` (the only `db.Items` reader): batches of `BatchSize` 500, `EvaluateAsync` for the preview (also held/unknown ones). Free space via `ILibraryVolumes.FreePercent`. Names in comparison form via `Core/Items/TextKeys.NameKey` (like `MetadataLinks.Key`), resolution classes via `Core/Items/VideoResolutions` (also `Metadata.Items.ItemResolutions`).
- **Service** `CleanupRuleService` (result without code: 400 -> `request.invalid`, 409 -> `item.conflict` in the endpoint), `arm` with a disabled user of the fixed selection -> 409 `cleanup.rule.user_invalid`. Templates `CleanupRuleTemplates`. `PUT`: `null` = unchanged, limits are removed only via `clearMaxItemsPerRun`/`clearMaxBytesPerRun` (D115, never together with a value), `schedule` via `""`, users via `[]`.
- Clips libraries (M6 `m6-clips`): the library check refuses them with `cleanup.rule.library_invalid` before the scope check (every scope, create and `PUT`).
- Tests `Cleanup.Tests/Rules`, `IntegrationTests/Cleanup/Rules`.
