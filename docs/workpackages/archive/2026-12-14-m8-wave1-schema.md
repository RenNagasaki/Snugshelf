# M8 wave 1 schema: addon and catalogue tables, abstractions project

Implementation plan: [2026-12-14-m8-wave1-schema](../plans/2026-12-14-m8-wave1-schema.md)

## Goal

Give both M8 wave 1 plans ("Server views" and "Addon contract and loader") every table and column they need and the
`Snugshelf.Addons.Abstractions` project, in one serial step on `main`, so that the two plans run in parallel without
migrations (plan-cli allows only one claimed plan with migrations) and with disjoint claims (developer decisions of
2026-12-14, recorded as D160 by this plan).

## Starting point

- D159 spec: ADDONS.md 4.2 (`AddonState`), 6.2 (`AddonData`), VIEWS.md 6.2 (`ClientCatalogue`), VIEWS.md 8.2 and 8.3
  (sections on the server, block user, admin contact: model changes of the "Server views" task); spike result in
  ADDONS.md 4.2 and `tools/spikes/m8-addon-load-context.md`. DATA_MODEL still says the refactor plan creates the
  addon and catalogue tables.
- `SecurityAudit.Kind` is the enum `SecurityAuditKind` stored as string with max length 40
  (`AuthConfigurations.cs:111`); addon audit kinds are `<addonId>:<name>` (ADDONS.md 3), addon ids up to 100
  characters.
- `Directory.Packages.props` has no `Microsoft.Extensions.*` entries; the solution resolves them transitively at
  10.0.15 with `CentralPackageTransitivePinningEnabled`. Every project inherits `VersionPrefix 0.1.0`.
- No addon, view or catalogue code exists in `src/` or `tests/`.

## Scope

Entities follow the model rules of DATABASE.md (GUIDv7 `Id` from `Entity`, `Version` concurrency where rows are
updated, enums stored as strings through an explicit value map to the spec spellings, e.g. `user-item`, `loaded`).
One migration `AddM8Wave1Schema` for both providers via `tools/add-migration.sh`:

