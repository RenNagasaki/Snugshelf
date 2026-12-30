using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Abstractions.Requests;

/// <summary>
/// What a backend accepts for one content kind: titles of <see cref="ProviderIds"/> (catalogue provider ids), looked up
/// also by <see cref="AlternateProviderIds"/>; a title without an id of every <see cref="RequiredAlternateProviderIds"/>
/// provider cannot be requested. A provider need not be registered at load.
/// </summary>
public sealed record RequestCatalogueSupport(
    string ContentKind,
    IReadOnlyList<string> ProviderIds,
    IReadOnlyList<string> AlternateProviderIds,
    IReadOnlyList<string> RequiredAlternateProviderIds);

/// <summary>
/// The answer of a validation: <see cref="NormalizedJson"/> to store when valid, else a local <see cref="Code"/>
/// (<see cref="ServiceRules.FailureCodePattern"/>) with an optional message for the caller, and since contract 1.10.0 the
/// refused field and the variant and arguments of the text <c>problems.&lt;code&gt;</c>.
/// </summary>
public sealed record RequestValidation
{
    private RequestValidation(string? normalizedJson, string? code, string? message, string? field = null, string? variant = null,
        IReadOnlyDictionary<string, object?>? arguments = null)
    {
        NormalizedJson = normalizedJson;
        Code = code;
        Message = message;
        Field = field;
        Variant = variant;
        Arguments = arguments;
    }

    public string? NormalizedJson { get; }

    public string? Code { get; }

    public string? Message { get; }

    /// <summary>The field of the request body the refusal is about, <c>null</c> when it concerns no single one (contract 1.10.0).</summary>
    public string? Field { get; }

    /// <summary>The variant of the text <c>problems.&lt;code&gt;.&lt;variant&gt;</c>, <c>null</c> for the text of the code (contract 1.10.0).</summary>
    public string? Variant { get; }

    /// <summary>The ICU arguments of the text, <c>null</c> without any (contract 1.10.0).</summary>
    public IReadOnlyDictionary<string, object?>? Arguments { get; }

    public bool IsValid => Code is null;

    public static RequestValidation Valid(string normalizedJson)
    {
        ArgumentNullException.ThrowIfNull(normalizedJson);
        return new RequestValidation(normalizedJson, null, null);
    }

    public static RequestValidation Invalid(string code, string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new RequestValidation(null, code, message);
    }

    /// <summary>
    /// A refusal with a text in the request language (contract 1.10.0): the addon's <c>problems.&lt;code&gt;.&lt;variant&gt;</c>, or
    /// <c>problems.&lt;code&gt;</c> when <paramref name="variant"/> is <c>null</c> or has no text, formatted with the ICU
    /// <paramref name="arguments"/>, also at <paramref name="field"/> of the request body. <paramref name="message"/> is the
    /// English answer without such a text. Never pass ids, paths or exception texts as arguments.
    /// </summary>
    /// <exception cref="ArgumentException">The code or the field is blank, or the variant is empty or contains whitespace.</exception>
    public static RequestValidation Invalid(string code, string? message, string? field, string? variant,
        IReadOnlyDictionary<string, object?>? arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (field is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(field);
        AddonResult.CheckVariant(variant);
        return new RequestValidation(null, code, message, field, variant, AddonResult.CopyArguments(arguments));
    }
}

/// <summary>
/// The outcome of a request backend call that reads its service: a value, or the service did not answer with a
/// <see cref="Code"/> for the log (the host keeps the last known state).
/// </summary>
public sealed record RequestCallResult<T>
{
    private RequestCallResult(bool isOk, T? value, string? code)
    {
        IsOk = isOk;
        Value = value;
        Code = code;
    }

    public bool IsOk { get; }

    public T? Value { get; }

    public string? Code { get; }

    public static RequestCallResult<T> Ok(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new RequestCallResult<T>(true, value, null);
    }

    public static RequestCallResult<T> Unavailable(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new RequestCallResult<T>(false, default, code);
    }
}

/// <summary>Advanced request options of a service: quality profiles, root folders and tags.</summary>
public sealed record RequestAdvancedOptions(IReadOnlyList<RequestOption> Profiles, IReadOnlyList<string> RootFolders, IReadOnlyList<RequestOption> Tags);

/// <summary>A quality profile or tag of a service.</summary>
public sealed record RequestOption(int Id, string Name);

/// <summary>A service of the backend for <see cref="IRequestBackend.IsActive"/>: its row and its target count per content kind.</summary>
public sealed record RequestServiceState(ServiceRecord Service, IReadOnlyDictionary<string, int> TargetCounts);

/// <summary>A requested season of a series with the episode numbers aired so far.</summary>
public sealed record RequestSendSeason(int Number, IReadOnlyList<int> AiredEpisodes);

/// <summary>
/// An approved request to send. <see cref="CatalogueProviderId"/> and <see cref="CatalogueKey"/> are the title's catalogue id,
/// <see cref="AlternateIds"/> its further ids (provider id to key). <see cref="Seasons"/> is <c>null</c> for a movie.
/// <see cref="TargetSettingsJson"/> is the target's validated settings, <see cref="OverridesJson"/> the request's validated
/// overrides or <c>null</c>. <see cref="UserId"/> and <see cref="UserName"/> name the requesting user (for an optional user tag).
/// </summary>
public sealed record RequestSendContext
{
    public required Guid RequestId { get; init; }

