using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Abstractions.Requests;

/// <summary>
/// A request backend (contract 1.5.0, ADDONS.md 1.1): takes approved requests for a service kind, reports their state,
/// the download queue and the titles its services already hold (D146, D148). Registered with
/// <c>IAddonBuilder.AddRequestBackend</c> under a kind (<see cref="ServiceRules.KindPattern"/>), listed in the manifest's
/// <c>contributes.requestBackends</c>, label <c>requestBackends.&lt;kind&gt;</c> in <c>en</c>; Sonarr and Radarr
/// come from the first-party addon <c>snugshelf.arr</c>. A service row of the addon and kind with the point
/// <see cref="ServiceRules.RequestBackend"/> is one of its services. The request workflow, rights, quotas, duplicate and
/// presence checks, locks, states, events and notices stay in the host.
/// <para>The host reads <see cref="ContentKinds"/>, <see cref="CatalogueSupport"/> and <see cref="SupportsAdvancedOptions"/>
/// once at load. Calls run outside core transactions in a scope per call with a time limit (2 min for a send, entry states,
/// the queue and the holdings list; 15 s for the advanced options; 10 s for a webhook). A backend ends its own calls shortly
/// before the limit, so a slow service is an outage. An exception, the time limit or an invalid returned value (a key outside
/// <see cref="ServiceRules.KeyPattern"/>, a failure code outside <see cref="ServiceRules.FailureCodePattern"/>, JSON over
/// its column) counts as the service not answering and raises <c>addon.handler_failed</c>; report an outage of the
/// service itself through the result types instead.</para>
/// </summary>
public interface IRequestBackend
{
    /// <summary>The content kinds this backend takes (<see cref="ServiceRules.Movie"/>, <see cref="ServiceRules.Series"/>), at least one.</summary>
    IReadOnlyList<string> ContentKinds { get; }

    /// <summary>Per content kind of <see cref="ContentKinds"/>: the catalogue providers whose titles it accepts and the alternate ids it uses.</summary>
    IReadOnlyList<RequestCatalogueSupport> CatalogueSupport { get; }

    /// <summary>Validates and normalizes a target's settings JSON (stored in <c>ExternalServiceTarget.Settings</c>).</summary>
    RequestValidation ValidateTargetSettings(string settingsJson);

    /// <summary>
    /// Validates and normalizes a request's overrides of its target (the advanced request fields packed by the host, stored
    /// in <c>MediaRequest.TargetSettings</c>).
    /// </summary>
    RequestValidation ValidateOverrides(string overridesJson);

    /// <summary>Whether requests may set advanced fields; <c>false</c> answers 400 <c>media_request.advanced_unsupported</c> for one that does.</summary>
    bool SupportsAdvancedOptions => false;

    /// <summary>The live advanced options of a service for <paramref name="contentKind"/>; <c>null</c> without advanced options.</summary>
    Task<RequestCallResult<RequestAdvancedOptions>?> GetAdvancedOptionsAsync(ServiceRecord service, string contentKind,
        CancellationToken cancellationToken) =>
        Task.FromResult<RequestCallResult<RequestAdvancedOptions>?>(null);

    /// <summary>
    /// Asked per availability snapshot with every service of the addon and kind: <c>false</c> takes the backend out. Default:
    /// at least one service has a target.
    /// </summary>
    bool IsActive(IReadOnlyList<RequestServiceState> services) =>
        services.Any(s => s.TargetCounts.Values.Any(count => count > 0));

    /// <summary>
    /// Sends an approved request. Idempotent: look the title up first and never add it twice, so a repeat after a lost answer
    /// returns the same entry key.
    /// </summary>
    Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken);

    /// <summary>
    /// The state of the entries of sent requests, one value per query asked: gone, or present and incomplete or complete for
    /// the queried seasons. The core checks local presence only for a complete entry.
    /// </summary>
    Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken);

    /// <summary>The download queue of the given entries (sent requests and held titles); entries without a download are absent.</summary>
    Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken);

    /// <summary>Every title the service holds (monitored or present by the backend's own rules), in any order: the host orders by entry key, ordinal.</summary>
    Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken);

    /// <summary>
    /// The quality of a holding on read (<see cref="ServiceRules.Standard"/> or <see cref="ServiceRules.Uhd"/>); <c>null</c>
    /// when it cannot be told (the service has no target). Pure: no I/O.
    /// </summary>
    string? HoldingQuality(HoldingQualityInput input);

    /// <summary>A verified webhook call to one of the backend's services; the default ignores it.</summary>
    Task HandleWebhookAsync(ServiceRecord service, ServiceWebhook webhook, CancellationToken cancellationToken) => Task.CompletedTask;
}