- **`AddonState`**: `Id`; `AddonId` (unique, at most 100, CHECK lowercase); `InstalledVersion`; `PendingVersion`
  (nullable); `Enabled`; `Status` (`loaded`, `failed`, `disabled`, `missing`); `Reason` (nullable); `TrustedPublisherKey`
  (nullable); `InstalledByUserId` (nullable, FK `SET NULL`); `StoreSchemaVersion` (version of the stored `AddonData`,
  needed by the 6.2 check; added to the 4.2 column list); display data of the last loaded manifest `Names` (JSON text
  like the manifest's `names`), `Publisher`, `License` (developer decision: a missing addon shows its last known name);
  `CreatedAt`, `UpdatedAt`, `Version`. `InstalledVersion` names the extracted folder `/config/addons/<id>/<version>/`
  that loads (ADDONS.md 7.3 layout, wave 1 load source).
- **`AddonData`**: `Id`; `AddonId` (at most 100); `Scope` (`global`, `library`, `item`, `user`, `user-item`); nullable
  `LibraryId`, `ItemId` (FKs `CASCADE`: a store write racing a purge or merge never fails the job; the participants
  still delete and re-point explicitly; a store write on a gone item fails for the addon, developer decision
  2026-12-14) and `UserId` (FK `RESTRICT`, rows go through the user deletion step); `Key` (at most 200); `Value` (JSON text; the 256 KiB and `Addons:StoreLimitMiB`
  limits belong to the loader's store); `UpdatedAt`; `Version`. CHECK `CK_AddonData_ScopeIds` (`global` no id,
  `library` only `LibraryId`, `item` only `ItemId`, `user` only `UserId`, `user-item` `UserId` and `ItemId`). Uniqueness
  per scope by five filtered unique indexes on (`AddonId`, scope ids, `Key`) filtered by `Scope`, the pattern of
  `RecommendationConfiguration` (no derived key column, so re-pointing an id cannot leave a stale key). Index and
  constraint names are explicit, and filter and CHECK texts are built from the same constants as the value map.
- **`ClientCatalogue`**: `Id`; `Hash` (unique, 64 lowercase hex); `Document` (normalized JSON text; size limit enforced
  by Server views at registration); `CreatedAt`; `LastUsedAt`.
- **Server views model changes** (developer decision 2026-12-14): `User.Sections` (nullable JSON text like
  `User.SidebarOrder`; format and validation belong to Server views); table **`UserBlock`** (`Id`, `BlockerUserId`,
  `BlockedUserId` (both FK `RESTRICT`), `CreatedAt`; unique pair; CHECK blocker != blocked);
  `ServerSettings.AdminContact` (nullable, at most 500).
- **`SecurityAudit.Kind`**: max length 40 -> 200; the CLR type stays `SecurityAuditKind` (the loader plan switches it
  to a string type; this plan proves that switch needs no migration).
- **Lifecycle** in `src/Snugshelf.Data/Addons/` (module name `addons`) and `src/Snugshelf.Data/Users/`:
  - `IItemPurgeParticipant`: for `ItemPurge` and every `LibraryDelete` batch, delete `item` and `user-item` rows of the
    batch's item ids (descendants included, as the purger passes them); in the final `LibraryDelete` batch delete the
    `library` rows.
  - `IItemMergeParticipant` with the default `keep-target` for every row: on a clash (same addon, scope, user and key at
    the target) the source row is deleted first, otherwise the source row is re-pointed to the target (the loader plan
    adds `keep-newer` and `custom`).
  - `IUserDeletionStep`s: `AddonData` `user` and `user-item` rows deleted; `AddonState.InstalledByUserId` set to null;
    `UserBlock` rows deleted in both directions. The export of blocks belongs to Server views.
- **`src/Snugshelf.Addons.Abstractions`**: AGPL-3.0, own `VersionPrefix 1.0.0` (contract version, independent of the
  server, ADDONS.md 2.1), guarded by `TreatAsLocalProperty` for `Version`, `VersionPrefix`, `VersionSuffix`,
  `AssemblyVersion`, `FileVersion`, `InformationalVersion`, because the image build passes `/p:Version` to every
  project (`Dockerfile`); package references `Microsoft.Extensions.DependencyInjection.Abstractions`,
  `Microsoft.Extensions.Options`, `Microsoft.Extensions.Logging.Abstractions` with `VersionOverride="10.0.0"` against
  central entries at the version the solution resolves (10.0.15), lock files regenerated; one placeholder type;
  `CLAUDE.md` of the project (unit "read first"). `tests/Snugshelf.Addons.Abstractions.Tests`. Both in `Snugshelf.slnx`;
  `Layering.cs` row (references nothing of the solution) and the edge `Snugshelf.Server` -> abstractions with the
  `ProjectReference` in `Snugshelf.Server.csproj` (so neither wave 1 plan has to touch them; module references come
  with wave 2); ArchitectureTests references the project and gets a rule
  that the abstractions use no EF Core, ASP.NET Core, Npgsql, SQLite or `Snugshelf.Core`/`Snugshelf.Data` namespace.

## Out of scope

- Any loader, store service, registry, endpoint or view code (plans "Addon contract and loader" and "Server views"),
  including the switch of `SecurityAudit.Kind` to a string type and the export part of `UserBlock`.
- The housekeeping of unused `ClientCatalogue` rows, `LastUsedAt` writes, the catalogue size limit (Server views).
- The addon store size limit, merge policies beyond `keep-target`, export parts of `AddonData` (loader plan).
- Neutral tables of ADDONS.md 6.3, installation, signatures (wave 2). Feedback J cannot be claimed while this plan is.

## Acceptance criteria

- [x] Migration `AddM8Wave1Schema` exists for Postgres and SQLite, `tools/check-migrations.sh` is green, the `Up`
  script of neither provider rebuilds a table (`dotnet ef migrations script` output has no `ef_temp_`; the SQLite
  `Down` may rebuild `User` and `ServerSettings`), and `Down` to the previous migration and `Up` again work on both providers
  with an existing 40-character `SecurityAudit` row surviving both directions (integration test).
- [x] `AddonData`: per scope a second row with the same addon, scope ids and key is refused, rows of another addon,
  user or item are accepted; a row whose ids do not match its scope is refused by `CK_AddonData_ScopeIds`; an
  upper-case `AddonState.AddonId` is refused (integration tests, both providers).
- [x] Purging a series deletes the `item` and `user-item` rows of the series, its seasons and episodes and keeps other
  items' rows; deleting a library with items deletes their `item` rows and the `library` rows; merging keeps the
  target's row on a clash (source row gone) and re-points the source row otherwise, after which a second row with the
  same key at the target is refused (integration tests, both providers).
- [x] Deleting a user deletes their `user` and `user-item` rows and their `UserBlock` rows in both directions and sets
  `AddonState.InstalledByUserId` to null; `UserDeletionTableTests` passes with the new tables.
- [x] `UserBlock` refuses a duplicate pair and a self-block; `User.Sections` and `ServerSettings.AdminContact`
  round-trip (integration tests, both providers).
- [x] The model reports max length 200 for `SecurityAudit.Kind`; on Postgres the column is `character varying(200)`,
  a 200-character value inserted by SQL is accepted and a 201-character one refused.
- [x] Switching `SecurityAudit.Kind` to `string` (same configuration) produces no pending model change (checked with
  `tools/check-migrations.sh` on a discarded scratch change; result recorded in the plan).
- [x] `Snugshelf.Addons.Abstractions` requests exactly `[10.0.0, )` for the three Microsoft.Extensions packages (its
  `packages.lock.json`), has version 1.0.0, and keeps assembly version 1.0.0.0 when built with `/p:Version=9.9.9-test`, and references no `Snugshelf.*`, EF Core or
  ASP.NET Core assembly
  (`Snugshelf.Addons.Abstractions.Tests` and the architecture tests, which now run for the project).
- [x] Docs: DATA_MODEL rows for every new table and column (and its addon section says the core tables exist since this
  step), DATABASE.md notes on the migration, ADDONS.md 2.1 (`Views` namespace owned by Server views) and 4.2
  (`StoreSchemaVersion`, display data, load source), ARCHITECTURE sections 3 and 7, `src/Snugshelf.Data/CLAUDE.md`
  "Addons" section, root `CLAUDE.md` unit rows, D160 in OPEN_QUESTIONS, TESTPLAN section 26.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` on exactly the final tree, and the new and touched integration
  test classes green on their own.

## Post-merge checks

- The origin/main pipeline after the developer's push is green (qualified CI: `migrations:check`, `test:server:pg18`).

## Open questions

None.
