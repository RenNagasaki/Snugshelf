# Spike M8: addon load context

Date: 2026-12-14
Environment: .NET SDK 10.0.403, runtime Microsoft.NETCore.App 10.0.14, Darwin arm64 (macOS)
Script: `tools/spikes/m8-addon-load-context.sh` (mini solution `tools/spikes/m8-addon-load-context/`, outside
`Snugshelf.slnx` and CI). Plan: `docs/plans/archive/2026-12-14-addon-load-context-spike.md`. Result in the binding spec:
[ADDONS.md section 4.2](../../docs/features/ADDONS.md).

## Question

Does the loading model of ADDONS.md section 4.2 hold on .NET 10: each addon in its own `AssemblyLoadContext`, the
abstractions assembly and the other shared assemblies from the host's default context, two addons with conflicting
versions of one library both working, and data access through a query contract without any EF Core type crossing it?

## Method

- The script copies the inputs (tracked and untracked, not ignored) into a temp folder and builds there, so nothing
  is written into the checkout; the spike projects opt out of the root central versions and lock files, the
  referenced `src/Snugshelf.Core`, `Snugshelf.Data` and `Snugshelf.Data.Sqlite` keep the root settings.
- `Spike.Addons.Abstractions` (1.0.0.0) stands in for `Snugshelf.Addons.Abstractions`: `IAddon.Configure(IAddonBuilder)`,
  the builder with the addon's own `IServiceCollection` and the host's `IItemQuery`, `ItemSummary`, `SampleOptions`
  and an `IAddonProbe` the host asks after `Configure`. It depends on Microsoft.Extensions 9.0.0 (lowest baseline).
- Fixture addons, each published into its own folder:
  - `old`: Newtonsoft.Json 12.0.3 and Microsoft.Extensions.DependencyInjection.Abstractions and Options 9.0.0.
    12.0.3 carries GHSA-5crp-9r3c-p9vr; the advisory is suppressed in exactly this project because the old version is
    the point of the spike. It is never part of the server or the image.
  - `new`: Newtonsoft.Json 13.0.3, Microsoft.Extensions 10.0.15.
  - `future`: like `new`, but compiled against `Spike.Addons.Abstractions` 1.1.0.0 (one extra member it uses).
  - `leaky`: references `Snugshelf.Data` and exposes `SnugshelfDbContext` in a public signature; only scanned.
- The host references the abstractions, `Snugshelf.Data`, `Snugshelf.Data.Sqlite`, Newtonsoft.Json 13.0.3 and
  Microsoft.Extensions 10.0.15. `AddonLoadContext` (one per addon, named `addon:<name>`) uses an
  `AssemblyDependencyResolver` on the addon's main dll and returns null (default context) for a fixed shared list:
  `Spike.Addons.Abstractions`, `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Options`,
  `Microsoft.Extensions.Primitives`, `Microsoft.Extensions.Logging.Abstractions`, `System.Text.Json`. Every other name
  resolves from the addon's folder. Every requested name is logged per context.
- Data: a fresh SQLite database migrated by `DatabaseMigrator`, one library with "Alpha" and "Bravo" (age rating 12)
  and "Charlie" (18); the viewer has access to the library and `MaxAge` 12. The stub `IItemQuery` runs
  `db.VisibleItemsFor(viewer).OrderBy(i => i.SortTitle)` and maps to `ItemSummary`; an unknown viewer id yields nothing.
- Scans: System.Reflection.Metadata follows assembly references transitively among the addon folders and the host's
  `Spike.*` assemblies and flags `Microsoft.EntityFrameworkCore*` and `Snugshelf.Data*`; a reflection scan checks the
  public signatures; the load log shows whether an addon context ever asked for such a name.

## Output (host lines, verbatim)

