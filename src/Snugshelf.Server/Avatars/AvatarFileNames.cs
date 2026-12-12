using System.Globalization;
using Snugshelf.Core.Avatars;

namespace Snugshelf.Server.Avatars;

/// <summary>
/// File names of the avatar folder (D155): <c>user-&lt;id&gt;-&lt;sha8&gt;.&lt;ext&gt;</c>, <c>invite-&lt;id&gt;-&lt;sha8&gt;.&lt;ext&gt;</c>
/// and <c>logo-&lt;sha8&gt;.&lt;ext&gt;</c> (id in <c>D</c> format, sha8 = the first 8 hex digits of the SHA-256 of the file).
/// The sha8 is the version in the URLs, so a new file gets a new URL and the old one can be cached forever.
/// </summary>
public static class AvatarFileNames
{
    public const string Webp = "webp";
    public const string Gif = "gif";
    public const string Png = "png";

    /// <summary>Uploads and outputs in progress start with a dot: <see cref="AvatarStore.Resolve"/> never serves them.</summary>
    public const string TempPrefix = ".";

    public static string For(AvatarTarget target, string sha8, string extension)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Kind switch
        {
            AvatarTargetKind.Logo => string.Create(CultureInfo.InvariantCulture, $"logo-{sha8}.{extension}"),
            AvatarTargetKind.User => string.Create(CultureInfo.InvariantCulture, $"user-{Owner(target):D}-{sha8}.{extension}"),
            AvatarTargetKind.InvitationPreset => string.Create(CultureInfo.InvariantCulture, $"invite-{Owner(target):D}-{sha8}.{extension}"),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
    }

    /// <summary>The sha8 of a name of this folder, <c>null</c> for any other name.</summary>
    public static string? Version(string? fileName)
    {
        if (fileName is null || !AvatarStore.IsFileName(fileName))
            return null;
        var dot = fileName.LastIndexOf('.');
        var dash = fileName.LastIndexOf('-');
        if (dot < 0 || dash < 0 || dot - dash != 9 || ContentType(fileName) is null)
            return null;
        var version = fileName[(dash + 1)..dot];
        return version.All(char.IsAsciiHexDigitLower) ? version : null;
    }

    /// <summary>Media type by extension, <c>null</c> for an extension the folder never writes.</summary>
    public static string? ContentType(string fileName) => Path.GetExtension(fileName) switch
    {
        "." + Webp => "image/webp",
        "." + Gif => "image/gif",
        "." + Png => "image/png",
        _ => null,
    };

    private static Guid Owner(AvatarTarget target) =>
        target.OwnerId ?? throw new ArgumentException("A user or invitation avatar needs its owner id.", nameof(target));
}
