using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Library;

/// <summary>
/// The endpoints below <c>/api/v1/addons/org.example.books/</c>: <c>GET info</c> (load-context probe like the conflict
/// fixtures), the named <c>details</c> (a section source) and <c>notify</c> (publishes <c>new-book</c>), <c>shelf</c>
/// (a problem without detail, so the host fills it from the translations), <c>GET list-query</c> (the server zone
/// <c>bookdb</c> got with its last list query, contract 1.9.0) and the behaviour switches.
/// </summary>
public static class BooksEndpoints
{
    public const string Details = "details";
    public const string Notify = "notify";
    public const string ShelfFull = "shelf_full";
    public const string SlowSwitch = "slow";
    public const string SwitchPrefix = "switch:";

    // Own options: JsonSerializerOptions.Default caches addon types process-wide and keeps the load context alive.
    private static readonly JsonSerializerOptions JsonOptions = new();

    internal static void Map(IAddonBuilder builder)
    {
        builder.MapGet("info", AddonEndpointPolicy.Api, AddonRateLimit.Api, _ => Task.FromResult(AddonResult.Json(Describe(builder.Context.Id))))
            .Produces<BooksInfo>();
        builder.MapGet("books/{id}/details", AddonEndpointPolicy.Api, AddonRateLimit.Api, GetDetails, Details).Produces<BookDetails>();
        builder.MapPost("books/notify", AddonEndpointPolicy.Admin, AddonRateLimit.Api, NotifyAsync, Notify)
            .Accepts<NotifyRequest>().Produces<NotifyResult>();
        builder.MapPost("books/shelf", AddonEndpointPolicy.Api, AddonRateLimit.Api, _ => Task.FromResult(AddonResult.Problem(ShelfFull, 409)));
        builder.MapPut("switches/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, SetSwitchAsync);
        builder.MapDelete("switches/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, ClearSwitchAsync);
        builder.MapGet("list-query", AddonEndpointPolicy.Admin, AddonRateLimit.Api,
            request => Task.FromResult(AddonResult.Json(new ListQueryInfo(request.Services.GetRequiredService<BookDbListCalls>().TimeZone))))
            .Produces<ListQueryInfo>();
    }

    /// <summary>The text the <c>stats</c> route shows, written by the private Humanizer.</summary>
    public static string ProbeText() => HumanizerProbe.Text();

    public static async Task<bool> IsOnAsync(IAddonStore store, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return await store.GetAsync(AddonStoreTarget.Global(), SwitchPrefix + name, cancellationToken) is not null;
    }

    private static BooksInfo Describe(string addonId)
    {
        var library = typeof(Humanizer.StringHumanizeExtensions).Assembly;
        var contract = typeof(IAddon).Assembly;
        return new BooksInfo(
            addonId,
            library.GetName().Version?.ToString() ?? "",
            AssemblyLoadContext.GetLoadContext(library)?.Name ?? "",
            contract.ManifestModule.ModuleVersionId,
            AssemblyLoadContext.GetLoadContext(contract)?.Name ?? "",
            ProbeText());
    }

    private static Task<AddonResult> GetDetails(AddonRequest request) =>
        Task.FromResult(Guid.TryParseExact(request.RouteValues["id"], "D", out var id)
            ? AddonResult.Json(new BookDetails(id, "A book of the books fixture."))
            : AddonResult.Problem("not_found", 404));

    private static async Task<AddonResult> NotifyAsync(AddonRequest request)
    {
        var body = await request.ReadJsonAsync<NotifyRequest>();
        if (body is null)
            return AddonResult.Problem("body_missing", 400);
        var notifications = request.Services.GetRequiredService<IAddonNotifications>();
        var created = await notifications.PublishAsync(new AddonNotificationDraft(body.UserId, BooksAddon.NewBook, body.DedupeKey,
            new JsonObject { ["title"] = body.Title }, targetItemId: body.ItemId), request.RequestAborted);
        return AddonResult.Json(new NotifyResult(created));
    }

    private static async Task<AddonResult> SetSwitchAsync(AddonRequest request)
    {
        var store = request.Services.GetRequiredService<IAddonStore>();
        var result = await store.SetAsync(AddonStoreTarget.Global(), SwitchPrefix + request.RouteValues["name"],
            JsonSerializer.SerializeToElement(true, JsonOptions), null, request.RequestAborted);
        return result.IsOk ? AddonResult.NoContent() : AddonResult.StoreLimit();
    }

    private static async Task<AddonResult> ClearSwitchAsync(AddonRequest request)
    {
        var store = request.Services.GetRequiredService<IAddonStore>();
        await store.DeleteAsync(AddonStoreTarget.Global(), SwitchPrefix + request.RouteValues["name"], null, request.RequestAborted);
        return AddonResult.NoContent();
    }
}

/// <param name="LibraryVersion">Assembly version of Humanizer as loaded for this addon.</param>
/// <param name="LibraryLoadContext">Name of the load context that holds Humanizer.</param>
/// <param name="AbstractionsMvid">MVID of the loaded <c>Snugshelf.Addons.Abstractions</c>.</param>
/// <param name="AbstractionsLoadContext">Name of the load context that holds the contract.</param>
/// <param name="Humanized">A call into the library.</param>
public sealed record BooksInfo(string AddonId, string LibraryVersion, string LibraryLoadContext, Guid AbstractionsMvid, string AbstractionsLoadContext,
    string Humanized);

public sealed record BookDetails(Guid Id, string Summary);

public sealed record NotifyRequest(Guid UserId, Guid ItemId, string Title, string DedupeKey);

public sealed record NotifyResult(bool Created);

public sealed record ListQueryInfo(string? TimeZone);
