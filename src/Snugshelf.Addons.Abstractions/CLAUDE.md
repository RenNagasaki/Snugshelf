# CLAUDE.md: `Snugshelf.Addons.Abstractions`

- The addon contract (D159, binding text `docs/features/ADDONS.md`; created empty by D160). License AGPL-3.0 like the repo.
- Own version: 1.0.0, never the server's (`TreatAsLocalProperty` keeps `/p:Version` out). Raise it only by the contract rules of ADDONS.md.
- References nothing of the solution. Microsoft.Extensions packages at the baseline 10.0.0 through `VersionOverride` in the csproj, never the server's current version (an addon built against it must run on every newer server). `tests/Snugshelf.Addons.Abstractions.Tests/BaselineTests` checks the lock file, the version and the references; `ArchitectureTests` keep EF Core, ASP.NET Core, the providers and every `Snugshelf.*` namespace out.
- Ownership in M8 wave 1: `Views/` (document model of VIEWS.md) belongs to the Server views plan, everything else to the "Addon contract and loader" plan.
