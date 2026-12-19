using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Entities;

/// <summary>
/// A service an addon talks to (ADDONS.md 6.3), e.g. a Sonarr or Radarr instance (D20). The URL is set by an admin only
/// (may be internal, ARCHITECTURE section 5 SSRF). The secret is stored encrypted with Data Protection, the webhook
/// secret only as a hash. <see cref="Settings"/> is the owning addon's JSON, read and written only through its typed
/// settings record.
/// </summary>
public sealed class ExternalService : Entity, IVersioned
{
    public const int MaxAddonIdLength = 100;

    public const int MaxKindLength = 32;

    public const int MaxNameLength = 200;

    public const int MaxBaseUrlLength = 2048;

    public const int MaxSecretLength = 4000;

    public const int MaxSettingsLength = 16_000;

    public const int MaxWebhookSecretHashLength = 512;

    /// <summary>The owning addon (<see cref="TransitionalArr.AddonId"/> for Sonarr and Radarr).</summary>
    public required string AddonId { get; set; }

    /// <summary>The addon's own kind string (<see cref="TransitionalArr.Sonarr"/>, <see cref="TransitionalArr.Radarr"/>).</summary>
    public required string Kind { get; set; }

    public required string Name { get; set; }

    public required string BaseUrl { get; set; }

    public required string SecretEncrypted { get; set; }

    public string Settings { get; set; } = "{}";

    public string? WebhookSecretHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>
/// What a request sends to a service (D145): for *arr quality profile, root folder and tags in <see cref="Settings"/>.
/// A service may carry targets of both qualities; per (<see cref="ContentKind"/>, <see cref="Quality"/>) at most one
/// target is the default. <see cref="ContentKind"/> is a copy of the service's content kind so the default index needs
/// no join.
/// </summary>
public sealed class ExternalServiceTarget : Entity, IVersioned
{
    public const int MaxNameLength = 200;

    public const int MaxSettingsLength = 16_000;

    public Guid ServiceId { get; set; }

    /// <summary>One of <see cref="ExternalContentKinds"/>.</summary>
    public required string ContentKind { get; set; }

    public required string Name { get; set; }

    /// <summary>One of <see cref="ExternalQuality"/>.</summary>
    public required string Quality { get; set; }

    public bool IsDefault { get; set; }

    public string Settings { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>Stored quality of a target or holding.</summary>
public static class ExternalQuality
{
    public const int MaxLength = 16;

    public const string Standard = "standard";

    public const string Uhd = "uhd";
}

/// <summary>Stored form of a <see cref="ContentKind"/> in the neutral tables.</summary>
public static class ExternalContentKinds
{
    public const int MaxLength = 16;

    public const string Movie = "movie";

    public const string Series = "series";

    public static string ToKey(ContentKind kind) => kind switch
    {
        ContentKind.Movie => Movie,
        ContentKind.Series => Series,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool TryParse(string? key, out ContentKind kind)
    {
        (var ok, kind) = key switch
        {
            Movie => (true, ContentKind.Movie),
            Series => (true, ContentKind.Series),
            _ => (false, default(ContentKind)),
        };
        return ok;
    }
}

// Transitional: the owner id and kinds of the built-in Sonarr and Radarr code; the arr addon plan moves them into
// snugshelf.arr and removes this class.
public static class TransitionalArr
{
    public const string AddonId = TransitionalAddedAtProviders.Arr;

    public const string Sonarr = "sonarr";

    public const string Radarr = "radarr";
}
