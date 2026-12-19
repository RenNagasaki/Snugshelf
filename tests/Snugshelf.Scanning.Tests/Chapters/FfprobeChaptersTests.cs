using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Scanning.Chapters;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.Scanning.Tests.Chapters;

/// <summary>Chapter rules of the work package m6-chapters (Scope 2), through <see cref="FfprobeOutput.Parse(string, string, out int)"/>.</summary>
public class FfprobeChaptersTests
{
    private static ProbeResult Parse(string chapters, out int dropped) =>
        FfprobeOutput.Parse($$"""{ "streams": [], "format": {}, "chapters": {{chapters}} }""", "a.mkv", out dropped)!;

    private static IReadOnlyList<ProbedChapter> Chapters(string chapters) => Parse(chapters, out _).Chapters!;

    private static string Json(string value) => JsonSerializer.Serialize(value);

    [Fact]
    public void Nanosecond_and_millisecond_time_bases_give_exact_ticks()
    {
        Assert.Equal(
            [new ProbedChapter(0, 0, 3_000_000_000, null)],
            Chapters("""[ { "time_base": "1/1000000000", "start": 0, "end": 300000000000 } ]"""));
        Assert.Equal(
            [new ProbedChapter(0, 1_255_000_000, 2_500_000_000, null)],
            Chapters("""[ { "time_base": "1/1000", "start": 125500, "end": 250000 } ]"""));
    }

    [Fact]
    public void Integer_values_may_be_numeric_strings()
    {
        Assert.Equal(
            [new ProbedChapter(0, 10_000_000, 20_000_000, null)],
            Chapters("""[ { "time_base": "1/1000", "start": "1000", "end": "2000", "start_time": "9.0" } ]"""));
    }

    [Fact]
    public void Start_below_the_cap_is_kept_and_start_at_or_above_is_dropped()
    {
        Assert.Equal(
            [new ProbedChapter(0, 90_000_000_000_000, 90_000_000_000_000, null)],
            Chapters("""[ { "time_base": "1/1000000000", "start": 9000000000000000 } ]"""));
        Assert.Empty(Chapters("""[ { "time_base": "1/1000000000", "start": 11000000000000000, "end": 12000000000000000 } ]"""));
        Assert.Empty(Chapters("""[ { "time_base": "1/1", "start": 10000000 } ]"""));
    }

    [Fact]
    public void End_above_the_cap_is_cut_to_the_cap()
    {
        Assert.Equal(
            [new ProbedChapter(0, 10_000_000, 100_000_000_000_000, null)],
            Chapters("""[ { "time_base": "1/1000000000", "start": 1000000000, "end": 12000000000000000 } ]"""));
    }

    [Fact]
    public void Time_base_outside_32_bit_falls_back_to_start_time()
    {
        Assert.Equal(
            [new ProbedChapter(0, 20_000_000, 20_000_000, null)],
            Chapters("""[ { "time_base": "4294967296/1", "start": 2, "start_time": "2.0" } ]"""));
    }

    [Theory]
    [InlineData("0/1000")]
    [InlineData("1/0")]
    [InlineData("-1/1000")]
    [InlineData("1000")]
    [InlineData("a/b")]
    public void Invalid_time_base_falls_back_to_start_time(string timeBase)
    {
        Assert.Equal(
            [new ProbedChapter(0, 30_000_000, 40_000_000, null)],
            Chapters($$"""[ { "time_base": "{{timeBase}}", "start": 999, "end": 9999, "start_time": "3", "end_time": "4" } ]"""));
    }

    [Fact]
    public void Missing_time_base_uses_decimal_seconds_rounded_to_the_tick()
    {
        Assert.Equal(
            [new ProbedChapter(0, 125_000_000, 302_500_000, null)],
            Chapters("""[ { "start_time": "12.5", "end_time": "30.25" } ]"""));
        Assert.Equal(1_000_000, Assert.Single(Chapters("""[ { "start_time": "0.1" } ]""")).StartTicks);
        Assert.Equal(12_345_678_901, Assert.Single(Chapters("""[ { "start_time": "1234.5678901" } ]""")).StartTicks);
        Assert.Equal(5, Assert.Single(Chapters("""[ { "start_time": "0.00000046" } ]""")).StartTicks);
    }

