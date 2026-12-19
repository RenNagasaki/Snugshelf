using System.Buffers.Binary;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>Format and size of a logo read from its header.</summary>
public sealed record LogoImageInfo(string Extension, string ContentType, int Width, int Height);

/// <summary>
/// Reads the dimensions of a PNG (<c>IHDR</c>) or WebP (<c>VP8 </c>, <c>VP8L</c>, <c>VP8X</c>) from its header bytes,
/// without an image library (LIVE_TV "API", logo). Anything else is null.
/// </summary>
public static class LogoImage
{
    public const string Png = "image/png";

    public const string WebP = "image/webp";

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static LogoImageInfo? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 24 && data[..8].SequenceEqual(PngSignature) && data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            var width = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
            var height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
            return width is 0 or > int.MaxValue || height is 0 or > int.MaxValue ? null : new("png", Png, (int)width, (int)height);
        }
        if (data.Length < 30 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
            return null;
        var chunk = data.Slice(12, 4);
        if (chunk.SequenceEqual("VP8 "u8))
        {
            if (data[23] != 0x9D || data[24] != 0x01 || data[25] != 0x2A)
                return null;
            var width = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(26, 2)) & 0x3FFF;
            var height = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(28, 2)) & 0x3FFF;
            return width == 0 || height == 0 ? null : new("webp", WebP, width, height);
        }
        if (chunk.SequenceEqual("VP8L"u8))
        {
            if (data[20] != 0x2F)
                return null;
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(21, 4));
            return new("webp", WebP, (int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }
        if (chunk.SequenceEqual("VP8X"u8))
        {
            var width = (data[24] | (data[25] << 8) | (data[26] << 16)) + 1;
            var height = (data[27] | (data[28] << 8) | (data[29] << 16)) + 1;
            return new("webp", WebP, width, height);
        }
        return null;
    }
}
