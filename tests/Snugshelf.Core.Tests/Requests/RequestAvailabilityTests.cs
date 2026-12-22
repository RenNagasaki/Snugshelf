using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;

namespace Snugshelf.Core.Tests.Requests;

public sealed class RequestAvailabilityTests
{
    private static readonly VersionSize Hd = new(1920, 1080);
    private static readonly VersionSize Uhd = new(3840, 2160);
    private static readonly VersionSize Unknown = new(null, null);
    private static readonly Guid Instance = Guid.CreateVersion7();
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Movie_is_present_per_quality_of_its_versions()
    {
        Assert.Equal(LocalPresence.Full, RequestAvailability.Movie([Hd], is4K: false));
        Assert.Equal(LocalPresence.None, RequestAvailability.Movie([Hd], is4K: true));
        Assert.Equal(LocalPresence.Full, RequestAvailability.Movie([Hd, Uhd], is4K: true));
        Assert.Equal(LocalPresence.Full, RequestAvailability.Movie([Unknown], is4K: false));
        Assert.Equal(LocalPresence.None, RequestAvailability.Movie([], is4K: false));
    }

    [Fact]
    public void Show_card_is_full_partial_or_none_per_quality()
    {
        IReadOnlyCollection<VersionSize>[] episodes = [[Hd], [Hd, Uhd], [Hd]];

        Assert.Equal(LocalPresence.Full, RequestAvailability.ShowCard(episodes, is4K: false));
        Assert.Equal(LocalPresence.Partial, RequestAvailability.ShowCard(episodes, is4K: true));
        Assert.Equal(LocalPresence.None, RequestAvailability.ShowCard([], is4K: false));
    }

    [Fact]
    public void Season_needs_every_aired_episode_in_the_quality()
    {
        var local = new Dictionary<int, IReadOnlyCollection<VersionSize>> { [1] = [Hd], [2] = [Uhd], [5] = [Hd] };

        Assert.Equal(LocalPresence.Partial, RequestAvailability.Season(local, [1, 2], is4K: false));
        Assert.Equal(LocalPresence.Full, RequestAvailability.Season(local, [1, 5], is4K: false));
        Assert.Equal(LocalPresence.None, RequestAvailability.Season(local, [3, 4], is4K: false));
    }

    [Fact]
    public void Season_without_aired_episodes_is_never_present()
    {
        var local = new Dictionary<int, IReadOnlyCollection<VersionSize>> { [1] = [Hd] };

        Assert.Equal(LocalPresence.None, RequestAvailability.Season(local, [], is4K: false));
    }

    [Fact]
    public void Present_beats_a_request_and_a_download()
    {
        OpenRequest[] requests = [new(false, MediaRequestStatus.Sent, Instance, "7", T0)];
        RequestDownload[] downloads = [new(Instance, "7", 0.5, null)];

        var availability = RequestAvailability.Of(LocalPresence.Full, LocalPresence.None, requests, downloads);

        Assert.Equal(new QualityAvailability(QualityState.Available), availability.Standard);
        Assert.Equal(QualityAvailability.None, availability.Uhd);
    }

    [Fact]
    public void Download_of_a_sent_request_shows_progress_for_its_quality()
    {
        OpenRequest[] requests = [new(true, MediaRequestStatus.Sent, Instance, "7", T0)];
        RequestDownload[] downloads = [new(Instance, "7", 0.4567, null), new(Instance, "8", 0.9, null)];

        var availability = RequestAvailability.Of(LocalPresence.None, LocalPresence.None, requests, downloads);

        Assert.Equal(QualityAvailability.None, availability.Standard);
        Assert.Equal(new QualityAvailability(QualityState.Downloading, 0.457), availability.Uhd);
    }

