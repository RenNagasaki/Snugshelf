using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.Metadata.Tests;

/// <summary>State per quality of Discover cards and the request dialog (D146 "Status per quality").</summary>
public sealed class DiscoverStatesTests
{
    private static readonly VersionSize Uhd = new(3840, 1600);
    private static readonly VersionSize Hd = new(1920, 1080);
    private static readonly VersionSize NoSize = new(null, null);
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static LocalTitle Movie(params VersionSize[] versions) => new(DiscoverKind.Movie, Guid.NewGuid(), versions, []);

    private static LocalEpisode Ep(int season, int episode, params VersionSize[] versions) => new(season, episode, versions);

    private static OpenTitleRequest Request(bool is4K, MediaRequestStatus status, Guid? instance = null, string? entry = null, DateTimeOffset? at = null, params int[] seasons) =>
        new(new OpenRequest(is4K, status, instance, entry, at ?? T0), seasons.Length == 0 ? null : seasons);

    private static (QualityState, QualityState) States(Availability a) => (a.Standard.State, a.Uhd.State);

    [Theory]
    [InlineData(3840, 1600, QualityState.None, QualityState.Available)]
    [InlineData(4096, 1716, QualityState.None, QualityState.Available)]
    [InlineData(3200, 1340, QualityState.None, QualityState.Available)]
    [InlineData(2560, 1440, QualityState.Available, QualityState.None)]
    [InlineData(1920, 1080, QualityState.Available, QualityState.None)]
    [InlineData(null, null, QualityState.Available, QualityState.None)]
    public void A_movie_version_counts_for_its_quality_only(int? width, int? height, QualityState standard, QualityState uhd)
    {
        var card = DiscoverStates.Card(Movie(new VersionSize(width, height)), [], [], []);

        Assert.Equal((standard, uhd), States(card));
    }

    [Fact]
    public void A_movie_with_both_versions_is_available_in_both_and_without_versions_in_none()
    {
        Assert.Equal((QualityState.Available, QualityState.Available), States(DiscoverStates.Card(Movie(Hd, Uhd), [], [], [])));
        Assert.Equal((QualityState.None, QualityState.None), States(DiscoverStates.Card(LocalTitle.None(DiscoverKind.Movie), [], [], [])));
        var (title, seasons) = DiscoverStates.Title(Movie(NoSize, Uhd), [], [], [], []);
        Assert.Equal((QualityState.Available, QualityState.Available), States(title));
        Assert.Empty(seasons);
    }

    [Fact]
    public void A_show_card_is_available_when_every_local_episode_has_the_quality_and_partial_when_some_have()
    {
        var show = new LocalTitle(DiscoverKind.Show, Guid.NewGuid(), [], [Ep(1, 1, Hd, Uhd), Ep(1, 2, Hd), Ep(2, 1, NoSize)]);

        Assert.Equal((QualityState.Available, QualityState.Partial), States(DiscoverStates.Card(show, [], [], [])));
        Assert.Equal((QualityState.None, QualityState.None), States(DiscoverStates.Card(new LocalTitle(DiscoverKind.Show, Guid.NewGuid(), [], []), [], [], [])));
    }

    [Fact]
    public void The_dialog_follows_aired_episodes_per_season_and_a_request_only_for_the_seasons_it_lists()
    {
        var show = new LocalTitle(DiscoverKind.Show, Guid.NewGuid(), [],
            [Ep(1, 1, Hd, Uhd), Ep(1, 2, Hd), Ep(1, 3, Uhd), Ep(2, 1, Hd), Ep(2, 2), Ep(3, 1, Hd, Uhd), Ep(0, 1, Hd)]);
        DiscoverSeason[] seasons =
        [
            new(0, "Specials", 1, null, [1]),
            new(1, "One", 3, null, [1, 2]),
            new(2, "Two", 2, null, [1, 2]),
            new(3, "Three", 8, new DateOnly(2099, 1, 1), []),
        ];

        var (title, views) = DiscoverStates.Title(show, seasons, [Request(true, MediaRequestStatus.Pending, seasons: 2)], [], []);

        // Episode 1x03 has not aired, so it neither counts nor is missing; season 3 has no aired episode and is never present.
        Assert.Equal(
            [(0, QualityState.Available, QualityState.None), (1, QualityState.Available, QualityState.Partial), (2, QualityState.Partial, QualityState.Requested), (3, QualityState.None, QualityState.None)],
            views.Select(v => (v.Number, v.Standard, v.Uhd)));
        Assert.Equal(("One", 3, (DateOnly?)null), (views[1].Name, views[1].EpisodeCount, views[1].AirDate));
        Assert.Equal((QualityState.Partial, QualityState.Requested), States(title));
    }

