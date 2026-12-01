using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Core.LiveTv;

/// <summary>
/// What decides who sees a channel, as a snapshot (also carried by the client event <c>channel</c>).
/// <see cref="LibraryIds"/> are the non-clip libraries of <c>ChannelLibrary</c>; clip libraries need no viewer access.
/// </summary>
public sealed record ChannelAudience(
    Guid OwnerUserId,
    ChannelVisibility Visibility,
    IReadOnlySet<Guid> MemberIds,
    int? AgeRating,
    bool HasUnrated,
    bool RatingStale,
    IReadOnlySet<Guid> LibraryIds);

/// <summary>
/// LIVE_TV "A viewer sees a channel when all of these hold", in memory (endpoints, events). The owner and admins always
/// see it, also while <see cref="ChannelAudience.RatingStale"/>; everyone else needs the visibility, the rating part of
/// <see cref="ItemViewer"/> and access to every non-clip library.
/// </summary>
public static class ChannelAccess
{
    public static bool CanSee(ItemViewer viewer, ChannelAudience audience)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(audience);
        if (viewer.IsAdmin || viewer.UserId == audience.OwnerUserId)
            return true;
        if (audience.RatingStale)
            return false;
        var listed = audience.Visibility switch
        {
            ChannelVisibility.AllUsers => true,
            ChannelVisibility.Selected => audience.MemberIds.Contains(viewer.UserId),
            _ => false,
        };
        return listed && RatingAllows(viewer, audience) && audience.LibraryIds.All(viewer.LibraryIds.Contains);
    }

    private static bool RatingAllows(ItemViewer viewer, ChannelAudience audience)
    {
        if (viewer.MaxAge is not { } max)
            return true;
        if (audience.AgeRating is { } age && age > max)
            return false;
        return !audience.HasUnrated || viewer.UnratedPolicy == UnratedPolicy.Show;
    }
}
