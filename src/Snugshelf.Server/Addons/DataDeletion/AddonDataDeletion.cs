using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.DataDeletion;

/// <summary>An addon whose data may be deleted: the <c>AddonState</c> row the job <c>addon-delete-data</c> targets.</summary>
public sealed record AddonDataDeletionTarget(Guid StateId, string AddonId)
{
    /// <summary>The job request of the deletion; <paramref name="userId"/> is the admin the audit names.</summary>
    public JobRequest JobRequest(Guid? userId) =>
        Core.Jobs.JobRequest.Create(JobKinds.AddonDeleteData, JobTargetTypes.Addon, StateId, new AddonDeleteDataJobParameters(userId));
}

/// <summary>Parameters of <c>addon-delete-data</c>: the admin who asked for it, for the audit.</summary>
public sealed record AddonDeleteDataJobParameters(Guid? UserId = null);

/// <summary>The preconditions of deleting a removed addon's data (work package scope item 13).</summary>
public interface IAddonDataDeletion
{
    /// <summary>
    /// The row of <paramref name="addonId"/> when its data may be deleted now: 404 <c>addon.not_found</c> without a row,
    /// 409 <c>addon.not_removed</c> unless its status is <c>missing</c> and its folder is gone or the row is a retired
    /// first-party addon (its folder goes with the data), 409 <c>addon.data_in_use</c> while libraries of its library
    /// types or non-archived import sources of it exist. Takes no lock.
    /// </summary>
    Task<AddonOutcome<AddonDataDeletionTarget>> CheckAsync(string addonId, CancellationToken cancellationToken);
}

/// <summary>
/// The checks of scope item 13. The addon's library types are the <c>libraryTypes</c> of its stored <c>Contributes</c>
/// that no loaded addon or built-in registers at this start; a row without <c>Contributes</c> counts every library whose
/// type is not registered at this start. Import sources count when their type is <c>&lt;addonId&gt;:*</c> or reserved for
/// the addon (<see cref="ReservedImportSources"/>) and they are not archived (archived ones keep their history, D44). A retired first-party row (<c>snugshelf.*</c>, <c>missing</c>,
/// no bundled file of this start names it) keeps its folder by design, so its folder does not refuse the deletion.
/// </summary>
public sealed class AddonDataDeletion(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ILibraryTypeRegistry libraryTypes,
    IFirstPartyBundle bundle,
    SnugshelfSettings settings) : IAddonDataDeletion
{
    public async Task<AddonOutcome<AddonDataDeletionTarget>> CheckAsync(string addonId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.AddonStates.AsNoTracking().SingleOrDefaultAsync(a => a.AddonId == addonId, cancellationToken).ConfigureAwait(false);
        if (row is null)
            return NotFound(addonId);
        if (await RefusalAsync(db, row, cancellationToken).ConfigureAwait(false) is { } problem)
            return problem;
        return new AddonDataDeletionTarget(row.Id, row.AddonId);
    }

    /// <summary>The refusal of <paramref name="row"/>, <c>null</c> when its data may be deleted now.</summary>
    internal async Task<AddonProblem?> RefusalAsync(SnugshelfDbContext db, AddonState row, CancellationToken cancellationToken)
    {
        if (row.Status != AddonStatus.Missing
            || (Directory.Exists(Folder(row.AddonId)) && !(await bundle.ReadAsync(cancellationToken).ConfigureAwait(false)).Retires(row.AddonId, row.Status)))
        {
            return new AddonProblem(StatusCodes.Status409Conflict, AddonInstallErrors.NotRemoved,
                $"The addon {row.AddonId} must be removed (status missing, folder gone) before its data can be deleted.");
        }

        var unregistered = await UnregisteredTypesAsync(db, row.Contributes, cancellationToken).ConfigureAwait(false);
        var libraries = await db.Libraries.AsNoTracking().Where(l => unregistered.Contains(l.Type)).Select(l => l.Type)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var prefix = ReservedImportSources.TypePrefix(row.AddonId);
        var reserved = ReservedImportSources.TypesOf(row.AddonId);
        var sources = await db.ImportSources.AsNoTracking()
            .CountAsync(s => s.ArchivedAt == null && (s.Type.StartsWith(prefix) || reserved.Contains(s.Type)), cancellationToken).ConfigureAwait(false);
        if (libraries.Count == 0 && sources == 0)
            return null;
        var types = libraries.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new AddonProblem(StatusCodes.Status409Conflict, AddonInstallErrors.DataInUse,
            $"The addon {row.AddonId} still has {libraries.Count} libraries ({string.Join(", ", types)}) and {sources} import sources.",
            AddonInstallErrors.DataInUseText(libraries.Count, sources, types));
    }

    /// <summary><c>/config/addons/&lt;id&gt;/</c> of <paramref name="addonId"/>.</summary>
    internal string Folder(string addonId) => Path.Combine(AddonLoader.AddonsRoot(settings), addonId);

    internal static AddonProblem NotFound(string addonId) =>
        new(StatusCodes.Status404NotFound, AddonErrors.NotFound, $"The addon {addonId} is not installed.");

    /// <summary>The library types counted as the addon's: unregistered ones from <c>Contributes</c>, or every unregistered type in use.</summary>
    private async Task<List<string>> UnregisteredTypesAsync(SnugshelfDbContext db, string? contributes, CancellationToken cancellationToken)
    {
        var candidates = contributes is null
            ? await db.Libraries.AsNoTracking().Select(l => l.Type).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false)
            : ContributedLibraryTypes(contributes);
        return [.. candidates.Where(t => !libraryTypes.IsRegistered(t)).Distinct(StringComparer.Ordinal)];
    }

    private static List<string> ContributedLibraryTypes(string contributes)
    {
        var parsed = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(contributes);
        return parsed is not null && parsed.TryGetValue(AddonContributes.LibraryTypes, out var types) ? types : [];
    }
}