    [Fact]
    public void Decimal_seconds_follow_the_same_caps()
    {
        Assert.Empty(Chapters("""[ { "start_time": "10000000" } ]"""));
        Assert.Empty(Chapters("""[ { "start_time": "-0.5", "end_time": "1" } ]"""));
        Assert.Equal(
            [new ProbedChapter(0, 10_000_000, 100_000_000_000_000, null)],
            Chapters("""[ { "start_time": "1", "end_time": "1.2e7" } ]"""));
    }

    [Fact]
    public void Chapter_without_any_start_is_dropped()
    {
        Assert.Empty(Chapters("""[ { "time_base": "1/1000", "end": 2000, "start_time": "1.0" }, { "end_time": "2.0" }, { "start_time": "x" }, 5 ]"""));
    }

    [Theory]
    [InlineData("""{ "time_base": "1/1000", "start": 1000 }""")]
    [InlineData("""{ "time_base": "1/1000", "start": 1000, "end": "x" }""")]
    [InlineData("""{ "time_base": "1/1000", "start": 1000, "end": 500 }""")]
    [InlineData("""{ "time_base": "1/1000", "start": 1000, "end": -5 }""")]
    [InlineData("""{ "start_time": "1.0", "end_time": "0.5" }""")]
    public void Missing_unparsable_or_earlier_end_becomes_the_start(string chapter)
    {
        Assert.Equal([new ProbedChapter(0, 10_000_000, 10_000_000, null)], Chapters($"[ {chapter} ]"));
    }

    [Fact]
    public void Negative_start_is_dropped_and_the_rest_reindexed()
    {
        Assert.Equal(
            [new ProbedChapter(0, 10_000_000, 20_000_000, null)],
            Chapters("""[ { "time_base": "1/1000000000", "start": -1, "end": 1000000000 }, { "time_base": "1/1000", "start": 1000, "end": 2000 } ]"""));
    }

    [Theory]
    [InlineData("""{ "time_base": "1/1000", "start": 0 }""", null)]
    [InlineData("""{ "time_base": "1/1000", "start": 0, "tags": { "title": "   " } }""", null)]
    [InlineData("""{ "time_base": "1/1000", "start": 0, "tags": { "title": 5 } }""", null)]
    [InlineData("""{ "time_base": "1/1000", "start": 0, "tags": { "TITLE": " Intro " } }""", "Intro")]
    [InlineData("""{ "time_base": "1/1000", "start": 0, "tags": { "title": "Op\u0001en\u007Fing\t" } }""", "Opening")]
    public void Title_is_cleaned(string chapter, string? expected)
    {
        Assert.Equal(expected, Assert.Single(Chapters($"[ {chapter} ]")).Title);
    }

    [Fact]
    public void Long_title_is_cut_without_splitting_a_surrogate_pair()
    {
        var plain = new string('a', 600);
        Assert.Equal(new string('a', MediaChapter.MaxTitleLength), Assert.Single(Chapters($$"""[ { "start_time": "0", "tags": { "title": {{Json(plain)}} } } ]""")).Title);

        var emoji = new string('a', 511) + "\U0001F600" + "b";
        Assert.Equal(new string('a', 511), Assert.Single(Chapters($$"""[ { "start_time": "0", "tags": { "title": {{Json(emoji)}} } } ]""")).Title);

        var fits = new string('a', 510) + "\U0001F600" + "b";
        Assert.Equal(new string('a', 510) + "\U0001F600", Assert.Single(Chapters($$"""[ { "start_time": "0", "tags": { "title": {{Json(fits)}} } } ]""")).Title);
    }

    [Fact]
    public void Chapters_are_sorted_by_start_and_reindexed()
    {
        Assert.Equal(
            [new ProbedChapter(0, 10_000_000, 10_000_000, "one"), new ProbedChapter(1, 20_000_000, 20_000_000, "two"), new ProbedChapter(2, 30_000_000, 30_000_000, "three")],
            Chapters("""
            [ { "start_time": "3", "tags": { "title": "three" } },
              { "start_time": "1", "tags": { "title": "one" } },
              { "start_time": "2", "tags": { "title": "two" } } ]
            """));
    }

    [Fact]
    public void Equal_starts_keep_input_order_and_both_stay()
    {
        Assert.Equal(
            [new ProbedChapter(0, 10_000_000, 50_000_000, "first"), new ProbedChapter(1, 10_000_000, 20_000_000, "second")],
            Chapters("""
            [ { "start_time": "1", "end_time": "5", "tags": { "title": "first" } },
              { "start_time": "1", "end_time": "2", "tags": { "title": "second" } } ]
            """));
    }

