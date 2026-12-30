using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Housekeeping;
using Snugshelf.Metadata.Images;

namespace Snugshelf.IntegrationTests.Housekeeping;

/// <summary>Step <c>person-photos</c> (D162): unreferenced photos older than one day go, referenced or younger ones stay. Both providers.</summary>
public sealed class PersonPhotoStepTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deletes_unreferenced_photos_older_than_a_day_with_their_sizes_and_keeps_the_rest(DatabaseKind kind)
    {
        await using var h = await HousekeepingHost.StartAsync(kind, postgres);
        var store = h.Host.Services.GetRequiredService<ImageStore>();
        var day = PersonPhotoStep.MinAge;
        var referenced = ImageStore.PersonPhotoPathFor(TransitionalCatalogue.TmdbProviderId, "/kept.jpg");
        var orphan = ImageStore.PersonPhotoPathFor(TransitionalCatalogue.TmdbProviderId, "/orphan.jpg");
        var young = ImageStore.PersonPhotoPathFor(TransitionalCatalogue.TmdbProviderId, "/young.jpg");
        var files = new Dictionary<string, (string Path, TimeSpan Age)>
        {
            ["referenced"] = (referenced, day * 3),
            ["referenced-size"] = (SizeOf(referenced), day * 3),
            ["orphan"] = (orphan, day + TimeSpan.FromMinutes(1)),
            ["orphan-size"] = (SizeOf(orphan), day + TimeSpan.FromMinutes(1)),
            ["young"] = (young, day - TimeSpan.FromMinutes(1)),
            ["young-size"] = (SizeOf(young), day * 3),
        };
        foreach (var (path, age) in files.Values)
        {
            var full = Path.Combine(store.Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, [1], Ct);
            File.SetLastWriteTimeUtc(full, (h.Now - age).UtcDateTime);
        }
        await h.SeedAsync(db => db.People.Add(new Person { Name = "Kept", NameKey = "kept", ProfilePath = "/kept.jpg", PhotoPath = referenced }));

        var step = h.Host.Services.GetServices<IHousekeepingStep>().OfType<PersonPhotoStep>().Single();
        await using var context = await h.ContextAsync();
        var result = await step.RunAsync(context, new HousekeepingContext(h.Now), Ct);

        Assert.Equal(("person-photos", 91), (step.Name, step.Order));
        Assert.Equal(3, result.Deleted);
        Assert.Equal(["referenced", "referenced-size", "young"],
            files.Where(f => File.Exists(Path.Combine(store.Root, f.Value.Path))).Select(f => f.Key).Order(StringComparer.Ordinal));
    }

    private static string SizeOf(string original) => Path.Combine(ImageStore.SizesFolder, original + "-320.webp");
}
