using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The request backend <c>bookshop</c> (contract 1.5.0, plan decision 16): takes <c>bookdb</c> titles (the catalogue of
/// <c>Fixtures.Library</c>) of both content kinds, without alternate ids and without advanced options. State lives in the
/// addon store (<see cref="ServiceState"/>) and is shared by every bookshop service: a send adds the entry <c>b-&lt;n&gt;</c>
/// once per catalogue id, the switch <see cref="ShopDownSwitch"/> makes sends fail with <see cref="ShopDownCode"/>, entry
/// states come from the entry list, the queue reports <see cref="ServiceState.BookshopProgress"/> for every known entry,
/// holdings are the list a test writes. Target settings are exactly <c>{ "shelf": "&lt;name&gt;" }</c>.
/// </summary>
public sealed class BookshopBackend(IAddonStore store, ServiceModes modes, TimeProvider time) : IRequestBackend
{
    public const string Kind = "bookshop";
    public const string CatalogueProvider = "bookdb";
    public const string EntryPrefix = "b-";
    public const string ShopDownSwitch = "shop-down";
    public const string ShopDownCode = "shop_down";
    public const string TargetInvalidCode = "target_invalid";
    public const string OverridesUnsupportedCode = "overrides_unsupported";
    public const string QualityUhd = "uhd";

    /// <summary>Counter (<c>count:</c>) and last call (<c>last:</c>) of the sends that reached the shop.</summary>
    public const string SendCounter = "bookshop-send";

    public const string ValidateTargetMember = "bookshop.validate-target";
    public const string ValidateOverridesMember = "bookshop.validate-overrides";
    public const string IsActiveMember = "bookshop.is-active";
    public const string SendMember = "bookshop.send";
    public const string EntryStatesMember = "bookshop.entry-states";
    public const string QueueMember = "bookshop.queue";
    public const string HoldingsMember = "bookshop.holdings";
    public const string HoldingQualityMember = "bookshop.holding-quality";

    public IReadOnlyList<string> ContentKinds { get; } = [ServiceRules.Movie, ServiceRules.Series];

    public IReadOnlyList<RequestCatalogueSupport> CatalogueSupport { get; } =
    [
        new(ServiceRules.Movie, [CatalogueProvider], [], []),
        new(ServiceRules.Series, [CatalogueProvider], [], []),
    ];

    public RequestValidation ValidateTargetSettings(string settingsJson)
    {
        if (modes.Behave(ValidateTargetMember))
            return RequestValidation.Invalid("Bad Code!");
        try
        {
            if (JsonNode.Parse(settingsJson) is JsonObject { Count: 1 } settings
                && settings["shelf"] is JsonValue shelf && shelf.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name))
                return RequestValidation.Valid(new JsonObject { ["shelf"] = name }.ToJsonString());
        }
        catch (JsonException)
        {
        }
        return RequestValidation.Invalid(TargetInvalidCode, """Target settings must be { "shelf": "<name>" }.""");
    }

    public RequestValidation ValidateOverrides(string overridesJson)
    {
        if (modes.Behave(ValidateOverridesMember))
            return RequestValidation.Invalid("Bad Code!");
        try
        {
            if (string.IsNullOrWhiteSpace(overridesJson) || JsonNode.Parse(overridesJson) is JsonObject { Count: 0 })
                return RequestValidation.Valid("{}");
        }
        catch (JsonException)
        {
        }
        return RequestValidation.Invalid(OverridesUnsupportedCode, "The bookshop takes no overrides.");
    }

    public bool IsActive(IReadOnlyList<RequestServiceState> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        modes.Behave(IsActiveMember);
        return services.Any(s => s.TargetCounts.Values.Any(count => count > 0));
    }

    public async Task<RequestSendOutcome> SendAsync(RequestSendContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var badKey = await modes.BehaveAsync(SendMember, time, cancellationToken);
        await FixtureState.IncrementAsync(store, SendCounter, cancellationToken);
        await FixtureState.SetLastAsync(store, SendCounter, new BookshopSendSeen(
            context.RequestId, context.Service.Id, context.ContentKind, context.CatalogueProviderId, context.CatalogueKey,
            context.Seasons?.Select(s => s.Number).ToList(), context.Quality, context.TargetSettingsJson, context.OverridesJson,
            context.UserId, context.UserName), cancellationToken);
        if (await FixtureState.IsOnAsync(store, ShopDownSwitch, cancellationToken))
            return RequestSendOutcome.Failed(ShopDownCode, "The bookshop is down.");
        if (badKey)
            return RequestSendOutcome.Sent(ServiceModes.InvalidKey);
        var entryKey = await ServiceState.UpdateListAsync<BookshopEntry, string>(store, ServiceState.BookshopEntries, entries =>
        {
            var known = entries.FirstOrDefault(e => e.CatalogueProviderId == context.CatalogueProviderId && e.CatalogueKey == context.CatalogueKey);
            if (known is not null)
                return known.EntryKey;
            var key = EntryPrefix + (entries.Select(e => Number(e.EntryKey)).DefaultIfEmpty(0).Max() + 1).ToString(CultureInfo.InvariantCulture);
            entries.Add(new BookshopEntry(key, context.ContentKind, context.CatalogueProviderId, context.CatalogueKey));
            return key;
        }, cancellationToken);
        return RequestSendOutcome.Sent(entryKey);
    }

    public async Task<RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>> GetEntryStatesAsync(ServiceRecord service,
        IReadOnlyList<RequestEntryQuery> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var badKey = await modes.BehaveAsync(EntryStatesMember, time, cancellationToken);
        var known = (await ServiceState.ReadListAsync<BookshopEntry>(store, ServiceState.BookshopEntries, cancellationToken))
            .ToDictionary(e => e.EntryKey, StringComparer.Ordinal);
        var states = new Dictionary<RequestEntryQuery, RequestEntryState>();
        foreach (var query in entries)
        {
            states[query] = badKey ? (RequestEntryState)99
                : !known.TryGetValue(query.EntryKey, out var entry) ? RequestEntryState.Gone
                : entry.State switch
                {
                    BookshopEntry.Complete => RequestEntryState.Complete,
                    BookshopEntry.Gone => RequestEntryState.Gone,
                    _ => RequestEntryState.Incomplete,
                };
        }
        return RequestCallResult<IReadOnlyDictionary<RequestEntryQuery, RequestEntryState>>.Ok(states);
    }

    public async Task<RequestCallResult<IReadOnlyList<RequestQueueEntry>>> GetQueueAsync(ServiceRecord service, IReadOnlyList<string> entryKeys,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entryKeys);
        var badKey = await modes.BehaveAsync(QueueMember, time, cancellationToken);
        var progress = await ServiceState.ReadAsync<double?>(store, ServiceState.BookshopProgress, cancellationToken);
        if (progress is not { } value)
            return RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Ok([]);
        var known = (await ServiceState.ReadListAsync<BookshopEntry>(store, ServiceState.BookshopEntries, cancellationToken)).Select(e => e.EntryKey)
            .Concat((await ServiceState.ReadListAsync<BookshopHolding>(store, ServiceState.BookshopHoldings, cancellationToken)).Select(h => h.EntryKey))
            .ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<RequestQueueEntry> queue = [.. entryKeys.Where(known.Contains)
            .Select(key => new RequestQueueEntry(badKey ? ServiceModes.InvalidKey : key, value, null))];
        return RequestCallResult<IReadOnlyList<RequestQueueEntry>>.Ok(queue);
    }

    public async Task<RequestCallResult<IReadOnlyList<RequestHolding>>> ListHoldingsAsync(ServiceRecord service, CancellationToken cancellationToken)
    {
        var badKey = await modes.BehaveAsync(HoldingsMember, time, cancellationToken);
        var holdings = await ServiceState.ReadListAsync<BookshopHolding>(store, ServiceState.BookshopHoldings, cancellationToken);
        IReadOnlyList<RequestHolding> list = [.. holdings.Select(h => new RequestHolding(
            badKey ? ServiceModes.InvalidKey : h.EntryKey, h.ContentKind, h.CatalogueIds, h.QualityKey, h.HeldSeasons))];
        return RequestCallResult<IReadOnlyList<RequestHolding>>.Ok(list);
    }

    public string? HoldingQuality(HoldingQualityInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (modes.Behave(HoldingQualityMember))
            return ServiceModes.InvalidKey;
        return input.QualityKey == QualityUhd ? ServiceRules.Uhd : ServiceRules.Standard;
    }

    private static int Number(string entryKey) =>
        entryKey.StartsWith(EntryPrefix, StringComparison.Ordinal)
        && int.TryParse(entryKey.AsSpan(EntryPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}

/// <summary>The last send that reached the shop (<c>last:bookshop-send</c>).</summary>
public sealed record BookshopSendSeen(
    Guid RequestId,
    Guid ServiceId,
    string ContentKind,
    string CatalogueProviderId,
    string CatalogueKey,
    IReadOnlyList<int>? Seasons,
    string Quality,
    string TargetSettingsJson,
    string? OverridesJson,
    Guid UserId,
    string UserName);
