using System.Globalization;
using Snugshelf.Core.Items;
using Snugshelf.Core.Problems;

namespace Snugshelf.Metadata.Surprise;

/// <summary>
/// Filters of <c>GET /surprise</c> (D155). <see cref="MaxRuntimeMinutes"/> compares a movie's runtime and a show's episode
/// runtime (<see cref="SurpriseRuntimes"/>); <see cref="MinRating"/> is 0 to 10 against <c>Item.Rating / 10</c>;
/// <see cref="MaxAgeRating"/> is an age stage against the effective rating. A set limit drops titles without that value.
/// </summary>
public sealed record SurpriseFilter(
    Guid? LibraryId = null,
    string? Genre = null,
    int? MaxRuntimeMinutes = null,
    int? MaxAgeRating = null,
    bool Unwatched = false,
    double? MinRating = null)
{
    public const int MaxRuntimeLimit = 1440;

    public const double MaxRatingValue = 10;

    /// <summary>The refusal of an invalid filter (English message and server text), otherwise <c>null</c>.</summary>
    public SurpriseFilterError? Validate()
    {
        if (MaxRuntimeMinutes is { } minutes && minutes is < 1 or > MaxRuntimeLimit)
            return new($"maxRuntime must be 1 to {MaxRuntimeLimit} minutes.",
                ProblemText.Of("problems.item.field_invalid.surprise_max_runtime", ("max", MaxRuntimeLimit)));
        if (MaxAgeRating is { } age && !AgeRatingStages.IsValid(age))
        {
            var allowed = string.Join(", ", AgeRatingStages.All);
            return new("maxAgeRating must be one of " + allowed + ".",
                ProblemText.Of("problems.item.field_invalid.surprise_max_age_rating", ("allowed", allowed)));
        }
        if (MinRating is { } rating && (!double.IsFinite(rating) || rating < 0 || rating > MaxRatingValue))
            return new("minRating must be 0 to " + MaxRatingValue.ToString(CultureInfo.InvariantCulture) + ".",
                ProblemText.Of("problems.item.field_invalid.surprise_min_rating", ("max", (int)MaxRatingValue)));
        return null;
    }

    /// <summary>Lowest <c>Item.Rating</c> (0 to 100) that meets <see cref="MinRating"/>.</summary>
    public int? MinItemRating => MinRating is { } rating ? (int)Math.Ceiling(Math.Round(rating * 10, 6)) : null;
}

/// <summary>Why a <see cref="SurpriseFilter"/> is refused: the English <see cref="Message"/> (the <c>title</c>) and the server text (D173).</summary>
public sealed record SurpriseFilterError(string Message, ProblemText Text);
