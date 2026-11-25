using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Actions.DeleteViaArr;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Tests.ArrDelete;

/// <summary><c>DeleteViaArr</c> ohne DB (<c>m4-arr-delete</c>): Scharfschalten und das Format der Unmonitor-Pflicht.</summary>
public sealed class DeleteViaArrUnitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Library Library(Guid? arr) => new() { Name = "l", Type = "movies", ArrInstanceId = arr };

    private static CleanupArmContext Context(params Library[] libraries) =>
        new(new CleanupRule { Name = "r", NameKey = "r", Action = CleanupAction.DeleteViaArr }, CleanupConditions.Parse("{}"), libraries, []);

    // Die Aktion braucht für CheckArmAsync weder DB noch *arr.
    private static DeleteViaArrAction Action() => new(null!, null!, null!);

    [Fact]
    public async Task Arming_needs_an_arr_instance_on_every_library_of_the_rule()
    {
        Assert.Null(await Action().CheckArmAsync(Context(Library(Guid.CreateVersion7()), Library(Guid.CreateVersion7())), Ct));
        Assert.Equal(CleanupErrors.RuleArrMissing, await Action().CheckArmAsync(Context(Library(Guid.CreateVersion7()), Library(null)), Ct));
        Assert.Equal(CleanupErrors.RuleArrMissing, await Action().CheckArmAsync(Context(Library(null)), Ct));
    }

    [Fact]
    public void Duty_ids_round_trip_and_leave_out_what_the_kind_does_not_need()
    {
        var season = new ArrUnmonitorIds(SeriesId: 41, SeasonNumber: 1, EpisodeIds: [4101, 4102]);
        Assert.Equal("""{"seriesId":41,"seasonNumber":1,"episodeIds":[4101,4102]}""", season.Write());
        var read = ArrUnmonitorIds.Read(season.Write())!;
        Assert.Equal((41, 1, (int?)null), (read.SeriesId!.Value, read.SeasonNumber!.Value, read.MovieId));
        Assert.Equal([4101, 4102], read.EpisodeIds!);
        Assert.Equal("""{"movieId":31}""", new ArrUnmonitorIds(MovieId: 31).Write());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Unreadable_duty_ids_are_null(string json) => Assert.Null(ArrUnmonitorIds.Read(json));
}
