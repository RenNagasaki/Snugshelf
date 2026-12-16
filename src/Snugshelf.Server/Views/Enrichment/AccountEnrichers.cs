using System.Text.Json.Nodes;
using Snugshelf.Server.Localization;
using static Snugshelf.Server.Views.Enrichment.JsonRead;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// <c>DeviceView</c> (<c>listOwnDevices</c>): platform, "this device" and the last use or the revocation (<c>subtitle</c>);
/// <c>revoke</c> (<c>revokeOwnDevice</c>) on a device that is not revoked, never for a caller signed in with an API key
/// (the operation answers 403 then).
/// </summary>
public sealed class DeviceEnricher(ILabelFormatter labels, IServerTexts texts) : IModelEnricher
{
    public string Model => EnrichedModels.DeviceView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var language = scope.Language;
        var id = String(entry, "id");
        var revoked = Time(entry, "revokedAt");
        var state = revoked is { } at
            ? texts.Format(language, TextKeys.LabelsDeviceRevoked, When(labels.Relative(at, language)))
            : Time(entry, "lastSeenAt") is { } seen ? texts.Format(language, TextKeys.LabelsDeviceLastSeen, When(labels.Relative(seen, language))) : null;
        EnrichmentScope.Write(entry,
            new LabelSet().Add("subtitle", LabelSet.Join(
                String(entry, "platform"), Bool(entry, "current") ? texts.Format(language, TextKeys.LabelsDeviceCurrent) : null, state)),
            new ModelView(null, null, null, null, new ActionSet()
                .Add(id is not null && revoked is null && AccountActions.Allowed(scope), ModelActions.Revoke, $"users/me/devices/{id}")
                .ToMap()));
    }

    internal static Dictionary<string, object?> When(string relative) => new() { ["when"] = relative };
}

/// <summary>
/// <c>ApiKeyView</c> (<c>listApiKeys</c>): state and last use (<c>subtitle</c>); <c>delete</c> (<c>deleteApiKey</c>) on every
/// listed key, never for a caller signed in with an API key (the operation answers 403 then).
/// </summary>
public sealed class ApiKeyEnricher(ILabelFormatter labels, IServerTexts texts) : IModelEnricher
{
    public string Model => EnrichedModels.ApiKeyView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var language = scope.Language;
        var id = String(entry, "id");
        EnrichmentScope.Write(entry,
            new LabelSet().Add("subtitle", LabelSet.Join(
                texts.Format(language, Bool(entry, "valid") ? TextKeys.LabelsApiKeyValid : TextKeys.LabelsApiKeyInvalid),
                Time(entry, "lastUsedAt") is { } used ? texts.Format(language, TextKeys.LabelsApiKeyLastUsed, DeviceEnricher.When(labels.Relative(used, language))) : null)),
            new ModelView(null, null, null, null, new ActionSet()
                .Add(id is not null && AccountActions.Allowed(scope), ModelActions.Delete, $"users/me/api-keys/{id}")
                .ToMap()));
    }
}

/// <summary><c>BlockedUserView</c> (<c>listOwnBlocks</c>): since when (<c>relative</c>); the avatar as poster; <c>unblock</c> (<c>unblockUser</c>).</summary>
public sealed class BlockedUserEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.BlockedUserView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var user = Object(entry, "user");
        var userId = user is null ? null : String(user, "id");
        EnrichmentScope.Write(entry,
            new LabelSet().Add("relative", Time(entry, "createdAt") is { } at ? labels.Relative(at, scope.Language) : null),
            new ModelView(null, null, user is null ? null : String(user, "avatarUrl"), null, new ActionSet()
                .Add(userId is not null && scope.Caller is not null, ModelActions.Unblock, $"users/me/blocks/{userId}")
                .ToMap()));
    }
}

/// <summary>The account management operations (own devices, API keys) refuse API key callers (D138, policy <c>interactive</c>).</summary>
internal static class AccountActions
{
    public static bool Allowed(EnrichmentScope scope) => scope.Caller is not null && !scope.Request.ApiKeyCaller;
}
