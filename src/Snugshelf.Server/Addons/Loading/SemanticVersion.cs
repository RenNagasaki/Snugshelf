using System.Globalization;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>
/// A version <c>major[.minor[.patch]][-prerelease][+build]</c> with SemVer precedence: missing parts count as 0, a
/// prerelease orders before its release (<c>0.1.0-dev</c> &lt; <c>0.1.0</c>), build metadata is ignored.
/// </summary>
public readonly record struct SemanticVersion(int Major, int Minor, int Patch, string? Prerelease) : IComparable<SemanticVersion>
{
    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var core = text.Split('+', 2)[0];
        var dash = core.IndexOf('-', StringComparison.Ordinal);
        string? prerelease = null;
        if (dash >= 0)
        {
            prerelease = core[(dash + 1)..];
            core = core[..dash];
            if (prerelease.Length == 0)
                return false;
        }
        var parts = core.Split('.');
        if (parts.Length is < 1 or > 3)
            return false;
        var numbers = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        }
        version = new SemanticVersion(numbers[0], numbers[1], numbers[2], prerelease);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        var byNumbers = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (byNumbers != 0)
            return byNumbers;
        return (Prerelease, other.Prerelease) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => string.CompareOrdinal(Prerelease, other.Prerelease),
        };
    }

    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}") + (Prerelease is null ? "" : "-" + Prerelease);
}

/// <summary>
/// The manifest's <c>contract</c> range (ADDONS.md 2.1): space separated bounds <c>&gt;=a.b[.c]</c> (inclusive lower) and
/// <c>&lt;a[.b[.c]]</c> (exclusive upper), each at most once, at least one.
/// </summary>
public sealed record ContractRange(SemanticVersion? Minimum, SemanticVersion? Below)
{
    public static bool TryParse(string? text, out ContractRange range)
    {
        range = new ContractRange(null, null);
        if (string.IsNullOrWhiteSpace(text))
            return false;
        SemanticVersion? minimum = null, below = null;
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith(">=", StringComparison.Ordinal) && minimum is null
                && SemanticVersion.TryParse(token[2..], out var low) && low.Prerelease is null && token[2..].Count(c => c == '.') >= 1)
                minimum = low;
            else if (token.StartsWith('<') && !token.StartsWith("<=", StringComparison.Ordinal) && below is null
                && SemanticVersion.TryParse(token[1..], out var high) && high.Prerelease is null)
                below = high;
            else
                return false;
        }
        if (minimum is null && below is null)
            return false;
        if (minimum is { } min && below is { } max && min >= max)
            return false;
        range = new ContractRange(minimum, below);
        return true;
    }

    public bool Contains(SemanticVersion version) =>
        (Minimum is not { } min || version >= min) && (Below is not { } max || version < max);
}
