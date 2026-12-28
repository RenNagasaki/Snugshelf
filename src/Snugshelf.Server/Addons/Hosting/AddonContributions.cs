using System.Text.Json;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Server.Addons.Hosting;

public sealed record AddonJobRegistration(string Name, Type HandlerType);

/// <summary><see cref="FirstRunAfter"/> is the delay of the first run after the start, one interval unless the addon chose another (contract 1.8.0).</summary>
public sealed record AddonTimerRegistration(string Name, Type HandlerType, TimeSpan Interval, TimeSpan FirstRunAfter);

public sealed record AddonLockRegistration(string Name, int Rank);

public sealed record AddonClientEventRegistration(string Name, Func<AddonSubscriber, JsonElement, bool>? Rule);

/// <summary>A domain event subscription: <see cref="EventType"/> is the contract record (<c>AddonItemPurged</c>, ...).</summary>
public sealed record AddonEventSubscription(Type EventType, Type HandlerType);

public sealed record AddonCspSource(AddonCspDirective Directive, string Host)
{
    /// <summary>The CSP directive name (<c>img-src</c>, ...).</summary>
    public string DirectiveName => Directive switch
    {
        AddonCspDirective.FrameSrc => "frame-src",
        AddonCspDirective.ImgSrc => "img-src",
        AddonCspDirective.MediaSrc => "media-src",
        AddonCspDirective.ConnectSrc => "connect-src",
        _ => throw new ArgumentOutOfRangeException(nameof(Directive), Directive, null),
    };

    /// <summary>The entry as the manifest's <c>contributes.csp</c> names it: <c>"&lt;directive&gt; &lt;host&gt;"</c>.</summary>
    public override string ToString() => DirectiveName + " " + Host;
}

/// <summary>
/// A source for every response while a library of the own type <see cref="LibraryType"/> exists (contract 1.8.0, first-party
/// only); <see cref="Source"/> is listed in <c>contributes.csp</c> like the others.
/// </summary>
public sealed record AddonLibraryCspSource(string LibraryType, AddonCspSource Source);

/// <summary>The handler of an operation the host declares for the addon in its own API (contract 1.8.0, first-party only).</summary>
public sealed record AddonLegacyOperationRegistration(string OperationId, Func<AddonLegacyRequest, Task<AddonResult>> Handler);

public sealed record AddonSettingRegistration(string Name, Type ValueType, object? DefaultValue, Func<object?, string?>? Validate);

public sealed record AddonMergePolicyRegistration(string KeyPrefix, AddonMergePolicy Policy, AddonMergeCallback? Custom);

public sealed record AddonHubRegistration(string Name, Type HubType, int Order, IReadOnlyDictionary<string, string> Titles);

public sealed record AddonHealthCheckRegistration(string Name, Type CheckType);

/// <summary>A theme source (contract 1.1.0): <see cref="SourceType"/> implements <c>IThemeSource</c>.</summary>
public sealed record AddonThemeSourceRegistration(string Name, Type SourceType);

/// <summary>A library type (contract 1.3.0): <see cref="TypeType"/> implements <c>ILibraryType</c>, a singleton of the addon.</summary>
public sealed record AddonLibraryTypeRegistration(string Name, Type TypeType);

/// <summary>A metadata provider (contract 1.4.0): <see cref="ProviderType"/> implements <c>IMetadataProvider</c>, transient in the addon.</summary>
public sealed record AddonMetadataProviderRegistration(string Id, Type ProviderType);

/// <summary>A catalogue provider (contract 1.4.0): <see cref="ProviderType"/> implements <c>ICatalogueProvider</c>, transient in the addon.</summary>
public sealed record AddonCatalogueProviderRegistration(string Id, Type ProviderType);

/// <summary>A request backend (contract 1.5.0) for a service kind: <see cref="BackendType"/> implements <c>IRequestBackend</c>, transient in the addon.</summary>
public sealed record AddonRequestBackendRegistration(string Kind, Type BackendType);

/// <summary>A media manager (contract 1.5.0) for a service kind: <see cref="ManagerType"/> implements <c>IMediaManager</c>, transient in the addon.</summary>
public sealed record AddonMediaManagerRegistration(string Kind, Type ManagerType);

/// <summary>An import source (contract 1.6.0), type <c>&lt;addonId&gt;:&lt;name&gt;</c>: <see cref="SourceType"/> implements <c>IImportSource</c>, transient in the addon.</summary>
public sealed record AddonImportSourceRegistration(string Name, Type SourceType);

