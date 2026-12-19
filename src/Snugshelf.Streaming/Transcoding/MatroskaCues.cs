namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// Liest die Keyframes einer Videospur aus dem Cues-Element einer Matroska/WebM-Datei (M3 Nachzug, D86 „Offen“): nur
/// EBML-Kopf, SeekHead, Info, Tracks und Cues, also wenige KB bis MB statt der ganzen Datei. Ergebnis in Sekunden wie
/// <c>pts_time</c> von ffprobe (CueTime × TimestampScale). <c>null</c>, wenn die Datei kein Matroska ist, keine Cues hat
/// oder die Spur nicht eindeutig zuzuordnen ist. Ob die Cues jeden Keyframe nennen, prüft
/// <see cref="KeyframeIndex"/> per Stichprobe (<see cref="CuesCheck"/>), weil Fragment n = Keyframe n gilt.
/// </summary>
public static class MatroskaCues
{
    private const uint EbmlId = 0x1A45DFA3;
    private const uint SegmentId = 0x18538067;
    private const uint SeekHeadId = 0x114D9B74;
    private const uint SeekId = 0x4DBB;
    private const uint SeekIdId = 0x53AB;
    private const uint SeekPositionId = 0x53AC;
    private const uint InfoId = 0x1549A966;
    private const uint TimestampScaleId = 0x2AD7B1;
    private const uint TracksId = 0x1654AE6B;
    private const uint TrackEntryId = 0xAE;
    private const uint TrackNumberId = 0xD7;
    private const uint TrackTypeId = 0x83;
    private const uint CuesId = 0x1C53BB6B;
    private const uint CuePointId = 0xBB;
    private const uint CueTimeId = 0xB3;
    private const uint CueTrackPositionsId = 0xB7;
    private const uint CueTrackId = 0xF7;
    private const uint ClusterId = 0x1F43B675;
    private const int VideoTrackType = 1;

    /// <summary>Obergrenze für ein gelesenes Element (Cues einer sehr langen Datei liegen weit darunter).</summary>
    private const long MaxElementSize = 64L * 1024 * 1024;

