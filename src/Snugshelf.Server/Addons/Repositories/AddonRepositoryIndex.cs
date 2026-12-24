using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Addons.Repositories;

/// <summary>A publisher key of an index: <see cref="Id"/> is only a label inside the index.</summary>
public sealed record AddonIndexKey(string Id, PublisherKey Key);

/// <summary>One addon version of an index (ADDONS.md 7.2); <see cref="Sha256"/> is lowercase hex.</summary>
public sealed record AddonIndexEntry(
    string Id,
    string Version,
    SemanticVersion ParsedVersion,
    string Contract,
    string? MinServerVersion,
    Uri Url,
    string Sha256,
    long Size,
    string? SignatureKey);

/// <summary>A validated repository <c>index.json</c> (ADDONS.md 7.2).</summary>
public sealed record AddonRepositoryIndex(string Name, IReadOnlyList<AddonIndexKey> PublisherKeys, IReadOnlyList<AddonIndexEntry> Addons)
{
    public const int MaxKeyIdLength = 200;

    /// <summary>The key an entry names in <c>signatureKey</c>, null when it names none.</summary>
    public PublisherKey? KeyOf(AddonIndexEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.SignatureKey is { } id ? PublisherKeys.Single(k => k.Id == id).Key : null;
    }

    /// <summary>
    /// Parses and validates the index: <c>name</c> (1 to 200 characters), <c>publisherKeys</c> (optional, unique ids,
    /// each an Ed25519 key), <c>addons</c> with id, version, contract range, optional <c>minServerVersion</c>, https
    /// <c>url</c>, 64 hex <c>sha256</c>, positive <c>size</c> and an optional <c>signatureKey</c> naming a listed key; an
    /// id and version appear once. Throws <see cref="AddonRepositoryIndexException"/> with the first violation.
    /// </summary>
    public static AddonRepositoryIndex Parse(byte[] json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            throw new AddonRepositoryIndexException($"The index is not valid JSON: {e.Message}");
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new AddonRepositoryIndexException("The index is not a JSON object.");
            var name = RequiredString(root, "name", "the index");
            if (name.Length > AddonRepository.MaxNameLength)
                throw new AddonRepositoryIndexException($"name is longer than {AddonRepository.MaxNameLength} characters.");
            var keys = ReadKeys(root);
            if (!root.TryGetProperty("addons", out var addons) || addons.ValueKind != JsonValueKind.Array)
                throw new AddonRepositoryIndexException("addons is missing or not an array.");
            var entries = new List<AddonIndexEntry>();
            var seen = new HashSet<(string, SemanticVersion)>();
            var index = 0;
            foreach (var element in addons.EnumerateArray())
            {
                var entry = ReadEntry(element, index, keys);
                if (!seen.Add((entry.Id, entry.ParsedVersion)))
                    throw new AddonRepositoryIndexException($"addons[{index}]: {entry.Id} {entry.Version} is listed twice.");
                entries.Add(entry);
                index++;
            }
            return new AddonRepositoryIndex(name, keys, entries);
        }
    }

    private static List<AddonIndexKey> ReadKeys(JsonElement root)
    {
        var keys = new List<AddonIndexKey>();
        if (!root.TryGetProperty("publisherKeys", out var array))
            return keys;
        if (array.ValueKind != JsonValueKind.Array)
            throw new AddonRepositoryIndexException("publisherKeys is not an array.");
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var where = $"publisherKeys[{index}]";
            if (element.ValueKind != JsonValueKind.Object)
                throw new AddonRepositoryIndexException($"{where} is not an object.");
            var id = RequiredString(element, "id", where);
            if (id.Length > MaxKeyIdLength)
                throw new AddonRepositoryIndexException($"{where}: id is longer than {MaxKeyIdLength} characters.");
            if (keys.Any(k => k.Id == id))
                throw new AddonRepositoryIndexException($"{where}: id '{id}' is listed twice.");
            if (!PublisherKey.TryParse(RequiredString(element, "ed25519", where), out var key))
                throw new AddonRepositoryIndexException($"{where}: ed25519 is not a base64 Ed25519 SubjectPublicKeyInfo.");
            keys.Add(new AddonIndexKey(id, key));
            index++;
        }
        return keys;
    }

    private static AddonIndexEntry ReadEntry(JsonElement element, int index, List<AddonIndexKey> keys)
    {
        var where = $"addons[{index}]";
        if (element.ValueKind != JsonValueKind.Object)
            throw new AddonRepositoryIndexException($"{where} is not an object.");
        var id = RequiredString(element, "id", where);
        if (!AddonManifestParser.IsValidId(id))
            throw new AddonRepositoryIndexException($"{where}: id '{id}' is not a lowercase reverse-DNS id.");
        var version = RequiredString(element, "version", where);
        if (version.Length > AddonState.MaxVersionLength || !SemanticVersion.TryParse(version, out var parsed))
            throw new AddonRepositoryIndexException($"{where}: version '{version}' is no version.");
        var contract = RequiredString(element, "contract", where);
        if (!ContractRange.TryParse(contract, out _))
            throw new AddonRepositoryIndexException($"{where}: contract '{contract}' is no contract range.");
        var minServerVersion = OptionalString(element, "minServerVersion", where);
        if (minServerVersion is not null && !SemanticVersion.TryParse(minServerVersion, out _))
            throw new AddonRepositoryIndexException($"{where}: minServerVersion '{minServerVersion}' is no version.");
        var url = RequiredString(element, "url", where);
        if (url.Length > AddonRepository.MaxUrlLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new AddonRepositoryIndexException($"{where}: url is not an https URL.");
        var sha256 = RequiredString(element, "sha256", where);
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
            throw new AddonRepositoryIndexException($"{where}: sha256 is not 64 hex characters.");
        if (!element.TryGetProperty("size", out var sizeElement) || sizeElement.ValueKind != JsonValueKind.Number
            || !sizeElement.TryGetInt64(out var size) || size <= 0)
            throw new AddonRepositoryIndexException($"{where}: size is missing or not a positive integer.");
        var signatureKey = OptionalString(element, "signatureKey", where);
        if (signatureKey is not null && keys.All(k => k.Id != signatureKey))
            throw new AddonRepositoryIndexException($"{where}: signatureKey '{signatureKey}' is not in publisherKeys.");
        return new AddonIndexEntry(id, version, parsed, contract, minServerVersion, uri, sha256.ToLowerInvariant(), size, signatureKey);
    }

    private static string RequiredString(JsonElement element, string property, string where) =>
        OptionalString(element, property, where) is { Length: > 0 } value
            ? value
            : throw new AddonRepositoryIndexException($"{where}: {property} is missing or empty.");

    private static string? OptionalString(JsonElement element, string property, string where)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : throw new AddonRepositoryIndexException($"{where}: {property} is not a string.");
    }
}

/// <summary>The index breaks the schema of ADDONS.md 7.2; <see cref="Exception.Message"/> names the first violation.</summary>
public sealed class AddonRepositoryIndexException(string message) : Exception(message);

/// <summary>Whether an index entry fits this server: its contract range and <c>minServerVersion</c>.</summary>
public static class AddonEntryCompatibility
{
    /// <summary>
    /// Null when <paramref name="entry"/> fits contract <paramref name="contractVersion"/> and server
    /// <paramref name="serverVersion"/>, else the reason key of <see cref="AddonInstallErrors.IncompatibleReasons"/>.
    /// </summary>
    public static string? Check(AddonIndexEntry entry, string contractVersion, string serverVersion)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!ContractRange.TryParse(entry.Contract, out var range) || !SemanticVersion.TryParse(contractVersion, out var contract)
            || !range.Contains(contract))
            return AddonInstallErrors.IncompatibleReasons.Contract;
        if (entry.MinServerVersion is { } minimum
            && (!SemanticVersion.TryParse(minimum, out var needed) || !SemanticVersion.TryParse(serverVersion, out var server) || server < needed))
            return AddonInstallErrors.IncompatibleReasons.ServerVersion;
        return null;
    }
}
