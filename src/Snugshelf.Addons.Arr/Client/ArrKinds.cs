using System.Globalization;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>The *arr product of a service (<see cref="ServiceRecord.Kind"/>).</summary>
internal enum ArrKind
{
    Sonarr,
    Radarr,
}

/// <summary>The *arr kind of a content kind (D145): Radarr fills movie libraries, Sonarr series libraries.</summary>
internal static class ArrKinds
{
    /// <summary><c>null</c> for a library type without a content kind and for one *arr does not fill.</summary>
    public static ArrKind? ForContent(string? contentKind) => contentKind switch
    {
        ServiceRules.Movie => ArrKind.Radarr,
        ServiceRules.Series => ArrKind.Sonarr,
        _ => null,
    };

    public static string ContentOf(ArrKind kind) => kind switch
    {
        ArrKind.Radarr => ServiceRules.Movie,
        ArrKind.Sonarr => ServiceRules.Series,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>The stored <see cref="ServiceRecord.Kind"/>.</summary>
    public static string ToKey(ArrKind kind) => kind switch
    {
        ArrKind.Sonarr => ArrNames.Sonarr,
        ArrKind.Radarr => ArrNames.Radarr,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary><c>false</c> for a kind string that is not Sonarr or Radarr.</summary>
    public static bool TryParse(string? key, out ArrKind kind)
    {
        (var ok, kind) = key switch
        {
            ArrNames.Sonarr => (true, ArrKind.Sonarr),
            ArrNames.Radarr => (true, ArrKind.Radarr),
            _ => (false, default(ArrKind)),
        };
        return ok;
    }

    /// <summary>The kind of a service the *arr code wrote; any other kind string is a broken row.</summary>
    public static ArrKind Parse(string key) =>
        TryParse(key, out var kind) ? kind : throw new InvalidOperationException($"'{key}' is not an *arr service kind.");
}

/// <summary>*arr entry, file and quality profile ids as the host stores them: decimal text, invariant culture.</summary>
internal static class ArrKeys
{
    public static string Format(int id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Digits only; a key the *arr code did not write gives <c>false</c> and is skipped like an unknown entry.</summary>
    public static bool TryParse(string? key, out int id) =>
        int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out id);
}
