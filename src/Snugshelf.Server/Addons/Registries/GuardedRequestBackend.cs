using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// An addon's request backend through <see cref="AddonServiceCalls"/> (decision 6): static members as read at load, every
/// call guarded with its time limit of <see cref="ServiceCallLimits"/> and its value check. A send failure code is returned as
/// <c>&lt;addonId&gt;.&lt;code&gt;</c>; a failing send answers <c>addon.handler_failed</c>.
/// </summary>
internal sealed class GuardedRequestBackend(
    LoadedAddon addon,
    string kind,
    Type backendType,
    IReadOnlyList<string> contentKinds,
    IReadOnlyList<RequestCatalogueSupport> catalogueSupport,
    bool supportsAdvancedOptions,
    AddonServiceCalls calls) : IRequestBackend
{
    /// <summary>The longest send failure message accepted (the length of an admin notice message).</summary>
    public const int MaxMessageLength = AddonNoticeText.MaxLength;

    private const string Failed = AddonErrors.HandlerFailed;

    public IReadOnlyList<string> ContentKinds => contentKinds;

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport => catalogueSupport;

    public bool SupportsAdvancedOptions => supportsAdvancedOptions;

    public RequestValidation ValidateTargetSettings(string settingsJson) =>
        calls.Run<IRequestBackend, RequestValidation>(addon, backendType, What("ValidateTargetSettings"), b => b.ValidateTargetSettings(settingsJson),
            v => ServiceValueChecks.Validation(v, ExternalServiceTarget.MaxSettingsLength), RequestValidation.Invalid(Failed));

    public RequestValidation ValidateOverrides(string overridesJson) =>
        calls.Run<IRequestBackend, RequestValidation>(addon, backendType, What("ValidateOverrides"), b => b.ValidateOverrides(overridesJson),
            v => ServiceValueChecks.Validation(v, MediaRequest.MaxTargetSettingsLength), RequestValidation.Invalid(Failed));

    public Task<RequestCallResult<RequestAdvancedOptions>?> GetAdvancedOptionsAsync(ServiceRecord service, string contentKind,
        CancellationToken cancellationToken) =>
        Call<RequestCallResult<RequestAdvancedOptions>?>(What("advanced options"), ServiceCallLimits.Page,
            (b, ct) => b.GetAdvancedOptionsAsync(service, contentKind, ct), _ => null, () => RequestCallResult<RequestAdvancedOptions>.Unavailable(Failed),
            cancellationToken);

    public bool IsActive(IReadOnlyList<RequestServiceState> services) =>
        calls.Run<IRequestBackend, bool>(addon, backendType, What("IsActive"), b => b.IsActive(services), _ => null, false);

    public async Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken)
    {
        var outcome = await Call(What("send"), ServiceCallLimits.Service, (b, ct) => b.SendAsync(context, ct), ServiceValueChecks.SendOutcome,
            () => RequestSendOutcome.Failed(Failed, $"The request backend of addon {addon.Id} failed."), cancellationToken).ConfigureAwait(false);
        return outcome.Success || outcome.Code == Failed ? outcome : RequestSendOutcome.Failed(addon.Id + "." + outcome.Code, outcome.Message ?? "");
    }

    public Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken) =>
        Call(What("entry states"), ServiceCallLimits.Service, (b, ct) => b.GetEntryStatesAsync(service, entries, ct), ServiceValueChecks.EntryStates,
            () => RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Unavailable(Failed), cancellationToken);

    public Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken) =>
        Call(What("queue"), ServiceCallLimits.Service, (b, ct) => b.GetQueueAsync(service, entryKeys, ct), ServiceValueChecks.Queue,
            () => RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Unavailable(Failed), cancellationToken);

    public Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken) =>
        Call(What("holdings"), ServiceCallLimits.Service, (b, ct) => b.ListHoldingsAsync(service, ct), ServiceValueChecks.Holdings,
            () => RequestCallResult<IReadOnlyList<RequestHolding>>.Unavailable(Failed), cancellationToken);

    public string? HoldingQuality(HoldingQualityInput input) =>
        calls.Run<IRequestBackend, string?>(addon, backendType, What("HoldingQuality"), b => b.HoldingQuality(input),
            q => q is null || ServiceRules.IsQuality(q) ? null : $"the quality '{q}' is neither '{ServiceRules.Standard}' nor '{ServiceRules.Uhd}'.", null);

    public Task HandleWebhookAsync(ServiceRecord service, ServiceWebhook webhook, CancellationToken cancellationToken) =>
        Call(What("webhook"), ServiceCallLimits.Webhook, async (b, ct) =>
        {
            await b.HandleWebhookAsync(service, webhook, ct).ConfigureAwait(false);
            return true;
        }, _ => null, () => false, cancellationToken);

    private Task<T> Call<T>(string what, TimeSpan timeout, Func<IRequestBackend, CancellationToken, Task<T>> call, Func<T, string?> check,
        Func<T> fallback, CancellationToken cancellationToken) =>
        calls.CallAsync(addon, backendType, what, timeout, call, check, fallback, cancellationToken);

    private string What(string member) => $"{member} of request backend '{kind}'";
}

