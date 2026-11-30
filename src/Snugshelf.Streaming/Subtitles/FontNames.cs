using System.Buffers.Binary;
using System.Text;

namespace Snugshelf.Streaming.Subtitles;

/// <summary>
/// Family (ID 1), full (ID 4) and PostScript (ID 6) names from the sfnt <c>name</c> table of a TrueType/OpenType font or
/// of every face of a collection (<c>ttcf</c>), as libass looks fonts up by them (D134). Records of platform 3 (Windows,
/// UTF-16BE) and platform 1 (Macintosh, Mac Roman). WOFF/WOFF2 and anything malformed give no names.
/// </summary>
public static class FontNames
{
    private const uint TrueType = 0x00010000;
    private const uint OpenType = 0x4F54544F; // OTTO
    private const uint AppleTrueType = 0x74727565; // true
    private const uint Collection = 0x74746366; // ttcf
    private const uint NameTag = 0x6E616D65; // name

    private static readonly int[] NameIds = [1, 4, 6];

    public static IReadOnlyList<string> Read(ReadOnlySpan<byte> font)
    {
        try
        {
            var faces = Faces(font);
            var names = new List<(int Id, string Value)>();
            foreach (var face in faces)
                names.AddRange(NamesOfFace(font, face));
            return [.. names.OrderBy(n => Array.IndexOf(NameIds, n.Id)).Select(n => n.Value).Distinct(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            return [];
        }
    }

    /// <summary>The font starts with an sfnt or WOFF signature.</summary>
    public static bool HasFontSignature(ReadOnlySpan<byte> font) =>
        font.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(font) is TrueType or OpenType or AppleTrueType or Collection
            or 0x774F4646 /* wOFF */ or 0x774F4632 /* wOF2 */;

    private static List<int> Faces(ReadOnlySpan<byte> font)
    {
        var signature = U32(font, 0);
        if (signature is TrueType or OpenType or AppleTrueType)
            return [0];
        if (signature != Collection)
            return [];
        var count = U32(font, 8);
        if (count > 1024)
            throw new FormatException();
        var faces = new List<int>();
        for (var i = 0; i < (int)count; i++)
            faces.Add(checked((int)U32(font, 12 + (4 * i))));
        return faces;
    }

    private static List<(int Id, string Value)> NamesOfFace(ReadOnlySpan<byte> font, int face)
    {
        var tables = U16(font, face + 4);
        for (var i = 0; i < tables; i++)
        {
            var record = face + 12 + (16 * i);
            if (U32(font, record) != NameTag)
                continue;
            var offset = checked((int)U32(font, record + 8));
            var length = checked((int)U32(font, record + 12));
            return NameTable(Slice(font, offset, length));
        }
        return [];
    }

    private static List<(int Id, string Value)> NameTable(ReadOnlySpan<byte> table)
    {
        var count = U16(table, 2);
        var strings = U16(table, 4);
        var result = new List<(int Id, string Value)>();
        for (var i = 0; i < count; i++)
        {
            var record = 6 + (12 * i);
            var platform = U16(table, record);
            var encoding = U16(table, record + 2);
            var id = U16(table, record + 6);
            var length = U16(table, record + 8);
            var offset = U16(table, record + 10);
            if (Array.IndexOf(NameIds, id) < 0)
                continue;
            var bytes = Slice(table, strings + offset, length);
            var value = platform switch
            {
                3 => Encoding.BigEndianUnicode.GetString(bytes),
                1 when encoding == 0 => MacRoman.GetString(bytes),
                _ => null,
            };
            value = value?.Trim('\0', ' ');
            if (!string.IsNullOrEmpty(value))
                result.Add((id, value));
        }
        return result;
    }

    private static Encoding MacRoman => CodePagesEncodingProvider.Instance.GetEncoding(10000)!;

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> data, int offset, int length) =>
        offset < 0 || length < 0 || offset > data.Length - length ? throw new FormatException() : data.Slice(offset, length);

    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(Slice(data, offset, 4));

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(Slice(data, offset, 2));
}