    /// <summary>
    /// Keyframes der Spur mit dem ffprobe-Index <paramref name="streamIndex"/> (Position im Tracks-Element, so zählt der
    /// Matroska-Demuxer von FFmpeg), sortiert und ohne Doppelte, oder <c>null</c>.
    /// </summary>
    public static async Task<IReadOnlyList<double>?> ReadAsync(string path, int streamIndex, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, useAsync: true);
        try
        {
            return await ReadAsync(stream, streamIndex, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    internal static async Task<IReadOnlyList<double>?> ReadAsync(Stream stream, int streamIndex, CancellationToken cancellationToken)
    {
        var reader = new EbmlReader(stream);
        var (id, size) = await reader.ReadHeaderAsync(cancellationToken).ConfigureAwait(false);
        if (id != EbmlId || size is not { } headerSize)
            return null;
        reader.Skip(headerSize);
        (id, var segmentSize) = await reader.ReadHeaderAsync(cancellationToken).ConfigureAwait(false);
        if (id != SegmentId)
            return null;
        var segmentStart = reader.Position;
        var segmentEnd = segmentSize is { } known ? segmentStart + known : stream.Length;

        long timestampScale = 1_000_000;
        var infoRead = false;
        List<(long Number, long Type)>? tracks = null;
        byte[]? cues = null;
        var positions = new Dictionary<uint, long>();
        var seenSeekHeads = new HashSet<long>();

        // Linear über die Elemente der obersten Ebene bis zum ersten Cluster, danach über die SeekHead-Positionen.
        while (reader.Position < segmentEnd)
        {
            var start = reader.Position;
            (id, size) = await reader.ReadHeaderAsync(cancellationToken).ConfigureAwait(false);
            if (id == ClusterId || size is not { } elementSize)
                break;
            await HandleAsync(id, elementSize, start).ConfigureAwait(false);
        }

        // Zwei Runden: Ein zweiter SeekHead (oft am Dateiende) kann erst in der ersten Runde Tracks oder Cues nennen.
        for (var round = 0; round < 2; round++)
        {
            foreach (var wanted in new[] { SeekHeadId, InfoId, TracksId, CuesId })
            {
                var needed = wanted switch
                {
                    InfoId => !infoRead,
                    TracksId => tracks is null,
                    CuesId => cues is null,
                    _ => true,
                };
                if (!needed || !positions.TryGetValue(wanted, out var relative))
                    continue;
                var absolute = segmentStart + relative;
                if (absolute < segmentStart || absolute >= segmentEnd || wanted == SeekHeadId && seenSeekHeads.Contains(absolute))
                    continue;
                reader.Seek(absolute);
                (id, size) = await reader.ReadHeaderAsync(cancellationToken).ConfigureAwait(false);
                if (id == wanted && size is { } elementSize)
                    await HandleAsync(id, elementSize, absolute).ConfigureAwait(false);
            }
        }

        if (tracks is null || cues is null || streamIndex < 0 || streamIndex >= tracks.Count || tracks[streamIndex].Type != VideoTrackType)
            return null;
        var times = ParseCues(cues, tracks[streamIndex].Number, timestampScale);
        return times.Count == 0 ? null : times;

        async Task HandleAsync(uint element, long elementSize, long start)
        {
            switch (element)
            {
                case SeekHeadId when seenSeekHeads.Add(start):
                    foreach (var (target, position) in ParseSeekHead(await reader.ReadBytesAsync(elementSize, cancellationToken).ConfigureAwait(false)))
                        positions.TryAdd(target, position);
                    break;
                case InfoId:
                    infoRead = true;
                    var scale = FindUInt(await reader.ReadBytesAsync(elementSize, cancellationToken).ConfigureAwait(false), TimestampScaleId);
                    if (scale is > 0)
                        timestampScale = scale.Value;
                    break;
                case TracksId:
                    tracks = ParseTracks(await reader.ReadBytesAsync(elementSize, cancellationToken).ConfigureAwait(false));
                    break;
                case CuesId:
                    cues = await reader.ReadBytesAsync(elementSize, cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    reader.Skip(elementSize);
                    break;
            }
        }
    }

    private static List<(uint Id, long Position)> ParseSeekHead(byte[] data)
    {
        var result = new List<(uint, long)>();
        foreach (var (id, seek) in Children(data))
        {
            if (id != SeekId)
                continue;
            uint? target = null;
            long? position = null;
            foreach (var (childId, child) in Children(seek))
            {
                if (childId == SeekIdId && child.Length is > 0 and <= 4)
                    target = (uint)ReadUInt(child);
                else if (childId == SeekPositionId)
                    position = ReadUInt(child);
            }
            if (target is { } t && position is { } p)
                result.Add((t, p));
        }
        return result;
    }

    private static List<(long Number, long Type)> ParseTracks(byte[] data)
    {
        var result = new List<(long, long)>();
        foreach (var (id, entry) in Children(data))
        {
            if (id != TrackEntryId)
                continue;
            result.Add((FindUInt(entry, TrackNumberId) ?? -1, FindUInt(entry, TrackTypeId) ?? -1));
        }
        return result;
    }

    private static List<double> ParseCues(byte[] data, long trackNumber, long timestampScale)
    {
        var times = new SortedSet<long>();
        foreach (var (id, point) in Children(data))
        {
            if (id != CuePointId)
                continue;
            long? time = null;
            var matches = false;
            foreach (var (childId, child) in Children(point))
            {
                if (childId == CueTimeId)
                    time = ReadUInt(child);
                else if (childId == CueTrackPositionsId && FindUInt(child, CueTrackId) == trackNumber)
                    matches = true;
            }
            if (matches && time is { } t)
                times.Add(t);
        }
        return [.. times.Select(t => t * (double)timestampScale / 1_000_000_000d)];
    }

    private static long? FindUInt(byte[] data, uint wanted)
    {
        foreach (var (id, child) in Children(data))
            if (id == wanted)
                return ReadUInt(child);
        return null;
    }

    private static long ReadUInt(ReadOnlySpan<byte> data)
    {
        if (data.Length > 8)
            throw new InvalidDataException("EBML integer too long.");
        long value = 0;
        foreach (var b in data)
            value = (value << 8) | b;
        return value;
    }

    /// <summary>Kinder eines Master-Elements im Speicher. Unbekannte Größen gibt es dort nicht (→ ungültig).</summary>
    private static IEnumerable<(uint Id, byte[] Data)> Children(byte[] data)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            var id = ReadVint(data, ref offset, keepMarker: true, out _);
            var size = ReadVint(data, ref offset, keepMarker: false, out var unknown);
            if (unknown || size < 0 || offset + size > data.Length)
                throw new InvalidDataException("Invalid EBML child.");
            yield return ((uint)id, data[offset..(int)(offset + size)]);
            offset += (int)size;
        }
    }

    private static long ReadVint(byte[] data, ref int offset, bool keepMarker, out bool unknown)
    {
        if (offset >= data.Length)
            throw new InvalidDataException("EBML truncated.");
        var first = data[offset];
        var length = System.Numerics.BitOperations.LeadingZeroCount((uint)first) - 23;
        if (first == 0 || length > (keepMarker ? 4 : 8) || offset + length > data.Length)
            throw new InvalidDataException("Invalid EBML length.");
        long value = keepMarker ? first : first & (0xFF >> length);
        var allOnes = value == (0xFF >> length);
        for (var i = 1; i < length; i++)
        {
            value = (value << 8) | data[offset + i];
            allOnes &= data[offset + i] == 0xFF;
        }
        offset += length;
        unknown = !keepMarker && allOnes;
        return value;
    }

    /// <summary>Liest Element-Köpfe aus dem Datenstrom und überspringt oder lädt Inhalte.</summary>
    private sealed class EbmlReader(Stream stream)
    {
        private readonly byte[] _header = new byte[12];

        public long Position { get; private set; } = stream.Position;

        public void Seek(long position)
        {
            stream.Seek(position, SeekOrigin.Begin);
            Position = position;
        }

        public void Skip(long size) => Seek(Position + size);

        /// <summary>ID mit Markierungsbit und Größe (<c>null</c> = unbekannt).</summary>
        public async Task<(uint Id, long? Size)> ReadHeaderAsync(CancellationToken cancellationToken)
        {
            var idLength = await ReadVintBytesAsync(0, 4, cancellationToken).ConfigureAwait(false);
            var sizeLength = await ReadVintBytesAsync(idLength, 8, cancellationToken).ConfigureAwait(false);
            var offset = 0;
            var id = ReadVint(_header, ref offset, keepMarker: true, out _);
            var size = ReadVint(_header, ref offset, keepMarker: false, out var unknown);
            Position += idLength + sizeLength;
            return ((uint)id, unknown ? null : size);
        }

        public async Task<byte[]> ReadBytesAsync(long size, CancellationToken cancellationToken)
        {
            if (size > MaxElementSize)
                throw new InvalidDataException("EBML element too large.");
            var buffer = new byte[size];
            await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
            Position += size;
            return buffer;
        }

        private async Task<int> ReadVintBytesAsync(int at, int maxLength, CancellationToken cancellationToken)
        {
            await stream.ReadExactlyAsync(_header.AsMemory(at, 1), cancellationToken).ConfigureAwait(false);
            var length = System.Numerics.BitOperations.LeadingZeroCount((uint)_header[at]) - 23;
            if (_header[at] == 0 || length > maxLength)
                throw new InvalidDataException("Invalid EBML header.");
            if (length > 1)
                await stream.ReadExactlyAsync(_header.AsMemory(at + 1, length - 1), cancellationToken).ConfigureAwait(false);
            return length;
        }
    }
}

/// <summary>
/// Stichprobe, ob Cues jeden Keyframe nennen (Fragment n = Keyframe n, D86): Jeder per ffprobe in einem Fenster gefundene
/// Keyframe hat einen Cue, und jeder Cue zwischen dem ersten und letzten Keyframe des Fensters ist ein gefundener Keyframe.
/// </summary>
public static class CuesCheck
{
    /// <summary>Toleranz: Cues und Pakete stehen beide in Ticks der TimestampScale (meist 1 ms).</summary>
    public const double Tolerance = 0.0015;

    public static bool Matches(IReadOnlyList<double> cues, IReadOnlyList<double> sampled)
    {
        ArgumentNullException.ThrowIfNull(cues);
        ArgumentNullException.ThrowIfNull(sampled);
        if (sampled.Count == 0)
            return false;
        var first = sampled.Min();
        var last = sampled.Max();
        if (sampled.Any(k => !Contains(cues, k)))
            return false;
        return cues.Where(c => c >= first - Tolerance && c <= last + Tolerance).All(c => sampled.Any(k => Math.Abs(k - c) <= Tolerance));
    }

    private static bool Contains(IReadOnlyList<double> sorted, double value)
    {
        int lo = 0, hi = sorted.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (Math.Abs(sorted[mid] - value) <= Tolerance)
                return true;
            if (sorted[mid] < value)
                lo = mid + 1;
            else
                hi = mid - 1;
        }
        return false;
    }
}
