using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.HostServices;

/// <summary><c>ILibraryQuery.AnyWithSettingAsync</c> (contract 1.9.0): which libraries count, and which keys are refused.</summary>
public sealed class LibrarySettingQueryTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_setting_counts_while_a_library_that_is_not_being_deleted_has_it_on(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(HostServiceCase.Start));
        var libraries = HostServiceCase.Service<ILibraryQuery>(host);

        var without = await libraries.AnyWithSettingAsync("Anime", Ct);
        await host.CreateLibraryAsync("Comics", "comics", host.Folder("comics"));
        var off = (await host.CreateLibraryAsync("Off", ItemHost.Movies, host.Folder("off"), new { Anime = false })).Id;
        var turnedOff = await libraries.AnyWithSettingAsync("Anime", Ct);
        var on = (await host.CreateLibraryAsync("On", ItemHost.Movies, host.Folder("on"), new { Anime = true })).Id;
        var turnedOn = await libraries.AnyWithSettingAsync("Anime", Ct);
        var otherCase = await libraries.AnyWithSettingAsync("anime", Ct);
        await SetAsync(host, on, deletingAt: HostServiceCase.Start);
        var deleting = await libraries.AnyWithSettingAsync("Anime", Ct);
        await SetAsync(host, off, settings: """{ "Anime": true }""");
        var second = await libraries.AnyWithSettingAsync("Anime", Ct);

        Assert.Equal((false, false, true, false, false, true), (without, turnedOff, turnedOn, otherCase, deleting, second));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Only_the_boolean_true_directly_under_the_key_counts(DatabaseKind kind)
    {
        await using var host = await HostServiceCase.StartAsync(postgres, kind, new FakeTimeProvider(HostServiceCase.Start));
        var libraries = HostServiceCase.Service<ILibraryQuery>(host);
        var library = (await host.CreateLibraryAsync("Comics", "comics", host.Folder("comics"))).Id;
        string[] stored =
        [
            """{ "Anime": "true" }""", """{ "Anime": 1 }""", """{ "Anime": null }""", """{ "Anime": { "Anime": true } }""", """{ "AnimeOnly": true }""",
            "[true]", "not json", "",
        ];

        var counted = new List<string>();
        foreach (var settings in stored)
        {
            await SetAsync(host, library, settings: settings);
            if (await libraries.AnyWithSettingAsync("Anime", Ct))
                counted.Add(settings);
        }

        Assert.Empty(counted);
    }

    [Fact]
    public async Task A_key_that_no_setting_can_have_is_refused()
    {
        await using var host = await HostServiceCase.StartAsync(postgres, DatabaseKind.Sqlite, new FakeTimeProvider(HostServiceCase.Start));
        var libraries = HostServiceCase.Service<ILibraryQuery>(host);
        var longest = "A" + new string('b', 63);

        foreach (var key in new[] { "", " ", "1Anime", "An-ime", "$.Anime", "Anime'", "\u00c4nime", longest + "b" })
            Assert.Equal("settingKey", (await Assert.ThrowsAsync<ArgumentException>(() => libraries.AnyWithSettingAsync(key, Ct))).ParamName);
        await Assert.ThrowsAsync<ArgumentNullException>(() => libraries.AnyWithSettingAsync(null!, Ct));
        Assert.False(await libraries.AnyWithSettingAsync(longest, Ct));
    }

    private static async Task SetAsync(ItemHost host, Guid libraryId, string? settings = null, DateTimeOffset? deletingAt = null)
    {
        await using var db = await host.ContextAsync();
        var library = await db.Libraries.SingleAsync(l => l.Id == libraryId, Ct);
        library.Settings = settings ?? library.Settings;
        library.DeletingAt = deletingAt;
        await db.SaveChangesAsync(Ct);
    }
}