/// <summary>
/// An optional capability of the import source <see cref="Name"/> of the same addon (contract 1.6.0): <see cref="CapabilityType"/>
/// implements <c>IImportWatchlists</c>, <c>IImportAccountProfiles</c> or <c>IImportSelfImport</c> by the list it is in, transient in the addon.
/// </summary>
public sealed record AddonImportCapabilityRegistration(string Name, Type CapabilityType);

/// <summary>The feed source (contract 1.6.0, at most one per addon): <see cref="SourceType"/> implements <c>IFeedSource</c>, transient in the addon.</summary>
public sealed record AddonFeedSourceRegistration(string Name, Type SourceType);

/// <summary>A view route <c>addon/&lt;addonId&gt;/&lt;pattern&gt;</c>; <see cref="ContributorType"/> implements <c>IViewContributor</c>.</summary>
public sealed record AddonViewRouteRegistration(string Pattern, Type ContributorType);

/// <summary><c>item/{id}</c> for items of <see cref="Kinds"/>.</summary>
public sealed record AddonItemViewRegistration(IReadOnlyList<string> Kinds, Type ContributorType);

/// <summary><c>library/{id}</c> for libraries of <see cref="LibraryType"/>.</summary>
public sealed record AddonLibraryViewRegistration(string LibraryType, Type ContributorType);

/// <summary>A library tab at <c>library/{id}/addon/&lt;addonId&gt;/&lt;key&gt;</c> for libraries of <see cref="LibraryType"/>.</summary>
public sealed record AddonLibraryTabRegistration(string LibraryType, string Key, Type ContributorType);

/// <summary>A section <see cref="Name"/> in <see cref="Slot"/>.</summary>
public sealed record AddonSlotSectionRegistration(string Slot, string Name, Type ContributorType)
{
    /// <summary>The entry as the manifest's <c>contributes.slots</c> names it: <c>"&lt;slot&gt;:&lt;name&gt;"</c>.</summary>
    public override string ToString() => Slot + ":" + Name;
}

/// <summary>A root navigation entry <c>addon:&lt;addonId&gt;:&lt;key&gt;</c>.</summary>
public sealed record AddonNavigationEntryRegistration(string Key, Type ContributorType);

/// <summary>A settings tab <c>addon:&lt;addonId&gt;:&lt;key&gt;</c> at <c>addon/&lt;addonId&gt;/settings/&lt;key&gt;</c>.</summary>
public sealed record AddonSettingsTabRegistration(string Key, Type ContributorType);

/// <summary>A notification kind <c>&lt;addonId&gt;:&lt;name&gt;</c>; <see cref="DetailsType"/> implements <c>IAddonNotificationDetails</c>.</summary>
public sealed record AddonNotificationKindRegistration(string Name, Type DetailsType);

/// <summary>A declared JSON response of an endpoint for the addon's OpenAPI document.</summary>
public sealed record AddonEndpointResponse(int StatusCode, Type Type);

/// <summary>
/// One addon endpoint as registered (<c>MapGet</c> and friends): served below <c>/api/v1/addons/&lt;addonId&gt;/</c>,
/// described in the addon's own OpenAPI document, never in the host document.
/// </summary>
public sealed class AddonEndpointDescriptor(string method, string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit,
    Func<AddonRequest, Task<AddonResult>> handler, string? name = null) : IAddonEndpointBuilder
{
    private readonly List<AddonEndpointResponse> _responses = [];

    public string Method { get; } = method;

    /// <summary>The pattern relative to the addon prefix, as registered.</summary>
    public string Pattern { get; } = pattern;

    public AddonEndpointPolicy Policy { get; } = policy;

    public AddonRateLimit RateLimit { get; } = rateLimit;

    public Func<AddonRequest, Task<AddonResult>> Handler { get; } = handler;

    /// <summary>The local name of a named endpoint (contract 1.3.0), <c>null</c> when unnamed.</summary>
    public string? Name { get; } = name;

    /// <summary>The operation id of a named endpoint, <c>&lt;addonId&gt;:&lt;name&gt;</c>; <c>null</c> when unnamed.</summary>
    public string? OperationId(string addonId) => Name is null ? null : addonId + ":" + Name;

    public Type? RequestType { get; private set; }

    public IReadOnlyList<AddonEndpointResponse> Responses => _responses;

    /// <summary>The entry as the manifest's <c>contributes.endpoints</c> names it: <c>"METHOD pattern"</c>.</summary>
    public override string ToString() => Method + " " + Pattern;

    public IAddonEndpointBuilder Produces<T>(int statusCode = 200)
    {
        _responses.Add(new AddonEndpointResponse(statusCode, typeof(T)));
        return this;
    }

    public IAddonEndpointBuilder Accepts<T>()
    {
        RequestType = typeof(T);
        return this;
    }
}

