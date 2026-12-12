using System.Buffers.Binary;
using System.Text;

namespace Snugshelf.IntegrationTests.Avatars;

/// <summary>
/// Upload fixtures of the avatar tests (D155): a 48x32 GIF with 3 frames, a 48x32 PNG, the GIF cut after 300 bytes and
/// generated files for the limits. Inline, so the test project needs no content items.
/// </summary>
internal static class AvatarFixtures
{
    /// <summary>48x32, 3 distinct frames (FFmpeg testsrc2, palettegen), loops forever.</summary>
    public static byte[] AnimatedGif { get; } = Convert.FromBase64String(
        "R0lGODlhMAAgAPf/MQAAPwAA/wA/AQA/PgD/AQD//x4APiQ0CyUADD4APj4/AD8AAEwZAFAAD1o1AGAAAGoaAHABAHctAIAA/5+eZbCJm8mRNc"
        + "19jdKDZOSCN+iEJv4AAP7+AP8A/v9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/"
        + "AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP"
        + "9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/"
        + "AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP"
        + "9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/"
        + "AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP"
        + "9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/"
        + "AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP"
        + "9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AAD/ACH/C05FVFNDQVBFMi4wAwEAAAAh+QQEIQAfACwAAAAAMAAgAAAI/wAnCBwo"
        + "kIDBgwY5KFyoMIDDhw47SJwosYDFixYJEkSIkCFDiBApUsSIUaCBkygFqFypUoHLly4ByJwpM4HNmzYH6Nyp0yTKkyxZwoRJkyZOnDx5+vwZdO"
        + "XQl0VnHr2ZdOfSlE0FPI0ZFcDUnFUH+FyAIIMGDRYOqD2A9qwDB0RnIihrNkODuw00mE17QOmEkwguZHgAQQMFtRQsQJCAdihNBBXsRvBw4a7g"
        + "CIUP89ywYcECDx48qwQNuqUC0C4lWMCwQCbomglIewALWicDCpw9gxYtQLZp1ApUY0Dg2gNs2bQ96HSAu/NnDw8yWGAgm4EFCxKAcy2+AAOGB7"
        + "IfYP+YXntn7ufRKTiQfeB6dg9xuXsHT1q8+vI6z+9eMJr0b/gKvDVXcceRlpxOaukXGn+9+afVaQAyVwFxALzmVWwGJqBTeQc051kDGGiAmWGI"
        + "KcaYBXAFaMGEMkEmmQaVNXCBiJn1NUCH592lgQfXrcWWBR5oEKBLcA0IwFwZJOkBXg1k4IF0au10wHme8dbUVgp0deFUYQ1AZZVZPfiUll9pGN"
        + "aXVgaFJZlfdYkmg1duxSaXZzpXJZxqytlVmW7aCWZWa+7ZZp13pimUnlHxSWihYQaa6KBVvdkookUpGqmfhjpFqVGQJiUpoJtK1elmmOJ56JiC"
        + "0nlpoaZqiuqjqnoZWuqkr1Y6qnmzglorp7GSyiqtjqV6VJcBAQAh+QQFIgD/ACwAAAAACgAKAAAILwA3CBwo8N8/ggQNFjTI0ICBhQz/OYTY8O"
        + "GGiAYnXsSYIQNFgw8qZnRoYORIhwEBACH5BAUhAP8ALAIAAgAOAAwAAAhOABcIHChAwL+DCAcSNIjwoEKBBRs6fBhRosAGDTRk+KdhAQKPExtg"
        + "0HAwQwWPFyZKXPlPIMuX/0RiaAAzJgYMCxo6oNDQgE8DNX8ClRgQADs=");

    /// <summary>48x32, one frame (FFmpeg testsrc).</summary>
    public static byte[] Png { get; } = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAADAAAAAgCAIAAADbtmxLAAAACXBIWXMAAAABAAAAAQBPJcTWAAAA+UlEQVR4nO2YCw6DIAyGaeI9ZDfdbrKr7C"
        + "Z6ks6KClJsFzaUJfxpjJI+PgsxIBgmZCOABmE3DDwK4zHuw3PzWl0iKqbhtTKFAC6h4KMAycF5mrCEtBJQCRongUmfspN1CFSuPU5HTUoDlaZx"
        + "ojXOCv3DlJ3TnqUWzduuXPUd+t1X8FNFTaq+Q5erAWlqQJoakKYGpKkBaYqBILVpKqp4+0FPdm8voGtvBrPYHf39aHgA2fQe3im00Ts9goCe8g"
        + "wUA88woPopu1wNSFNHG9ZhtlXbor+t65/vatM/G+y8XJnPlj7MMx8lLIYBDkiAlQ/h3yjzbG/KMMkJ3+FmZe3fpIicAAAAAElFTkSuQmCC");

    /// <summary>The animated GIF cut inside its first frame: ffprobe still reads the header, decoding fails.</summary>
    public static byte[] TruncatedGif { get; } = AnimatedGif[..300];

    /// <summary>GIF magic bytes followed by zeros, 11 MiB in total.</summary>
    public static byte[] ElevenMiB()
    {
        var bytes = new byte[11 * 1024 * 1024];
        "GIF89a"u8.CopyTo(bytes);
        return bytes;
    }

    /// <summary>A 1x1 GIF with <paramref name="frames"/> frames of one pixel each (smallest valid LZW data per frame).</summary>
    public static byte[] GifWithFrames(int frames)
    {
        using var stream = new MemoryStream();
        stream.Write("GIF89a"u8);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(size, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(size[2..], 1);
        stream.Write(size);
        stream.Write([0x80, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF]);
        byte[] frame = [0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0x00, 0x02, 0x02, 0x44, 0x01, 0x00];
        for (var i = 0; i < frames; i++)
            stream.Write(frame);
        stream.WriteByte(0x3B);
        return stream.ToArray();
    }

    public static byte[] NotAnImage { get; } = Encoding.ASCII.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'/>");

    /// <summary>A valid 1x1 lossless WebP: refused by type, uploads take GIF, PNG and JPEG only.</summary>
    public static byte[] StillWebp { get; } = Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==");
}
