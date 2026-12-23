using System.Text.Json;
using Snugshelf.Core.Problems;

namespace Snugshelf.Server.Views.Catalogue;

/// <summary>Outcome of reading a <c>registerCatalogue</c> body.</summary>
public abstract record ClientCatalogueReadResult
{
    private ClientCatalogueReadResult()
    {
    }

    /// <summary>Normalized catalogue, its canonical JSON and hash.</summary>
    public sealed record Accepted(ClientCatalogueDocument Catalogue, string Json, string Hash) : ClientCatalogueReadResult;

    /// <summary>400 <c>request.invalid</c>: the English reason and its localized text.</summary>
    public sealed record Invalid(string Detail, ProblemText Text) : ClientCatalogueReadResult;

    /// <summary>406 <c>view.format_unsupported</c>.</summary>
    public sealed record FormatUnsupported(string? MinClientVersion) : ClientCatalogueReadResult;

    /// <summary>400 <c>catalogue.primitives_missing</c>.</summary>
    public sealed record PrimitivesMissing(IReadOnlyList<string> Missing) : ClientCatalogueReadResult;
}

/// <summary>
/// Reads and checks a <c>registerCatalogue</c> body (VIEWS.md 3, 6.1) in a fixed order: raw size, JSON shape and
/// entry counts, closed values (platform, input, store policy), then a served format major (406), then the mandatory
/// primitives. The first failing check answers.
/// </summary>
public static class ClientCatalogueReader
{
    public const int MaxBytes = 64 * 1024;
    public const int MaxBlocks = 500;
    public const int MaxEngines = 50;
    public const int MaxNameLength = 100;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly ClientCatalogueReadResult.Invalid TooLarge = new(
        $"The catalogue is larger than {MaxBytes} bytes.",
        ProblemText.Of("problems.request.invalid.catalogue_too_large", ("limit", MaxBytes)));