/// <summary>The value checks of decision 6 on what a request backend or media manager returned; <c>null</c> = valid.</summary>
internal static class ServiceValueChecks
{
    public const int MaxFieldLength = 200;

    public const int MaxVariantLength = 64;

    public static string? Key(string? key, string name) =>
        ServiceRules.IsValidKey(key) ? null : $"the {name} '{key}' does not match {ServiceRules.KeyPattern}.";

    public static string? Validation(RequestValidation? validation, int maxLength)
    {
        if (validation is null)
            return "no validation result.";
        if (!validation.IsValid)
        {
            if (!ServiceRules.IsValidFailureCode(validation.Code))
                return $"the code '{validation.Code}' does not match {ServiceRules.FailureCodePattern}.";
            if (validation.Field is { } field && (field.Length > MaxFieldLength || field.Any(char.IsControl)))
                return $"the field of the refusal is longer than {MaxFieldLength} characters or has control characters.";
            return validation.Variant is { Length: > MaxVariantLength } ? $"the text variant is longer than {MaxVariantLength} characters." : null;
        }
        return validation.NormalizedJson!.Length <= maxLength ? null : $"the normalized JSON is longer than {maxLength} characters.";
    }

    public static string? SendOutcome(RequestSendOutcome? outcome)
    {
        if (outcome is null)
            return "no send outcome.";
        if (outcome.Success)
            return Key(outcome.EntryKey, "entry key");
        if (!ServiceRules.IsValidFailureCode(outcome.Code))
            return $"the failure code '{outcome.Code}' does not match {ServiceRules.FailureCodePattern}.";
        return outcome.Message is { Length: > GuardedRequestBackend.MaxMessageLength }
            ? $"the failure message is longer than {GuardedRequestBackend.MaxMessageLength} characters."
            : null;
    }

    public static string? EntryStates(RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>? result)
    {
        if (result is null)
            return "no result.";
        if (!result.IsOk)
            return null;
        foreach (var (query, state) in result.Value!)
        {
            if (!Enum.IsDefined(state))
                return $"the entry state {(int)state} of '{query.EntryKey}' is not defined.";
        }
        return null;
    }

    public static string? Queue(RequestCallResult<IReadOnlyList<RequestQueueEntry>>? result)
    {
        if (result is null)
            return "no result.";
        if (!result.IsOk)
            return null;
        foreach (var entry in result.Value!)
        {
            if (Key(entry.EntryKey, "entry key") is { } problem)
                return problem;
            if (!(entry.Progress is >= 0 and <= 1))
                return $"the progress {entry.Progress} of '{entry.EntryKey}' is outside 0 to 1.";
        }
        return null;
    }

    public static string? Holdings(RequestCallResult<IReadOnlyList<RequestHolding>>? result)
    {
        if (result is null)
            return "no result.";
        if (!result.IsOk)
            return null;
        foreach (var holding in result.Value!)
        {
            if ((Key(holding.EntryKey, "entry key") ?? Key(holding.QualityKey, "quality key")) is { } problem)
                return problem;
            if (!ServiceRules.IsContentKind(holding.ContentKind))
                return $"the content kind '{holding.ContentKind}' of '{holding.EntryKey}' is unknown.";
            if (holding.ContentKind == ExternalContentKinds.Movie ? holding.HeldSeasons is not null
                    : holding.HeldSeasons is not { Count: > 0 } seasons || seasons.Any(n => n < 0))
                return $"the held seasons of '{holding.EntryKey}' do not fit its content kind (a series needs non-negative season numbers, a movie none).";
            foreach (var (provider, key) in holding.CatalogueIds)
            {
                if (!CatalogueId.TryCreate(provider, key, out _))
                    return $"the catalogue id '{provider}:{key}' of '{holding.EntryKey}' is not valid.";
            }
        }
        return null;
    }
}