/// <summary>
/// The staging registry of one addon (work package scope item 3): everything <c>Configure</c> registered. The loader
/// validates it and commits it to the host registries only when every check passed.
/// </summary>
public sealed class AddonContributions
{
    public List<AddonJobRegistration> Jobs { get; } = [];

    public List<AddonTimerRegistration> Timers { get; } = [];

    public List<AddonLockRegistration> Locks { get; } = [];

    public List<AddonClientEventRegistration> ClientEvents { get; } = [];

    public List<AddonEventSubscription> EventSubscriptions { get; } = [];

    public List<string> AuditKinds { get; } = [];

    public List<AddonCspSource> CspSources { get; } = [];

    public List<AddonLibraryCspSource> LibraryCspSources { get; } = [];

    public List<AddonLegacyOperationRegistration> LegacyOperations { get; } = [];

    public List<AddonSettingRegistration> Settings { get; } = [];

    public List<Type> StoreUpgrades { get; } = [];

    public List<Type> ExportParts { get; } = [];

    public List<Func<AddonUserDeleting, CancellationToken, Task<AddonAfterCommitAction?>>> UserDeletingCallbacks { get; } = [];

    public List<Func<AddonUserDeletion, CancellationToken, Task>> UserDeletedCallbacks { get; } = [];

    public List<Func<AddonItemPurge, CancellationToken, Task>> ItemPurgeCallbacks { get; } = [];

    public List<Func<AddonItemMerge, CancellationToken, Task>> ItemMergeCallbacks { get; } = [];

    public List<AddonMergePolicyRegistration> MergePolicies { get; } = [];

    public List<Type> HousekeepingSteps { get; } = [];

    public List<Type> RestoreFollowUpSteps { get; } = [];

    public List<Type> StartupSteps { get; } = [];

    public List<AddonHubRegistration> Hubs { get; } = [];

    public List<AddonHealthCheckRegistration> HealthChecks { get; } = [];

    public List<string> Meters { get; } = [];

    public List<AddonEndpointDescriptor> Endpoints { get; } = [];

    /// <summary>Theme sources in registration order (the query order inside the addon).</summary>
    public List<AddonThemeSourceRegistration> ThemeSources { get; } = [];

    public List<AddonLibraryTypeRegistration> LibraryTypes { get; } = [];

    /// <summary>Metadata providers in registration order (the registry order inside the addon).</summary>
    public List<AddonMetadataProviderRegistration> MetadataProviders { get; } = [];

    /// <summary>Catalogue providers in registration order (the registry order inside the addon).</summary>
    public List<AddonCatalogueProviderRegistration> CatalogueProviders { get; } = [];

    /// <summary>Request backends in registration order (the registry order inside the addon).</summary>
    public List<AddonRequestBackendRegistration> RequestBackends { get; } = [];

    /// <summary>Media managers in registration order (the registry order inside the addon).</summary>
    public List<AddonMediaManagerRegistration> MediaManagers { get; } = [];

    /// <summary>Import sources in registration order (the registry order inside the addon).</summary>
    public List<AddonImportSourceRegistration> ImportSources { get; } = [];

    public List<AddonImportCapabilityRegistration> ImportWatchlists { get; } = [];

    public List<AddonImportCapabilityRegistration> ImportAccountProfiles { get; } = [];

    public List<AddonImportCapabilityRegistration> ImportSelfImports { get; } = [];

    /// <summary>Feed sources in registration order; more than one refuses the addon.</summary>
    public List<AddonFeedSourceRegistration> FeedSources { get; } = [];

    public List<AddonViewRouteRegistration> ViewRoutes { get; } = [];

    public List<AddonItemViewRegistration> ItemViews { get; } = [];

    public List<AddonLibraryViewRegistration> LibraryViews { get; } = [];

    public List<AddonLibraryTabRegistration> LibraryTabs { get; } = [];

    /// <summary>Slot sections in registration order (the order inside a slot).</summary>
    public List<AddonSlotSectionRegistration> SlotSections { get; } = [];

    public List<AddonNavigationEntryRegistration> NavigationEntries { get; } = [];

    public List<AddonSettingsTabRegistration> SettingsTabs { get; } = [];

    public List<AddonNotificationKindRegistration> NotificationKinds { get; } = [];
}
