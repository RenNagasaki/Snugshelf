using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Integrations;

/// <summary>
/// The *arr kind of a content kind (D145): Radarr fills movie libraries, Sonarr series libraries. The only mapping
/// between the two; everything outside the *arr code works with the content kind.
/// </summary>
public static class ArrKinds
{
    public static ArrKind? ForContent(ContentKind? content) => content is { } kind ? Of(kind) : null;

    public static ArrKind Of(ContentKind content) => content switch
    {
        ContentKind.Movie => ArrKind.Radarr,
        ContentKind.Series => ArrKind.Sonarr,
        _ => throw new ArgumentOutOfRangeException(nameof(content), content, null),
    };

    public static ContentKind ContentOf(ArrKind kind) => kind switch
    {
        ArrKind.Radarr => ContentKind.Movie,
        ArrKind.Sonarr => ContentKind.Series,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>The stored <c>ExternalService.Kind</c>.</summary>
    public static string ToKey(ArrKind kind) => kind switch
    {
        ArrKind.Sonarr => TransitionalArr.Sonarr,
        ArrKind.Radarr => TransitionalArr.Radarr,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary><c>false</c> for a kind string that is not Sonarr or Radarr.</summary>
    public static bool TryParse(string? key, out ArrKind kind)
    {
        (var ok, kind) = key switch
        {
            TransitionalArr.Sonarr => (true, ArrKind.Sonarr),
            TransitionalArr.Radarr => (true, ArrKind.Radarr),
            _ => (false, default(ArrKind)),
        };
        return ok;
    }

    /// <summary>The kind of a service the *arr code wrote; any other kind string is a broken row.</summary>
    public static ArrKind Parse(string key) =>
        TryParse(key, out var kind) ? kind : throw new InvalidOperationException($"'{key}' is not an *arr service kind.");
}

/// <summary>
/// *arr entry and quality profile ids as the neutral tables store them (<c>ExternalHolding.ExternalEntryKey</c>,
/// <c>QualityKey</c>, <c>MediaRequest.ExternalEntryKey</c>): decimal text, invariant culture.
/// </summary>
public static class ArrKeys
{
    public static string Format(int id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Digits only; a key the *arr code did not write gives <c>false</c> and is skipped like an unknown entry.</summary>
    public static bool TryParse(string? key, out int id) =>
        int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out id);
}
