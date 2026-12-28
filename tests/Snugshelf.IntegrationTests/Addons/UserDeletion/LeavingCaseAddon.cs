using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.IntegrationTests.Addons.UserDeletion;

/// <summary>
/// An addon whose only callback is <c>OnUserDeleting</c>. The global store row <see cref="ModeRow"/> says how it behaves;
/// <see cref="SeenRow"/> is what the callback read, <see cref="AfterRow"/> what the returned action did.
/// </summary>
public class LeavingCaseAddon : IAddon
{
    public const string Token = "token";
    public const string NoteRow = "note";
    public const string ModeRow = "mode";
    public const string SeenRow = "seen";
    public const string AfterRow = "after";
    public const string Audit = "revoked";

    public const string Throw = "throw";
    public const string Statement = "statement";
    public const string HiddenStatement = "hidden-statement";
    public const string Unbound = "unbound";
    public const string Slow = "slow";
    public const string AfterThrow = "after-throw";
    public const string AfterSlow = "after-slow";

    /// <summary>What a slow callback or action waits for; the test's clock never fires it, only tells that the wait began.</summary>
    public static readonly TimeSpan Forever = TimeSpan.FromDays(40);

    private static readonly AddonStoreTarget Global = AddonStoreTarget.Global();

    public virtual void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddAuditKind(Audit);
        builder.OnUserDeleting(DeletingAsync);
    }

    protected static async Task<string?> TextAsync(IAddonStore store, AddonStoreTarget target, string row, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return (await store.GetAsync(target, row, cancellationToken))?.Value.GetString();
    }

    private static async Task<AddonAfterCommitAction?> DeletingAsync(AddonUserDeleting deleting, CancellationToken cancellationToken)
    {
        var token = await deleting.Secrets.GetForUserAsync(deleting.UserId, Token, cancellationToken);
        var note = await TextAsync(deleting.Store, AddonStoreTarget.User(deleting.UserId), NoteRow, cancellationToken);
        await deleting.Store.SetAsync(Global, SeenRow, JsonSerializer.SerializeToElement($"{token} {note}"), cancellationToken: cancellationToken);
        await deleting.Secrets.SetForUserAsync(deleting.UserId, "second", "x", cancellationToken);
        var mode = await TextAsync(deleting.Store, Global, ModeRow, cancellationToken);
        switch (mode)
        {
            case Throw:
                throw new InvalidDataException("the callback throws on request");
            case Statement:
                // Two statements the database refuses: an unknown item on both providers, a NUL character on Postgres.
                await deleting.Store.SetAsync(AddonStoreTarget.Item(Guid.CreateVersion7()), "lost", JsonSerializer.SerializeToElement(1),
                    cancellationToken: cancellationToken);
                await deleting.Store.GetAsync(Global, "nul\0", cancellationToken);
                throw new InvalidDataException("the statement failed");
            case HiddenStatement:
                try
                {
                    await deleting.Store.GetAsync(Global, "nul\0", cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Hiding the failure is the case under test.
                }
                break;
            case Unbound:
                await deleting.Services.GetRequiredService<IAddonStore>().SetAsync(Global, "unbound", JsonSerializer.SerializeToElement(1),
                    cancellationToken: cancellationToken);
                break;
            case Slow:
                await Task.Delay(Forever, deleting.Services.GetRequiredService<TimeProvider>(), cancellationToken);
                break;
        }
        return (services, stop) => AfterAsync(services, mode, token, stop);
    }

    private static async Task AfterAsync(IServiceProvider services, string? mode, string? token, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<IAddonStore>();
        var runs = (await store.GetAsync(Global, AfterRow, cancellationToken))?.Value.GetArrayLength() ?? 0;
        await store.SetAsync(Global, AfterRow, JsonSerializer.SerializeToElement(Enumerable.Repeat(token, runs + 1)), cancellationToken: cancellationToken);
        await services.GetRequiredService<IAddonAudit>().WriteAsync(Audit, cancellationToken: cancellationToken);
        if (mode == AfterThrow)
            throw new InvalidDataException("the action throws on request");
        if (mode == AfterSlow)
            await Task.Delay(Forever, services.GetRequiredService<TimeProvider>(), CancellationToken.None);
    }
}

/// <summary>The same addon, which also refuses the deletion from <c>OnStoreUserDeleted</c> while the global row <see cref="VetoRow"/> exists.</summary>
public sealed class VetoCaseAddon : LeavingCaseAddon
{
    public const string VetoRow = "veto";

    public override void Configure(IAddonBuilder builder)
    {
        base.Configure(builder);
        builder.OnStoreUserDeleted(async (deletion, cancellationToken) =>
        {
            if (await TextAsync(deletion.Store, AddonStoreTarget.Global(), VetoRow, cancellationToken) is not null)
                throw new InvalidOperationException("the deletion is refused on request");
        });
    }
}
