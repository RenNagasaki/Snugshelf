using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Key of a viewer's shift stream (plan D-7): first 12 lowercase hex of SHA-256 over <c>"{viewerId:N}|{at.UtcTicks}"</c>,
/// so a new timeshift of the same viewer gets a new <c>rev</c> and old URLs answer 404.
/// </summary>
public static class ShiftRevision
{
    public const int Length = 12;

    public static string Of(Guid viewerId, DateTimeOffset at) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{viewerId:N}|{at.UtcTicks}"))))[..Length];
}
