using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Localization;

/// <summary>Labels of typed values (VIEWS.md 9.2) in German and English, with the clock and the server time zone fixed.</summary>
public sealed class LabelFormatterTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private readonly FakeTimeProvider _time = new(Now);
    private readonly LabelFormatter _labels;

    public LabelFormatterTests()
    {
        var texts = new ServerTexts(ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly), fallBackToEnglish: false);
        _labels = new LabelFormatter(texts, _time, Berlin);
    }

    [Theory]
    [InlineData(CountUnit.Episodes, 0, "0 Folgen", "0 episodes")]
    [InlineData(CountUnit.Episodes, 1, "1 Folge", "1 episode")]
    [InlineData(CountUnit.Episodes, 2, "2 Folgen", "2 episodes")]
    [InlineData(CountUnit.Episodes, 21, "21 Folgen", "21 episodes")]
    [InlineData(CountUnit.Seasons, 0, "0 Staffeln", "0 seasons")]
    [InlineData(CountUnit.Seasons, 1, "1 Staffel", "1 season")]
    [InlineData(CountUnit.Seasons, 2, "2 Staffeln", "2 seasons")]
    [InlineData(CountUnit.Seasons, 21, "21 Staffeln", "21 seasons")]
    [InlineData(CountUnit.Titles, 0, "0 Titel", "0 titles")]
    [InlineData(CountUnit.Titles, 1, "1 Titel", "1 title")]
    [InlineData(CountUnit.Titles, 2, "2 Titel", "2 titles")]
    [InlineData(CountUnit.Titles, 21, "21 Titel", "21 titles")]
    [InlineData(CountUnit.Minutes, 0, "0 Minuten", "0 minutes")]
    [InlineData(CountUnit.Minutes, 1, "1 Minute", "1 minute")]
    [InlineData(CountUnit.Minutes, 2, "2 Minuten", "2 minutes")]
    [InlineData(CountUnit.Minutes, 21, "21 Minuten", "21 minutes")]
    [InlineData(CountUnit.Titles, 1000, "1.000 Titel", "1,000 titles")]
    public void Counts_use_the_plural_rules_and_number_format_of_the_language(CountUnit unit, long count, string german, string english)
    {
        Assert.Equal(german, _labels.Count(unit, count, "de"));
        Assert.Equal(english, _labels.Count(unit, count, "en"));
    }

    [Theory]
    [InlineData(0, "0 Min.", "0 min")]
    [InlineData(59, "59 Min.", "59 min")]
    [InlineData(60, "1 Std.", "1 hr")]
    [InlineData(116, "1 Std. 56 Min.", "1 hr 56 min")]
    [InlineData(1500, "25 Std.", "25 hr")]
    public void Runtime_in_hours_and_minutes(int minutes, string german, string english)
    {
        Assert.Equal(german, _labels.Runtime(TimeSpan.FromMinutes(minutes), "de"));
        Assert.Equal(english, _labels.Runtime(TimeSpan.FromMinutes(minutes), "en"));
    }

    [Fact]
    public void Runtime_rounds_to_the_nearest_minute()
    {
        Assert.Equal("1 Std.", _labels.Runtime(TimeSpan.FromSeconds(59 * 60 + 30), "de"));
        Assert.Equal("59 Min.", _labels.Runtime(TimeSpan.FromSeconds(59 * 60 + 29), "de"));
    }

    [Fact]
    public void Duration_and_remaining_time()
    {
        Assert.Equal("45 Sek.", _labels.Duration(TimeSpan.FromSeconds(45), "de"));
        Assert.Equal("45 sec", _labels.Duration(TimeSpan.FromSeconds(45), "en"));
        Assert.Equal("24 Min.", _labels.Duration(TimeSpan.FromMinutes(24), "de"));
        Assert.Equal("11 Std. 2 Min.", _labels.Duration(TimeSpan.FromMinutes(662), "de"));
        Assert.Equal("noch 31 Min.", _labels.Remaining(TimeSpan.FromMinutes(31), "de"));
        Assert.Equal("31 min left", _labels.Remaining(TimeSpan.FromMinutes(31), "en"));
    }

    [Fact]
    public void Episode_code_and_air_date()
    {
        Assert.Equal("S2 E4", _labels.EpisodeCode(2, 4, "de"));
        Assert.Equal("S2 E4", _labels.EpisodeCode(2, 4, "en"));
        Assert.Equal("3. Januar 2027", _labels.AirDate(new DateOnly(2027, 1, 3), "de"));
        Assert.Equal("January 3, 2027", _labels.AirDate(new DateOnly(2027, 1, 3), "en"));
    }

    [Fact]
    public void Delete_at_names_the_day_and_the_year_only_when_it_differs()
    {
        var thisYear = new DateTimeOffset(2027, 1, 3, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal("Wird am 3. Januar gelöscht", _labels.DeleteAt(thisYear, "de"));
        Assert.Equal("Will be deleted on January 3", _labels.DeleteAt(thisYear, "en"));

        var nextYear = new DateTimeOffset(2028, 1, 3, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal("Wird am 3. Januar 2028 gelöscht", _labels.DeleteAt(nextYear, "de"));
        Assert.Equal("Will be deleted on January 3, 2028", _labels.DeleteAt(nextYear, "en"));
    }

    [Fact]
    public void Delete_at_uses_the_server_time_zone_on_dst_switch_days()
    {
        // 00:30 local time is still the previous day in UTC on both switch days of 2027.
        var springForward = new DateTimeOffset(2027, 3, 28, 0, 30, 0, TimeSpan.FromHours(1));
        Assert.Equal(new DateTimeOffset(2027, 3, 27, 23, 30, 0, TimeSpan.Zero), springForward.ToUniversalTime());
        Assert.Equal("Wird am 28. März gelöscht", _labels.DeleteAt(springForward.ToUniversalTime(), "de"));
        Assert.Equal("Will be deleted on March 28", _labels.DeleteAt(springForward.ToUniversalTime(), "en"));

        var fallBack = new DateTimeOffset(2027, 10, 31, 0, 30, 0, TimeSpan.FromHours(2)).ToUniversalTime();
        Assert.Equal("Wird am 31. Oktober gelöscht", _labels.DeleteAt(fallBack, "de"));
        Assert.Equal("Will be deleted on October 31", _labels.DeleteAt(fallBack, "en"));
    }

    [Fact]
    public void Relative_times_in_both_directions()
    {
        Assert.Equal("gerade eben", _labels.Relative(Now.AddSeconds(-30), "de"));
        Assert.Equal("just now", _labels.Relative(Now.AddSeconds(59), "en"));
        Assert.Equal("vor 1 Minute", _labels.Relative(Now.AddMinutes(-1), "de"));
        Assert.Equal("vor 5 Minuten", _labels.Relative(Now.AddMinutes(-5), "de"));
        Assert.Equal("5 minutes ago", _labels.Relative(Now.AddMinutes(-5), "en"));
        Assert.Equal("vor 2 Stunden", _labels.Relative(Now.AddHours(-2), "de"));
        Assert.Equal("1 hour ago", _labels.Relative(Now.AddMinutes(-61), "en"));
        Assert.Equal("in 1 Tag", _labels.Relative(Now.AddDays(1), "de"));
        Assert.Equal("in 6 days", _labels.Relative(Now.AddDays(6).AddHours(23), "en"));
        Assert.Equal("vor 21 Minuten", _labels.Relative(Now.AddMinutes(-21), "de"));
        Assert.Equal("in 21 hours", _labels.Relative(Now.AddHours(21), "en"));
        Assert.Equal("22. Dezember 2026", _labels.Relative(Now.AddDays(-10), "de"));
        Assert.Equal("January 11, 2027", _labels.Relative(Now.AddDays(10), "en"));
    }

    [Fact]
    public void Relative_times_follow_the_clock()
    {
        var at = Now.AddMinutes(-5);
        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal("vor 3 Stunden", _labels.Relative(at, "de"));
    }

    [Theory]
    [InlineData(QualityState.Available, false, false, "Steht in deinem Regal", "On your shelf")]
    [InlineData(QualityState.Partial, false, false, "Teilweise im Regal", "Partly on your shelf")]
    [InlineData(QualityState.Requested, false, false, "Angefragt", "Requested")]
    [InlineData(QualityState.Downloading, false, false, "Wird hinzugefügt", "Being added")]
    [InlineData(QualityState.Downloading, true, false, "Wird in 4K hinzugefügt", "Being added in 4K")]
    [InlineData(QualityState.Partial, true, false, "Teilweise in 4K im Regal", "Partly on your shelf in 4K")]
    [InlineData(QualityState.Downloading, false, true, "Angefragt", "Requested")]
    [InlineData(QualityState.Downloading, true, true, "In 4K angefragt", "Requested in 4K")]
    [InlineData(QualityState.Partial, false, true, "Steht in deinem Regal", "On your shelf")]
    [InlineData(QualityState.Available, true, true, "In 4K im Regal", "On your shelf in 4K")]
    public void Availability_with_and_without_the_store_policy(QualityState state, bool uhd, bool apple, string german, string english)
    {
        Assert.Equal(german, _labels.Availability(state, uhd, apple, "de"));
        Assert.Equal(english, _labels.Availability(state, uhd, apple, "en"));
    }

    [Fact]
    public void No_availability_label_without_a_state()
    {
        Assert.Null(_labels.Availability(QualityState.None, uhd: false, applePolicy: false, "de"));
        Assert.Null(_labels.Availability(QualityState.None, uhd: true, applePolicy: true, "en"));
    }

    [Theory]
    [InlineData(MediaRequestStatus.Pending, false, "Wartet auf Freigabe", "Waiting for approval")]
    [InlineData(MediaRequestStatus.Approved, false, "Freigegeben", "Approved")]
    [InlineData(MediaRequestStatus.Sent, false, "Gesendet", "Sent")]
    [InlineData(MediaRequestStatus.Available, false, "Verfügbar", "Available")]
    [InlineData(MediaRequestStatus.Declined, false, "Abgelehnt", "Declined")]
    [InlineData(MediaRequestStatus.Failed, false, "Fehlgeschlagen", "Failed")]
    [InlineData(MediaRequestStatus.Pending, true, "Angefragt", "Requested")]
    [InlineData(MediaRequestStatus.Approved, true, "Angefragt", "Requested")]
    [InlineData(MediaRequestStatus.Sent, true, "Angefragt", "Requested")]
    [InlineData(MediaRequestStatus.Available, true, "Verfügbar", "Available")]
    [InlineData(MediaRequestStatus.Declined, true, "Abgelehnt", "Declined")]
    [InlineData(MediaRequestStatus.Failed, true, "Senden hat nicht geklappt. Ein Admin schaut es sich an.", "Sending failed. An admin takes a look.")]
    public void Request_status_with_and_without_the_store_policy(MediaRequestStatus status, bool apple, string german, string english)
    {
        Assert.Equal(german, _labels.RequestStatus(status, apple, "de"));
        Assert.Equal(english, _labels.RequestStatus(status, apple, "en"));
    }

    [Fact]
    public void Quality_and_age_rating()
    {
        Assert.Equal("4K", _labels.Quality(uhd: true, "de"));
        Assert.Equal("Standard", _labels.Quality(uhd: false, "en"));
        Assert.Equal("FSK 12", _labels.AgeRating(" FSK 12 ", 12, "en"));
        Assert.Equal("ab 16", _labels.AgeRating(null, 16, "de"));
        Assert.Equal("16+", _labels.AgeRating("", 16, "en"));
        Assert.Null(_labels.AgeRating(null, null, "de"));
    }

    [Fact]
    public void An_unknown_language_reads_english()
    {
        Assert.Equal("1 hr 56 min", _labels.Runtime(TimeSpan.FromMinutes(116), "fr"));
        Assert.Equal("1,000", _labels.Number(1000, "fr"));
    }
}
