using Snugshelf.Metadata.Collections;

namespace Snugshelf.Metadata.Tests.Collections;

public sealed class SmartCollectionFilterTests
{
    private static readonly Guid Person = Guid.Parse("0193a5d0-0000-7000-8000-000000000001");

    public static TheoryData<SmartCollectionFilter, string> Invalid() => new()
    {
        { new SmartCollectionFilter(), "at least one filter" },
        { new SmartCollectionFilter(Genre: "   "), "at least one filter" },
        { new SmartCollectionFilter(PersonIds: []), "at least one filter" },
        { new SmartCollectionFilter(YearFrom: 1799), "yearFrom" },
        { new SmartCollectionFilter(YearTo: 3001), "yearTo" },
        { new SmartCollectionFilter(YearFrom: 2000, YearTo: 1999), "after yearTo" },
        { new SmartCollectionFilter(Resolution: "4k"), "resolution" },
        { new SmartCollectionFilter(PersonIds: [Person], Role: "writer"), "role" },
        { new SmartCollectionFilter(PersonIds: [.. Enumerable.Range(0, 11).Select(_ => Guid.CreateVersion7())]), "At most 10" },
        { new SmartCollectionFilter(Genre: new string('g', 101)), "genre" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_filters_are_refused(SmartCollectionFilter filter, string message) =>
        Assert.Contains(message, filter.Validate(), StringComparison.Ordinal);

    [Fact]
    public void Boundary_years_and_a_single_filter_are_valid()
    {
        Assert.Null(new SmartCollectionFilter(YearFrom: 1800, YearTo: 3000).Validate());
        Assert.Null(new SmartCollectionFilter(YearFrom: 2000, YearTo: 2000).Validate());
        Assert.Null(new SmartCollectionFilter(Resolution: "uhd").Validate());
        Assert.Null(new SmartCollectionFilter(PersonIds: [Person], Role: "director").Validate());
    }

    [Fact]
    public void Normalizing_trims_the_genre_drops_duplicate_people_and_a_role_without_people()
    {
        var normalized = new SmartCollectionFilter(Genre: "  Horror ", PersonIds: [Person, Person], Role: "cast").Normalized();
        Assert.Equal(("Horror", "cast"), (normalized.Genre, normalized.Role));
        Assert.Equal([Person], normalized.PersonIds!);

        var withoutPeople = new SmartCollectionFilter(Genre: "", YearFrom: 1990, Role: "cast").Normalized();
        Assert.Equal((null, null, (IReadOnlyList<Guid>?)null), (withoutPeople.Genre, withoutPeople.Role, withoutPeople.PersonIds));
    }

    [Fact]
    public void The_stored_json_reads_back_and_unreadable_json_is_no_filter()
    {
        var filter = new SmartCollectionFilter("Horror", 1980, 1999, "hd", [Person], "director");
        var parsed = SmartCollectionFilter.Parse(filter.ToJson())!;
        Assert.Equal((filter.Genre, filter.YearFrom, filter.YearTo, filter.Resolution, filter.Role), (parsed.Genre, parsed.YearFrom, parsed.YearTo, parsed.Resolution, parsed.Role));
        Assert.Equal([Person], parsed.PersonIds!);
        Assert.Null(SmartCollectionFilter.Parse("{not json"));
        Assert.Null(SmartCollectionFilter.Parse(null));
        Assert.Null(SmartCollectionFilter.Parse(""));
    }
}
