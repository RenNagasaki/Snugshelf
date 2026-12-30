using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The connection test: version and kind, root folders with their mapped path, quality profiles, tags and how many entries lie
/// under a library folder of the kind.
/// </summary>
internal sealed class ArrConnectionTest(IAddonServices services, ArrServiceOpener opener, ArrApi api, ArrEntryLoader loader)
{
    public async Task<AddonResult> RunAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await services.FindInstanceAsync(id, cancellationToken).ConfigureAwait(false) is not { } service)
            return ArrAnswers.NotFound();
        var opened = await opener.OpenAsync(service, null, cancellationToken).ConfigureAwait(false);
        return opened.Code == ArrErrors.NotFound
            ? ArrAnswers.NotFound()
            : AddonResult.Json(await TestAsync(opened.Instance, cancellationToken).ConfigureAwait(false));
    }

    private async Task<ArrTestResult> TestAsync(ArrInstanceConnection instance, CancellationToken cancellationToken)
    {
        var result = new ArrTestResult(false, null, null, null, null, [], [], [], null);
        if (instance.Connection is not { } connection)
            return result with { Code = ArrErrors.ApiKeyUnreadable, Message = "The stored API key cannot be decrypted. Enter it again." };
        List<ArrRootFolder> roots;
        List<ArrQualityProfile> profiles;
        List<ArrTag> tags;
        try
        {
            var status = await api.GetStatusAsync(connection, cancellationToken).ConfigureAwait(false);
            result = result with { AppName = status.AppName, Version = status.Version };
            var expected = instance.Kind.ToString();
            if (!string.Equals(status.AppName, expected, StringComparison.OrdinalIgnoreCase))
                return result with { Code = ArrErrors.KindMismatch, Message = $"The instance is {status.AppName ?? "unknown"}, not {expected}." };
            roots = await api.GetRootFoldersAsync(connection, cancellationToken).ConfigureAwait(false);
            profiles = await api.GetQualityProfilesAsync(connection, cancellationToken).ConfigureAwait(false);
            tags = await api.GetTagsAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            return result with { Code = e.Code, Message = e.Message };
        }
        result = result with
        {
            RootFolders = [.. roots.Where(r => !string.IsNullOrEmpty(r.Path)).Select(r => RootFolder(r, instance.Mappings))],
            QualityProfiles = [.. profiles.Select(p => new ArrTestQualityProfile(p.Id, p.Name ?? string.Empty)).OrderBy(p => p.Id)],
            Tags = [.. tags.Select(t => new ArrTestTag(t.Id, t.Label ?? string.Empty)).OrderBy(t => t.Id)],
        };

        var libraries = await services.ListKindLibrariesAsync(cancellationToken).ConfigureAwait(false);
        var loaded = await loader.LoadAsync(instance, ArrLibraryFolders.FoldersOf(libraries, instance.Kind), cancellationToken).ConfigureAwait(false);
        if (loaded.State != ArrInstanceState.Ok)
            return result with { Code = loaded.Code, Message = "The instance did not list its entries." };
        var placed = loaded.Entries.Count(e => e.LocalPath is not null);
        return result with { Success = true, Ownership = new ArrOwnershipSummary(loaded.Entries.Count, placed, loaded.Entries.Count - placed) };
    }

    private static ArrTestRootFolder RootFolder(ArrRootFolder root, IReadOnlyList<PathMapping> mappings)
    {
        var local = ArrPathMapper.ToLocal(root.Path!, mappings);
        return new ArrTestRootFolder(root.Path!, root.Accessible, local, local is not null && Directory.Exists(local));
    }
}
