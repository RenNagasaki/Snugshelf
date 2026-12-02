using System.Buffers.Text;
using System.Text;

namespace Snugshelf.Scanning.Clips;

/// <summary>
/// Keyset cursor of <c>GET /clips</c>: the last row of a page (<c>SortKey</c>, <c>Id</c>) as Base64Url of
/// <c>c1|&lt;SortKey&gt;|&lt;Id:N&gt;</c>. Own type because Scanning cannot use the item cursor of Metadata.
/// </summary>
public sealed record ClipCursor(string SortKey, Guid Id)
{
    private const string Prefix = "c1|";

    public string Encode() => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(Prefix + SortKey + "|" + Id.ToString("N")));

    /// <summary>The cursor, or null when <paramref name="text"/> is empty or does not decode.</summary>
    public static ClipCursor? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        string plain;
        try
        {
            plain = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Base64Url.DecodeFromChars(text));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return null;
        }
        // The sort key may contain the separator, the id never does.
        var last = plain.LastIndexOf('|');
        if (!plain.StartsWith(Prefix, StringComparison.Ordinal) || last < Prefix.Length || !Guid.TryParseExact(plain.AsSpan(last + 1), "N", out var id))
            return null;
        return new ClipCursor(plain[Prefix.Length..last], id);
    }
}