    [Theory]
    [InlineData("""{ "streams": [], "format": {} }""")]
    [InlineData("""{ "streams": [], "format": {}, "chapters": { "start": 0 } }""")]
    [InlineData("""{ "streams": [], "format": {}, "chapters": [] }""")]
    public void Missing_object_or_empty_chapters_give_an_empty_list(string json)
    {
        var result = FfprobeOutput.Parse(json, "a.mkv", out var dropped);

        Assert.NotNull(result?.Chapters);
        Assert.Empty(result.Chapters);
        Assert.Equal(0, dropped);
    }

    [Fact]
    public void More_than_1000_chapters_keep_the_earliest_1000()
    {
        var chapters = Enumerable.Range(0, 1001).Reverse().Select(i => $$"""{ "time_base": "1/1", "start": {{i}} }""");

        var result = Parse("[" + string.Join(",", chapters) + "]", out var dropped);

        Assert.Equal(1, dropped);
        Assert.Equal(1000, result.Chapters!.Count);
        Assert.Equal(Enumerable.Range(0, 1000), result.Chapters.Select(c => c.Index));
        Assert.Equal(999 * 10_000_000L, result.Chapters[^1].StartTicks);
    }

    [Fact]
    public void Exactly_1000_chapters_drop_nothing()
    {
        var chapters = Enumerable.Range(0, 1000).Select(i => $$"""{ "time_base": "1/1", "start": {{i}} }""");

        Assert.Equal(1000, Parse("[" + string.Join(",", chapters) + "]", out var dropped).Chapters!.Count);
        Assert.Equal(0, dropped);
    }

    [Fact]
    public void Format_and_streams_are_unchanged_by_chapters()
    {
        var result = FfprobeOutput.Parse("""
        {
          "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 64, "height": 36 } ],
          "format": { "duration": "6.0", "bit_rate": "11205" },
          "chapters": [ { "time_base": "1/1000", "start": 0, "end": 2000 } ]
        }
        """, "a.mkv", out _);

        Assert.NotNull(result);
        Assert.Equal(("mkv", 11205L, 64, 36, "SDR", TimeSpan.FromSeconds(6)), (result.Container, result.Bitrate, result.Width, result.Height, result.VideoRange, result.Runtime));
        Assert.Equal([new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, false, false, Width: 64, Height: 36)], result.Streams);
        Assert.Equal([new ProbedChapter(0, 0, 20_000_000, null)], result.Chapters);
    }

    [Fact]
    public void Stream_title_and_language_are_cut_without_splitting_a_surrogate_pair()
    {
        var title = new string('a', 499) + "\U0001F600" + "b";
        var language = new string('a', 34) + "\U0001F600";
        var result = FfprobeOutput.Parse($$"""
        { "streams": [ { "codec_type": "audio", "tags": { "title": {{Json(title)}}, "language": {{Json(language)}} } } ], "format": {} }
        """, "a.mkv");

        var audio = Assert.Single(result!.Streams);
        Assert.Equal(new string('a', 499), audio.Title);
        Assert.Equal(new string('a', 34), audio.Language);
    }

    [Theory]
    [InlineData(null, 5, null)]
    [InlineData("", 5, "")]
    [InlineData("abcde", 5, "abcde")]
    [InlineData("abcdef", 5, "abcde")]
    public void Cut_keeps_short_values_and_cuts_long_ones(string? value, int max, string? expected)
    {
        Assert.Equal(expected, FfprobeOutput.Cut(value, max));
    }

    [Fact]
    public void Chapter_rows_map_one_to_one()
    {
        var file = Guid.NewGuid();

        var rows = ChapterRows.For(file, [new ProbedChapter(0, 0, 20_000_000, "Opening"), new ProbedChapter(1, 20_000_000, 40_000_000, null)]);

        Assert.Equal(
            [(file, 0, 0L, 20_000_000L, (string?)"Opening"), (file, 1, 20_000_000L, 40_000_000L, null)],
            rows.Select(r => (r.MediaFileId, r.Index, r.StartTicks, r.EndTicks, r.Title)));
        Assert.All(rows, r => Assert.Equal(0, r.Id));
        Assert.Empty(ChapterRows.For(file, null));
        Assert.Empty(ChapterRows.For(file, []));
    }
}
