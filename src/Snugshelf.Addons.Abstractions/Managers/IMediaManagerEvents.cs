namespace Snugshelf.Addons.Abstractions.Managers;

/// <summary>
/// The trigger of a media manager (contract 1.5.0), a host service bound to the calling addon: ids of services of other
/// addons are ignored. The host maps the folders to libraries of the service's content kinds, ignores folders outside them
/// and runs debounced partial scans (30 s quiet, at most 5 min).
/// </summary>
public interface IMediaManagerEvents
{
    /// <summary>Files below <paramref name="localFolders"/> (local paths) of <paramref name="serviceId"/> changed.</summary>
    void FoldersChanged(Guid serviceId, IReadOnlyList<string> localFolders);
}

