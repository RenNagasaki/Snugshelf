using System.Text;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.LiveTv;

/// <summary>
/// The one normal form of a clip tag (LIVE_TV "Wave 0b additions"), used for folder tags, manual tags and the
/// <c>tag</c> filter alike: trimmed, NFC, whitespace runs as one space, lower case invariant.
/// </summary>
public static class ClipTags
{
    public const int MaxLength = ClipTag.MaxTagLength;

    /// <summary>The normalized tag, or null when it is empty or longer than <see cref="MaxLength"/> afterwards.</summary>
    public static string? Normalize(string? raw)
    {
        if (raw is null)
            return null;
        var composed = raw.Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(composed.Length);
        var pendingSpace = false;
        foreach (var c in composed)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            builder.Append(c);
        }
        var tag = builder.ToString().ToLowerInvariant();
        return tag.Length == 0 || tag.Length > MaxLength ? null : tag;
    }
}