    public static async Task<ClientCatalogueReadResult> ReadAsync(Stream body, IViewFormats formats, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var buffer = new byte[MaxBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length && (read = await body.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false)) > 0)
            length += read;
        if (length > MaxBytes)
            return TooLarge;
        return Read(buffer.AsSpan(0, length), formats);
    }

    public static ClientCatalogueReadResult Read(ReadOnlySpan<byte> body, IViewFormats formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        if (body.Length > MaxBytes)
            return TooLarge;
        ClientCatalogueRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<ClientCatalogueRequest>(body, Json);
        }
        catch (JsonException)
        {
            return Invalid("The catalogue is not valid JSON of the catalogue shape.", "problems.request.invalid.catalogue_not_json");
        }
        if (request is null)
            return Invalid("The catalogue is empty.", "problems.request.invalid.catalogue_empty");
        if (Check(request) is { } error)
            return error;

        var catalogue = ClientCatalogueNormalizer.Normalize(ToDocument(request));
        if (formats.Choose(catalogue.Formats) is null)
            return new ClientCatalogueReadResult.FormatUnsupported(formats.MinClientVersion(catalogue.Client.Platform));
        var missing = MandatoryPrimitives.MissingIn(catalogue);
        if (missing.Count > 0)
            return new ClientCatalogueReadResult.PrimitivesMissing(missing);
        var json = ClientCatalogueNormalizer.ToJson(catalogue);
        return new ClientCatalogueReadResult.Accepted(catalogue, json, ClientCatalogueNormalizer.Hash(json));
    }

    private static ClientCatalogueReadResult.Invalid Invalid(string detail, string key, params (string Name, object? Value)[] arguments) =>
        new(detail, ProblemText.Of(key, arguments));

    private static ClientCatalogueReadResult.Invalid? Check(ClientCatalogueRequest request)
    {
        if (request.Blocks is null)
            return Invalid("blocks is required.", "problems.request.invalid.catalogue_blocks_required");
        if (request.Blocks.Count > MaxBlocks)
            return Invalid($"At most {MaxBlocks} block entries.", "problems.request.invalid.catalogue_too_many_blocks", ("limit", MaxBlocks));
        if (request.Engines is { Count: > MaxEngines })
            return Invalid($"At most {MaxEngines} engine entries.", "problems.request.invalid.catalogue_too_many_engines", ("limit", MaxEngines));
        if (request.Client is not { } client)
            return Invalid("client is required.", "problems.request.invalid.catalogue_client_required");
        if (!IsText(client.Name) || !IsText(client.Version))
            return Invalid($"client.name and client.version are required, at most {MaxNameLength} characters.",
                "problems.request.invalid.catalogue_client_name", ("limit", MaxNameLength));
        var platforms = string.Join(", ", ClientCatalogueValues.Platforms);
        if (client.Platform is null || !ClientCatalogueValues.Platforms.Contains(client.Platform, StringComparer.Ordinal))
            return Invalid($"client.platform must be one of {platforms}.", "problems.request.invalid.catalogue_client_platform", ("allowed", platforms));
        if (request.Capabilities is not { } capabilities)
            return Invalid("capabilities is required.", "problems.request.invalid.catalogue_capabilities_required");
        var inputs = string.Join(", ", ClientCatalogueValues.Inputs);
        if (capabilities.Input is null || capabilities.Input.Any(i => i is null || !ClientCatalogueValues.Inputs.Contains(i, StringComparer.Ordinal)))
            return Invalid($"capabilities.input is required, a subset of {inputs}.", "problems.request.invalid.catalogue_input", ("allowed", inputs));
        if (capabilities.StorePolicy is not (null or ClientCatalogueValues.StorePolicyApple))
            return Invalid($"capabilities.storePolicy must be null or {ClientCatalogueValues.StorePolicyApple}.",
                "problems.request.invalid.catalogue_store_policy", ("allowed", ClientCatalogueValues.StorePolicyApple));
        if (capabilities.Languages is { } languages && !languages.All(IsName))
            return Invalid("capabilities.languages holds an invalid name.", "problems.request.invalid.catalogue_languages");
        if (request.Formats is null || request.Formats.Any(f => f < 1))
            return Invalid("formats is required, every entry a positive integer.", "problems.request.invalid.catalogue_formats");
        if (request.Blocks.Any(b => b is null || !IsName(b.Type) || b.V is null || b.V.Count == 0 || b.V.Any(v => v < 1)))
            return Invalid("Every block needs a type and at least one positive version.", "problems.request.invalid.catalogue_blocks");
        if (request.Engines is { } engines
            && engines.Any(e => e is null || !IsName(e.Type) || e.V < 1 || (e.Features is { } features && !features.All(IsName))))
            return Invalid("Every engine needs a type, a positive version and valid feature names.", "problems.request.invalid.catalogue_engines");
        if (request.Icons is { } icons && !icons.All(IsName))
            return Invalid("icons holds an invalid name.", "problems.request.invalid.catalogue_icons");
        return null;
    }

    private static ClientCatalogueDocument ToDocument(ClientCatalogueRequest request)
    {
        var capabilities = request.Capabilities;
        return new ClientCatalogueDocument(
            new ClientCatalogueClient(request.Client.Name, request.Client.Version, request.Client.Platform),
            request.Formats,
            [.. request.Blocks.Select(b => new ClientCatalogueBlock(b.Type, b.V))],
            [.. (request.Engines ?? []).Select(e => new ClientCatalogueEngine(e.Type, e.V, e.Features ?? []))],
            request.Icons ?? [],
            new ClientCatalogueCapabilities(capabilities.Input, capabilities.WebEngine, capabilities.Admin, capabilities.StorePolicy, capabilities.Languages ?? []));
    }

    private static bool IsText(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= MaxNameLength;

    /// <summary>Type, feature, icon and language names: ASCII letters, digits and <c>. _ : -</c>, starting with a letter or digit.</summary>
    private static bool IsName(string? value) =>
        value is { Length: > 0 and <= MaxNameLength }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');
}
