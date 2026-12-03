using System.Buffers.Binary;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Reads where an fMP4 fragment lies on the output timeline from its boxes instead of FFmpeg's rounded <c>EXTINF</c>:
/// the video track of the init (<c>tkhd</c> id, <c>mdhd</c> timescale, <c>trex</c> default duration), and per fragment the
/// presentation time of its first video sample (<c>tfdt</c> plus the first composition offset of <c>trun</c>) and the summed
/// sample durations. A boundary off by one frame would put a fragment into the wrong cell.
/// </summary>
internal static class FragmentTimes
{
    /// <summary>Video track id, timescale and default sample duration of an init segment; <c>null</c> when it has no video track.</summary>
    public static (uint TrackId, uint Timescale, uint DefaultDuration)? VideoTrack(ReadOnlySpan<byte> init)
    {
        var moov = Child(init, "moov");
        if (moov.IsEmpty)
            return null;
        uint? track = null;
        uint timescale = 0;
        foreach (var (type, trak) in Boxes(moov))
        {
            if (type != "trak")
                continue;
            var mdia = Child(trak, "mdia");
            var hdlr = Child(mdia, "hdlr");
            if (hdlr.Length < 12 || System.Text.Encoding.ASCII.GetString(hdlr.Slice(8, 4)) != "vide")
                continue;
            var tkhd = Child(trak, "tkhd");
            var mdhd = Child(mdia, "mdhd");
            if (tkhd.Length < 24 || mdhd.Length < 24)
                return null;
            track = BinaryPrimitives.ReadUInt32BigEndian(tkhd[(tkhd[0] == 1 ? 20 : 12)..]);
            timescale = BinaryPrimitives.ReadUInt32BigEndian(mdhd[(mdhd[0] == 1 ? 20 : 12)..]);
            break;
        }
        if (track is not { } id || timescale == 0)
            return null;
        uint defaultDuration = 0;
        foreach (var (type, trex) in Boxes(Child(moov, "mvex")))
        {
            if (type == "trex" && trex.Length >= 16 && BinaryPrimitives.ReadUInt32BigEndian(trex[4..]) == id)
                defaultDuration = BinaryPrimitives.ReadUInt32BigEndian(trex[12..]);
        }
        return (id, timescale, defaultDuration);
    }

    /// <summary>
    /// Presentation start and length (in timescale units) of the video samples of a fragment file; <c>null</c> when the
    /// file holds no video sample.
    /// </summary>
    public static (long Start, long Duration)? Of(ReadOnlySpan<byte> fragment, (uint TrackId, uint Timescale, uint DefaultDuration) video)
    {
        long? start = null;
        long duration = 0;
        foreach (var (type, moof) in Boxes(fragment))
        {
            if (type != "moof")
                continue;
            foreach (var (childType, traf) in Boxes(moof))
            {
                if (childType != "traf")
                    continue;
                var tfhd = Child(traf, "tfhd");
                if (tfhd.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(tfhd[4..]) != video.TrackId)
                    continue;
                var flags = Flags(tfhd);
                var offset = 8;
                if ((flags & 0x01) != 0)
                    offset += 8;
                if ((flags & 0x02) != 0)
                    offset += 4;
                var defaultDuration = (flags & 0x08) != 0 ? BinaryPrimitives.ReadUInt32BigEndian(tfhd[offset..]) : video.DefaultDuration;
                var tfdt = Child(traf, "tfdt");
                long decode = tfdt.IsEmpty ? 0 : tfdt[0] == 1 ? (long)BinaryPrimitives.ReadUInt64BigEndian(tfdt[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tfdt[4..]);
                foreach (var (runType, trun) in Boxes(traf))
                {
                    if (runType != "trun")
                        continue;
                    var (first, length) = Run(trun, defaultDuration);
                    start ??= decode + first;
                    decode += length;
                    duration += length;
                }
            }
        }
        return start is { } s ? (s, duration) : null;
    }

    /// <summary>Composition offset of the first sample and the summed durations of a <c>trun</c>.</summary>
    private static (long FirstOffset, long Duration) Run(ReadOnlySpan<byte> trun, uint defaultDuration)
    {
        var version = trun[0];
        var flags = Flags(trun);
        var count = BinaryPrimitives.ReadUInt32BigEndian(trun[4..]);
        var offset = 8;
        if ((flags & 0x01) != 0)
            offset += 4;
        if ((flags & 0x04) != 0)
            offset += 4;
        long total = 0;
        long first = 0;
        for (var i = 0; i < count; i++)
        {
            long sampleDuration = defaultDuration;
            if ((flags & 0x100) != 0)
            {
                sampleDuration = BinaryPrimitives.ReadUInt32BigEndian(trun[offset..]);
                offset += 4;
            }
            if ((flags & 0x200) != 0)
                offset += 4;
            if ((flags & 0x400) != 0)
                offset += 4;
            if ((flags & 0x800) != 0)
            {
                var raw = BinaryPrimitives.ReadUInt32BigEndian(trun[offset..]);
                if (i == 0)
                    first = version == 0 ? raw : unchecked((int)raw);
                offset += 4;
            }
            total += sampleDuration;
        }
        return (first, total);
    }

    private static uint Flags(ReadOnlySpan<byte> fullBox) => BinaryPrimitives.ReadUInt32BigEndian(fullBox) & 0x00FF_FFFF;

    private static ReadOnlySpan<byte> Child(ReadOnlySpan<byte> parent, string type)
    {
        foreach (var (childType, payload) in Boxes(parent))
        {
            if (childType == type)
                return payload;
        }
        return [];
    }

    private static List<(string Type, byte[] Payload)> BoxList(ReadOnlySpan<byte> data)
    {
        var boxes = new List<(string, byte[])>();
        var position = 0;
        while (position + 8 <= data.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            var type = System.Text.Encoding.ASCII.GetString(data.Slice(position + 4, 4));
            var header = 8;
            if (size == 1 && position + 16 <= data.Length)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data[(position + 8)..]);
                header = 16;
            }
            else if (size == 0)
            {
                size = data.Length - position;
            }
            if (size < header || position + size > data.Length)
                break;
            boxes.Add((type, type == "mdat" ? [] : data.Slice(position + header, (int)size - header).ToArray()));
            position += (int)size;
        }
        return boxes;
    }

    private static IEnumerable<(string Type, byte[] Payload)> Boxes(ReadOnlySpan<byte> data) => BoxList(data);

    private static ReadOnlySpan<byte> Child(byte[] parent, string type) => Child(parent.AsSpan(), type);
}
