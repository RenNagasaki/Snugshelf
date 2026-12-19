using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Streaming.LiveTv.Stitch;

namespace Snugshelf.Streaming.Tests.LiveTv.Stitch;

public sealed class StitchRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private const int Lead = 10;

    private const int IdleHours = 6;

    private static readonly TimeSpan Ms = TimeSpan.FromMilliseconds(1);

    private static readonly DateTimeOffset LatestStart = Now.AddSeconds(Lead + 30);

    private static readonly DateTimeOffset EarliestEnd = Now.AddHours(-IdleHours);

    [Fact]
    public void A_program_starting_exactly_at_now_plus_lead_plus_30_s_is_inside_and_1_ms_later_outside()
    {
        Assert.True(StitchRules.InDecideWindow(LatestStart, LatestStart.AddMinutes(5), Now, Lead, IdleHours));
        Assert.True(StitchRules.InDecideWindow(LatestStart - Ms, LatestStart.AddMinutes(5), Now, Lead, IdleHours));
        Assert.False(StitchRules.InDecideWindow(LatestStart + Ms, LatestStart.AddMinutes(5), Now, Lead, IdleHours));
    }

    [Fact]
    public void A_program_ending_1_ms_after_now_minus_idle_hours_is_inside_and_one_ending_exactly_then_outside()
    {
        Assert.True(StitchRules.InDecideWindow(EarliestEnd.AddMinutes(-5), EarliestEnd + Ms, Now, Lead, IdleHours));
        Assert.False(StitchRules.InDecideWindow(EarliestEnd.AddMinutes(-5), EarliestEnd, Now, Lead, IdleHours));
        Assert.False(StitchRules.InDecideWindow(EarliestEnd.AddMinutes(-5), EarliestEnd - Ms, Now, Lead, IdleHours));
    }

    [Fact]
    public void The_window_follows_the_lead_setting()
    {
        var start = Now.AddSeconds(45);

        Assert.False(StitchRules.InDecideWindow(start, start.AddMinutes(1), Now, 10, IdleHours));
        Assert.True(StitchRules.InDecideWindow(start, start.AddMinutes(1), Now, 15, IdleHours));
    }

    [Theory]
    [InlineData(0, 7_000, 70_000_000)]
    [InlineData(0, 0, 0)]
    [InlineData(1_200_000, 2_500, 12_025_000_000)]
    public void Tune_in_position_is_in_point_plus_offset_in_ticks(long inPointMs, long offsetMs, long expected) =>
        Assert.Equal(expected, StitchRules.TuneInPositionTicks(inPointMs, offsetMs));

    [Fact]
    public void Audio_of_the_channel_language_prefers_the_default_flag_over_the_lower_index()
    {
        var english = Audio(1, "eng", isDefault: true);
        var german = Audio(2, "ger");
        var germanDefault = Audio(3, "ger", isDefault: true);

        var choice = StitchRules.ChannelTracks([english, german, germanDefault], "ger", ChannelSubtitleRule.Off, null);

        Assert.Equal(germanDefault.Id, choice.AudioStreamId);
    }

    [Fact]
    public void Audio_of_the_channel_language_without_a_default_flag_takes_the_lowest_index()
    {
        var english = Audio(1, "eng", isDefault: true);
        var germanLater = Audio(4, "ger");
        var german = Audio(2, "deu");

        var choice = StitchRules.ChannelTracks([english, germanLater, german], "ger", ChannelSubtitleRule.Off, null);

        Assert.Equal(german.Id, choice.AudioStreamId);
    }

    [Fact]
    public void Without_a_channel_language_or_with_a_missing_one_the_source_default_audio_plays()
    {
        var german = Audio(1, "ger");
        var englishDefault = Audio(2, "eng", isDefault: true);
        IReadOnlyList<MediaStream> streams = [german, englishDefault];

        Assert.Equal(englishDefault.Id, StitchRules.ChannelTracks(streams, null, ChannelSubtitleRule.Off, null).AudioStreamId);
        Assert.Equal(englishDefault.Id, StitchRules.ChannelTracks(streams, "fre", ChannelSubtitleRule.Off, null).AudioStreamId);
        Assert.Equal(german.Id, StitchRules.ChannelTracks([german, Audio(3, "eng")], null, ChannelSubtitleRule.Off, null).AudioStreamId);
    }

    [Fact]
    public void Off_chooses_no_subtitle_even_with_a_forced_one_in_the_audio_language()
    {
        var choice = StitchRules.ChannelTracks([Audio(1, "eng"), Subtitle(2, "eng", forced: true)], "eng", ChannelSubtitleRule.Off, "eng");

        Assert.Equal((Guid?)null, choice.SubtitleStreamId);
    }

    [Fact]
    public void Forced_picks_the_forced_track_of_the_audio_language_text_before_image()
    {
        var english = Audio(1, "eng");
        var germanForced = Subtitle(2, "ger", forced: true);
        var englishNormal = Subtitle(3, "eng");
        var englishForcedImage = Subtitle(4, "eng", forced: true, image: true, isDefault: true);
        var englishForcedText = Subtitle(5, "eng", forced: true);

        var choice = StitchRules.ChannelTracks([english, germanForced, englishNormal, englishForcedImage, englishForcedText], "eng",
            ChannelSubtitleRule.Forced, "ger");

        Assert.Equal(englishForcedText.Id, choice.SubtitleStreamId);
    }

    [Fact]
    public void Requested_audio_replaces_the_channel_audio_and_decides_the_forced_language()
    {
        var english = Audio(1, "eng", isDefault: true);
        var german = Audio(2, "ger");
        var englishForced = Subtitle(3, "eng", forced: true);
        var germanForced = Subtitle(4, "ger", forced: true);

        var choice = StitchRules.ChannelTracks([english, german, englishForced, germanForced], "eng", ChannelSubtitleRule.Forced, null, german);

        Assert.Equal(german.Id, choice.AudioStreamId);
        Assert.Equal(germanForced.Id, choice.SubtitleStreamId);
    }

    [Fact]
    public void A_pin_wins_over_the_channel_language_and_a_forced_subtitle_follows_the_pinned_language()
    {
        var english = Audio(1, "eng", isDefault: true);
        var german = Audio(2, "ger");
        var englishForced = Subtitle(3, "eng", forced: true);
        var germanForced = Subtitle(4, "ger", forced: true);

        var choice = StitchRules.ChannelTracks([english, german, englishForced, germanForced], "eng", ChannelSubtitleRule.Forced, null,
            pin: new AudioPinRef(2, "ger", null, 2));

        Assert.Equal((german.Id, germanForced.Id), (choice.AudioStreamId, choice.SubtitleStreamId));
    }

    [Fact]
    public void A_track_named_in_the_request_wins_over_the_pin()
    {
        var english = Audio(1, "eng", isDefault: true);
        var german = Audio(2, "ger");
        var french = Audio(3, "fre");

        var choice = StitchRules.ChannelTracks([english, german, french], "eng", ChannelSubtitleRule.Off, null, requestedAudio: french,
            pin: new AudioPinRef(2, "ger", null, 2));

        Assert.Equal(french.Id, choice.AudioStreamId);
    }

    [Fact]
    public void A_pin_that_resolves_to_no_track_leaves_the_channel_language()
    {
        var english = Audio(1, "eng", isDefault: true);
        var german = Audio(2, "ger");

        var choice = StitchRules.ChannelTracks([english, german], "ger", ChannelSubtitleRule.Off, null, pin: new AudioPinRef(2, "ger", "Comedy dub", 2));

        Assert.Equal(german.Id, choice.AudioStreamId);
        Assert.Equal(english.Id, StitchRules.ChannelAudio([english, german], null, new AudioPinRef(2, "ger", "Comedy dub", 2))?.Id);
    }

    [Fact]
    public void An_external_audio_file_is_never_a_channel_track_not_even_through_a_pin()
    {
        var external = Audio(0, "ger", isDefault: true);
        external.ExternalPath = "/media/movie.ger.mka";
        var english = Audio(1, "eng");

        Assert.Equal(english.Id, StitchRules.ChannelAudio([external, english], "ger")?.Id);
        Assert.Equal(english.Id, StitchRules.ChannelAudio([external, english], null, new AudioPinRef(0, "ger", null, 2))?.Id);
    }

    [Fact]
    public void Forced_without_a_forced_track_in_the_audio_language_chooses_none()
    {
        var choice = StitchRules.ChannelTracks([Audio(1, "eng"), Subtitle(2, "ger", forced: true), Subtitle(3, "eng")], "eng",
            ChannelSubtitleRule.Forced, "ger");

        Assert.Equal((Guid?)null, choice.SubtitleStreamId);
    }

    [Fact]
    public void Language_picks_the_normal_track_before_the_forced_one_then_text_before_image_then_default()
    {
        var forcedText = Subtitle(2, "ger", forced: true, isDefault: true);
        var normalImage = Subtitle(3, "ger", image: true, isDefault: true);
        var normalText = Subtitle(4, "ger");
        var normalTextDefault = Subtitle(5, "ger", isDefault: true);
        IReadOnlyList<MediaStream> streams = [Audio(1, "eng"), forcedText, normalImage, normalText, normalTextDefault];

        Assert.Equal(normalTextDefault.Id, StitchRules.ChannelTracks(streams, "eng", ChannelSubtitleRule.Language, "ger").SubtitleStreamId);
        Assert.Equal(normalText.Id, StitchRules.ChannelTracks([Audio(1, "eng"), forcedText, normalImage, normalText], "eng",
            ChannelSubtitleRule.Language, "ger").SubtitleStreamId);
        Assert.Equal(normalImage.Id, StitchRules.ChannelTracks([Audio(1, "eng"), forcedText, normalImage], "eng",
            ChannelSubtitleRule.Language, "ger").SubtitleStreamId);
        Assert.Equal(forcedText.Id, StitchRules.ChannelTracks([Audio(1, "eng"), forcedText], "eng",
            ChannelSubtitleRule.Language, "ger").SubtitleStreamId);
    }

    [Theory]
    [InlineData("fre")]
    [InlineData("")]
    [InlineData(null)]
    public void Language_with_a_missing_or_empty_language_chooses_none(string? language)
    {
        var choice = StitchRules.ChannelTracks([Audio(1, "eng"), Subtitle(2, "eng"), Subtitle(3, "ger")], "eng", ChannelSubtitleRule.Language, language);

        Assert.Equal((Guid?)null, choice.SubtitleStreamId);
    }

    private static MediaStream Audio(int index, string language, bool isDefault = false) => new()
    {
        Index = index, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = language, IsDefault = isDefault,
    };

    private static MediaStream Subtitle(int index, string language, bool forced = false, bool image = false, bool isDefault = false) => new()
    {
        Index = index, Type = MediaStreamType.Subtitle, Codec = image ? "hdmv_pgs_subtitle" : "subrip", Language = language, IsForced = forced,
        IsDefault = isDefault,
    };
}
