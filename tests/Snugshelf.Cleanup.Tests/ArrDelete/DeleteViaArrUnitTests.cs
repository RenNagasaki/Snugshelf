using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Actions.DeleteViaArr;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Cleanup.Tests.ArrDelete;

/// <summary><c>DeleteViaArr</c> ohne DB (<c>m4-arr-delete</c>): Scharfschalten und das Format der Unmonitor-Pflicht.</summary>
public sealed class DeleteViaArrUnitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Instance = Guid.CreateVersion7();

    /// <summary>Coverage as <see cref="IArrOwnership.GetLibraryCoverageAsync"/> reports it (system boundary: it asks *arr).</summary>
    private sealed class FixedCoverage(params ArrLibraryCoverage[] rows) : IArrOwnership
    {
        public Task<IArrOwnershipSnapshot> LoadAsync(ContentKind content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ArrLibraryCoverage>> GetLibraryCoverageAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ArrLibraryCoverage>>(rows);
    }

    private static Library Library() => new() { Name = "l", Type = "movies" };

    private static ArrLibraryCoverage Covered(Library library) => new(library.Id, ContentKind.Movie, [Instance], true);

    private static ArrLibraryCoverage Uncovered(Library library, bool complete = true) => new(library.Id, ContentKind.Movie, [], complete);

    private static Task<string?> ArmAsync(IArrOwnership coverage, params Library[] libraries) =>
        new DeleteViaArrAction(null!, null!, coverage, null!, null!).CheckArmAsync(
            new CleanupArmContext(new CleanupRule { Name = "r", NameKey = "r", Action = CleanupAction.DeleteViaManager }, CleanupConditions.Parse("{}"), libraries, []), Ct);

    [Fact]
    public async Task Arming_needs_an_instance_covering_every_library_of_the_rule()
    {
        Library a = Library(), b = Library();
        Assert.Null(await ArmAsync(new FixedCoverage(Covered(a), Covered(b)), a, b));
        // A covering instance decides even when another instance of the kind did not answer.
        Assert.Null(await ArmAsync(new FixedCoverage(Covered(a) with { Complete = false }), a));
        Assert.Equal(CleanupErrors.RuleArrMissing, await ArmAsync(new FixedCoverage(Covered(a), Uncovered(b)), a, b));
        // Not covered and an instance silent: unknown, so retryable rather than missing.
        Assert.Equal(CleanupErrors.ArrUnavailable, await ArmAsync(new FixedCoverage(Covered(a), Uncovered(b, complete: false)), a, b));
        // A library that is certainly not covered wins over one that cannot be told.
        Assert.Equal(CleanupErrors.RuleArrMissing, await ArmAsync(new FixedCoverage(Uncovered(a, complete: false), Uncovered(b)), a, b));
        // No row (library unknown to coverage) or a type without *arr (clips).
        Assert.Equal(CleanupErrors.RuleArrMissing, await ArmAsync(new FixedCoverage(), a));
        Assert.Equal(CleanupErrors.RuleArrMissing, await ArmAsync(new FixedCoverage(new ArrLibraryCoverage(a.Id, null, [], true)), a));
    }

    [Fact]
    public void Duty_ids_round_trip_and_leave_out_what_the_kind_does_not_need()
    {
        var season = new ArrUnmonitorIds(SeriesId: 41, SeasonNumber: 1, EpisodeIds: [4101, 4102]);
        Assert.Equal("""{"seriesId":41,"seasonNumber":1,"episodeIds":[4101,4102]}""", season.Write());
        var read = ArrUnmonitorIds.Parse(season.Write())!;
        Assert.Equal((41, 1, (int?)null), (read.SeriesId!.Value, read.SeasonNumber!.Value, read.MovieId));
        Assert.Equal([4101, 4102], read.EpisodeIds!);
        Assert.Equal("""{"movieId":31}""", new ArrUnmonitorIds(MovieId: 31).Write());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Unreadable_duty_ids_are_null(string json) => Assert.Null(ArrUnmonitorIds.Parse(json));
}
