using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Core.Tests.LiveTv;

/// <summary>The audio rule of a channel (D143, work package Scope 3 steps 2 and 3), by chosen stream index.</summary>
public sealed class ChannelAudioRuleTests
{
    private static AudioCandidate Track(int index, string? language, string? title = null, int? channels = 2, bool isDefault = false) =>
        new(index, language, title, channels, isDefault);

    private static readonly AudioCandidate[] TwoGermanDubs =
    [
        Track(1, "ger", "Kinofassung", 6, isDefault: true),
        Track(2, "ger", "Comedy-Synchro", 2),
        Track(3, "eng", null, 6),
    ];

    [Fact]
    public void A_pin_whose_index_still_describes_the_track_wins_over_the_channel_rule()
    {
        var pin = new AudioPinRef(2, "ger", "Comedy-Synchro", 2);

        Assert.Equal(2, ChannelAudioRule.Choose(TwoGermanDubs, pin, "ger")?.Index);
        Assert.Equal(2, ChannelAudioRule.Choose(TwoGermanDubs, pin, "eng")?.Index);
    }

    [Fact]
    public void A_pin_compares_languages_in_normal_form()
    {
        Assert.Equal(2, ChannelAudioRule.Choose([Track(1, "deu"), Track(2, "de", "B")], new AudioPinRef(2, "ger", "B", 2), null)?.Index);
    }

    [Fact]
    public void A_moved_index_finds_the_one_equal_track()
    {
        AudioCandidate[] rescanned = [Track(1, "ger", "Kinofassung", 6, isDefault: true), Track(2, "eng", null, 6), Track(4, "ger", "Comedy-Synchro", 2)];

        Assert.Equal(4, ChannelAudioRule.Choose(rescanned, new AudioPinRef(3, "ger", "Comedy-Synchro", 2), "ger")?.Index);
        Assert.Equal(4, ChannelAudioRule.Choose(rescanned, new AudioPinRef(2, "ger", "Comedy-Synchro", 2), "ger")?.Index);
    }

    [Fact]
    public void Two_equal_tracks_with_a_moved_index_make_the_pin_ignored()
    {
        AudioCandidate[] tracks = [Track(1, "eng", null, 6, isDefault: true), Track(3, "ger", null, 2), Track(4, "ger", null, 2)];
        var pin = new AudioPinRef(2, "ger", null, 2);

        Assert.Null(ChannelAudioRule.Resolve(tracks, pin));
        Assert.Equal(3, ChannelAudioRule.Choose(tracks, pin, "ger")?.Index);
        Assert.Equal(1, ChannelAudioRule.Choose(tracks, pin, null)?.Index);
    }

    [Fact]
    public void Two_equal_tracks_keep_the_pin_when_the_index_still_matches()
    {
        AudioCandidate[] tracks = [Track(1, "ger", null, 2, isDefault: true), Track(2, "ger", null, 2)];

        Assert.Equal(2, ChannelAudioRule.Choose(tracks, new AudioPinRef(2, "ger", null, 2), "ger")?.Index);
    }

    [Theory]
    [InlineData("eng", "Comedy-Synchro", 2)]
    [InlineData("ger", "Comedy", 2)]
    [InlineData("ger", "Comedy-Synchro", 6)]
    [InlineData("ger", "Comedy-Synchro", null)]
    public void A_pin_no_track_equals_falls_back_to_the_channel_rule(string language, string title, int? channels)
    {
        var pin = new AudioPinRef(2, language, title, channels);

        Assert.Null(ChannelAudioRule.Resolve(TwoGermanDubs, pin));
        Assert.Equal(3, ChannelAudioRule.Choose(TwoGermanDubs, pin, "eng")?.Index);
        Assert.Equal(1, ChannelAudioRule.Choose(TwoGermanDubs, pin, "ger")?.Index);
    }

    [Fact]
    public void Null_equals_null_in_title_and_language()
    {
        AudioCandidate[] tracks = [Track(1, "eng", "Main", 6, isDefault: true), Track(5, "und", null, null)];

        Assert.Equal(5, ChannelAudioRule.Choose(tracks, new AudioPinRef(7, null, null, null), "eng")?.Index);
    }

