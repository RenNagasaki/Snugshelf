using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.Addons.Plex.Tests;

internal static class HistoryKit
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static PlexSource Source(PlexFakeServer server, int pageSize = 500) => Source(new PlexFixture(server.CreateHandler()), pageSize: pageSize);

    public static PlexSource Source(PlexFixture plex, SourceLog? log = null, int pageSize = 500) =>
        new(plex.Client, plex.Budget, plex.Connections, log ?? new SourceLog()) { PageSize = pageSize };

    public static async Task<List<T>> ToListAsync<T>(this IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source.WithCancellation(Ct))
            list.Add(item);
        return list;
    }

    /// <summary>Every account with its states in all libraries, as a run reads them.</summary>
    public static async Task<Dictionary<string, (List<ImportState> States, ImportReadCounters Counters)>> ReadAllAsync(PlexSource source, ImportConnection connection)
    {
        var info = await source.TestAsync(connection, Ct);
        var result = new Dictionary<string, (List<ImportState>, ImportReadCounters)>();
        foreach (var account in await source.GetAccountsAsync(connection, Ct).ToListAsync())
        {
            var counters = new ImportReadCounters();
            var query = new ImportStateQuery([.. info.Libraries.Select(l => l.Key)], Counters: counters);
            result[account.Key] = (await source.GetStatesAsync(connection, account, query, Ct).ToListAsync(), counters);
        }
        return result;
    }

    /// <summary>A Plex answer with <paramref name="entries"/> under <paramref name="list"/>.</summary>
    public static string Answer(string list, IEnumerable<JsonObject> entries) =>
        new JsonObject { ["MediaContainer"] = new JsonObject { [list] = new JsonArray([.. entries.Select(e => e.DeepClone())]) } }.ToJsonString();
}

/// <summary>Keeps every line as it is written.</summary>
internal sealed class SourceLog : ILogger<PlexSource>
{
    private readonly ConcurrentQueue<(LogLevel Level, string Text)> _lines = new();

    public IReadOnlyList<(LogLevel Level, string Text)> Lines => [.. _lines];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        _lines.Enqueue((logLevel, formatter(state, exception) + exception));
}

/// <summary>
/// Moves the clock by what a request takes before it is answered. A request that takes <c>null</c> never gets an answer and
/// completes <see cref="Hanging"/>.
/// </summary>
internal sealed class TimedHandler(HttpMessageHandler inner, Func<HttpRequestMessage, TimeSpan?> takes) : DelegatingHandler(inner)
{
    private readonly TaskCompletionSource _hanging = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TestClock? Clock { get; set; }

    public Task Hanging => _hanging.Task;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (takes(request) is { } time)
        {
            Clock!.Advance(time);
            cancellationToken.ThrowIfCancellationRequested();
            return await base.SendAsync(request, cancellationToken);
        }
        var never = Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        _hanging.TrySetResult();
        await never;
        throw new InvalidOperationException("Unreachable.");
    }
}
