using System.Text.Json;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>Store schema upgrade: counts <c>count:upgrade</c>, keeps <c>last:upgrade</c>; switch <c>fail-upgrade</c> throws.</summary>
internal sealed class FullStoreUpgrade : IAddonStoreUpgrade
{
    public async Task UpgradeAsync(int from, int to, IAddonStore store, CancellationToken cancellationToken)
    {
        if (await FixtureState.IsOnAsync(store, FixtureState.FailUpgrade, cancellationToken))
            throw new InvalidOperationException("The Full fixture's store upgrade fails by request.");
        await FixtureState.IncrementAsync(store, "upgrade", cancellationToken);
        await FixtureState.SetLastAsync(store, "upgrade", new UpgradeCall(from, to), cancellationToken);
    }
}

public sealed record UpgradeCall(int From, int To);

/// <summary>Export part <c>extra</c>: <c>{ "userId": "...", "source": "full" }</c>.</summary>
internal sealed class ExtraExportPart : IAddonExportPart
{
    public string Name => "extra";

    public Task WriteAsync(Guid userId, Utf8JsonWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteString("userId", userId);
        writer.WriteString("source", "full");
        writer.WriteEndObject();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Lifecycle callbacks inside the core transaction: each counts <c>count:store-&lt;operation&gt;</c> through the bound
/// store, and throws while its switch (<c>fail-user-deletion</c>, <c>fail-purge</c>, <c>fail-merge</c>) is on.
/// </summary>
internal static class StoreCallbacks
{
    public static async Task UserDeletedAsync(AddonUserDeletion deletion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deletion);
        await FailWhenOnAsync(deletion.Store, FixtureState.FailUserDeletion, cancellationToken);
        await FixtureState.IncrementAsync(deletion.Store, "store-user-deleted", cancellationToken);
    }

    public static async Task ItemPurgeAsync(AddonItemPurge purge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(purge);
        await FailWhenOnAsync(purge.Store, FixtureState.FailPurge, cancellationToken);
        await FixtureState.IncrementAsync(purge.Store, "store-item-purge", cancellationToken);
    }

    public static async Task ItemMergeAsync(AddonItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(merge);
        await FailWhenOnAsync(merge.Store, FixtureState.FailMerge, cancellationToken);
        await FixtureState.IncrementAsync(merge.Store, "store-item-merge", cancellationToken);
    }

    /// <summary>Custom merge of <c>custom:</c> entries: the target keeps <c>{ "Source": ..., "Target": ... }</c>.</summary>
    public static Task<JsonElement> MergeCustomAsync(AddonMergeConflict conflict, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        return Task.FromResult(FullAddon.ToElement(new MergedValue(conflict.Source.Value, conflict.Target.Value)));
    }

    private static async Task FailWhenOnAsync(IAddonStore store, string switchName, CancellationToken cancellationToken)
    {
        if (await FixtureState.IsOnAsync(store, switchName, cancellationToken))
            throw new InvalidOperationException($"The Full fixture fails by request ({switchName}).");
    }
}

public sealed record MergedValue(JsonElement Source, JsonElement Target);
