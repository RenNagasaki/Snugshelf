using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>Instances and request targets as the API shows them, with the warnings of their root folders (D145).</summary>
internal sealed class ArrViews(IAddonServices services)
{
    /// <summary>By name, each with its targets: standard before 4K, default first, then by name.</summary>
    public async Task<List<ArrInstanceView>> InstancesAsync(IReadOnlyList<ServiceRecord> instances, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instances);
        var targets = new Dictionary<Guid, IReadOnlyList<ServiceTargetRecord>>();
        foreach (var instance in instances)
            targets[instance.Id] = await services.ListTargetsOrNoneAsync(instance.Id, cancellationToken).ConfigureAwait(false);
        var libraries = targets.Values.All(t => t.Count == 0) ? [] : await services.ListKindLibrariesAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. instances.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id).Select(instance => Instance(instance,
            [
                .. targets[instance.Id].OrderBy(t => t.Quality == ServiceRules.Uhd).ThenByDescending(t => t.IsDefault)
                    .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id).Select(t => Target(instance, t, libraries)),
            ])),
        ];
    }

    public async Task<ArrInstanceView> InstanceAsync(ServiceRecord instance, CancellationToken cancellationToken) =>
        (await InstancesAsync([instance], cancellationToken).ConfigureAwait(false))[0];

    public async Task<ArrRequestTargetView> TargetAsync(ServiceRecord instance, ServiceTargetRecord target, CancellationToken cancellationToken) =>
        Target(instance, target, await services.ListKindLibrariesAsync(cancellationToken).ConfigureAwait(false));

    public static ArrInstanceView Instance(ServiceRecord instance, List<ArrRequestTargetView> targets)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var settings = ArrConnections.SettingsOf(instance);
        return new(instance.Id, ArrKinds.Parse(instance.Kind), instance.Name, instance.BaseUrl, settings.PathMappings, settings.RemoveEntryAfterDelete,
            instance.HasWebhookSecret, instance.CreatedAt, targets);
    }

    private static ArrRequestTargetView Target(ServiceRecord instance, ServiceTargetRecord target, IReadOnlyList<ArrKindLibrary> libraries)
    {
        var kind = ArrKinds.Parse(instance.Kind);
        // A row the *arr code did not write reads as the record's defaults.
        var settings = ArrTargetSettings.Parse(target.SettingsJson) ?? new ArrTargetSettings();
        return new(
            target.Id,
            target.ServiceId,
            kind,
            target.Name,
            target.Quality == ServiceRules.Uhd,
            target.IsDefault,
            settings.QualityProfileId,
            settings.RootFolderPath,
            settings.Tags,
            settings.MinimumAvailability,
            settings.SeriesType,
            settings.SeasonFolders,
            settings.AnimeQualityProfileId,
            settings.AnimeRootFolderPath,
            settings.AnimeTags,
            settings.SearchOnAdd,
            target.Version,
            Warnings(settings, ArrConnections.SettingsOf(instance).PathMappings, ArrLibraryFolders.FoldersOf(libraries, kind)),
            target.CreatedAt,
            settings.TagRequestsWithUser);
    }

    private static List<string> Warnings(ArrTargetSettings settings, IReadOnlyList<PathMapping> mappings, IReadOnlyList<string> folders)
    {
        var outside = new[] { settings.RootFolderPath, settings.AnimeRootFolderPath }.OfType<string>()
            .Any(root => ArrPathMapper.ToLocal(root, mappings) is not { } local || !ArrLibraryFolders.IsUnderAny(local, folders));
        return outside ? [ArrErrors.TargetRootOutsideLibraries] : [];
    }
}
