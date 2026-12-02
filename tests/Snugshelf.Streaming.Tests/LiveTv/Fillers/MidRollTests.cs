using Snugshelf.Core.Entities;
using static Snugshelf.Streaming.Tests.LiveTv.Fillers.FillerKit;

namespace Snugshelf.Streaming.Tests.LiveTv.Fillers;

/// <summary>Mid-roll breaks at chapter starts or every interval, with the spacing rule at both ends.</summary>
public class MidRollTests
{
    private readonly FillerKit _kit = new();

    [Fact]
    public void Chapters_closer_than_the_spacing_to_the_start_are_skipped()
    {
        var ad = _kit.Clip("Ad", Sec(30));
        var movie = _kit.Movie("Heat", Min(50), Min(5), Min(20), Min(40));
        var context = Context([Rule(FillerRole.MidRoll, [ad], mode: MidRollMode.Chapters, interval: 15, spacing: 8)]);

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal(
        [
            "Content Heat 08:00:00-08:20:00 0-1200",
            "MidRoll Ad 08:20:00-08:20:30 0-30",
            "Content Heat 08:20:30-08:40:30 1200-2400",
            "MidRoll Ad 08:40:30-08:41:00 0-30",
            "Content Heat 08:41:00-08:51:00 2400-3000",
        ], _kit.Show(layout.Programs));
        Assert.Equal(Min(51), layout.LengthMs);
    }

    [Fact]
    public void Item_without_chapters_falls_back_to_the_interval_and_keeps_the_spacing_before_the_end()
    {
        var ad = _kit.Clip("Ad", Sec(30));
        var movie = _kit.Movie("Heat", Min(50));
        var context = Context([Rule(FillerRole.MidRoll, [ad], mode: MidRollMode.Chapters, interval: 15, spacing: 8)]);

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal(
        [
            "Content Heat 08:00:00-08:15:00 0-900",
            "MidRoll Ad 08:15:00-08:15:30 0-30",
            "Content Heat 08:15:30-08:30:30 900-1800",
            "MidRoll Ad 08:30:30-08:31:00 0-30",
            "Content Heat 08:31:00-08:51:00 1800-3000",
        ], _kit.Show(layout.Programs));
    }

    [Fact]
    public void Interval_mode_ignores_chapters()
    {
        var ad = _kit.Clip("Ad", Sec(30));
        var movie = _kit.Movie("Heat", Min(50), Min(10), Min(20));
        var context = Context([Rule(FillerRole.MidRoll, [ad], mode: MidRollMode.Interval, interval: 15, spacing: 8)]);

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal([0, Min(15), Min(30)], layout.Programs.Where(p => p.Role == ProgramRole.Content).Select(p => p.InMs));
    }

    [Fact]
    public void Breaks_exactly_at_the_spacing_from_start_and_end_are_kept()
    {
        var ad = _kit.Clip("Ad", Sec(30));
        var movie = _kit.Movie("Heat", Min(50), Min(8) - 1, Min(8), Min(42), Min(42) + 1);
        var context = Context([Rule(FillerRole.MidRoll, [ad], mode: MidRollMode.Chapters, spacing: 8)]);

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal([0, Min(8), Min(42)], layout.Programs.Where(p => p.Role == ProgramRole.Content).Select(p => p.InMs));
    }

    [Fact]
    public void Two_part_version_breaks_at_its_version_axis_chapters_with_clip_count_clips_per_break()
    {
        var a = _kit.Clip("A", Sec(10));
        var b = _kit.Clip("B", Sec(20));
        // Part 1 runs 30 min with chapters at 0 and 12; part 2 has part-local chapters at 0 and 25 (version axis 30, 55).
        var movie = _kit.Movie("Two parts", Min(70), 0, Min(12), Min(30), Min(55));
        var context = Context([Rule(FillerRole.MidRoll, [a, b], clipCount: 2, mode: MidRollMode.Chapters, spacing: 8)]);

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal(
        [
            "Content Two parts 08:00:00-08:12:00 0-720",
            "MidRoll A 08:12:00-08:12:10 0-10",
            "MidRoll B 08:12:10-08:12:30 0-20",
            "Content Two parts 08:12:30-08:30:30 720-1800",
            "MidRoll A 08:30:30-08:30:40 0-10",
            "MidRoll B 08:30:40-08:31:00 0-20",
            "Content Two parts 08:31:00-08:56:00 1800-3300",
            "MidRoll A 08:56:00-08:56:10 0-10",
            "MidRoll B 08:56:10-08:56:30 0-20",
            "Content Two parts 08:56:30-09:11:30 3300-4200",
        ], _kit.Show(layout.Programs));
        Assert.Equal(Min(71) + Sec(30), layout.LengthMs);
    }

    [Fact]
    public void Mid_roll_without_usable_clips_leaves_the_content_whole()
    {
        var movie = _kit.Movie("Heat", Min(50), Min(20));
        var context = Context([Rule(FillerRole.MidRoll, [_kit.Clip("Zero", 0), _kit.Clip("Short", 500)], mode: MidRollMode.Chapters)]);

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal(["Content Heat 08:00:00-08:50:00 0-3000"], _kit.Show(layout.Programs));
    }

    [Fact]
    public void Chapter_mode_without_chapters_and_without_interval_has_no_breaks()
    {
        var movie = _kit.Movie("Heat", Min(50));
        var context = Context([Rule(FillerRole.MidRoll, [_kit.Clip("Ad", Sec(30))], mode: MidRollMode.Chapters, interval: null)]);

        var layout = _kit.Planner.Layout(context, movie);

        Assert.Equal(["Content Heat 08:00:00-08:50:00 0-3000"], _kit.Show(layout.Programs));
    }
}
