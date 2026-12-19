using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Core.Tests;

/// <summary><see cref="ItemViewer.CanSee"/>: Bibliothekszugriff und Altersfreigabe (DATA_MODEL „Altersfreigabe“, Plan m1-age).</summary>
public sealed class ItemViewerTests
{
    private static readonly Guid Library = Guid.CreateVersion7();
    private static readonly Guid Other = Guid.CreateVersion7();

    private static ItemViewer User(int? maxAge, UnratedPolicy policy = UnratedPolicy.Hide) =>
        new(Guid.CreateVersion7(), false, new HashSet<Guid> { Library }, maxAge, policy);

    [Theory]
    [InlineData(null, UnratedPolicy.Hide, 18, true)]
    [InlineData(null, UnratedPolicy.Hide, null, true)]
    [InlineData(12, UnratedPolicy.Hide, 12, true)]
    [InlineData(12, UnratedPolicy.Hide, 16, false)]
    [InlineData(12, UnratedPolicy.Hide, 0, true)]
    [InlineData(12, UnratedPolicy.Hide, null, false)]
    [InlineData(12, UnratedPolicy.Show, null, true)]
    [InlineData(12, UnratedPolicy.Show, 16, false)]
    [InlineData(0, UnratedPolicy.Hide, 0, true)]
    [InlineData(0, UnratedPolicy.Hide, 6, false)]
    public void Age_limit_and_unrated_policy(int? maxAge, UnratedPolicy policy, int? effectiveAgeRating, bool visible)
    {
        Assert.Equal(visible, User(maxAge, policy).CanSee(Library, effectiveAgeRating));
    }

    [Fact]
    public void Library_access_comes_first()
    {
        Assert.False(User(null).CanSee(Other, 0));
        Assert.False(User(18, UnratedPolicy.Show).CanSee(Other, null));
    }

    [Fact]
    public void Admins_have_neither_limit()
    {
        var admin = ItemViewer.Admin(Guid.CreateVersion7());
        Assert.True(admin.CanSee(Other, 18));
        Assert.True(admin.CanSee(Other, null));
        // Auch mit gespeicherter Grenze (D66 Punkt 5: bei Admins ohne Wirkung).
        Assert.True((admin with { MaxAge = 6 }).CanSee(Other, 18));
    }

    [Fact]
    public void Stages_are_the_glossary_values()
    {
        Assert.Equal([0, 6, 12, 16, 18], AgeRatingStages.All);
        Assert.All(AgeRatingStages.All, s => Assert.True(AgeRatingStages.IsValid(s)));
        Assert.False(AgeRatingStages.IsValid(13));
        Assert.False(AgeRatingStages.IsValid(-1));
    }
}