```
SHARED Spike.Addons.Abstractions,Microsoft.Extensions.DependencyInjection.Abstractions,Microsoft.Extensions.Options,Microsoft.Extensions.Primitives,Microsoft.Extensions.Logging.Abstractions,System.Text.Json
PASS C1 type identity: old: assignable=True abstractions=1.0.0.0@Default copyInAddonContext=False; new: assignable=True abstractions=1.0.0.0@Default copyInAddonContext=False
PASS C2 version conflict: host: 13.0.0.0@Default; old: 12.0.0.0@addon:old ownCopy=True json={"Name":"old","Count":3}; new: 13.0.0.0@addon:new ownCopy=True json={"Name":"new","Count":3}
PASS C3 control without own context: loaded=True newtonsoft=13.0.0.0@Default
PASS C4 shared Microsoft.Extensions and System.Text.Json: Microsoft.Extensions.DependencyInjection.Abstractions=10.0.0.0@Default; Microsoft.Extensions.Options=10.0.0.0@Default; Microsoft.Extensions.Primitives=10.0.0.0@Default; System.Text.Json=10.0.0.0@Default; shippedDiAbstractions=9.0.0.0; IOptions<SampleOptions>.Greeting=old; JsonSerializerOptions host type=True; inAddonContexts=none
PASS C5 data access: old: known=[Alpha,Bravo] unknown=[]; new: known=[Alpha,Bravo] unknown=[]
PASS C6 no EF type crosses the contract: scanned=16 dlls referenceHits=0 signatureHits=0 addonContextRequests=0
PASS C7 negative control of C6: referenceHits=[Spike.Addon.Leaky -> Snugshelf.Data | Spike.Addon.Leaky -> Snugshelf.Data -> Microsoft.EntityFrameworkCore | Spike.Addon.Leaky -> Snugshelf.Data -> Microsoft.EntityFrameworkCore.Relational | Spike.Addon.Leaky -> Snugshelf.Data -> Microsoft.EntityFrameworkCore.Abstractions] (Snugshelf.Data=True, EF transitive=True) signatureHits=[LeakyContract.Pass : SnugshelfDbContext (Snugshelf.Data)]
PASS C8 newer shared assembly: future failed at step=type error=ReflectionTypeLoadException/FileNotFoundException file=Spike.Addons.Abstractions requested=1.1.0.0; old and new intact=True
```

Exit 0. After the run the ignored-file listing of `src` and `tools/spikes` was unchanged and no lock file changed.

## Findings

1. **Own context per addon works (C1, C2).** Addon old runs Newtonsoft.Json 12.0.0.0 in `addon:old` while the host
   holds 13.0.0.0 in the default context; addon new loads its own private 13.0.0.0 copy although the host has the
   same version. The contract types are the host's: one `Spike.Addons.Abstractions` instance, no copy in an addon
   context.
2. **Without its own context the conflict is silent (C3).** Loaded into the default context, addon old gets the
   host's 13.0.0.0 for its 12.0.0.0 reference without any error: the default context accepts a higher version. A
   behaviour change of the library would only show at runtime, so the own context is required, not optional.
3. **Older shared assemblies are unified upward (C4).** An addon built against Microsoft.Extensions 9.0.0 runs with
   the host's 10.0.0.0 DI abstractions, Options and Primitives; the 9.0.0 copies in its folder are never loaded.
   `IOptions<SampleOptions>` and `JsonSerializerOptions` keep their type identity across the boundary.
   `Microsoft.Extensions.Logging.Abstractions` is in the shared list but was not exercised.
4. **A newer shared assembly fails before `Configure` (C8).** An addon built against abstractions 1.1.0.0 on a host
   with 1.0.0.0 fails already when its types are loaded (`ReflectionTypeLoadException` with a
   `FileNotFoundException` for `Spike.Addons.Abstractions` 1.1.0.0, not a `FileLoadException`), so `Configure` never
   runs and the other addons stay intact. The error names neither the addon nor the version gap in a readable way.
   Measured on the stand-in abstractions only; that the same holds for a newer `Microsoft.Extensions.*` reference is a
   conclusion from the same default-context rule, not a measurement.
5. **The query contract is enough for real data access (C5).** Both addons read through `IItemQuery`, the host runs
   `VisibleItemsFor` on `SnugshelfDbContext`, and the addons see exactly the visible items without any EF type.
6. **The scan shape catches leaks (C6, C7).** Transitive metadata references plus public signatures plus the load
   log found nothing in the clean fixtures and found the leaky fixture's direct `Snugshelf.Data` reference, the EF
   assemblies behind it and the `SnugshelfDbContext` in its signature.
7. **Build notes for the loader's tests:** `dotnet build -o` redirects referenced projects too (the host is built
   into its own folder instead), and on macOS the temp folder must be used by its physical path: behind the
   `/var` symlink MSBuild saw the same projects under two paths and lost their references.
