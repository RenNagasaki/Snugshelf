using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Loading;

/// <summary>
/// The signature check at load (work package scope item 9): the content digest catches changed and added files, a
/// signed version needs its key still trusted, an unsigned one the confirmation. Both providers.
/// </summary>
public sealed class SignatureCheckTests(PostgresFixture postgres)
{
    private const string Id = LoadingHost.Id;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_row_without_a_digest_gets_the_folder_digest_and_its_contributes_stored(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var folder = AddonFixtures.Folder(db, AddonFixture.Full);
        var expected = (await AddonContentDigest.FromFolderAsync(folder, Ct)).Digest;

        await using var host = await LoadingHost.StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal((AddonStatus.Loaded, expected), (state.Status, state.ContentDigest));
        Assert.Equal(AddonManifestParser.Read(folder, Id, LoadingHost.Installed).ContributesJson(), state.Contributes);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_changed_file_refuses_the_addon_at_the_next_start(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await (await LoadingHost.StartAsync(db)).StopAsync();
        await File.AppendAllTextAsync(Path.Combine(AddonFixtures.Folder(db, AddonFixture.Full), "addon.json"), "\n", Ct);

        await using var host = await LoadingHost.StartAsync(db);

        await AssertFilesChangedAsync(host);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_added_file_refuses_the_addon_at_the_next_start(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await (await LoadingHost.StartAsync(db)).StopAsync();
        Directory.CreateDirectory(Path.Combine(AddonFixtures.Folder(db, AddonFixture.Full), "extra"));
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, AddonFixture.Full), "extra", "note.txt"), "added", Ct);

        await using var host = await LoadingHost.StartAsync(db);

        await AssertFilesChangedAsync(host);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unconfirmed_unsigned_addon_waits_without_a_load_failure(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        await LoadingHost.UpdateAsync(db, u => u.SetProperty(a => a.UnsignedConfirmed, false));

        await using var host = await LoadingHost.StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal((AddonStatus.AwaitingConfirmation, "The addon is unsigned and waits for an admin's confirmation."), (state.Status, state.Reason));
        Assert.Null(LoadingHost.LoadedVersion(host));
        Assert.Empty(await host.NoticesAsync(AddonErrors.LoadFailed));
        Assert.Equal(Id, Assert.Single(await host.NoticesAsync(AddonErrors.AwaitingConfirmation)).Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_key_that_lost_trust_makes_the_addon_wait_and_a_confirmation_loads_it_as_unsigned(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var key = TestPackages.TrustedKey(TestPackages.Key(7));
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            context.AddonPublisherKeys.Add(new AddonPublisherKey { Fingerprint = key.Fingerprint, PublicKey = TestPackages.PublicKey(TestPackages.Key(7)), TrustedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync(Ct);
        }
        await LoadingHost.UpdateAsync(db, u => u.SetProperty(a => a.TrustedPublisherKey, key.Fingerprint).SetProperty(a => a.UnsignedConfirmed, false));

        var signed = await LoadingHost.StartAsync(db);
        var signedVersion = LoadingHost.LoadedVersion(signed);
        await signed.StopAsync();
        await using (var context = db.CreateContexts().CreateDbContext())
            await context.AddonPublisherKeys.ExecuteDeleteAsync(Ct);
        var waiting = await LoadingHost.StartAsync(db);
        var waitingState = await AddonFixtures.StateAsync(db, Id);
        var waitingVersion = LoadingHost.LoadedVersion(waiting);
        var loadFailed = await waiting.NoticesAsync(AddonErrors.LoadFailed);
        var confirmed = await waiting.Host.Services.GetRequiredService<IAddonInstaller>().ConfirmAsync(Id, waiting.AdminId, Ct);
        await waiting.StopAsync();
        await using var host = await LoadingHost.StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal(LoadingHost.Installed, signedVersion);
        Assert.Equal(AddonStatus.AwaitingConfirmation, waitingState.Status);
        Assert.Contains(key.Fingerprint, waitingState.Reason, StringComparison.Ordinal);
        Assert.Null(waitingVersion);
        Assert.Empty(loadFailed);
        Assert.Equal(key.Fingerprint, confirmed.Value!.LostFingerprint);
        Assert.Equal((AddonStatus.Loaded, (string?)null, true, LoadingHost.Installed),
            (state.Status, state.TrustedPublisherKey, state.UnsignedConfirmed, LoadingHost.LoadedVersion(host)));
    }

    private static async Task AssertFilesChangedAsync(Metadata.ItemHost host)
    {
        var state = await AddonFixtures.StateAsync(host.Db, Id);
        Assert.Equal((AddonStatus.Failed, ContentSignatureCheck.FilesChanged), (state.Status, state.Reason));
        Assert.Null(LoadingHost.LoadedVersion(host));
        Assert.Equal(Id, Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed)).Scope);
    }
}
