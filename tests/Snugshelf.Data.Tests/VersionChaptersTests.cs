using Snugshelf.Core.Entities;
using Snugshelf.Data.Playback;

namespace Snugshelf.Data.Tests;

/// <summary><see cref="VersionChapters.Map"/>: chapters on the version axis (LIVE_TV "Chapters (S4)", D88).</summary>
public class VersionChaptersTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static long Minutes(int value) => TimeSpan.FromMinutes(value).Ticks;

    private static MediaFile File(MediaVersion version, int? part, int? runtimeMinutes, bool missing = false, string? audioCodec = "aac")
    {
        var file = new MediaFile
        {
            MediaVersionId = version.Id, Path = $"/media/movie-part{part ?? 0}.mkv", PartNumber = part,
            Runtime = runtimeMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null, MissingSince = missing ? T0 : null,
        };
        file.Streams.Add(new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" });
        if (audioCodec is not null)
            file.Streams.Add(new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = audioCodec });
        version.Files.Add(file);
        return file;
    }

    private static MediaChapter Chapter(MediaFile file, int index, int startMinute, int endMinute, string? title = null) => new()
    {
        MediaFileId = file.Id, Index = index, StartTicks = Minutes(startMinute), EndTicks = Minutes(endMinute), Title = title,
    };

    [Fact]
    public void A_single_file_maps_one_to_one_in_index_order()
    {
        var version = new MediaVersion();
        var file = File(version, null, 50);

        var chapters = VersionChapters.Map(version, [Chapter(file, 1, 20, 50, "End"), Chapter(file, 0, 0, 20, "Start")]);

        Assert.Equal([new VersionChapter(0, Minutes(20), "Start"), new VersionChapter(Minutes(20), Minutes(50), "End")], chapters);
    }

    [Fact]
    public void A_second_part_is_shifted_by_the_runtime_of_the_first()
    {
        var version = new MediaVersion();
        var second = File(version, 2, 40);
        var first = File(version, 1, 30);

        var chapters = VersionChapters.Map(version,
            [Chapter(second, 0, 0, 15), Chapter(second, 1, 15, 40), Chapter(first, 0, 0, 10), Chapter(first, 1, 10, 30)]);

        Assert.Equal(
        [
            new VersionChapter(0, Minutes(10), null), new VersionChapter(Minutes(10), Minutes(30), null),
            new VersionChapter(Minutes(30), Minutes(45), null), new VersionChapter(Minutes(45), Minutes(70), null),
        ], chapters);
    }

    [Fact]
    public void A_missing_runtime_of_the_last_part_does_not_matter()
    {
        var version = new MediaVersion();
        File(version, 1, 30);
        var second = File(version, 2, null);

        var chapters = VersionChapters.Map(version, [Chapter(second, 0, 5, 10)]);

        Assert.Equal([new VersionChapter(Minutes(35), Minutes(40), null)], chapters);
    }

    [Fact]
    public void A_missing_runtime_of_an_earlier_part_gives_no_chapters()
    {
        var version = new MediaVersion();
        var first = File(version, 1, null);
        var second = File(version, 2, 40);

        Assert.Empty(VersionChapters.Map(version, [Chapter(first, 0, 0, 10), Chapter(second, 0, 0, 10)]));
    }

    [Fact]
    public void A_missing_part_gives_no_chapters()
    {
        var version = new MediaVersion();
        var first = File(version, 1, 30);
        File(version, 2, 40, missing: true);

        Assert.Empty(VersionChapters.Map(version, [Chapter(first, 0, 0, 10)]));
    }

    [Fact]
    public void An_incompatible_part_gives_no_chapters()
    {
        var version = new MediaVersion();
        var first = File(version, 1, 30);
        File(version, 2, 40, audioCodec: null);

        Assert.Empty(VersionChapters.Map(version, [Chapter(first, 0, 0, 10)]));
    }

    [Fact]
    public void A_missing_single_file_or_no_file_gives_no_chapters()
    {
        var missing = new MediaVersion();
        var file = File(missing, null, 50, missing: true);

        Assert.Empty(VersionChapters.Map(missing, [Chapter(file, 0, 0, 20)]));
        Assert.Empty(VersionChapters.Map(new MediaVersion(), []));
    }

    [Fact]
    public void A_file_without_chapters_gives_no_chapters_and_foreign_chapters_are_ignored()
    {
        var version = new MediaVersion();
        File(version, null, 50);
        var other = new MediaVersion();
        var foreign = File(other, null, 50);

        Assert.Empty(VersionChapters.Map(version, [Chapter(foreign, 0, 0, 20)]));
    }
}
