using System.Text;
using Snugshelf.Core.Items;

namespace Snugshelf.Core.Requests;

/// <summary>
/// The *arr tag of a requesting user (D146): Sonarr and Radarr accept only <c>^[a-z0-9-]+$</c>. The suffix is the random
/// tail of the GUIDv7 id, so users created in the same minute still differ.
/// </summary>
public static class RequestTagLabel
{
    public const int MaxSlugLength = 40;

    public static string For(Guid userId, string userName)
    {
        var folded = TextKeys.Fold(userName);
        var slug = new StringBuilder(folded.Length);
        foreach (var c in folded)
        {
            var keep = c is >= 'a' and <= 'z' or >= '0' and <= '9';
            if (keep)
                slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }
        var text = slug.ToString().Trim('-');
        if (text.Length > MaxSlugLength)
            text = text[..MaxSlugLength].TrimEnd('-');
        if (text.Length == 0)
            text = "user";
        var id = userId.ToString("N");
        return $"snugshelf-{text}-{id[^8..]}";
    }
}
