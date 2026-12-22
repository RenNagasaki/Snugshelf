using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// A request backend of an addon as read at load (contract 1.5.0): its kind and static members, fixed for the start. The
/// catalogue provider ids are checked for their form only; a provider need not be registered.
/// </summary>
public sealed record AddonRequestBackend(
    string Kind,
    Type BackendType,
    IReadOnlyList<string> ContentKinds,
    IReadOnlyList<RequestCatalogueSupport> CatalogueSupport,
    bool SupportsAdvancedOptions);

/// <summary>A media manager of an addon as read at load (contract 1.5.0): its kind and static members, fixed for the start.</summary>
public sealed record AddonMediaManager(
    string Kind,
    Type ManagerType,
    IReadOnlyList<string> ContentKinds,
    IReadOnlyList<ManagerActionKind> ActionKinds);

public static partial class AddonContributionValidator
{
    /// <summary>The translation key of a request backend kind's label.</summary>
    public static string RequestBackendLabelKey(string kind) => "requestBackends." + kind;

    /// <summary>The translation key of a media manager kind's label.</summary>
    public static string MediaManagerLabelKey(string kind) => "mediaManagers." + kind;

    private static (List<AddonRequestBackend> Backends, List<AddonMediaManager> Managers) CheckServices(
        AddonContributions contributions, IServiceProvider services, AddonTexts texts)
    {
        CheckServiceKinds("request backend", contributions.RequestBackends.Select(r => r.Kind));
        CheckServiceKinds("media manager", contributions.MediaManagers.Select(r => r.Kind));

        var backends = new List<AddonRequestBackend>();
        foreach (var registration in contributions.RequestBackends)
        {
            var backend = ReadRequestBackend(registration, services);
            var what = $"request backend '{backend.Kind}'";
            CheckContentKinds(what, backend.ContentKinds);
            foreach (var support in backend.CatalogueSupport)
                CheckCatalogueSupport(what, support, backend.ContentKinds);
            Unique($"catalogue support of {what} for content kind", backend.CatalogueSupport.Select(s => s.ContentKind));
            if (backend.ContentKinds.FirstOrDefault(k => !backend.CatalogueSupport.Any(s => s.ContentKind == k)) is { } unsupported)
                Fail($"{what}: the content kind '{unsupported}' has no catalogue support.");
            RequireEnglish(texts, RequestBackendLabelKey(backend.Kind), what);
            backends.Add(backend);
        }

        var managers = new List<AddonMediaManager>();
        foreach (var registration in contributions.MediaManagers)
        {
            var manager = ReadMediaManager(registration, services);
            var what = $"media manager '{manager.Kind}'";
            CheckContentKinds(what, manager.ContentKinds);
            if (manager.ActionKinds.FirstOrDefault(a => !ServiceRules.IsValidActionKind(a.Kind)) is { } badAction)
                Fail($"{what}: the action kind '{badAction.Kind}' does not match {ServiceRules.ActionKindPattern}.");
            if (manager.ActionKinds.FirstOrDefault(a => !ServiceRules.IsValidAuditDetailName(a.AuditDetailName)) is { } badName)
                Fail($"{what}: the audit detail name '{badName.AuditDetailName}' of action kind '{badName.Kind}' does not match {ServiceRules.AuditDetailNamePattern}.");
            Unique($"action kind of {what}", manager.ActionKinds.Select(a => a.Kind));
            RequireEnglish(texts, MediaManagerLabelKey(manager.Kind), what);
            managers.Add(manager);
        }
        return (backends, managers);
    }

    private static void CheckServiceKinds(string what, IEnumerable<string> kinds)
    {
        var list = kinds.ToList();
        if (list.FirstOrDefault(k => !ServiceRules.IsValidKind(k)) is { } bad)
            Fail($"{what} '{bad}': the kind does not match {ServiceRules.KindPattern}.");
        Unique(what, list);
    }

    private static void CheckContentKinds(string what, IReadOnlyList<string> contentKinds)
    {
        if (contentKinds.Count == 0)
            Fail($"{what} serves no content kind.");
        if (contentKinds.FirstOrDefault(k => !ServiceRules.IsContentKind(k)) is { } unknown)
            Fail($"{what}: the content kind '{unknown}' is neither '{ServiceRules.Movie}' nor '{ServiceRules.Series}'.");
        Unique($"content kind of {what}", contentKinds);
    }

    private static void CheckCatalogueSupport(string what, RequestCatalogueSupport support, IReadOnlyList<string> contentKinds)
    {
        if (!contentKinds.Contains(support.ContentKind, StringComparer.Ordinal))
            Fail($"{what}: the catalogue support names the content kind '{support.ContentKind}', which the backend does not serve.");
        var ids = support.ProviderIds.Concat(support.AlternateProviderIds).Concat(support.RequiredAlternateProviderIds);
        if (ids.FirstOrDefault(id => !ProviderRules.IsValidId(id)) is { } badId)
            Fail($"{what}: the catalogue provider id '{badId}' for content kind '{support.ContentKind}' does not match {ProviderRules.IdPattern}.");
        if (support.RequiredAlternateProviderIds.FirstOrDefault(id => !support.AlternateProviderIds.Contains(id, StringComparer.Ordinal)) is { } notAlternate)
            Fail($"{what}: the required alternate provider '{notAlternate}' for content kind '{support.ContentKind}' is not among its alternate providers.");
    }

    private static AddonRequestBackend ReadRequestBackend(AddonRequestBackendRegistration registration, IServiceProvider services) =>
        ReadProvider("request backend", registration.Kind, registration.BackendType, services, (IRequestBackend backend) =>
            new AddonRequestBackend(
                registration.Kind,
                registration.BackendType,
                [.. backend.ContentKinds ?? throw new InvalidOperationException("its content kinds are null.")],
                [.. (backend.CatalogueSupport ?? throw new InvalidOperationException("its catalogue support is null."))
                    .Select(s => s is null ? throw new InvalidOperationException("it lists a null catalogue support.")
                        : s with
                        {
                            ProviderIds = [.. s.ProviderIds ?? throw new InvalidOperationException("the provider ids of a catalogue support are null.")],
                            AlternateProviderIds = [.. s.AlternateProviderIds ?? throw new InvalidOperationException("the alternate provider ids of a catalogue support are null.")],
                            RequiredAlternateProviderIds = [.. s.RequiredAlternateProviderIds ?? throw new InvalidOperationException("the required alternate provider ids of a catalogue support are null.")],
                        })],
                backend.SupportsAdvancedOptions));

    private static AddonMediaManager ReadMediaManager(AddonMediaManagerRegistration registration, IServiceProvider services) =>
        ReadProvider("media manager", registration.Kind, registration.ManagerType, services, (IMediaManager manager) =>
            new AddonMediaManager(
                registration.Kind,
                registration.ManagerType,
                [.. manager.ContentKinds ?? throw new InvalidOperationException("its content kinds are null.")],
                [.. (manager.ActionKinds ?? throw new InvalidOperationException("its action kinds are null."))
                    .Select(a => a ?? throw new InvalidOperationException("it lists a null action kind."))]));
}