    [Fact]
    public void Shared_instance_reports_the_download_only_for_the_newest_request()
    {
        OpenRequest[] requests =
        [
            new(false, MediaRequestStatus.Sent, Instance, "7", T0),
            new(true, MediaRequestStatus.Sent, Instance, "7", T0.AddDays(1)),
        ];
        RequestDownload[] downloads = [new(Instance, "7", 0.2, null)];

        var availability = RequestAvailability.Of(LocalPresence.None, LocalPresence.None, requests, downloads);

        Assert.Equal(new QualityAvailability(QualityState.Requested), availability.Standard);
        Assert.Equal(new QualityAvailability(QualityState.Downloading, 0.2), availability.Uhd);
    }

    [Fact]
    public void Open_request_without_download_is_requested_and_beats_partial()
    {
        OpenRequest[] requests = [new(false, MediaRequestStatus.Pending, null, null, T0)];

        var availability = RequestAvailability.Of(LocalPresence.Partial, LocalPresence.Partial, requests, []);

        Assert.Equal(new QualityAvailability(QualityState.Requested), availability.Standard);
        Assert.Equal(new QualityAvailability(QualityState.Partial), availability.Uhd);
    }

    [Theory]
    [InlineData(MediaRequestStatus.Declined)]
    [InlineData(MediaRequestStatus.Failed)]
    [InlineData(MediaRequestStatus.Available)]
    public void Closed_requests_do_not_count(MediaRequestStatus status)
    {
        OpenRequest[] requests = [new(false, status, Instance, "7", T0)];
        RequestDownload[] downloads = [new(Instance, "7", 0.5, null)];

        var availability = RequestAvailability.Of(LocalPresence.None, LocalPresence.None, requests, downloads);

        Assert.Equal(Availability.None, availability);
    }

    [Fact]
    public void Progress_is_clamped()
    {
        OpenRequest[] requests = [new(false, MediaRequestStatus.Sent, Instance, "7", T0)];

        var availability = RequestAvailability.Of(LocalPresence.None, LocalPresence.None, requests, [new(Instance, "7", 1.7, null)]);

        Assert.Equal(1, availability.Standard.Progress);
    }

    [Fact]
    public void Held_title_counts_as_requested_in_its_quality_only()
    {
        HeldTitle[] held = [new(false, Instance, "7", null)];

        var availability = RequestAvailability.Of(LocalPresence.None, LocalPresence.None, [], [], held);

        Assert.Equal(new QualityAvailability(QualityState.Requested), availability.Standard);
        Assert.Equal(QualityAvailability.None, availability.Uhd);
    }

    [Fact]
    public void Held_beats_partial_and_loses_to_full_presence()
    {
        HeldTitle[] held = [new(false, Instance, "7", [1]), new(true, Instance, "8", [1])];

        var availability = RequestAvailability.Of(LocalPresence.Partial, LocalPresence.Full, [], [], held);

        Assert.Equal(new QualityAvailability(QualityState.Requested), availability.Standard);
        Assert.Equal(new QualityAvailability(QualityState.Available), availability.Uhd);
    }

    [Fact]
    public void Download_of_a_held_entry_shows_downloading_in_the_held_quality()
    {
        HeldTitle[] held = [new(true, Instance, "7", null)];
        RequestDownload[] downloads = [new(Instance, "7", 0.25, null), new(Instance, "99", 0.9, null)];

        var availability = RequestAvailability.Of(LocalPresence.None, LocalPresence.None, [], downloads, held);

        Assert.Equal(QualityAvailability.None, availability.Standard);
        Assert.Equal(new QualityAvailability(QualityState.Downloading, 0.25), availability.Uhd);
    }

    [Fact]
    public void A_sent_request_owns_the_download_before_a_held_title_on_the_same_entry()
    {
        OpenRequest[] requests = [new(false, MediaRequestStatus.Sent, Instance, "7", T0)];
        HeldTitle[] held = [new(true, Instance, "7", null)];
        RequestDownload[] downloads = [new(Instance, "7", 0.5, null)];

        var availability = RequestAvailability.Of(LocalPresence.None, LocalPresence.None, requests, downloads, held);

        Assert.Equal(new QualityAvailability(QualityState.Downloading, 0.5), availability.Standard);
        Assert.Equal(new QualityAvailability(QualityState.Requested), availability.Uhd);
    }
}
