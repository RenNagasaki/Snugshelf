using Snugshelf.Integrations.Feeds.Fetch;

namespace Snugshelf.Integrations.Tests.Feeds;

/// <summary>The rules of the feed fetch and retention (decisions 8, 15 and 22 of plan <c>m8-ext-import-feeds</c>) without I/O.</summary>
public sealed class FeedFetchRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid A = new("00000000-0000-7000-8000-00000000000a");
    private static readonly Guid B = new("00000000-0000-7000-8000-00000000000b");
    private static readonly Guid C = new("00000000-0000-7000-8000-00000000000c");

    [Fact]
    public void A_publication_time_is_stored_in_utc()
    {
        var stored = FeedFetchRules.StoredPublishedAt(new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.FromHours(2)), Now);

        Assert.Equal((new DateTimeOffset(2026, 12, 22, 7, 30, 0, TimeSpan.Zero), TimeSpan.Zero), (stored, stored.Offset));
    }

    [Fact]
    public void A_date_up_to_one_day_ahead_stays_and_a_later_one_is_clamped_to_the_fetch_time()
    {
        var oneDay = FeedFetchRules.StoredPublishedAt(Now.AddDays(1), Now);
        var beyond = FeedFetchRules.StoredPublishedAt(Now.AddDays(1).AddTicks(1), Now);
        var past = FeedFetchRules.StoredPublishedAt(Now.AddYears(-3), Now);

        Assert.Equal((Now.AddDays(1), Now, Now.AddYears(-3)), (oneDay, beyond, past));
    }

    [Fact]
    public void A_complete_result_marks_every_available_entry_it_does_not_list_and_clears_listed_unavailable_ones()
    {
        var stored = new[] { new StoredFeedEntry(A, "a", false), new StoredFeedEntry(B, "b", true), new StoredFeedEntry(C, "c", true) };

        var (mark, clear) = FeedFetchRules.Availability(stored, new HashSet<string>(StringComparer.Ordinal) { "b", "new" }, complete: true);

        Assert.Equal([A], mark);
        Assert.Equal([B], clear);
    }

    [Fact]
    public void An_incremental_result_marks_nothing_but_still_clears_an_entry_that_is_back()
    {
        var stored = new[] { new StoredFeedEntry(A, "a", false), new StoredFeedEntry(B, "b", true) };

        var (mark, clear) = FeedFetchRules.Availability(stored, new HashSet<string>(StringComparer.Ordinal) { "b" }, complete: false);

        Assert.Empty(mark);
        Assert.Equal([B], clear);
    }

    [Fact]
    public void An_empty_complete_result_marks_every_available_entry()
    {
        var stored = new[] { new StoredFeedEntry(A, "a", false), new StoredFeedEntry(B, "b", true) };

        var (mark, clear) = FeedFetchRules.Availability(stored, new HashSet<string>(StringComparer.Ordinal), complete: true);

        Assert.Equal([A], mark);
        Assert.Empty(clear);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Only_an_entry_published_after_the_follow_notifies(int minutesAfterFollow, bool expected)
    {
        var followed = Now.AddDays(-1);

        Assert.Equal(expected, FeedFetchRules.Notifies(followed.AddMinutes(minutesAfterFollow), followed, Now, unavailable: false));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void Only_an_entry_published_within_the_last_seven_days_notifies(int minutesBeyondSevenDays, bool expected)
    {
        var published = Now - TimeSpan.FromDays(7) - TimeSpan.FromMinutes(minutesBeyondSevenDays);

        Assert.Equal(expected, FeedFetchRules.Notifies(published, Now.AddYears(-1), Now, unavailable: false));
    }

    [Fact]
    public void An_unavailable_entry_never_notifies() =>
        Assert.False(FeedFetchRules.Notifies(Now.AddHours(-1), Now.AddDays(-1), Now, unavailable: true));

    [Fact]
    public void The_retention_cutoff_is_thirty_days_back() =>
        Assert.Equal(new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero), FeedFetchRules.RetentionCutoff(Now));

    [Fact]
    public void The_first_version7_guid_of_a_millisecond_sorts_between_the_ids_created_before_and_at_it()
    {
        var at = Now;
        var first = FeedFetchRules.FirstVersion7At(at);
        var before = Guid.CreateVersion7(at.AddMilliseconds(-1));
        var same = Guid.CreateVersion7(at);
        var after = Guid.CreateVersion7(at.AddMilliseconds(1));

        Assert.Equal((7, "01a29d9f-6a00-7000-8000-000000000000"), (first.Version, first.ToString()));
        Assert.Equal((-1, 1, 1), (before.CompareTo(first), same.CompareTo(first), after.CompareTo(first)));
        Assert.True(StringComparer.Ordinal.Compare(before.ToString().ToUpperInvariant(), first.ToString().ToUpperInvariant()) < 0);
    }
}
