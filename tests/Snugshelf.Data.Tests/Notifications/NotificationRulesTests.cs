using Snugshelf.Core.Metadata;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Problems;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Data.Tests.Notifications;

/// <summary>Cursor and switch validation of the notification box (D155).</summary>
public sealed class NotificationRulesTests
{
    [Fact]
    public void A_cursor_round_trips_time_and_id_exactly()
    {
        var cursor = new NotificationCursor(new DateTimeOffset(2026, 12, 12, 8, 30, 15, TimeSpan.Zero).AddTicks(1234560), Guid.CreateVersion7());

        var text = cursor.Encode();

        Assert.Equal(32, text.Length);
        Assert.Equal(cursor, NotificationCursor.Decode(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void A_malformed_cursor_is_refused(string text) => Assert.Null(NotificationCursor.Decode(text));

    [Fact]
    public void A_cursor_with_ticks_outside_the_date_range_is_refused()
    {
        var bytes = new byte[24];
        Array.Fill(bytes, (byte)0xFF, 0, 8);
        var text = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.Null(NotificationCursor.Decode(text));
    }

    [Fact]
    public void Known_distinct_kinds_and_an_empty_list_are_valid()
    {
        Assert.Null(NotificationService.Validate([], NotificationKinds.Core));
        Assert.Null(NotificationService.Validate(["episode-aired", "request-available"], NotificationKinds.Core));
    }

    [Theory]
    [InlineData("unknown", "Unknown notification kind 'unknown'.")]
    [InlineData("Episode-Aired", "Unknown notification kind 'Episode-Aired'.")]
    [InlineData(null, "Unknown notification kind ''.")]
    public void An_unknown_kind_is_refused_with_its_name_in_the_message_but_not_in_the_text(string? kind, string expected) =>
        Assert.Equal(Refusal(expected, "problems.request.invalid.notifications_kind_unknown"),
            NotificationService.Validate(["recommendation", kind], NotificationKinds.Core));

    [Fact]
    public void A_missing_list_and_a_duplicate_are_refused()
    {
        Assert.Equal(Refusal("off is required.", "problems.request.invalid.notifications_off_required"), NotificationService.Validate(null, NotificationKinds.Core));
        Assert.Equal(Refusal("off holds a kind twice.", "problems.request.invalid.notifications_kind_twice"),
            NotificationService.Validate(["recommendation", "recommendation"], NotificationKinds.Core));
    }

    private static SettingsError Refusal(string message, string key) =>
        new("request.invalid", message, new ProblemText(key), new ProblemField("off", new ProblemText(key)));
}
