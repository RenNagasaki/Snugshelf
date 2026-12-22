using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Integrations;

/// <summary>A date added a media manager reports for a file, with the addon id of that manager (D145, D166).</summary>
public readonly record struct ManagerDate(DateTimeOffset At, string AddonId);

/// <summary>
/// The date added of the media managers for <c>AddedAt</c> (D19, decision 13 of plan <c>m8-ext-requests-managers</c>):
/// one bulk lookup per scan, never per file. Keys are local Snugshelf paths. User: the scanner; implementation: the host.
/// </summary>
public interface IManagerDateAdded
{
    /// <summary>
    /// Every available media manager that serves <paramref name="content"/> and has a service row, restricted to files
    /// under <paramref name="libraryFolders"/>: per path the earliest plausible date any of them reports, with that
    /// manager's addon id (a tie keeps the manager first in registry order). Empty without such a manager.
    /// </summary>
    Task<IReadOnlyDictionary<string, ManagerDate>> GetByPathAsync(
        ContentKind content, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken);
}
