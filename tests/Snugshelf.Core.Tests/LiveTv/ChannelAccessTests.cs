using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Core.Tests.LiveTv;

/// <summary>LIVE_TV "A viewer sees a channel when all of these hold", per rule.</summary>
public sealed class ChannelAccessTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();
    private static readonly Guid MemberId = Guid.CreateVersion7();
    private static readonly Guid StrangerId = Guid.CreateVersion7();
    private static readonly Guid Movies = Guid.CreateVersion7();
    private static readonly Guid Shows = Guid.CreateVersion7();

    private static ItemViewer Viewer(Guid userId, int? maxAge = null, UnratedPolicy unrated = UnratedPolicy.Show, params Guid[] libraries) =>
        new(userId, false, new HashSet<Guid>(libraries.Length == 0 ? [Movies] : libraries), maxAge, unrated);

    private static ChannelAudience Audience(ChannelVisibility visibility = ChannelVisibility.AllUsers, int? rating = null, bool unrated = false,
        bool stale = false, params Guid[] libraries) =>
        new(OwnerId, visibility, new HashSet<Guid> { MemberId }, rating, unrated, stale,
            new HashSet<Guid>(libraries.Length == 0 ? [Movies] : libraries));

    [Fact]
    public void Owner_sees_a_private_channel_a_stranger_does_not()
    {
        Assert.True(ChannelAccess.CanSee(Viewer(OwnerId), Audience(ChannelVisibility.Private)));
        Assert.False(ChannelAccess.CanSee(Viewer(StrangerId), Audience(ChannelVisibility.Private)));
    }

    [Fact]
    public void Admin_sees_every_channel_regardless_of_rating_libraries_and_staleness()
    {
        var audience = Audience(ChannelVisibility.Private, rating: 18, unrated: true, stale: true, libraries: [Shows]);

        Assert.True(ChannelAccess.CanSee(ItemViewer.Admin(StrangerId), audience));
    }

    [Fact]
    public void All_users_channel_is_seen_by_any_user()
    {
        Assert.True(ChannelAccess.CanSee(Viewer(StrangerId), Audience(ChannelVisibility.AllUsers)));
    }

    [Fact]
    public void Selected_channel_is_seen_by_members_only()
    {
        Assert.True(ChannelAccess.CanSee(Viewer(MemberId), Audience(ChannelVisibility.Selected)));
        Assert.False(ChannelAccess.CanSee(Viewer(StrangerId), Audience(ChannelVisibility.Selected)));
    }

    [Fact]
    public void Max_age_allows_a_rating_equal_to_it_and_refuses_one_above()
    {
        Assert.True(ChannelAccess.CanSee(Viewer(StrangerId, maxAge: 12), Audience(rating: 12)));
        Assert.True(ChannelAccess.CanSee(Viewer(StrangerId, maxAge: 12), Audience(rating: 6)));
        Assert.False(ChannelAccess.CanSee(Viewer(StrangerId, maxAge: 12), Audience(rating: 16)));
    }

    [Fact]
    public void Unrated_content_follows_the_unrated_policy_under_a_max_age()
    {
        Assert.False(ChannelAccess.CanSee(Viewer(StrangerId, maxAge: 16, unrated: UnratedPolicy.Hide), Audience(rating: 12, unrated: true)));
        Assert.True(ChannelAccess.CanSee(Viewer(StrangerId, maxAge: 16, unrated: UnratedPolicy.Show), Audience(rating: 12, unrated: true)));
    }

    [Fact]
    public void Without_max_age_there_is_no_limit_even_with_hide()
    {
        Assert.True(ChannelAccess.CanSee(Viewer(StrangerId, unrated: UnratedPolicy.Hide), Audience(rating: 18, unrated: true)));
    }

    [Fact]
    public void Every_non_clip_library_needs_access()
    {
        Assert.False(ChannelAccess.CanSee(Viewer(StrangerId), Audience(libraries: [Movies, Shows])));
        Assert.True(ChannelAccess.CanSee(Viewer(StrangerId, libraries: [Movies, Shows]), Audience(libraries: [Movies, Shows])));
    }

    [Fact]
    public void A_stale_rating_leaves_the_channel_to_its_owner()
    {
        Assert.True(ChannelAccess.CanSee(Viewer(OwnerId, maxAge: 6, libraries: [Shows]), Audience(rating: 18, stale: true)));
        Assert.False(ChannelAccess.CanSee(Viewer(StrangerId), Audience(stale: true)));
    }

    [Theory]
    [InlineData(true, false, LiveTvCreators.Admins, true)]
    [InlineData(true, true, LiveTvCreators.Admins, true)]
    [InlineData(true, false, LiveTvCreators.AdminsAndAllowed, true)]
    [InlineData(true, true, LiveTvCreators.AdminsAndAllowed, true)]
    [InlineData(false, false, LiveTvCreators.Admins, false)]
    [InlineData(false, true, LiveTvCreators.Admins, false)]
    [InlineData(false, false, LiveTvCreators.AdminsAndAllowed, false)]
    [InlineData(false, true, LiveTvCreators.AdminsAndAllowed, true)]
    public void Only_admins_or_allowed_users_under_admins_and_allowed_may_create(bool isAdmin, bool canCreateChannels,
        LiveTvCreators creators, bool expected)
    {
        Assert.Equal(expected, ChannelAccess.CanCreate(isAdmin, canCreateChannels, creators));
    }
}
