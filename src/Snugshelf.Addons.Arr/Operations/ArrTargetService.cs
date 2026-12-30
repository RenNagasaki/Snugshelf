using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The request target operations (D145). A target is checked in this order: name, fields of the kind, a free name, then profiles,
/// root folders and tags live against the instance. A committed change reports the holdings (D148).
/// </summary>
internal sealed class ArrTargetService(IAddonServices services, ArrServiceOpener opener, ArrApi api, ArrViews views, IRequestBackendEvents events)
{
    public const int MaxNameLength = 200;

    private const string Path = "/api/v1/integrations/arr/targets/";

    public Task<AddonResult> CreateAsync(Guid instanceId, ArrRequestTargetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ArrAnswers.RunAsync(async () =>
        {
            if (await services.FindInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false) is not { } instance)
                return ArrAnswers.NotFound();
            var (target, refused) = await CheckAsync(instance, input, null, ArrAnswers.NotFound, cancellationToken).ConfigureAwait(false);
            if (target is null)
                return refused!;
            var created = await services.CreateTargetAsync(instance.Id, target, cancellationToken).ConfigureAwait(false);
            events.HoldingsChanged(instance.Id);
            return AddonResult.Created(Path + created.Id, await views.TargetAsync(instance, created, cancellationToken).ConfigureAwait(false));
        }, ArrAnswers.NotFound);
    }

    public Task<AddonResult> UpdateAsync(Guid targetId, ArrRequestTargetInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ArrAnswers.RunAsync(async () =>
        {
            if (await FindAsync(targetId, cancellationToken).ConfigureAwait(false) is not { } stored)
                return ArrAnswers.TargetNotFound();
            if (input.Version is not { } version)
                return ArrAnswers.Problem(ArrErrors.TargetFieldInvalid, 400, "version_required");
            if (version != stored.Target.Version)
                return ArrAnswers.Problem(ArrErrors.VersionConflict, 409);
            var (target, refused) = await CheckAsync(stored.Instance, input, stored, ArrAnswers.TargetNotFound, cancellationToken).ConfigureAwait(false);
            if (target is null)
                return refused!;
            var changed = await services.UpdateTargetAsync(stored.Instance.Id, targetId, target, version, cancellationToken).ConfigureAwait(false);
            events.HoldingsChanged(stored.Instance.Id);
            return AddonResult.Json(await views.TargetAsync(stored.Instance, changed, cancellationToken).ConfigureAwait(false));
        }, ArrAnswers.TargetNotFound);
    }

    public Task<AddonResult> DeleteAsync(Guid targetId, CancellationToken cancellationToken) => ArrAnswers.RunAsync(async () =>
    {
        if (await FindAsync(targetId, cancellationToken).ConfigureAwait(false) is not { } stored)
            return ArrAnswers.TargetNotFound();
        await services.DeleteTargetAsync(stored.Instance.Id, targetId, cancellationToken).ConfigureAwait(false);
        events.HoldingsChanged(stored.Instance.Id);
        return AddonResult.NoContent();
    }, ArrAnswers.TargetNotFound);

    /// <summary>A target id comes without its instance, so every instance is looked through.</summary>
    private async Task<StoredTarget?> FindAsync(Guid targetId, CancellationToken cancellationToken)
    {
        foreach (var instance in await services.ListInstancesAsync(cancellationToken).ConfigureAwait(false))
        {
            var targets = await services.ListTargetsOrNoneAsync(instance.Id, cancellationToken).ConfigureAwait(false);
            if (targets.FirstOrDefault(t => t.Id == targetId) is { } target)
                return new StoredTarget(instance, target, targets);
        }
        return null;
    }

    /// <summary>Exactly one of the target to store and the refusal. <paramref name="stored"/> is the target to change, <c>null</c> for a new one.</summary>
    private async Task<(ServiceTargetInput? Target, AddonResult? Refused)> CheckAsync(ServiceRecord instance, ArrRequestTargetInput input, StoredTarget? stored,
        Func<AddonResult> notFound, CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaxNameLength)
            return (null, ArrAnswers.Problem(ArrErrors.TargetNameInvalid, 400, "length", "max", MaxNameLength));
        var kind = ArrKinds.Parse(instance.Kind);
        var fields = input.ToFields();
        if (ArrTargetValidation.CheckTarget(kind, fields) is { } error)
            return (null, ArrAnswers.Problem(error.Code, 400, error.Variant, error.Arguments));
        var siblings = stored?.Siblings ?? await services.ListTargetsAsync(instance.Id, cancellationToken).ConfigureAwait(false);
        if (siblings.Any(t => t.Id != stored?.Target.Id && string.Equals(t.Name, name, StringComparison.Ordinal)))
            return Invalid(ArrErrors.TargetNameTaken);

        var opened = await opener.OpenAsync(instance, null, cancellationToken).ConfigureAwait(false);
        if (opened.Code == ArrErrors.NotFound)
            return (null, notFound());
        if (opened.Instance.Connection is not { } connection)
            return (null, ArrAnswers.Problem(ArrErrors.ApiKeyUnreadable, 502));
        List<ArrQualityProfile> profiles;
        List<ArrRootFolder> roots;
        List<ArrTag> tags;
        try
        {
            profiles = await api.GetQualityProfilesAsync(connection, cancellationToken).ConfigureAwait(false);
            roots = await api.GetRootFoldersAsync(connection, cancellationToken).ConfigureAwait(false);
            tags = await api.GetTagsAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (ArrApiException e)
        {
            return (null, ArrAnswers.Problem(e.Code, 502));
        }

        if (new[] { fields.QualityProfileId, fields.AnimeQualityProfileId }.OfType<int>().Any(id => !profiles.Any(p => p.Id == id)))
            return Invalid(ArrErrors.TargetProfileInvalid);
        var root = KnownRoot(roots, fields.RootFolderPath!);
        var animeRoot = fields.AnimeRootFolderPath is null ? null : KnownRoot(roots, fields.AnimeRootFolderPath);
        if (root is null || (fields.AnimeRootFolderPath is not null && animeRoot is null))
            return Invalid(ArrErrors.TargetRootInvalid);
        var known = tags.Select(t => t.Id).ToHashSet();
        if ((fields.Tags ?? []).Concat(fields.AnimeTags ?? []).Any(t => !known.Contains(t)))
            return Invalid(ArrErrors.TargetTagInvalid);

        return (new ServiceTargetInput(ArrKinds.ContentOf(kind), name, input.Is4K == true ? ServiceRules.Uhd : ServiceRules.Standard, input.IsDefault ?? false,
            ArrTargetValidation.Normalize(kind, fields, root, animeRoot).Write()), null);

        static (ServiceTargetInput?, AddonResult?) Invalid(string code) => (null, ArrAnswers.Problem(code, 400));
    }

    /// <summary>The root folder as the instance spells it, compared without trailing separators (Windows paths case-insensitive).</summary>
    private static string? KnownRoot(IEnumerable<ArrRootFolder> roots, string path)
    {
        var wanted = LocalPaths.TrimEnd(path);
        var comparison = LocalPaths.IsWindows(wanted) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return roots.Select(r => r.Path).FirstOrDefault(r => r is not null && string.Equals(LocalPaths.TrimEnd(r), wanted, comparison));
    }

    private sealed record StoredTarget(ServiceRecord Instance, ServiceTargetRecord Target, IReadOnlyList<ServiceTargetRecord> Siblings);
}
