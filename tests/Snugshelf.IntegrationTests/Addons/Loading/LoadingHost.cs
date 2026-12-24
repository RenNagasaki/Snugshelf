using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons.Loading;

/// <summary>The loader's test seam: a load that fails right after its store upgrade, a start that ends before the host started.</summary>
internal sealed class TestLoaderSeam : IAddonLoaderSeam
{
    public const string FailureMessage = "The test fails the load after the store upgrade.";

    public bool Started { get; init; } = true;

    public string? FailAfterUpgrade { get; init; }

    public Task AfterStoreUpgradeAsync(string addonId, CancellationToken cancellationToken) =>
        addonId == FailAfterUpgrade ? throw new InvalidOperationException(FailureMessage) : Task.CompletedTask;

    public bool HostStarted() => Started;
}

/// <summary>Pending versions of the Full fixture and the host helpers of the loader tests.</summary>
internal static class LoadingHost
{
    public const string Id = "org.example.full";
    public const string Installed = "1.2.0";
    public const string Pending = "1.3.0";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Copies Full as version <paramref name="version"/> (manifest changed by <paramref name="change"/>); returns its content digest.</summary>
    public static async Task<string> CopyVersionAsync(TestDatabase db, string version, Action<JsonObject>? change = null)
    {
        var folder = AddonFixtures.Copy(db, AddonFixture.Full with { Version = version });
        var path = Path.Combine(folder, "addon.json");
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(path, Ct))!.AsObject();
        manifest["version"] = version;
        change?.Invoke(manifest);
        await File.WriteAllTextAsync(path, manifest.ToJsonString(), Ct);
        return (await AddonContentDigest.FromFolderAsync(folder, Ct)).Digest;
    }

    /// <summary>Installs Full 1.2.0 with a pending 1.3.0 (confirmed unsigned unless told otherwise).</summary>
    public static async Task<string> InstallWithPendingAsync(TestDatabase db, Action<JsonObject>? change = null, bool confirmed = true, bool enabled = true,
        int attempts = 0, bool copyPending = true)
    {
        await AddonFixtures.InstallAsync(db, AddonFixture.Full, enabled, storeSchemaVersion: 1);
        var digest = copyPending ? await CopyVersionAsync(db, Pending, change) : new string('0', 64);
        await UpdateAsync(db, u => u.SetProperty(a => a.PendingVersion, Pending).SetProperty(a => a.PendingContentDigest, digest)
            .SetProperty(a => a.PendingUnsignedConfirmed, confirmed).SetProperty(a => a.PendingAttempts, attempts));
        return digest;
    }

    public static async Task UpdateAsync(TestDatabase db,
        Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<AddonState>> setters)
    {
        await using var context = db.CreateContexts().CreateDbContext();
        await context.AddonStates.Where(a => a.AddonId == Id).ExecuteUpdateAsync(setters, Ct);
    }

    public static Task<ItemHost> StartAsync(TestDatabase db, TestLoaderSeam? seam = null) =>
        AddonFixtures.StartAsync(db, s =>
        {
            if (seam is null)
                return;
            s.RemoveAll<IAddonLoaderSeam>();
            s.AddSingleton<IAddonLoaderSeam>(seam);
        });

    /// <summary>The version of Full the registry holds at this start, null when it is not loaded.</summary>
    public static string? LoadedVersion(ItemHost host) =>
        host.Host.Services.GetRequiredService<AddonRegistry>().Addons.SingleOrDefault(a => a.Id == Id)?.Manifest.Version;

    public static string VersionFolder(TestDatabase db, string version) => Path.Combine(AddonFixtures.AddonsRoot(db), Id, version);
}
