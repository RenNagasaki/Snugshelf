# CLAUDE.md: `Snugshelf.Addons.Abstractions`

- The addon contract (D159, binding text `docs/features/ADDONS.md`; created empty by D160). License AGPL-3.0 like the repo.
- Own version: 1.2.0 (1.1.0 added theme sources, D162; 1.2.0 the view document model, M8 server views), never the server's (`TreatAsLocalProperty` keeps `/p:Version` out). Raise it only by the contract rules of ADDONS.md.
- References nothing of the solution. Microsoft.Extensions packages at the baseline 10.0.0 through `VersionOverride` in the csproj, never the server's current version (an addon built against it must run on every newer server). `tests/Snugshelf.Addons.Abstractions.Tests/BaselineTests` checks the lock file, the version and the references; `ArchitectureTests` keep EF Core, ASP.NET Core, the providers and every `Snugshelf.*` namespace out.
- Ownership in M8 wave 1: `Views/` (document model of VIEWS.md) belongs to the Server views plan, everything else to the "Addon contract and loader" plan.
- `ContractInfo.Version` (const, 1.2.0) must equal the assembly version; `BaselineTests` checks both.

## Layout (one namespace per folder, `Snugshelf.Addons.Abstractions.<Folder>`)

| Folder | Holds |
|---|---|
| root | `IAddon` (entry point), `AddonContext` (id, version, folder, logging, clock), `AddonNames` (local name rule `^[a-z0-9][a-z0-9-]{0,63}$`, the host prefixes `<addonId>:`), `IAddonNotices`, `ContractInfo` |
| `Building/` | `IAddonBuilder`: `Services` plus one method group per registry of ADDONS.md 3; implemented by the host, which validates everything after `Configure` |
| `Jobs/` | job handler and context, `AddonJobFailedException`, `IAddonTimer`, `IAddonJobScheduler`, `AddonLockKey` (keys `addon:<rank>:<addonId>:<name>[:<suffix>]`, band 100..199), `IAddonLocks` |
| `Events/` | client events (`AddonSubscriber`, `IAddonClientEvents`), domain event records (`AddonItemPurged`, `AddonLibraryDeleted`, `AddonUserDeleted`, `AddonItemIdentityChanged`) and `IAddonEventHandler<T>` |
| `Store/` | `IAddonStore` over `AddonData` (`AddonStoreTarget` per scope, typed results, never throws for limit or conflict), `IAddonStoreUpgrade`, merge policy and callback, lifecycle callback records (user deletion, purge, merge), `IAddonExportPart` |
| `Settings/` | `IAddonSettings` |
| `Security/` | `IAddonAudit`, `IAddonSecrets`, `AddonCspDirective` |
| `Http/` | endpoint abstraction without ASP.NET types: `AddonRequest`, `AddonResult` (closed set of sealed results), policies, rate limits, `IAddonEndpointBuilder` (OpenAPI types), `IAddonHttpClients` |
| `Items/` | `IItemQuery`, `ILibraryQuery` (limit 500), `AddonViewer`, `ItemSummary`, `LibrarySummary`, `IAddonHomeHub` |
| `Lifecycle/` | D63 steps: housekeeping (result `More`), restore follow-up, start-up |
| `Health/` | `IAddonHealthCheck`, `AddonHealthResult` (`Healthy` or `Degraded`, never unhealthy) |
| `Themes/` | `IThemeSource` (contract 1.1.0, `AddThemeSource<T>(name)`, manifest `contributes.themeSources`): `ThemeQuery` (`movie`/`series`, title, year, external IDs, original language) to `ThemeCandidate` (URL, ISO 639-1 language or null, audio media type); the host downloads, filters by language and caps each call at 10 s |
| `Views/` | View document model of VIEWS.md 4 and 5 (contract 1.2.0), immutable records with `required`/`init` checks: `ViewDocument` (`ViewKind`, `ViewAppearance`, `ViewImage`), `ViewSection` (`SectionA11y`, `SectionFocus`), `SectionData` (`Items` JsonArray or `Item` JsonObject, never both; nodes shared, clone before changing) with `DataSource`, `Block` (`BlockA11y` incl. `Decorative`), `ValueMap` (ordered props/params/body, unknown members kept), `PropValue` = `LiteralValue` or `Binding` (`{ "$bind": path }`; a literal object with `$bind` is refused), `BindingPath` (1..8 segments `[A-Za-z0-9_]+`, else `ArgumentException`), sealed `ViewAction` set with discriminator `type` (toggle `on`/`off` written with `type`; `call`/`submit`/source URLs must start with `/api/v1/`, method an upper-case HTTP verb) and `CallThen` (`refresh`/`navigate`/`replace`/`back`/`toast`), `FieldProps`/`FormBlocks` (a `form` holds fields as `children`, values as prop `values`, submit as `action`). `ViewJson.Options` (read-only, camelCase, nulls omitted except `redirect`, `appearance.backdrop`, `source.next`, `source.etag`); `ViewJson.Deserialize<T>` turns every refusal into `JsonException`. The resolver and binding-position rules live in the host (`Server/Views/Resolution`) |
