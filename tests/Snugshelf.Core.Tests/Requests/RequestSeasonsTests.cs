using Snugshelf.Core.Requests;

namespace Snugshelf.Core.Tests.Requests;

public sealed class RequestSeasonsTests
{
    private static readonly int[] Known = [0, 1, 2, 3];

    [Fact]
    public void Normalize_sorts_and_removes_duplicates()
    {
        Assert.Equal([1, 2, 3], RequestSeasons.Normalize([3, 1, 2, 1], Known));
    }

    [Fact]
    public void Normalize_keeps_specials_only_when_listed()
    {
        Assert.Equal([0, 2], RequestSeasons.Normalize([2, 0], Known));
        Assert.Equal([2], RequestSeasons.Normalize([2], Known));
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 4 })]
    [InlineData(new[] { 1, -1 })]
    public void Normalize_refuses_empty_or_unknown(int[] asked) =>
        Assert.Null(RequestSeasons.Normalize(asked, Known));

    [Fact]
    public void Normalize_refuses_null() => Assert.Null(RequestSeasons.Normalize(null, Known));

    [Fact]
    public void All_means_every_season_but_specials()
    {
        Assert.Equal([1, 2, 3], RequestSeasons.All([3, 0, 1, 2]));
        Assert.Empty(RequestSeasons.All([0]));
    }

    [Fact]
    public void Select_drops_present_and_open_seasons()
    {
        var selection = RequestSeasons.Select([1, 2, 3, 4], present: new HashSet<int> { 1 }, open: new HashSet<int> { 1, 3 });

        Assert.Equal([2, 4], selection.Requested);
        Assert.Equal([1], selection.DroppedAsPresent);
        Assert.Equal([3], selection.DroppedAsOpen);
        Assert.Null(selection.RefusalCode);
    }

    [Fact]
    public void Nothing_left_because_of_an_open_request_is_a_duplicate()
    {
        var selection = RequestSeasons.Select([1, 2], present: new HashSet<int> { 1 }, open: new HashSet<int> { 2 });

        Assert.Empty(selection.Requested);
        Assert.Equal(RequestErrors.Duplicate, selection.RefusalCode);
    }

    [Fact]
    public void Nothing_left_because_everything_is_present_is_already_available()
    {
        var selection = RequestSeasons.Select([1, 2], present: new HashSet<int> { 1, 2 }, open: new HashSet<int>());

        Assert.Equal(RequestErrors.AlreadyAvailable, selection.RefusalCode);
    }
}
