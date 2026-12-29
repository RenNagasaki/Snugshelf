using System.Buffers.Binary;
using System.Text;

namespace Snugshelf.Addons.YouTube;

/// <summary>Position in the list of new videos: publish time (UTC ticks) and video id, so a page boundary survives a refreshed feed.</summary>
internal readonly record struct YouTubeFeedCursor(DateTimeOffset At, string VideoId)
{
    private const int MaxLength = 64;

    public string Encode()
    {
        var id = Encoding.ASCII.GetBytes(VideoId);
        var bytes = new byte[8 + id.Length];
        BinaryPrimitives.WriteInt64BigEndian(bytes, At.UtcTicks);
        id.CopyTo(bytes, 8);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary><c>null</c> = not a cursor.</summary>
    public static YouTubeFeedCursor? Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxLength)
            return null;
        try
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            var bytes = Convert.FromBase64String(padded);
            if (bytes.Length <= 8)
                return null;
            var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
            var videoId = Encoding.ASCII.GetString(bytes, 8, bytes.Length - 8);
            if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks || !YouTubeIds.IsVideoId(videoId))
                return null;
            return new YouTubeFeedCursor(new DateTimeOffset(ticks, TimeSpan.Zero), videoId);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
