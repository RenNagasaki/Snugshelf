using Snugshelf.Core.Problems;

namespace Snugshelf.Data.Social;

/// <summary>
/// Outcome of a social operation: <see cref="Value"/> on success, else the HTTP status, the problem code, the English
/// message (the <c>title</c>) and the server text and failing form fields (D173).
/// </summary>
public sealed record SocialResult<T>(
    T? Value, int Status, string? Code = null, string? Message = null, ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static SocialResult<T> Ok(T value) => new(value, 200);

    public static SocialResult<T> Fail(int status, string code, string message) => new(default, status, code, message);

    public static SocialResult<T> Fail(int status, string code, string message, ProblemText text, IReadOnlyList<ProblemField>? fields = null) =>
        new(default, status, code, message, text, fields);

    /// <summary>This failure as the result of another operation, with its text and fields.</summary>
    public SocialResult<TOther> Failure<TOther>() => new(default, Status, Code, Message, Text, Fields);
}

/// <summary>
/// Problem codes of reviews, recommendations, reports and blocks (D155 (f), (g), VIEWS.md 8.2); texts under
/// <c>errors.review</c>, <c>errors.recommendation</c> and <c>errors.social</c>.
/// </summary>
public static class SocialErrors
{
    public const string ItemNotFound = "item.not_found";
    public const string ReviewNotFound = "review.not_found";
    public const string ReviewTextInvalid = "review.text_invalid";
    public const string ReviewForbidden = "review.forbidden";
    public const string ReviewKindUnsupported = "review.kind_unsupported";
    public const string RecommendationNotFound = "recommendation.not_found";
    public const string RecommendationNoTmdbId = "recommendation.no_tmdb_id";
    public const string RecommendationKindUnsupported = "recommendation.kind_unsupported";
    public const string RecommendationNoteInvalid = "recommendation.note_invalid";
    public const string RecommendationTargetsInvalid = "recommendation.targets_invalid";
    public const string RecommendationDuplicate = "recommendation.duplicate";
    public const string RecommendationRecipientInvalid = "recommendation.recipient_invalid";
    public const string ReportOwn = "social.report_own";
    public const string BlockSelf = "social.block_self";
    public const string BlockUnknownUser = "social.block_unknown_user";

    /// <summary>Code of the admin notice a report raises (scope <c>review:&lt;id&gt;</c> or <c>recommendation:&lt;id&gt;</c>).</summary>
    public const string ContentReported = "content.reported";
}
