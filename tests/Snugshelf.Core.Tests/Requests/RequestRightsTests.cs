using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;

namespace Snugshelf.Core.Tests.Requests;

public sealed class RequestRightsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static RequestPrincipal Member(
        bool canRequest = true, bool canRequest4K = false, bool advanced = false, bool auto = false, bool auto4K = false,
        RequestQuota? movieQuota = null, RequestQuota? showQuota = null, bool admin = false, bool guest = false, bool disabled = false) =>
        new(Guid.CreateVersion7(), admin, guest, disabled, canRequest, canRequest4K, advanced, auto, auto4K, movieQuota, showQuota);

    [Fact]
    public void Member_with_the_standard_right_may_request_standard_but_not_4K()
    {
        var member = Member();

        Assert.True(RequestRights.MayRequest(member, is4K: false));
        Assert.False(RequestRights.MayRequest(member, is4K: true));
        Assert.False(RequestRights.MayUseAdvanced(member));
        Assert.False(RequestRights.AutoApproves(member, is4K: false));
    }

    [Fact]
    public void Each_right_counts_only_for_its_quality()
    {
        var member = Member(canRequest: false, canRequest4K: true, auto4K: true);

        Assert.False(RequestRights.MayRequest(member, is4K: false));
        Assert.True(RequestRights.MayRequest(member, is4K: true));
        Assert.True(RequestRights.AutoApproves(member, is4K: true));
        Assert.False(RequestRights.AutoApproves(member, is4K: false));
    }

    [Fact]
    public void Advanced_right_is_separate()
    {
        Assert.True(RequestRights.MayUseAdvanced(Member(advanced: true)));
    }

    [Fact]
    public void Effective_admin_has_every_right_without_any_flag()
    {
        var admin = Member(canRequest: false, admin: true);

        Assert.True(RequestRights.MayRequest(admin, is4K: false));
        Assert.True(RequestRights.MayRequest(admin, is4K: true));
        Assert.True(RequestRights.MayUseAdvanced(admin));
        Assert.True(RequestRights.AutoApproves(admin, is4K: true));
    }

    [Fact]
    public void Principal_of_an_admin_row_through_an_api_key_is_not_an_admin()
    {
        var user = new User { Name = "keyed", NameKey = "keyed", Role = UserRole.Admin, CanRequest = true };

        var principal = RequestPrincipal.Of(user, effectiveAdmin: false);

        Assert.False(RequestRights.MayRequest(principal, is4K: true));
        Assert.True(RequestRights.MayRequest(principal, is4K: false));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Guest_and_disabled_have_nothing_even_with_flags(bool guest, bool disabled)
    {
        var principal = Member(true, true, true, true, true, guest: guest, disabled: disabled);

        Assert.False(RequestRights.MayRequest(principal, is4K: false));
        Assert.False(RequestRights.MayRequest(principal, is4K: true));
        Assert.False(RequestRights.MayUseAdvanced(principal));
        Assert.False(RequestRights.AutoApproves(principal, is4K: false));
    }

    [Fact]
    public void Disabled_admin_has_nothing()
    {
        Assert.False(RequestRights.MayRequest(Member(admin: true, disabled: true), is4K: false));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 1, true)]
    [InlineData(1000, 365, true)]
    [InlineData(1001, 30, false)]
    [InlineData(5, 366, false)]
    [InlineData(-1, 7, false)]
    public void Quota_bounds(int limit, int days, bool valid) =>
        Assert.Equal(valid, RequestQuota.IsValid(limit, days));

    [Fact]
    public void Quota_needs_both_values()
    {
        Assert.Null(RequestQuota.Of(5, null));
        Assert.Null(RequestQuota.Of(null, 7));
        Assert.Equal(new RequestQuota(5, 7), RequestQuota.Of(5, 7));
    }

    [Fact]
    public void Movie_quota_counts_requests_inside_the_window_with_counted_status()
    {
        var member = Member(movieQuota: new RequestQuota(5, 7));
        QuotaEntry[] history =
        [
            new(DiscoverKind.Movie, Now.AddDays(-1), MediaRequestStatus.Pending, 1),
            new(DiscoverKind.Movie, Now.AddDays(-2), MediaRequestStatus.Approved, 1),
            new(DiscoverKind.Movie, Now.AddDays(-3), MediaRequestStatus.Sent, 1),
            new(DiscoverKind.Movie, Now.AddDays(-4), MediaRequestStatus.Available, 1),
            new(DiscoverKind.Movie, Now.AddDays(-5), MediaRequestStatus.Declined, 1),
            new(DiscoverKind.Movie, Now.AddDays(-5), MediaRequestStatus.Failed, 1),
            new(DiscoverKind.Show, Now.AddDays(-1), MediaRequestStatus.Pending, 3),
        ];

        Assert.Equal(1, RequestRights.Remaining(member, DiscoverKind.Movie, history, Now));
    }

    [Fact]
    public void Request_exactly_at_the_window_start_no_longer_counts()
    {
        var member = Member(movieQuota: new RequestQuota(1, 7));
        QuotaEntry[] atBoundary = [new(DiscoverKind.Movie, Now.AddDays(-7), MediaRequestStatus.Sent, 1)];
        QuotaEntry[] inside = [new(DiscoverKind.Movie, Now.AddDays(-7).AddSeconds(1), MediaRequestStatus.Sent, 1)];

        Assert.Equal(1, RequestRights.Remaining(member, DiscoverKind.Movie, atBoundary, Now));
        Assert.Equal(0, RequestRights.Remaining(member, DiscoverKind.Movie, inside, Now));
    }

    [Fact]
    public void Show_quota_counts_seasons_and_never_goes_below_zero()
    {
        var member = Member(showQuota: new RequestQuota(4, 30));
        QuotaEntry[] history =
        [
            new(DiscoverKind.Show, Now.AddDays(-1), MediaRequestStatus.Sent, RequestRights.Units(DiscoverKind.Show, [1, 2, 3])),
            new(DiscoverKind.Show, Now.AddDays(-2), MediaRequestStatus.Pending, RequestRights.Units(DiscoverKind.Show, [1, 2])),
        ];

        Assert.Equal(0, RequestRights.Remaining(member, DiscoverKind.Show, history, Now));
    }

    [Fact]
    public void Without_quota_or_as_admin_the_rest_is_unlimited()
    {
        QuotaEntry[] history = [new(DiscoverKind.Movie, Now, MediaRequestStatus.Sent, 1)];

        Assert.Null(RequestRights.Remaining(Member(), DiscoverKind.Movie, history, Now));
        Assert.Null(RequestRights.Remaining(Member(admin: true, movieQuota: new RequestQuota(1, 1)), DiscoverKind.Movie, history, Now));
        Assert.Null(RequestRights.Remaining(Member(movieQuota: new RequestQuota(1, 1)), DiscoverKind.Show, history, Now));
    }

    [Fact]
    public void Units_are_one_per_movie_and_one_per_season()
    {
        Assert.Equal(1, RequestRights.Units(DiscoverKind.Movie, null));
        Assert.Equal(3, RequestRights.Units(DiscoverKind.Show, [0, 1, 2]));
    }
}
