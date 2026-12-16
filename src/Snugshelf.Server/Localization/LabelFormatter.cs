using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;

namespace Snugshelf.Server.Localization;

/// <summary>Counted things with a plural text (VIEWS.md 9.2).</summary>
public enum CountUnit
{
    Episodes,
    Seasons,
    Titles,
    Minutes,
}

/// <summary>
/// Ready texts for typed values (VIEWS.md 9.2, the <c>labels</c> object): numbers and dates with the culture of the
/// language, dates in <c>Server:TimeZone</c>, plurals through the server texts. Under store policy <c>apple</c> (D147)
/// availability and request status never say how a title arrives.
/// </summary>
public interface ILabelFormatter
{
    /// <summary>Whole minutes: "1 Std. 56 Min." / "1 hr 56 min", "59 Min.", "1 Std.".</summary>
    string Runtime(TimeSpan runtime, string language);

    /// <summary>Like <see cref="Runtime"/>, below one minute in seconds ("45 Sek.").</summary>
    string Duration(TimeSpan duration, string language);

    /// <summary>"noch 31 Min." / "31 min left".</summary>
    string Remaining(TimeSpan remaining, string language);

    /// <summary>"S2 E4".</summary>
    string EpisodeCode(int season, int episode, string language);

    /// <summary>"3. Januar 2027" / "January 3, 2027".</summary>
    string AirDate(DateOnly date, string language);

    /// <summary>"Wird am 3. Januar gelöscht": the day in the server's time zone, the year only when it is not this year.</summary>
    string DeleteAt(DateTimeOffset at, string language);

    /// <summary>"vor 5 Minuten", "in 2 Tagen", "gerade eben"; from seven days on the date.</summary>
    string Relative(DateTimeOffset at, string language);

    /// <summary>"1 Folge", "21 Folgen", "1.000 Titel".</summary>
    string Count(CountUnit unit, long count, string language);

    string Number(long value, string language);

    /// <summary>The state of one quality, <c>null</c> for <see cref="QualityState.None"/>.</summary>
    string? Availability(QualityState state, bool uhd, bool applePolicy, string language);

    /// <summary>"Standard" or "4K".</summary>
    string Quality(bool uhd, string language);

    /// <summary>The source's own rating ("FSK 12", "PG-13"), else the normalized stage ("ab 12"), else <c>null</c>.</summary>
    string? AgeRating(string? contentRating, int? ageRating, string language);

    /// <summary>The status of a request; under <c>apple</c> pending, approved and sent read "Angefragt", failed the generic text.</summary>
    string RequestStatus(MediaRequestStatus status, bool applePolicy, string language);
}

public sealed class LabelFormatter(IServerTexts texts, TimeProvider time, TimeZoneInfo zone) : ILabelFormatter
{
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    public string Runtime(TimeSpan runtime, string language)
    {
        var minutes = (long)Math.Round(Math.Max(0, runtime.TotalMinutes), MidpointRounding.AwayFromZero);
        var (hours, rest) = Math.DivRem(minutes, 60);
        if (hours == 0)
            return Text(language, TextKeys.LabelsMinutes, ("minutes", Number(rest, language)));
        return rest == 0
            ? Text(language, TextKeys.LabelsHours, ("hours", Number(hours, language)))
            : Text(language, TextKeys.LabelsHoursMinutes, ("hours", Number(hours, language)), ("minutes", Number(rest, language)));
    }

    public string Duration(TimeSpan duration, string language)
    {
        var seconds = (long)Math.Round(Math.Max(0, duration.TotalSeconds), MidpointRounding.AwayFromZero);
        return seconds < 60
            ? Text(language, TextKeys.LabelsSeconds, ("seconds", Number(seconds, language)))
            : Runtime(TimeSpan.FromSeconds(seconds), language);
    }

    public string Remaining(TimeSpan remaining, string language) =>
        Text(language, TextKeys.LabelsRemaining, ("duration", Duration(remaining, language)));

    public string EpisodeCode(int season, int episode, string language) =>
        Text(language, TextKeys.LabelsEpisodeCode, ("season", Number(season, language)), ("episode", Number(episode, language)));

    public string AirDate(DateOnly date, string language) => FormatDay(date, withYear: true, language);

    public string DeleteAt(DateTimeOffset at, string language)
    {
        var day = LocalDay(at);
        var withYear = day.Year != LocalDay(time.GetUtcNow()).Year;
        return Text(language, TextKeys.LabelsDeleteAt, ("date", FormatDay(day, withYear, language)));
    }

