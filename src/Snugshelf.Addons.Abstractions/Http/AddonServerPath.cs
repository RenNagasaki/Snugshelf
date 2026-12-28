namespace Snugshelf.Addons.Abstractions.Http;

/// <summary>
/// The rule for a path of this server (contract 1.8.0), without the base path the host adds: it starts with one <c>/</c>
/// and has no <c>//</c>, no backslash and no control character anywhere, a query included. A browser therefore never
/// reads it as another host.
/// </summary>
public static class AddonServerPath
{
    public static bool IsValid(string? path) =>
        path is ['/', ..] && !path.Contains("//", StringComparison.Ordinal) && !path.Any(c => c == '\\' || char.IsControl(c));

    internal static string Checked(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return IsValid(path)
            ? path
            : throw new ArgumentException("A server path starts with one '/' and has no '//', backslash or control character.", nameof(path));
    }
}
