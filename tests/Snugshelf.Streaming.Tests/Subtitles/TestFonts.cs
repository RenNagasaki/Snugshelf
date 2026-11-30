using System.Buffers.Binary;
using System.Text;

namespace Snugshelf.Streaming.Tests.Subtitles;

/// <summary>A record of the sfnt <c>name</c> table: platform 3 = UTF-16BE, platform 1 = Mac Roman.</summary>
public sealed record TestFontName(int Platform, int NameId, string Value);

/// <summary>
/// Minimal fonts for the parser and the attachment tests (D134): an sfnt with only a <c>name</c> table (enough for
/// <c>FontNames</c> and the signature check), a collection of such faces, and WOFF2 bytes with only the signature.
/// </summary>
public static class TestFonts
{
    public static byte[] Ttf(string family, string full, string postScript) =>
        Sfnt([new(3, 1, family), new(3, 4, full), new(3, 6, postScript)]);

    public static byte[] Sfnt(IReadOnlyList<TestFontName> names) => Face(names, 0);

    public static byte[] Collection(params IReadOnlyList<TestFontName>[] faces)
    {
        var header = 12 + (4 * faces.Length);
        var offsets = new List<int>();
        var bodies = new List<byte[]>();
        var offset = header;
        foreach (var face in faces)
        {
            var body = Face(face, offset);
            offsets.Add(offset);
            bodies.Add(body);
            offset += body.Length;
        }
        var result = new byte[offset];
        "ttcf"u8.CopyTo(result);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8), (uint)faces.Length);
        for (var i = 0; i < faces.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(12 + (4 * i)), (uint)offsets[i]);
            bodies[i].CopyTo(result, offsets[i]);
        }
        return result;
    }

    /// <summary>WOFF2 signature followed by <paramref name="marker"/> (distinct content per test).</summary>
    public static byte[] Woff2(string marker) => [.. "wOF2"u8, .. Encoding.ASCII.GetBytes(marker)];

    /// <summary>
    /// One face: offset table with one table record (<c>name</c>) and the name table right after it. Table offsets count
    /// from the start of the file, <paramref name="start"/> is where this face begins.
    /// </summary>
    private static byte[] Face(IReadOnlyList<TestFontName> names, int start)
    {
        var strings = names.Select(n => n.Platform == 3
            ? Encoding.BigEndianUnicode.GetBytes(n.Value)
            : CodePagesEncodingProvider.Instance.GetEncoding(10000)!.GetBytes(n.Value)).ToList();
        var stringOffset = 6 + (12 * names.Count);
        var table = new byte[stringOffset + strings.Sum(s => s.Length)];
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), (ushort)names.Count);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), (ushort)stringOffset);
        var position = 0;
        for (var i = 0; i < names.Count; i++)
        {
            var record = table.AsSpan(6 + (12 * i));
            BinaryPrimitives.WriteUInt16BigEndian(record, (ushort)names[i].Platform);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], (ushort)(names[i].Platform == 3 ? 1 : 0));
            BinaryPrimitives.WriteUInt16BigEndian(record[4..], (ushort)(names[i].Platform == 3 ? 0x409 : 0));
            BinaryPrimitives.WriteUInt16BigEndian(record[6..], (ushort)names[i].NameId);
            BinaryPrimitives.WriteUInt16BigEndian(record[8..], (ushort)strings[i].Length);
            BinaryPrimitives.WriteUInt16BigEndian(record[10..], (ushort)position);
            strings[i].CopyTo(table, stringOffset + position);
            position += strings[i].Length;
        }

        var face = new byte[28 + table.Length];
        BinaryPrimitives.WriteUInt32BigEndian(face, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(face.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16BigEndian(face.AsSpan(6), 16);
        "name"u8.CopyTo(face.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(face.AsSpan(20), (uint)(start + 28));
        BinaryPrimitives.WriteUInt32BigEndian(face.AsSpan(24), (uint)table.Length);
        table.CopyTo(face, 28);
        return face;
    }
}
