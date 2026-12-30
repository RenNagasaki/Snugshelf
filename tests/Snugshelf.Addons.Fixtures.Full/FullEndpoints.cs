using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Addons.Abstractions.Settings;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The endpoints the host tests drive, below <c>/api/v1/addons/org.example.full/</c>. Store routes take the scope
/// <c>global</c>, <c>library</c>, <c>item</c>, <c>user</c> or <c>user-item</c> with the ids as query values
/// <c>libraryId</c>, <c>itemId</c>, <c>userId</c> (user scopes default to the caller).
/// </summary>
public static class FullEndpoints
{
    /// <summary>The body of <c>GET image</c>: a 1x1 PNG.</summary>
    public static readonly byte[] ImageBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    public const string ImageEtagInput = "org.example.full:image:v1";

    internal static void Map(IAddonBuilder builder)
    {
        builder.MapGet("store/{scope}", AddonEndpointPolicy.Api, AddonRateLimit.Api, ListStoreAsync).Produces<StorePageView>();
        builder.MapGet("store/{scope}/{key}", AddonEndpointPolicy.Api, AddonRateLimit.Api, GetStoreAsync).Produces<StoreEntryView>();
        builder.MapPut("store/{scope}/{key}", AddonEndpointPolicy.Api, AddonRateLimit.Api, PutStoreAsync)
            .Accepts<StoreWrite>().Produces<StoreWritten>();
        builder.MapDelete("store/{scope}/{key}", AddonEndpointPolicy.Api, AddonRateLimit.Api, DeleteStoreAsync);

        builder.MapGet("secrets/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, GetSecretAsync).Produces<SecretValue>();
        builder.MapPut("secrets/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, PutSecretAsync).Accepts<SecretValue>();
        builder.MapDelete("secrets/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, DeleteSecretAsync);

        builder.MapPost("jobs", AddonEndpointPolicy.Admin, AddonRateLimit.Api, EnqueueJobAsync)
            .Accepts<JobRequest>().Produces<JobQueued>(202);
        builder.MapPost("events", AddonEndpointPolicy.Admin, AddonRateLimit.Api, PublishEvent).Accepts<PingRequest>();
        builder.MapPost("notices", AddonEndpointPolicy.Admin, AddonRateLimit.Api, RaiseNoticeAsync);
        builder.MapPost("audit", AddonEndpointPolicy.Api, AddonRateLimit.Api, WriteAuditAsync);
        builder.MapGet("settings", AddonEndpointPolicy.Api, AddonRateLimit.Api, GetSettings).Produces<SettingsView>();

        builder.MapGet("items", AddonEndpointPolicy.Api, AddonRateLimit.Api, ListItemsAsync).Produces<ItemSummaryPage>();
        builder.MapGet("libraries", AddonEndpointPolicy.Api, AddonRateLimit.Api, ListLibrariesAsync).Produces<IReadOnlyList<LibrarySummary>>();

        builder.MapGet("locks", AddonEndpointPolicy.Api, AddonRateLimit.Api, DescribeLock).Produces<LockView>();
        builder.MapPost("locks/{suffix}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, TakeLockAsync).Produces<LockView>();

        builder.MapGet("counters", AddonEndpointPolicy.Api, AddonRateLimit.Api, GetCountersAsync).Produces<IReadOnlyDictionary<string, int>>();
        builder.MapPut("switches/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, SetSwitchAsync);
        builder.MapDelete("switches/{name}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, ClearSwitchAsync);

        builder.MapGet("whoami", AddonEndpointPolicy.Interactive, AddonRateLimit.Api, WhoAmI).Produces<CallerView>();
        builder.MapGet("admin/ping", AddonEndpointPolicy.Admin, AddonRateLimit.Api, _ => Task.FromResult(AddonResult.Json(new Pong(true))))
            .Produces<Pong>();
        builder.MapGet("problem", AddonEndpointPolicy.Api, AddonRateLimit.Api, _ => Task.FromResult(AddonResult.Problem("teapot", 418, "short and stout")));
        builder.MapGet("image", AddonEndpointPolicy.Api, AddonRateLimit.Media,
            _ => Task.FromResult(AddonResult.Image(new MemoryStream(ImageBytes, writable: false), "image/png", [ImageEtagInput])));
    }

    private static IAddonStore Store(AddonRequest request) => request.Services.GetRequiredService<IAddonStore>();

    private static async Task<AddonResult> ListStoreAsync(AddonRequest request)
    {
        if (Target(request) is not { } target)
            return InvalidTarget();
        var limit = request.GetQuery("limit") is { } text ? int.Parse(text, CultureInfo.InvariantCulture) : 100;
        try
        {
            var page = await Store(request).ListAsync(target, request.GetQuery("prefix") ?? "", request.GetQuery("after"), limit, request.RequestAborted);
            return AddonResult.Json(new StorePageView(page.Entries.Select(StoreEntryView.From).ToList(), page.NextAfterKey));
        }
        catch (ArgumentException e)
        {
            return AddonResult.Problem("invalid_request", 400, e.Message);
        }
    }

    private static async Task<AddonResult> GetStoreAsync(AddonRequest request)
    {
        if (Target(request) is not { } target)
            return InvalidTarget();
        try
        {
            var entry = await Store(request).GetAsync(target, request.RouteValues["key"], request.RequestAborted);
            return entry is null ? AddonResult.Problem("not_found", 404) : AddonResult.Json(StoreEntryView.From(entry));
        }
        catch (ArgumentException e)
        {
            return AddonResult.Problem("invalid_request", 400, e.Message);
        }
    }

    private static async Task<AddonResult> PutStoreAsync(AddonRequest request)
    {
        if (Target(request) is not { } target)
            return InvalidTarget();
        var body = await request.ReadJsonAsync<StoreWrite>();
        if (body is null)
            return AddonResult.Problem("invalid_request", 400, "A body { value, expectedVersion } is required.");
        try
        {
            var result = await Store(request).SetAsync(target, request.RouteValues["key"], body.Value, body.ExpectedVersion, request.RequestAborted);
            return result.Status switch
            {
                AddonStoreStatus.Ok => AddonResult.Json(new StoreWritten(result.Version ?? 0)),
                AddonStoreStatus.StoreLimit => AddonResult.StoreLimit(),
                _ => StatusProblem(result.Status),
            };
        }
        catch (ArgumentException e)
        {
            return AddonResult.Problem("invalid_request", 400, e.Message);
        }
    }

    private static async Task<AddonResult> DeleteStoreAsync(AddonRequest request)
    {
        if (Target(request) is not { } target)
            return InvalidTarget();
        long? expected = request.GetQuery("expectedVersion") is { } text ? long.Parse(text, CultureInfo.InvariantCulture) : null;
        try
        {
            var status = await Store(request).DeleteAsync(target, request.RouteValues["key"], expected, request.RequestAborted);
            return status == AddonStoreStatus.Ok ? AddonResult.NoContent() : StatusProblem(status);
        }
        catch (ArgumentException e)
        {
            return AddonResult.Problem("invalid_request", 400, e.Message);
        }
    }

    private static async Task<AddonResult> GetSecretAsync(AddonRequest request)
    {
        var value = await request.Services.GetRequiredService<IAddonSecrets>().GetAsync(request.RouteValues["name"], request.RequestAborted);
        return value is null ? AddonResult.Problem("not_found", 404) : AddonResult.Json(new SecretValue(value));
    }

    private static async Task<AddonResult> PutSecretAsync(AddonRequest request)
    {
        var body = await request.ReadJsonAsync<SecretValue>();
        if (body is null)
            return AddonResult.Problem("invalid_request", 400, "A body { value } is required.");
        await request.Services.GetRequiredService<IAddonSecrets>().SetAsync(request.RouteValues["name"], body.Value, request.RequestAborted);
        return AddonResult.NoContent();
    }

    private static async Task<AddonResult> DeleteSecretAsync(AddonRequest request) =>
        await request.Services.GetRequiredService<IAddonSecrets>().DeleteAsync(request.RouteValues["name"], request.RequestAborted)
            ? AddonResult.NoContent()
            : AddonResult.Problem("not_found", 404);

    private static async Task<AddonResult> EnqueueJobAsync(AddonRequest request)
    {
        var body = await request.ReadJsonAsync<JobRequest>();
        var parameters = new JsonObject { ["fail"] = body?.Fail ?? false };
        var jobId = await request.Services.GetRequiredService<IAddonJobScheduler>().EnqueueAsync(FullAddon.Job, parameters, request.RequestAborted);
        return AddonResult.Json(new JobQueued(jobId), 202);
    }

    private static async Task<AddonResult> PublishEvent(AddonRequest request)
    {
        var body = await request.ReadJsonAsync<PingRequest>();
        var payload = new JsonObject { ["targetUserId"] = body?.TargetUserId?.ToString(), ["throw"] = body?.Throw ?? false };
        request.Services.GetRequiredService<IAddonClientEvents>().Publish(FullAddon.ClientEvent, payload);
        return AddonResult.NoContent();
    }

    private static async Task<AddonResult> RaiseNoticeAsync(AddonRequest request)
    {
        await request.Services.GetRequiredService<IAddonNotices>()
            .RaiseAsync(FullAddon.Notice, new JsonObject { ["raisedBy"] = request.UserId.ToString() }, request.RequestAborted);
        return AddonResult.NoContent();
    }

    private static async Task<AddonResult> WriteAuditAsync(AddonRequest request)
    {
        await request.Services.GetRequiredService<IAddonAudit>()
            .WriteAsync(FullAddon.AuditKind, new JsonObject { ["via"] = "endpoint" }, request.UserId, null, request.RequestAborted);
        return AddonResult.NoContent();
    }

    private static Task<AddonResult> GetSettings(AddonRequest request)
    {
        var settings = request.Services.GetRequiredService<IAddonSettings>();
        return Task.FromResult(AddonResult.Json(new SettingsView(
            settings.Get<string>(FullAddon.GreetingSetting), settings.Get<int>(FullAddon.LimitSetting))));
    }

    private static async Task<AddonResult> ListItemsAsync(AddonRequest request)
    {
        var items = request.Services.GetRequiredService<IItemQuery>();
        var limit = request.GetQuery("limit") is { } text ? int.Parse(text, CultureInfo.InvariantCulture) : 100;
        if (!Guid.TryParse(request.GetQuery("libraryId"), out var libraryId))
        {
            var newest = await items.NewestAsync(request.Viewer, null, request.GetQuery("kind"), limit, request.RequestAborted);
            return AddonResult.Json(new ItemSummaryPage(newest, newest.Count));
        }
        var offset = request.GetQuery("offset") is { } skip ? int.Parse(skip, CultureInfo.InvariantCulture) : 0;
        return AddonResult.Json(await items.ListAsync(request.Viewer, libraryId, request.GetQuery("kind"), offset, limit, request.RequestAborted));
    }

    /// <summary>The caller's libraries, or for an admin with <c>?folders=true</c> every library as the services see it.</summary>
    private static async Task<AddonResult> ListLibrariesAsync(AddonRequest request) => request.IsAdmin && request.GetQuery("folders") == "true"
        ? AddonResult.Json(await request.Services.GetRequiredService<IAddonServices>().ListLibrariesAsync(request.RequestAborted))
        : AddonResult.Json(await request.Services.GetRequiredService<ILibraryQuery>().ListAsync(request.Viewer, request.RequestAborted));

    private static Task<AddonResult> DescribeLock(AddonRequest request)
    {
        var fullLock = request.Services.GetRequiredService<FullLock>();
        return Task.FromResult(AddonResult.Json(new LockView(fullLock.LockKey.Key(), fullLock.LockKey.Rank)));
    }

    private static async Task<AddonResult> TakeLockAsync(AddonRequest request)
    {
        var fullLock = request.Services.GetRequiredService<FullLock>();
        var lockName = fullLock.LockKey.Key(request.RouteValues["suffix"]);
        var held = await request.Services.GetRequiredService<IAddonLocks>().TryAcquireAsync(lockName, request.RequestAborted);
        if (held is null)
            return AddonResult.Problem("lock_held", 409);
        await held.DisposeAsync();
        return AddonResult.Json(new LockView(lockName, fullLock.LockKey.Rank));
    }

    private static async Task<AddonResult> GetCountersAsync(AddonRequest request) =>
        AddonResult.Json(await FixtureState.CountersAsync(Store(request), request.RequestAborted));

    private static async Task<AddonResult> SetSwitchAsync(AddonRequest request)
    {
        var result = await Store(request).SetAsync(
            AddonStoreTarget.Global(), FixtureState.SwitchPrefix + request.RouteValues["name"], FullAddon.ToElement(true), null, request.RequestAborted);
        return result.IsOk ? AddonResult.NoContent() : StatusProblem(result.Status);
    }

    private static async Task<AddonResult> ClearSwitchAsync(AddonRequest request)
    {
        await Store(request).DeleteAsync(AddonStoreTarget.Global(), FixtureState.SwitchPrefix + request.RouteValues["name"], null, request.RequestAborted);
        return AddonResult.NoContent();
    }

    private static Task<AddonResult> WhoAmI(AddonRequest request)
    {
        request.Services.GetRequiredService<FullMetrics>().Requests.Add(1);
        return Task.FromResult(AddonResult.Json(new CallerView(request.UserId, request.IsAdmin, request.Language, request.Viewer)));
    }

    private static AddonStoreTarget? Target(AddonRequest request)
    {
        Guid? Query(string name) => Guid.TryParse(request.GetQuery(name), out var id) && id != Guid.Empty ? id : null;
        return request.RouteValues["scope"] switch
        {
            "global" => AddonStoreTarget.Global(),
            "library" => Query("libraryId") is { } libraryId ? AddonStoreTarget.Library(libraryId) : null,
            "item" => Query("itemId") is { } itemId ? AddonStoreTarget.Item(itemId) : null,
            "user" => AddonStoreTarget.User(Query("userId") ?? request.UserId),
            "user-item" => Query("itemId") is { } userItemId ? AddonStoreTarget.UserItem(Query("userId") ?? request.UserId, userItemId) : null,
            _ => null,
        };
    }

    private static AddonResult InvalidTarget() =>
        AddonResult.Problem("invalid_target", 400, "Unknown scope or a missing id.");

    private static AddonResult StatusProblem(AddonStoreStatus status) => status switch
    {
        AddonStoreStatus.NotFound => AddonResult.Problem("not_found", 404),
        AddonStoreStatus.Conflict => AddonResult.Problem("conflict", 409),
        AddonStoreStatus.StoreLimit => AddonResult.StoreLimit(),
        _ => AddonResult.Problem("store_failed", 500, status.ToString()),
    };
}

public sealed record StoreEntryView(string Key, JsonElement Value, long Version, DateTimeOffset UpdatedAt)
{
    internal static StoreEntryView From(AddonStoreEntry entry) => new(entry.Key, entry.Value, entry.Version, entry.UpdatedAt);
}

public sealed record StorePageView(IReadOnlyList<StoreEntryView> Entries, string? NextAfterKey);

/// <param name="Value">The JSON value to store.</param>
/// <param name="ExpectedVersion">Optimistic version; <c>-1</c> writes only when absent, <c>null</c> unconditionally.</param>
public sealed record StoreWrite(JsonElement Value, long? ExpectedVersion);

public sealed record StoreWritten(long Version);

public sealed record SecretValue(string Value);

/// <param name="Fail">True makes the job fail with the local code <c>requested</c>.</param>
public sealed record JobRequest(bool? Fail);

public sealed record JobQueued(Guid JobId);

/// <param name="TargetUserId">The non-admin user who may see the event; admins see it always.</param>
/// <param name="Throw">True makes the visibility rule throw.</param>
public sealed record PingRequest(Guid? TargetUserId, bool? Throw);

public sealed record SettingsView(string Greeting, int Limit);

public sealed record LockView(string Key, int Rank);

public sealed record CallerView(Guid UserId, bool IsAdmin, string Language, AddonViewer Viewer);

public sealed record Pong(bool Ok);