    [Fact]
    public void A_title_compares_trimmed_and_cut_to_the_stored_length()
    {
        var longTitle = new string('x', ChannelAudioPin.MaxTitleLength + 20);
        AudioCandidate[] tracks = [Track(1, "eng", "Main"), Track(2, "eng", "  " + longTitle + " ")];
        var stored = AudioPinRef.Of(tracks[1]);

        Assert.Equal(ChannelAudioPin.MaxTitleLength, stored.Title?.Length);
        Assert.Equal(2, ChannelAudioRule.Choose(tracks, stored with { StreamIndex = 9 }, "eng")?.Index);
    }

    [Fact]
    public void Without_a_pin_the_channel_language_prefers_its_default_track_then_the_lowest_index()
    {
        AudioCandidate[] tracks = [Track(1, "eng", isDefault: true), Track(2, "ger"), Track(3, "ger", isDefault: true), Track(4, "ger")];

        Assert.Equal(3, ChannelAudioRule.Choose(tracks, null, "deu")?.Index);
        Assert.Equal(2, ChannelAudioRule.Choose([Track(1, "eng", isDefault: true), Track(4, "ger"), Track(2, "ger")], null, "ger")?.Index);
    }

    [Fact]
    public void Without_a_rule_or_a_track_of_its_language_the_default_flag_wins_else_the_lowest_index()
    {
        AudioCandidate[] flagged = [Track(1, "eng"), Track(2, "ger", isDefault: true)];
        AudioCandidate[] unflagged = [Track(3, "eng"), Track(2, "ger")];

        Assert.Equal(2, ChannelAudioRule.Choose(flagged, null, null)?.Index);
        Assert.Equal(2, ChannelAudioRule.Choose(flagged, null, "fre")?.Index);
        Assert.Equal(2, ChannelAudioRule.Choose(unflagged, null, null)?.Index);
    }

    [Fact]
    public void No_candidates_choose_nothing()
    {
        Assert.Null(ChannelAudioRule.Choose([], new AudioPinRef(1, "ger", null, 2), "ger"));
    }

    [Fact]
    public void Of_stores_the_normalized_language_and_the_trimmed_title()
    {
        var pin = AudioPinRef.Of(Track(3, "deu", "  Kommentar ", 2));

        Assert.Equal(new AudioPinRef(3, "ger", "Kommentar", 2), pin);
        Assert.Equal(new AudioPinRef(4, null, null, 6), AudioPinRef.Of(Track(4, "und", "   ", 6)));
    }

    [Fact]
    public void Candidates_are_the_embedded_audio_streams_of_the_primary_file_by_index()
    {
        var version = new MediaVersion();
        var part1 = new MediaFile { Path = "/m/movie-cd1.mkv", PartNumber = 1, MediaVersionId = version.Id };
        var part2 = new MediaFile { Path = "/m/movie-cd2.mkv", PartNumber = 2, MediaVersionId = version.Id };
        part1.Streams.AddRange([
            new MediaStream { Index = 2, Type = MediaStreamType.Audio, Language = "eng", Channels = 6, MediaFileId = part1.Id },
            new MediaStream { Index = 0, Type = MediaStreamType.Video, MediaFileId = part1.Id },
            new MediaStream { Index = 1, Type = MediaStreamType.Audio, Language = "ger", Title = "Dub", Channels = 2, IsDefault = true, MediaFileId = part1.Id },
            new MediaStream { Index = 9, Type = MediaStreamType.Subtitle, ExternalPath = "/m/movie.de.srt", MediaFileId = part1.Id },
        ]);
        part2.Streams.Add(new MediaStream { Index = 1, Type = MediaStreamType.Audio, Language = "fre", MediaFileId = part2.Id });
        version.Files.AddRange([part2, part1]);

        Assert.Equal([new AudioCandidate(1, "ger", "Dub", 2, true), new AudioCandidate(2, "eng", null, 6, false)], ChannelAudioRule.Candidates(version));
    }
}
