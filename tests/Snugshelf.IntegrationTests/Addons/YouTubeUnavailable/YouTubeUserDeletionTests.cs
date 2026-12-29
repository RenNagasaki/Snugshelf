using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Addons;
using Snugshelf.Data.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.YouTube;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUnavailable;

/// <summary>
/// Rows that go while <c>snugshelf.youtube</c> is switched off: with their user (ADDONS.md 6.2, D177 (9)) and, for the rows
/// of the image before the addon, in the nightly check (work package m8-youtube-addon scope 5). Both providers.
/// </summary>
public sealed class YouTubeUserDeletionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Deletes the user and waits for the work the deletion left for after the commit.</summary>
    private static async Task DeleteAsync(YouTubeOffScene scene, Guid user)
    {
        await scene.AnswerAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false", expected: HttpStatusCode.NoContent);
        var callbacks = (AddonLifecycleCallbacks)scene.Host.Host.Services.GetRequiredService<IAddonLifecycleCallbacks>();
        await callbacks.LastAfterCommit.WaitAsync(ItemHost.Wait, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task While_the_addon_is_not_loaded_every_row_of_the_user_goes_and_nothing_is_revoked(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var stays = await scene.AddLinkedUserAsync();
        await scene.RestartWithoutAsync();
        Assert.Equal(YouTubeOffScene.AllRows, await scene.TablesAsync(scene.User));
        Assert.Equal(YouTubeOffScene.AllRows, await scene.TablesAsync(stays));
        var others = await scene.StoredAsync(stays);

        await DeleteAsync(scene, scene.User);

        Assert.Empty(await scene.TablesAsync(scene.User));
        Assert.Equal(others, await scene.StoredAsync(stays));
        Assert.Empty(scene.Fake.Calls);
        scene.AssertNoSecretLogged();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Between_disabling_and_the_restart_every_row_of_the_user_goes_and_the_token_is_revoked_once(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var stays = await scene.AddLinkedUserAsync();
        var others = await scene.StoredAsync(stays);
        await scene.SetEnabledAsync(false);
        scene.Fake.ClearCalls();
        bool? userAtRevoke = null;
        scene.Fake.BeforeRevoke = async () =>
        {
            await using var db = await scene.Host.ContextAsync();
            userAtRevoke = await db.Users.AnyAsync(u => u.Id == scene.User, Ct);
        };

        await DeleteAsync(scene, scene.User);

        var revoke = Assert.Single(scene.Fake.Calls);
        Assert.Equal((FakeYouTube.RevokeUrl, "token=1%2F%2Ffake-rt"), (revoke.Url, revoke.Body));
        Assert.False(userAtRevoke);
        Assert.Empty(await scene.TablesAsync(scene.User));
        Assert.Equal(others, await scene.StoredAsync(stays));
        scene.AssertNoSecretLogged();
    }

    /// <summary>The unlink and the relink were stored, the check after them did not run (an interrupted request).</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_night_clears_old_rows_without_their_stored_link_and_keeps_the_others(DatabaseKind kind)
    {
        await using var scene = await YouTubeOffScene.StartAsync(kind, postgres);
        var (unlinked, relinked) = (await scene.AddLinkedUserAsync(), await scene.AddLinkedUserAsync());
        await using (var db = await scene.Host.ContextAsync())
        {
            db.UserNotifications.AddRange(new[] { scene.User, unlinked, relinked }.Select(u => new UserNotification
            {
                UserId = u, Kind = YouTubeOldRows.OldNotificationKind, DedupeKey = "yt:old", CreatedAt = YouTubeHosts.Start,
            }));
            var links = await db.AddonData.Where(d => d.AddonId == AddonFixtures.YouTubeId && d.Key == YouTubeStoreLayout.LinkKey)
                .ToDictionaryAsync(d => d.UserId!.Value, Ct);
            db.AddonData.Remove(links[unlinked]);
            var id = YouTubeStoreLayout.LinkId(links[relinked].Value)!.Value;
            links[relinked].Value = links[relinked].Value.Replace(id.ToString(), Guid.CreateVersion7().ToString(), StringComparison.Ordinal);
            await db.SaveChangesAsync(Ct);
        }
        await scene.RestartWithoutAsync();
        var kept = await scene.StoredAsync(scene.User);
        var store = await scene.StoreRowsAsync();

        await YouTubeBackend.RunRetentionAsync(scene.Host);

        Assert.Equal(["old link", "old mute", "old seen", "old notification"], await scene.OldRowsAsync(scene.User));
        Assert.Equal(kept, await scene.StoredAsync(scene.User));
        Assert.Empty(await scene.OldRowsAsync(unlinked));
        Assert.Empty(await scene.OldRowsAsync(relinked));
        Assert.Equal(store, await scene.StoreRowsAsync());
        Assert.Empty(scene.Fake.Calls);
        scene.AssertNoSecretLogged();
    }
}