    public required string ContentKind { get; init; }

    public required string CatalogueProviderId { get; init; }

    public required string CatalogueKey { get; init; }

    public IReadOnlyDictionary<string, string> AlternateIds { get; init; } = new Dictionary<string, string>();

    public IReadOnlyList<RequestSendSeason>? Seasons { get; init; }

    /// <summary><see cref="ServiceRules.Standard"/> or <see cref="ServiceRules.Uhd"/>.</summary>
    public required string Quality { get; init; }

    public required ServiceRecord Service { get; init; }

    public required string TargetSettingsJson { get; init; }

    public string? OverridesJson { get; init; }

    /// <summary>The title is anime by its metadata (a backend may pick another profile or series type).</summary>
    public bool IsAnime { get; init; }

    public required Guid UserId { get; init; }

    public required string UserName { get; init; }
}

/// <summary>
/// The result of a send: success with the service's <see cref="EntryKey"/> (<see cref="ServiceRules.KeyPattern"/>), or a
/// local failure <see cref="Code"/> (<see cref="ServiceRules.FailureCodePattern"/>, stored as <c>&lt;addonId&gt;.&lt;code&gt;</c>)
/// with a message.
/// </summary>
public sealed record RequestSendOutcome
{
    private RequestSendOutcome(bool success, string? entryKey, string? code, string? message)
    {
        Success = success;
        EntryKey = entryKey;
        Code = code;
        Message = message;
    }

    public bool Success { get; }

    public string? EntryKey { get; }

    public string? Code { get; }

    public string? Message { get; }

    public static RequestSendOutcome Sent(string entryKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryKey);
        return new RequestSendOutcome(true, entryKey, null, null);
    }

    public static RequestSendOutcome Failed(string code, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new RequestSendOutcome(false, null, code, message);
    }
}

/// <summary>
/// A sent request's entry to look up: its key, content kind and for a series the requested season numbers, ascending
/// (<c>null</c> for a movie). Compared by value, so the seasons list is part of the key only through <see cref="SeasonsKey"/>.
/// </summary>
public sealed record RequestEntryQuery(string EntryKey, string ContentKind, string? SeasonsKey)
{
    public static RequestEntryQuery Of(string entryKey, string contentKind, IReadOnlyCollection<int>? seasons) =>
        new(entryKey, contentKind, seasons is null ? null : string.Join(',', seasons.Order()));

    public IReadOnlyList<int>? Seasons => SeasonsKey is null ? null
        : SeasonsKey.Length == 0 ? [] : SeasonsKey.Split(',').Select(int.Parse).ToList();
}

/// <summary>
/// The state of a sent request's entry on its service: <see cref="Gone"/>, <see cref="Incomplete"/> (present, the requested
/// content not fully held) or <see cref="Complete"/> (a movie has its file; every requested season is fully held).
/// </summary>
public enum RequestEntryState
{
    Gone,
    Incomplete,
    Complete,
}

/// <summary>A download of an entry: <see cref="Progress"/> from 0 to 1, <see cref="EstimatedCompletion"/> when known.</summary>
public sealed record RequestQueueEntry(string EntryKey, double Progress, DateTimeOffset? EstimatedCompletion);

/// <summary>
/// A title a service holds: its entry key, content kind, catalogue ids (provider id to key, e.g. the ids the backend looks
/// titles up by), its quality key (<see cref="ServiceRules.KeyPattern"/>, read through <see cref="IRequestBackend.HoldingQuality"/>)
/// and for a series the held season numbers, ascending (<c>null</c> for a movie).
/// </summary>
public sealed record RequestHolding(
    string EntryKey,
    string ContentKind,
    IReadOnlyDictionary<string, string> CatalogueIds,
    string QualityKey,
    IReadOnlyList<int>? HeldSeasons);

/// <summary>
/// What <see cref="IRequestBackend.HoldingQuality"/> decides from: a holding's quality key, the service's targets and the
/// overrides JSON of the service's sent and available UHD requests.
/// </summary>
public sealed record HoldingQualityInput(string QualityKey, IReadOnlyList<ServiceTargetRecord> Targets, IReadOnlyList<string> UhdRequestOverrides);
