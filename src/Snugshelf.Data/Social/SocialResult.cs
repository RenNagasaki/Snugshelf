namespace Snugshelf.Data.Social;

/// <summary>Outcome of a social operation: <see cref="Value"/> on success, else the HTTP status and the problem code.</summary>
public sealed record SocialResult<T>(T? Value, int Status, string? Code = null, string? Message = null)
{
    public static SocialResult<T> Ok(T value) => new(value, 200);

    public static SocialResult<T> Fail(int status, string code, string message) => new(default, status, code, message);
}

/// <summary>Problem codes of reviews and recommendations (D155 (f), (g)); texts under <c>errors.review</c> and <c>errors.recommendation</c>.</summary>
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
}
