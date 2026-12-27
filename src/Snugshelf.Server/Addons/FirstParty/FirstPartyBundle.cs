using System.IO.Compression;
using System.Text.Json;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Addons.FirstParty;

/// <summary>
/// Reads <c>addons/first-party/</c> next to the server assembly (work package scope item 3): every <c>*.snugaddon</c>
/// (case-sensitive) plus <c>first-party-key.pub</c>. A package is valid when it is a zip whose <c>addon.json</c>
/// passes the manifest rules of the install (<see cref="AddonManifestParser.ParsePackage"/>) with a <c>snugshelf.*</c>
/// id, and no other package names the same id; the installer checks signature and compatibility at its inspection.
/// There is no setting: operators cannot point it elsewhere.
/// </summary>
public sealed partial class FirstPartyBundle : IFirstPartyBundle
{
    public const string KeyFile = "first-party-key.pub";
    public const string PackagePattern = "*.snugaddon";

    private readonly string _root;
    private readonly ILogger<FirstPartyBundle> _logger;
    private readonly Lock _gate = new();
    private Task<FirstPartyBundleContents>? _read;

    public FirstPartyBundle(ILogger<FirstPartyBundle> logger)
        : this(DefaultRoot, logger)
    {
    }

    internal FirstPartyBundle(string root, ILogger<FirstPartyBundle> logger)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(logger);
        _root = Path.GetFullPath(root);
        _logger = logger;
    }

    /// <summary><c>&lt;server folder&gt;/addons/first-party</c> (<c>/app/addons/first-party</c> in the image).</summary>
    public static string DefaultRoot => Path.Combine(AppContext.BaseDirectory, "addons", "first-party");

    /// <summary>Reads the bundle at the first call; every later call answers the same contents or the same exception.</summary>
    public Task<FirstPartyBundleContents> ReadAsync(CancellationToken cancellationToken)
    {
        Task<FirstPartyBundleContents> read;
        lock (_gate)
            read = _read ??= ReadCoreAsync(CancellationToken.None);
        return read.WaitAsync(cancellationToken);
    }

    private async Task<FirstPartyBundleContents> ReadCoreAsync(CancellationToken cancellationToken)
    {
        var keyPath = Path.Combine(_root, KeyFile);
        var files = Directory.Exists(_root)
            ? Directory.EnumerateFiles(_root, PackagePattern, new EnumerationOptions { MatchCasing = MatchCasing.CaseSensitive })
                .Order(StringComparer.Ordinal).ToList()
            : [];
        var hasKey = File.Exists(keyPath);
        if (!hasKey && files.Count == 0)
        {
            LogEmpty(_logger, _root);
            return FirstPartyBundleContents.Empty;
        }
        if (!hasKey)
            throw new FirstPartyBundleException(keyPath, $"The first-party bundle has packages but no key file {keyPath}.");
        string keyText;
        try
        {
            keyText = await File.ReadAllTextAsync(keyPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FirstPartyBundleException(keyPath, $"The first-party key file {keyPath} cannot be read: {e.Message}");
        }
        if (!PublisherKey.TryParse(keyText, out var key))
            throw new FirstPartyBundleException(keyPath, $"The first-party key file {keyPath} is not a base64 Ed25519 SubjectPublicKeyInfo.");

        var read = new List<(string FileName, string Path, Manifest? Manifest, string? Digest, string? Reason)>();
        foreach (var path in files)
            read.Add(await ReadPackageAsync(path, cancellationToken).ConfigureAwait(false));

        var duplicates = read.Where(r => r.Reason is null).GroupBy(r => r.Manifest!.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(r => r.FileName)), StringComparer.Ordinal);
        var packages = new List<FirstPartyPackage>();
        var invalid = new List<FirstPartyInvalidFile>();
        foreach (var (fileName, path, manifest, digest, reason) in read)
        {
            if (reason is not null)
                invalid.Add(new FirstPartyInvalidFile(fileName, manifest?.Id, reason));
            else if (duplicates.TryGetValue(manifest!.Id, out var named))
                invalid.Add(new FirstPartyInvalidFile(fileName, manifest.Id, $"The id '{manifest.Id}' appears in more than one bundled package ({named})."));
            else
                packages.Add(new FirstPartyPackage(fileName, path, manifest.Id, manifest.Version, digest!));
        }
        foreach (var file in invalid)
            LogInvalid(_logger, file.FileName, file.Reason);
        LogRead(_logger, packages.Count, invalid.Count, key.Fingerprint);
        return new FirstPartyBundleContents(key, packages, invalid);
    }

    private sealed record Manifest(string Id, string Version);

    private static async Task<(string FileName, string Path, Manifest? Manifest, string? Digest, string? Reason)> ReadPackageAsync(string path,
        CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(path);
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var content = await AddonContentDigest.FromZipAsync(file, cancellationToken).ConfigureAwait(false);
            file.Position = 0;
            var (manifestJson, entries) = await ReadManifestAsync(file, cancellationToken).ConfigureAwait(false);
            var (manifest, reason) = ParseManifest(manifestJson, entries);
            if (reason is not null)
                return (fileName, path, manifest, null, reason);
            if (!FirstPartyBundleContents.IsFirstPartyId(manifest!.Id))
                return (fileName, path, manifest, null,
                    $"The id '{manifest.Id}' does not use the prefix '{AddonManifestParser.ReservedIdPrefix}' of first-party addons.");
            return (fileName, path, manifest, content.Digest, null);
        }
        catch (InvalidDataException e)
        {
            return (fileName, path, null, null, $"The file is not a package with an addon.json: {e.Message}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (fileName, path, null, null, $"The file cannot be read: {e.Message}");
        }
    }

    /// <summary>The bytes of <c>addon.json</c> and the names of every file entry of the package.</summary>
    private static async Task<(byte[] Manifest, IReadOnlySet<string> Entries)> ReadManifestAsync(Stream package, CancellationToken cancellationToken)
    {
        await using var zip = await ZipArchive.CreateAsync(package, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken)
            .ConfigureAwait(false);
        var entry = zip.GetEntry(AddonContentDigest.ManifestFile) ?? throw new InvalidDataException("The package has no addon.json.");
        await using var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        var entries = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        return (buffer.ToArray(), entries);
    }

    /// <summary>
    /// The id and version of the manifest; a reason when either is unusable or another manifest rule fails (the id stays
    /// when it is readable).
    /// </summary>
    private static (Manifest? Manifest, string? Reason) ParseManifest(byte[] json, IReadOnlySet<string> entries)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (null, "addon.json is not a JSON object.");
            var id = root.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String ? idValue.GetString() : null;
            if (!AddonManifestParser.IsValidId(id))
                return (null, "addon.json has no valid id.");
            var version = root.TryGetProperty("version", out var versionValue) && versionValue.ValueKind == JsonValueKind.String ? versionValue.GetString() : null;
            if (version is null || version.Length > AddonManifestParser.MaxVersionLength || !SemanticVersion.TryParse(version, out _))
                return (new Manifest(id!, version ?? ""), "addon.json has no valid semantic version.");
            var manifest = new Manifest(id!, version);
            using var reader = new StreamReader(new MemoryStream(json));
            try
            {
                AddonManifestParser.ParsePackage(reader.ReadToEnd(), entries.Contains);
            }
            catch (AddonManifestException e)
            {
                return (manifest, "Invalid manifest: " + e.Reason);
            }
            return (manifest, null);
        }
        catch (JsonException e)
        {
            return (null, $"addon.json is not valid JSON: {e.Message}");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "First-party bundle: none in {Root}")]
    private static partial void LogEmpty(ILogger logger, string root);

    [LoggerMessage(Level = LogLevel.Information, Message = "First-party bundle: {Packages} packages, {Invalid} skipped, key {Fingerprint}")]
    private static partial void LogRead(ILogger logger, int packages, int invalid, string fingerprint);

    [LoggerMessage(Level = LogLevel.Error, Message = "First-party package {File} skipped: {Reason}")]
    private static partial void LogInvalid(ILogger logger, string file, string reason);
}