    public string Relative(DateTimeOffset at, string language)
    {
        var difference = at - time.GetUtcNow();
        var span = difference.Duration();
        var future = difference > TimeSpan.Zero;
        if (span < TimeSpan.FromMinutes(1))
            return Text(language, TextKeys.LabelsRelativeNow);
        if (span >= Week)
            return AirDate(LocalDay(at), language);
        var (key, count) = span switch
        {
            _ when span < TimeSpan.FromHours(1) => (future ? TextKeys.LabelsRelativeInMinutes : TextKeys.LabelsRelativeMinutesAgo, (long)span.TotalMinutes),
            _ when span < TimeSpan.FromDays(1) => (future ? TextKeys.LabelsRelativeInHours : TextKeys.LabelsRelativeHoursAgo, (long)span.TotalHours),
            _ => (future ? TextKeys.LabelsRelativeInDays : TextKeys.LabelsRelativeDaysAgo, (long)span.TotalDays),
        };
        return Plural(language, key, count);
    }

    public string Count(CountUnit unit, long count, string language) => Plural(language, unit switch
    {
        CountUnit.Episodes => TextKeys.LabelsCountEpisodes,
        CountUnit.Seasons => TextKeys.LabelsCountSeasons,
        CountUnit.Titles => TextKeys.LabelsCountTitles,
        CountUnit.Minutes => TextKeys.LabelsCountMinutes,
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null),
    }, count);

    public string Number(long value, string language) => value.ToString("N0", LanguageCultures.Of(LanguageCultures.Normalize(language)));

    public string? Availability(QualityState state, bool uhd, bool applePolicy, string language)
    {
        if (applePolicy)
            state = state switch
            {
                QualityState.Downloading => QualityState.Requested,
                QualityState.Partial => QualityState.Available,
                _ => state,
            };
        var key = (state, uhd) switch
        {
            (QualityState.Available, false) => TextKeys.LabelsAvailabilityAvailable,
            (QualityState.Available, true) => TextKeys.LabelsAvailabilityAvailableUhd,
            (QualityState.Partial, false) => TextKeys.LabelsAvailabilityPartial,
            (QualityState.Partial, true) => TextKeys.LabelsAvailabilityPartialUhd,
            (QualityState.Requested, false) => TextKeys.LabelsAvailabilityRequested,
            (QualityState.Requested, true) => TextKeys.LabelsAvailabilityRequestedUhd,
            (QualityState.Downloading, false) => TextKeys.LabelsAvailabilityAdding,
            (QualityState.Downloading, true) => TextKeys.LabelsAvailabilityAddingUhd,
            _ => null,
        };
        return key is null ? null : Text(language, key);
    }

    public string Quality(bool uhd, string language) => Text(language, uhd ? TextKeys.LabelsQualityUhd : TextKeys.LabelsQualityStandard);

    public string? AgeRating(string? contentRating, int? ageRating, string language)
    {
        if (!string.IsNullOrWhiteSpace(contentRating))
            return contentRating.Trim();
        return ageRating is { } age ? Text(language, TextKeys.LabelsAgeRating, ("age", Number(age, language))) : null;
    }

    public string RequestStatus(MediaRequestStatus status, bool applePolicy, string language) => Text(language, (status, applePolicy) switch
    {
        (MediaRequestStatus.Pending or MediaRequestStatus.Approved or MediaRequestStatus.Sent, true) => TextKeys.LabelsStatusRequested,
        (MediaRequestStatus.Failed, true) => TextKeys.LabelsStatusFailedGeneric,
        (MediaRequestStatus.Pending, false) => TextKeys.LabelsStatusPending,
        (MediaRequestStatus.Approved, false) => TextKeys.LabelsStatusApproved,
        (MediaRequestStatus.Sent, false) => TextKeys.LabelsStatusSent,
        (MediaRequestStatus.Available, _) => TextKeys.LabelsStatusAvailable,
        (MediaRequestStatus.Declined, _) => TextKeys.LabelsStatusDeclined,
        _ => TextKeys.LabelsStatusFailed,
    });

    private DateOnly LocalDay(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    private static string FormatDay(DateOnly day, bool withYear, string language)
    {
        var lang = LanguageCultures.Normalize(language);
        var pattern = (lang, withYear) switch
        {
            ("de", true) => "d. MMMM yyyy",
            ("de", false) => "d. MMMM",
            (_, true) => "MMMM d, yyyy",
            _ => "MMMM d",
        };
        return day.ToString(pattern, LanguageCultures.Of(lang));
    }

    private string Plural(string language, string key, long count) =>
        texts.Format(language, key, new Dictionary<string, object?> { ["count"] = count, ["n"] = Number(count, language) });

    private string Text(string language, string key, params (string Name, object Value)[] arguments) =>
        texts.Format(language, key, arguments.Length == 0 ? null : arguments.ToDictionary(a => a.Name, a => (object?)a.Value, StringComparer.Ordinal));
}
