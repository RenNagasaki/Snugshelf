# M8 spike: addon load context

Implementation plan: [2026-12-14-addon-load-context-spike](../plans/2026-12-14-addon-load-context-spike.md)

## Goal

Prove, before the loader plan of M8 wave 1 builds on it, that the loading model of ADDONS.md section 4.2 holds on
.NET 10: each addon in its own `AssemblyLoadContext`, the shared abstractions assembly (and the other shared
assemblies of section 4.2) resolved from the host's default context, two addons carrying conflicting versions of the
same library both working, and real data access through a query contract without any EF Core type crossing it. The
result and its consequences for the loader are recorded in ADDONS.md section 4.2, so the loader plan starts from
measured behaviour instead of assumptions.

## Starting point

- D159 (12) and ADDONS.md sections 2.1 and 4.2 fix the model; section 4.2 says "A spike (M8, before the loader) proves
  this with a conflicting package version"; section 11 assigns the permanent load-context test to the loader plan
  ("spike, then a test").
- `Snugshelf.Addons.Abstractions` does not exist yet (loader plan). There is no addon code in `src/`.
- Spikes of earlier milestones live in `tools/spikes/` (script plus a result `.md`, e.g. M6), outside the solution
  and outside CI.
- Decisions of this session (developer, 2026-12-14): the spike is a standalone throwaway mini solution under
  `tools/spikes/m8-addon-load-context/`, not in `Snugshelf.slnx` and not in CI; the version conflict uses
  Newtonsoft.Json 12.0.3 against 13.0.3 (spike only); the EF proof uses a stub `IItemQuery` without EF types,
  implemented by the spike host over the real `SnugshelfDbContext` on SQLite, plus a metadata check that neither the
  abstractions nor the addons reference an EF Core assembly.

## Scope

- Mini solution `tools/spikes/m8-addon-load-context/`: the spike projects opt out of the root central versions and
  lock files with their own `Directory.Build.props` and `Directory.Packages.props`; the referenced src projects keep
  the root settings and stay unchanged. `Spike.Addons.Abstractions` (stand-in contract, plus a 1.1.0.0 build for one
  fixture), fixture addons old, new, future and leaky, the spike host with a minimal load context.
- Script `tools/spikes/m8-addon-load-context.sh` that copies the inputs (tracked and untracked, not ignored) into a temp folder, builds and runs
  everything there (nothing is written into the checkout) and exits 1 when a check fails, 2 on a setup error.
- Result file `tools/spikes/m8-addon-load-context.md` (method, environment without names, output, findings).
- ADDONS.md section 4.2: the spike result and its consequences for the loader (shared assembly list, how to treat an
  addon compiled against other versions of shared assemblies, anything the spike disproves).
- Roadmap tick of the spike task, `tools/CLAUDE.md` spike line.

## Out of scope

- The real loader, `Snugshelf.Addons.Abstractions`, `IAddon` and builder of the contract, registries, `AddonState`,
  load checks, manifests and packages (loader plan, wave 1).
- A permanent test in `Snugshelf.slnx` or CI (loader plan, ADDONS.md section 11).
- Server views, installation and updates, neutral tables, first-party addon refactor, settings forms, Apple app,
  WebUI rebuild, Feedback J, D130, D131.
- Unloading (collectible contexts): ADDONS.md 4.2 loads at start only.
- Any change in `src/`, `tests/`, `Directory.Packages.props` or a lock file of the solution.

## Acceptance criteria

- [x] `tools/spikes/m8-addon-load-context.sh` runs with exit 0 (before and after the commit) and prints one line
      `PASS Cn <what> <values>` per check C1 to C8 of the implementation plan, with the concrete values compared.
- [x] C1 type identity: the entry types of addons old and new are assignable to the host's `IAddon`, and the
      `Spike.Addons.Abstractions` assembly they use is the default-context instance (no copy in an addon context).
- [x] C2 version conflict: addon old runs Newtonsoft.Json 12.0.0.0 in `addon:old`, addon new its own 13.0.0.0 in
      `addon:new`, the host 13.0.0.0 in the default context; each addon returns the exact expected JSON.
- [x] C3 control: `Spike.Addon.Old` loaded into the default context without an own context gets the host's 13.0.0.0
      or fails with a Newtonsoft.Json load exception; any other outcome fails the check.
- [x] C4 shared Microsoft.Extensions and System.Text.Json: addon old, built against
      Microsoft.Extensions.DependencyInjection.Abstractions and Options 9.0.0, registers and resolves a service and hands
      over `IOptions<T>` and `JsonSerializerOptions` with the host's types (assembly version 10.0.0.0 from the default
      context); no addon context holds a `Microsoft.Extensions.*` or `System.Text.Json` assembly.
- [x] C5 data access: addons old and new read through the stub `IItemQuery` (host implementation over
      `SnugshelfDbContext` on a fresh migrated SQLite database, `VisibleItemsFor` with an age limit) exactly
      `["Alpha", "Bravo"]` for the known viewer and nothing for an unknown viewer id.
- [x] C6 no EF type crosses the contract: the transitive metadata scan of `Spike.Addons.Abstractions` and the addon
      folders finds no `Microsoft.EntityFrameworkCore*` or `Snugshelf.Data*` reference, the public signatures of
      `Spike.Addons.Abstractions` contain no such type, and no addon context requested such an assembly.
- [x] C7 negative control: the same scans report the `Snugshelf.Data` reference and the `SnugshelfDbContext`
      signature of the leaky fixture.
- [x] C8 newer shared assembly: an addon built against `Spike.Addons.Abstractions` 1.1.0.0 fails before `Configure`
      returns, the failing step and exception type are printed, and the other addons still pass.
- [x] `tools/spikes/m8-addon-load-context.md` records date, SDK version, OS and architecture (no host or machine
      names, no paths), method, the PASS lines and the findings; ADDONS.md section 4.2 carries the result with its
      consequences for the loader plan.
- [x] Checkout hygiene: the ignored-file listing of `src` and `tools/spikes` is identical before and after a run, no
      lock file or `Directory.Packages.props` changes, only claimed paths change, the path grep finds nothing.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green for exactly the final tree.

## Post-merge checks

- After the developer's push: the origin/main pipeline is green, including the privacy gate before the mirror job.

## Open questions

None.
