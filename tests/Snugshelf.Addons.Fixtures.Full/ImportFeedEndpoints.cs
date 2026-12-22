using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// Registers the library type <c>casts</c>, the import source <c>fullimport</c> with every optional capability and the feed
/// source <c>fullfeed</c> (contract 1.6.0), and the admin endpoints that set their store rows: <c>PUT import/states</c>,
/// <c>POST import/pins/{pinId}/confirm</c>, <c>PUT feeds/{feed}</c>, <c>PUT feeds/{feed}/entries/{entryId}</c> and
/// <c>DELETE feeds/{feed}/entries/{entryId}</c>. Failure modes go through <c>PUT state</c>.
/// </summary>
public static class ImportFeedEndpoints
{
    internal static void Register(IAddonBuilder builder)
    {
        builder.AddLibraryType<CastsLibraryType>(CastsLibraryType.Name);
        builder.AddImportSource<FullImportSource>(FullImportSource.Name);
        builder.AddImportWatchlists<FullImportSource>(FullImportSource.Name);
        builder.AddImportAccountProfiles<FullImportSource>(FullImportSource.Name);
        builder.AddImportSelfImport<FullImportSource>(FullImportSource.Name);
        builder.AddFeedSource<FullFeedSource>(FullFeedSource.Name);

        builder.MapPut("import/states", AddonEndpointPolicy.Admin, AddonRateLimit.Api, PutImportStatesAsync).Accepts<ImportStatesWrite>();
        builder.MapPost("import/pins/{pinId}/confirm", AddonEndpointPolicy.Admin, AddonRateLimit.Api, ConfirmPinAsync).Accepts<PinConfirm>();
        builder.MapPut("feeds/{feed}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, PutFeedAsync).Accepts<FeedWrite>();
        builder.MapPut("feeds/{feed}/entries/{entryId}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, PutEntryAsync).Accepts<FeedEntryWrite>();
        builder.MapDelete("feeds/{feed}/entries/{entryId}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, DeleteEntryAsync);
    }

    private static IAddonStore Store(AddonRequest request) => request.Services.GetRequiredService<IAddonStore>();

    private static async Task<AddonResult> PutImportStatesAsync(AddonRequest request)
    {
        var body = await request.ReadJsonAsync<JsonObject>();
        if (body is null)
            return AddonResult.Problem("invalid_request", 400, "A body with accounts or sessions is required.");
        ImportStatesWrite write;
        try
        {
            write = body.Deserialize<ImportStatesWrite>(ServiceState.Json) ?? new ImportStatesWrite();
        }
        catch (JsonException e)
        {
            return AddonResult.Problem("invalid_state", 400, e.Message);
        }
        if (write.Accounts?.Keys.FirstOrDefault(k => !FullImportCatalogue.IsAccount(k)) is { } unknown)
            return AddonResult.Problem("invalid_state", 400, $"'{unknown}' is not an account (owner, guest).");

        var store = Store(request);
        if (body.ContainsKey("accounts"))
            await ServiceState.WriteAsync(store, FullImportSource.StatesKey, write.Accounts ?? new Dictionary<string, IReadOnlyList<ImportState>>(), request.RequestAborted);
        if (body.ContainsKey("sessions"))
            await ServiceState.WriteAsync(store, FullImportSource.SessionsKey, write.Sessions ?? [], request.RequestAborted);
        return AddonResult.NoContent();
    }

    private static async Task<AddonResult> ConfirmPinAsync(AddonRequest request)
    {
        var pinId = request.RouteValues["pinId"];
        var account = (await request.ReadJsonAsync<PinConfirm>())?.Account ?? FullImportCatalogue.Owner;
        if (!FullImportCatalogue.IsAccount(account))
            return AddonResult.Problem("invalid_state", 400, $"'{account}' is not an account (owner, guest).");
        var found = await ServiceState.UpdateListAsync<FullImportPin, bool>(Store(request), FullImportSource.PinsKey, pins =>
        {
            var index = pins.FindIndex(p => p.PinId == pinId);
            if (index < 0)
                return false;
            pins[index] = pins[index] with { Account = account };
            return true;
        }, request.RequestAborted);
        return found ? AddonResult.NoContent() : AddonResult.Problem("not_found", 404, $"The PIN '{pinId}' is unknown.");
    }

    private static async Task<AddonResult> PutFeedAsync(AddonRequest request)
    {
        if (FullFeedSource.ParseNumber(request.RouteValues["feed"]) is not { } feed)
            return InvalidFeed();
        var body = await request.ReadJsonAsync<JsonObject>();
        if (body is null)
            return AddonResult.Problem("invalid_request", 400, "A body with title, complete or entries is required.");
        FeedWrite write;
        try
        {
            write = body.Deserialize<FeedWrite>(ServiceState.Json) ?? new FeedWrite();
        }
        catch (JsonException e)
        {
            return AddonResult.Problem("invalid_state", 400, e.Message);
        }
        if (write.Entries?.FirstOrDefault(e => !FullFeedEntry.IsValidEntryId(e.EntryId)) is { } bad)
            return AddonResult.Problem("invalid_state", 400, $"The entry id '{bad.EntryId}' is not 1 to 32 characters of [a-z0-9-].");

        await UpdateFeedAsync(request, feed, current => current with
        {
            Title = body.ContainsKey("title") ? write.Title : current.Title,
            Complete = write.Complete ?? current.Complete,
            Entries = body.ContainsKey("entries") ? write.Entries ?? [] : current.Entries,
        });
        return AddonResult.NoContent();
    }

    private static async Task<AddonResult> PutEntryAsync(AddonRequest request)
    {
        if (FullFeedSource.ParseNumber(request.RouteValues["feed"]) is not { } feed)
            return InvalidFeed();
        var entryId = request.RouteValues["entryId"];
        if (!FullFeedEntry.IsValidEntryId(entryId))
            return AddonResult.Problem("invalid_state", 400, "The entry id is not 1 to 32 characters of [a-z0-9-].");
        var body = await request.ReadJsonAsync<FeedEntryWrite>();
        if (body is null || string.IsNullOrEmpty(body.Title))
            return AddonResult.Problem("invalid_request", 400, "A body { title, publishedAt, thumbnailUrl? } is required.");
        var entry = new FullFeedEntry(entryId, body.Title, body.PublishedAt, body.ThumbnailUrl);
        await UpdateFeedAsync(request, feed, current =>
        {
            var index = current.Entries.ToList().FindIndex(e => e.EntryId == entryId);
            IReadOnlyList<FullFeedEntry> entries = index < 0 ? [.. current.Entries, entry] : [.. current.Entries.Select((e, i) => i == index ? entry : e)];
            return current with { Entries = entries };
        });
        return AddonResult.NoContent();
    }

    private static async Task<AddonResult> DeleteEntryAsync(AddonRequest request)
    {
        if (FullFeedSource.ParseNumber(request.RouteValues["feed"]) is not { } feed)
            return InvalidFeed();
        var entryId = request.RouteValues["entryId"];
        await UpdateFeedAsync(request, feed, current => current with { Entries = [.. current.Entries.Where(e => e.EntryId != entryId)] });
        return AddonResult.NoContent();
    }

    private static async Task UpdateFeedAsync(AddonRequest request, int feed, Func<FullFeed, FullFeed> change)
    {
        var store = Store(request);
        var key = FullFeedSource.FeedKey(feed);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var entry = await store.GetAsync(AddonStoreTarget.Global(), key, request.RequestAborted);
            var current = entry?.Value.Deserialize<FullFeed>(ServiceState.Json) ?? new FullFeed();
            var write = await store.SetAsync(AddonStoreTarget.Global(), key, JsonSerializer.SerializeToElement(change(current), ServiceState.Json),
                entry?.Version ?? AddonStoreVersions.Absent, request.RequestAborted);
            if (write.IsOk)
                return;
            if (write.Status is not (AddonStoreStatus.Conflict or AddonStoreStatus.NotFound))
                throw new InvalidOperationException($"'{key}' could not be written: {write.Status}.");
        }
        throw new InvalidOperationException($"'{key}' stayed contended.");
    }

    private static AddonResult InvalidFeed() => AddonResult.Problem("invalid_request", 400, "The feed is a number of 1 to 9 digits without a leading zero.");
}

/// <summary>
/// The body of <c>PUT import/states</c>: every member present replaces its part.
/// </summary>
/// <param name="Accounts">Per account (<c>owner</c>, <c>guest</c>) its states with plays (<see cref="FullImportSource.StatesKey"/>).</param>
/// <param name="Sessions">The running plays (<see cref="FullImportSource.SessionsKey"/>).</param>
public sealed record ImportStatesWrite(
    IReadOnlyDictionary<string, IReadOnlyList<ImportState>>? Accounts = null,
    IReadOnlyList<ImportActivity>? Sessions = null);

/// <param name="Account">The account the PIN signs in (<c>owner</c> when absent).</param>
public sealed record PinConfirm(string? Account);

/// <summary>The body of <c>PUT feeds/{feed}</c>: <c>title</c> and <c>entries</c> replace when present, <c>complete</c> when not null.</summary>
public sealed record FeedWrite(string? Title = null, bool? Complete = null, IReadOnlyList<FullFeedEntry>? Entries = null);

/// <summary>The body of <c>PUT feeds/{feed}/entries/{entryId}</c>: adds the entry or replaces the one with that id in place.</summary>
public sealed record FeedEntryWrite(string Title, DateTimeOffset PublishedAt, string? ThumbnailUrl = null);