    [Fact]
    public void The_title_is_available_when_every_aired_season_above_zero_is_and_specials_do_not_count()
    {
        var show = new LocalTitle(DiscoverKind.Show, Guid.NewGuid(), [], [Ep(1, 1, Uhd), Ep(1, 2, Uhd), Ep(2, 1, Uhd)]);
        DiscoverSeason[] seasons = [new(0, "Specials", 4, null, [1, 2]), new(1, "One", 2, null, [1, 2]), new(2, "Two", 1, null, [1]), new(3, "Three", 0, null, [])];

        var (title, _) = DiscoverStates.Title(show, seasons, [], [], []);

        Assert.Equal((QualityState.None, QualityState.Available), States(title));
    }

    [Fact]
    public void On_a_shared_instance_the_download_belongs_to_the_newest_sent_request_only()
    {
        var instance = Guid.NewGuid();
        var requests = new[]
        {
            Request(false, MediaRequestStatus.Sent, instance, "5", T0),
            Request(true, MediaRequestStatus.Sent, instance, "5", T0.AddHours(1)),
        };
        var downloads = new[] { new RequestDownload(instance, "5", 0.42, null), new RequestDownload(Guid.NewGuid(), "5", 0.9, null) };

        var card = DiscoverStates.Card(Movie(Hd), requests, downloads, []);

        Assert.Equal(new Availability(new QualityAvailability(QualityState.Available), new QualityAvailability(QualityState.Downloading, 0.42)), card);
        var notLocal = DiscoverStates.Card(LocalTitle.None(DiscoverKind.Movie), requests, downloads, []);
        Assert.Equal(new Availability(new QualityAvailability(QualityState.Requested), new QualityAvailability(QualityState.Downloading, 0.42)), notLocal);
    }

    [Fact]
    public void A_held_title_is_requested_in_its_quality_downloading_with_its_queue_record_and_loses_to_a_local_version()
    {
        var instance = Guid.NewGuid();
        HeldTitle[] held = [new HeldTitle(true, instance, "31", null)];

        Assert.Equal((QualityState.None, QualityState.Requested), States(DiscoverStates.Card(LocalTitle.None(DiscoverKind.Movie), [], [], held)));
        Assert.Equal((QualityState.None, QualityState.Available), States(DiscoverStates.Card(Movie(Uhd), [], [], held)));
        var downloading = DiscoverStates.Card(Movie(Hd), [], [new RequestDownload(instance, "31", 0.25, null), new RequestDownload(instance, "32", 0.9, null)], held);
        Assert.Equal(new Availability(new QualityAvailability(QualityState.Available), new QualityAvailability(QualityState.Downloading, 0.25)), downloading);
        var (title, seasons) = DiscoverStates.Title(LocalTitle.None(DiscoverKind.Movie), [], [], [], held);
        Assert.Equal((QualityState.None, QualityState.Requested), States(title));
        Assert.Empty(seasons);
    }

    [Fact]
    public void A_held_show_beats_partial_on_the_card_and_marks_only_its_held_seasons_in_the_dialog()
    {
        var instance = Guid.NewGuid();
        var show = new LocalTitle(DiscoverKind.Show, Guid.NewGuid(), [], [Ep(1, 1, Hd), Ep(1, 2, Hd), Ep(2, 1, Hd), Ep(2, 2)]);
        DiscoverSeason[] seasons = [new(1, "One", 2, null, [1, 2]), new(2, "Two", 2, null, [1, 2]), new(3, "Three", 2, null, [1, 2])];
        HeldTitle[] held = [new HeldTitle(false, instance, "41", [2, 3])];

        Assert.Equal((QualityState.Partial, QualityState.None), States(DiscoverStates.Card(show, [], [], [])));
        Assert.Equal((QualityState.Requested, QualityState.None), States(DiscoverStates.Card(show, [], [], held)));
        var (title, views) = DiscoverStates.Title(show, seasons, [], [new RequestDownload(instance, "41", 0.5, null)], held);

        Assert.Equal(
            [(1, QualityState.Available, QualityState.None), (2, QualityState.Downloading, QualityState.None), (3, QualityState.Downloading, QualityState.None)],
            views.Select(v => (v.Number, v.Standard, v.Uhd)));
        Assert.Equal(new QualityAvailability(QualityState.Downloading, 0.5), title.Standard);
        var (_, notDownloading) = DiscoverStates.Title(show, seasons, [], [], held);
        Assert.Equal(
            [(1, QualityState.Available, QualityState.None), (2, QualityState.Requested, QualityState.None), (3, QualityState.Requested, QualityState.None)],
            notDownloading.Select(v => (v.Number, v.Standard, v.Uhd)));
    }

    [Fact]
    public void Declined_or_failed_requests_are_not_requested()
    {
        var card = DiscoverStates.Card(LocalTitle.None(DiscoverKind.Movie), [Request(false, MediaRequestStatus.Declined), Request(true, MediaRequestStatus.Failed)], [], []);

        Assert.Equal((QualityState.None, QualityState.None), States(card));
    }
}
