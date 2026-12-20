using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Events;

/// <summary>
/// <c>GET /api/v1/events</c> (D8, D17): Server-Sent Events, angemeldet nur über den <c>Authorization</c>-Header,
/// geprüft beim Verbindungsaufbau. Wiederaufnahme per <c>Last-Event-ID</c>, Heartbeat-Kommentar alle 15 s.
/// </summary>
public static class EventStreamEndpoints
{
    public const string ContentType = "text/event-stream";
    public const string Heartbeat = ": heartbeat\n\n";

    internal const string Description = """
        Data is JSON. An unknown Last-Event-ID yields resync. Event types and recipients:
        - `notice`: admin notice raised, repeated or acknowledged. Admins only.
        - `job`: job created, state or progress changed. Admins only.
        - `server-updated`: server version changed since the client's last event ID. All signed-in users.
        - `resync`: missed events cannot be replayed, reload data. All signed-in users.
        - `item`: item added or changed. Users who can see the item (library access and age rating).
        - `item-merged`: item merged, old ID to target. Users who can see the target.
        - `item-state`: user state of an item changed. The own user only, not other admins.
        - `library-changed`: many items of a library changed. Admins and users with access to the library; with a user (YouTube per user) only that user.
        - `session`: playback session started, active/idle or ended with endReason. The own user and admins.
        - `progress`: playback progress of a session. The own user only, not admins.
        - `import-progress`: progress and counters of an import run or rematch. Admins only.
        - `cleanup-candidate`: state of a cleanup candidate on an item, without user and note. Users who can see the item.
        - `cleanup-run`: cleanup rule run started, paused or finished. Admins only.
        - `channel`: Live TV channel updated, its programs changed, or removed (change: updated, programs, removed). Admins, the owner and users who may see the channel; removed goes to users who could see it before and no longer can.
        - `request-changed`: a media request was created, changed status or was cancelled (status: pending, approved, sent, available, declined, failed, cancelled). The owner and admins.
        - `sidebar-order`: the own sidebar order changed (order: the stored keys, empty = default). The own user only, not admins.
        - `home-carousel`: the own home carousel choice changed (mode: newest or random, libraryIds: the stored libraries, empty = the server default set). The own user only, not admins.
        - `user-language`: the own user language changed (language: de, en or null = server default; effectiveLanguage: the UI language that applies). The own user only, not admins.
        - `theme-language`: the own theme option changed (ownLanguage: prefer theme music in the user language); item views carry new themeUrl values. The own user only, not admins.
        - `notification`: the own notification box changed (change: created, read, read-all, deleted; notificationId, null for read-all); reload list and unread count. The own user only, not admins.
        - `notification-prefs`: the own notification switches changed (off: the kinds switched off). The own user only, not admins.
        - `home-shelves`: the own home shelves changed (shelves: the ordered { key, on } list as GET /users/me/home-shelves returns it). The own user only, not admins.
        - `user-blocks`: the own blocks changed (userId: the other user, blocked: true after a block, false after an unblock); reload blocks, reviews, recommendations and notifications. The own user only, not admins.
        - `addons-changed`: an admin enabled or disabled an addon (addonId, enabled); its view routes, slot sections, navigation entries and settings tabs appear or go at once, reload views stale on it. All signed-in users.
        """;

    public static RouteGroupBuilder MapEventStreamEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/events", StreamAsync)
            .WithTags("Events")
            .WithName("getEvents")
            .WithSummary("Server-Sent Events stream. Authorization header only, resume with Last-Event-ID.")
            .WithDescription(Description)
            .Produces(StatusCodes.Status200OK, contentType: ContentType)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(SnugshelfAuth.InteractivePolicy);
        return api;
    }

    private static async Task StreamAsync(
        HttpContext context,
        EventHub hub,
        IOptions<EventStreamOptions> options,
        IOptions<JsonOptions> json,
        IHostApplicationLifetime lifetime,
        IItemVisibilityCache items)
    {
        var subscriber = EventSubscriber.From(context.User);
        if (subscriber is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        // Sicht des Users vorab in den Cache, damit die Prüfung von Item-Events (synchron) nicht die DB fragt.
        if (!subscriber.IsAdmin)
            await items.GetViewerAsync(subscriber.UserId, context.RequestAborted);

        var response = context.Response;
        response.ContentType = ContentType;
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";

        using var connection = hub.Connect(subscriber, context.Request.Headers["Last-Event-ID"].ToString());
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var cancellationToken = stopping.Token;
        var serializer = json.Value.SerializerOptions;
        var interval = options.Value.HeartbeatInterval;

        try
        {
            // Sofort ein Kommentar: Header und Verbindung stehen, bevor das erste Event kommt.
            await response.WriteAsync(": connected\n\n", cancellationToken);
            await response.Body.FlushAsync(cancellationToken);
            while (true)
            {
                using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                heartbeat.CancelAfter(interval);
                bool open;
                try
                {
                    open = await connection.Reader.WaitToReadAsync(heartbeat.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    await response.WriteAsync(Heartbeat, cancellationToken);
                    await response.Body.FlushAsync(cancellationToken);
                    continue;
                }
                if (!open)
                    return;
                while (connection.Reader.TryRead(out var outgoing))
                    await response.WriteAsync(Format(outgoing, serializer), cancellationToken);
                await response.Body.FlushAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Client weg oder Server fährt herunter: normales Ende.
        }
    }

    /// <summary>Ein Event im SSE-Format. JSON ist einzeilig, ein <c>data</c>-Feld genügt.</summary>
    public static string Format(OutgoingEvent outgoing, JsonSerializerOptions serializer)
    {
        ArgumentNullException.ThrowIfNull(outgoing);
        var data = JsonSerializer.Serialize(outgoing.Event.Data, outgoing.Event.Data.GetType(), serializer);
        return new StringBuilder()
            .Append("id: ").Append(outgoing.Id).Append('\n')
            .Append("event: ").Append(outgoing.Event.EventType).Append('\n')
            .Append("data: ").Append(data).Append("\n\n")
            .ToString();
    }

    public static IServiceCollection AddSnugshelfEvents(this IServiceCollection services)
    {
        services.AddSingleton<IEventBus, InProcessEventBus>();
        services.TryAddSingleton<IClientEventRuleSource>(NoClientEventRules.Instance);
        services.AddSingleton<IEventVisibility, EventVisibility>();
        services.AddSingleton<EventHub>();
        services.AddSingleton<ItemEventPublisher>();
        services.AddHostedService(sp => sp.GetRequiredService<ItemEventPublisher>());
        services.AddSingleton<CleanupEventPublisher>();
        services.AddHostedService(sp => sp.GetRequiredService<CleanupEventPublisher>());
        services.AddOptions<EventStreamOptions>();
        return services;
    }
}
