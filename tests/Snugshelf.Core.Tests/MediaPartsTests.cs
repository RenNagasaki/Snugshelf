using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Core.Tests;

/// <summary>Mehrteilige Versionen (D88): Reihenfolge, Vollständigkeit, gleiche Spuren, auswählbare Spuren.</summary>
public sealed class MediaPartsTests
{
    [Fact]
    public void Parts_play_in_part_order_and_tracks_come_from_part_one()
    {
        var version = new MediaVersion();
        var cd2 = Part(version, "/m/a - cd2.mkv", 2);
        var cd1 = Part(version, "/m/b - cd1.mkv", 1);
        Assert.True(MediaParts.IsMultiPart(version));
        Assert.Equal([cd1, cd2], MediaParts.Ordered(version));
        Assert.Same(cd1, MediaParts.Primary(version));
        Assert.Equal(cd1.Streams, MediaParts.SelectableStreams(version));
        Assert.Null(MediaParts.Problem(version));
        Assert.True(MediaParts.Playable(version));
    }

    [Fact]
    public void A_missing_part_or_different_tracks_make_the_version_unplayable()
    {
        var version = new MediaVersion();
        Part(version, "/m/cd1.mkv", 1);
        var cd2 = Part(version, "/m/cd2.mkv", 2);
        cd2.MissingSince = DateTimeOffset.UnixEpoch;
        Assert.Equal(PlaybackErrors.PartsUnavailable, MediaParts.Problem(version));
        Assert.False(MediaParts.Playable(version));

        cd2.MissingSince = null;
        cd2.Streams[1].Codec = "ac3";
        Assert.Equal(PlaybackErrors.PartsIncompatible, MediaParts.Problem(version));

        // Profil und Bittiefe zählen nicht, externe Untertitel auch nicht.
        cd2.Streams[1].Codec = "aac";
        cd2.Streams[0].BitDepth = null;
        cd2.Streams.Add(new MediaStream { MediaFileId = cd2.Id, Index = 1000, Type = MediaStreamType.Subtitle, Codec = "subrip", ExternalPath = "/m/cd2.srt" });
        Assert.Null(MediaParts.Problem(version));
    }

    [Fact]
    public void A_single_file_keeps_the_old_rules()
    {
        var version = new MediaVersion();
        var file = Part(version, "/m/film.mkv", null);
        Assert.False(MediaParts.IsMultiPart(version));
        Assert.Null(MediaParts.Problem(version));
        file.MissingSince = DateTimeOffset.UnixEpoch;
        Assert.False(MediaParts.Playable(version));
        Assert.Null(MediaParts.Primary(version));
    }

    [Fact]
    public void The_default_version_is_the_highest_playable_one()
    {
        var uhd = new MediaVersion { Id = Guid.Parse("00000000-0000-0000-0000-000000000003"), Height = 2160 };
        Part(uhd, "/m/uhd - cd1.mkv", 1);
        Part(uhd, "/m/uhd - cd2.mkv", 2).MissingSince = DateTimeOffset.UnixEpoch;
        var hdB = new MediaVersion { Id = Guid.Parse("00000000-0000-0000-0000-000000000002"), Height = 1080 };
        Part(hdB, "/m/hd-b.mkv", null);
        var hdA = new MediaVersion { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"), Height = 1080 };
        Part(hdA, "/m/hd-a.mkv", null);
        var gone = new MediaVersion { Height = 4320 };
        Part(gone, "/m/gone.mkv", null).MissingSince = DateTimeOffset.UnixEpoch;

        Assert.Same(hdA, MediaParts.DefaultVersion([gone, uhd, hdB, hdA]));
    }

    [Fact]
    public void Without_a_playable_version_the_highest_present_one_is_returned_for_its_problem()
    {
        var uhd = new MediaVersion { Height = 2160 };
        Part(uhd, "/m/uhd - cd1.mkv", 1);
        Part(uhd, "/m/uhd - cd2.mkv", 2).MissingSince = DateTimeOffset.UnixEpoch;
        var sd = new MediaVersion { Height = 576 };
        Part(sd, "/m/sd - cd1.mkv", 1);
        Part(sd, "/m/sd - cd2.mkv", 2).Streams[1].Codec = "opus";

        Assert.Same(uhd, MediaParts.DefaultVersion([sd, uhd]));
        Assert.Equal(PlaybackErrors.PartsUnavailable, MediaParts.Problem(uhd));
    }

    [Fact]
    public void Without_any_present_file_there_is_no_default_version()
    {
        var version = new MediaVersion();
        Part(version, "/m/film.mkv", null).MissingSince = DateTimeOffset.UnixEpoch;

        Assert.Null(MediaParts.DefaultVersion([version]));
        Assert.Null(MediaParts.DefaultVersion([]));
    }

    private static MediaFile Part(MediaVersion version, string path, int? part)
    {
        var file = new MediaFile { MediaVersionId = version.Id, Path = path, PartNumber = part };
        file.Streams.Add(new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264", BitDepth = 8 });
        file.Streams.Add(new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac" });
        version.Files.Add(file);
        return file;
    }
}
