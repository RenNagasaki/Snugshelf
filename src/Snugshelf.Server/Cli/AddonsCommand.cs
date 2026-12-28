using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Packages;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Cli;

/// <summary>
/// <c>snugshelf addons keygen|public-key|pack|fingerprint</c> (D175): signing keys and signed <c>.snugaddon</c> packages
/// for publishers and the first-party build. Start step 0 like every command: no host, no database, no lock.
/// </summary>
public static class AddonsCommand
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public const string Usage =
        """
        Usage:
          snugshelf addons keygen --private <file> --public <file>
                        Write a new Ed25519 key pair (private: PKCS#8 in base64, owner-only; public: SPKI in base64)
                        and print the public key's fingerprint.
          snugshelf addons public-key <private file> --out <file>
                        Write the public half of a private key and print its fingerprint.
          snugshelf addons pack <folder> --key <private file> --out <file> [--version <version>]
                        Sign the addon folder into a .snugaddon package and print id, version, content digest and
                        fingerprint. --version replaces the version in the packed addon.json only; one that ends in
                        dev or local gets a suffix from the content (0.1.0-dev.c1a2b3c4).
          snugshelf addons fingerprint <public file>
                        Print the fingerprint of a public key.
        Output files must not exist yet.
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var command = args.Count > 0 ? args[0] : null;
        var rest = args.Skip(1).ToList();
        int? code = command switch
        {
            "keygen" when Arguments.TryParse(rest, 0, ["--private", "--public"], out var a)
                && !SamePath(a.Options["--private"], a.Options["--public"])
                => await KeygenAsync(a.Options["--private"], a.Options["--public"], output, error, cancellationToken).ConfigureAwait(false),
            "public-key" when Arguments.TryParse(rest, 1, ["--out"], out var a)
                => await PublicKeyAsync(a.Positional[0], a.Options["--out"], output, error, cancellationToken).ConfigureAwait(false),
            "pack" when Arguments.TryParse(rest, 1, ["--key", "--out"], out var a, optional: ["--version"])
                => await PackAsync(a.Positional[0], a.Options["--key"], a.Options["--out"], a.Options.GetValueOrDefault("--version"),
                    output, error, cancellationToken).ConfigureAwait(false),
            "fingerprint" when Arguments.TryParse(rest, 1, [], out var a)
                => await FingerprintAsync(a.Positional[0], output, error, cancellationToken).ConfigureAwait(false),
            _ => null,
        };
        if (code is { } result)
        {
            return result;
        }
        await error.WriteLineAsync($"snugshelf: invalid arguments for 'addons{(command is null ? "" : " " + command)}'.").ConfigureAwait(false);
        await error.WriteLineAsync(Usage).ConfigureAwait(false);
        return ExitCodes.Usage;
    }

    private static async Task<int> KeygenAsync(string privatePath, string publicPath, TextWriter output, TextWriter error, CancellationToken ct)
    {
        foreach (var path in new[] { privatePath, publicPath })
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                return await ExistsAsync(path, error).ConfigureAwait(false);
            }
        }
        var key = AddonSigningKey.Generate();
        if (await WriteNewAsync(privatePath, key.ToPkcs8Base64(), ownerOnly: true, error, ct).ConfigureAwait(false) is { } privateFailed)
        {
            return privateFailed;
        }
        if (await WriteNewAsync(publicPath, key.PublicKey.PublicKey, ownerOnly: false, error, ct).ConfigureAwait(false) is { } publicFailed)
        {
            // Nothing else knows the new private key yet, so it must not stay without its public half.
            File.Delete(privatePath);
            return publicFailed;
        }
        await output.WriteLineAsync(key.PublicKey.Fingerprint).ConfigureAwait(false);
        return ExitCodes.Ok;
    }

    private static async Task<int> PublicKeyAsync(string privatePath, string outPath, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var (key, failed) = await ReadSigningKeyAsync(privatePath, error, ct).ConfigureAwait(false);
        if (key is null)
        {
            return failed;
        }
        if (await WriteNewAsync(outPath, key.PublicKey.PublicKey, ownerOnly: false, error, ct).ConfigureAwait(false) is { } writeFailed)
        {
            return writeFailed;
        }
        await output.WriteLineAsync(key.PublicKey.Fingerprint).ConfigureAwait(false);
        return ExitCodes.Ok;
    }

    private static async Task<int> FingerprintAsync(string publicPath, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var text = await ReadTextAsync(publicPath, error, ct).ConfigureAwait(false);
        if (text is null)
        {
            return ExitCodes.DataError;
        }
        if (!PublisherKey.TryParse(text, out var key))
        {
            await error.WriteLineAsync($"error: {publicPath} is not a base64 Ed25519 SubjectPublicKeyInfo.").ConfigureAwait(false);
            return ExitCodes.DataError;
        }
        await output.WriteLineAsync(key.Fingerprint).ConfigureAwait(false);
        return ExitCodes.Ok;
    }

    private static async Task<int> PackAsync(string folder, string keyPath, string outPath, string? version, TextWriter output, TextWriter error, CancellationToken ct)
    {
        if (!Directory.Exists(folder))
        {
            await error.WriteLineAsync($"error: the addon folder {folder} does not exist.").ConfigureAwait(false);
            return ExitCodes.DataError;
        }
        AddonManifest manifest;
        try
        {
            manifest = AddonManifestParser.ReadForInstall(folder);
        }
        catch (AddonManifestException e)
        {
            await error.WriteLineAsync($"error: {e.Reason}").ConfigureAwait(false);
            return ExitCodes.DataError;
        }
        if (File.Exists(Path.Combine(folder, AddonContentDigest.SignatureFile)))
        {
            await error.WriteLineAsync($"error: the addon folder already has a root {AddonContentDigest.SignatureFile}.").ConfigureAwait(false);
            return ExitCodes.DataError;
        }
        if (IsInside(outPath, folder))
        {
            await error.WriteLineAsync($"error: the output file {outPath} must not be inside the addon folder.").ConfigureAwait(false);
            return ExitCodes.Usage;
        }
        var (key, keyFailed) = await ReadSigningKeyAsync(keyPath, error, ct).ConfigureAwait(false);
        if (key is null)
        {
            return keyFailed;
        }
        string? stamped = null;
        if (version is not null)
        {
            try
            {
                var packedVersion = await AddonPackageVersion.ForFolderAsync(folder, version, ct).ConfigureAwait(false);
                stamped = await AddonPackageVersion.StampAsync(folder, packedVersion, ct).ConfigureAwait(false);
                manifest = AddonManifestParser.ParsePackage(stamped, file => File.Exists(Path.Combine(folder, file)));
            }
            catch (AddonManifestException e)
            {
                await error.WriteLineAsync($"error: --version {version}: {e.Reason}").ConfigureAwait(false);
                return ExitCodes.Usage;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return await UnreadableFolderAsync(e, error).ConfigureAwait(false);
            }
        }
        FileStream file;
        try
        {
            file = OpenNew(outPath, ownerOnly: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(outPath) || Directory.Exists(outPath)
                ? await ExistsAsync(outPath, error).ConfigureAwait(false)
                : await CannotCreateAsync(outPath, e, error).ConfigureAwait(false);
        }

        AddonContent content;
        try
        {
            await using (file)
            {
                content = await AddonPackageSigner.PackAsync(folder, key, file, ct, stamped).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Delete(outPath);
            return await UnreadableFolderAsync(e, error).ConfigureAwait(false);
        }
        catch
        {
            File.Delete(outPath);
            throw;
        }

        string? refusal;
        try
        {
            refusal = await CheckPackageAsync(outPath, content, ct).ConfigureAwait(false);
        }
        catch
        {
            File.Delete(outPath);
            throw;
        }
        if (refusal is not null)
        {
            File.Delete(outPath);
            await error.WriteLineAsync($"error: the written package would be refused ({refusal}); nothing was written.").ConfigureAwait(false);
            return ExitCodes.DataError;
        }
        await output.WriteLineAsync($"id: {manifest.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"version: {manifest.Version}").ConfigureAwait(false);
        await output.WriteLineAsync($"content digest: {content.Digest}").ConfigureAwait(false);
        await output.WriteLineAsync($"fingerprint: {key.PublicKey.Fingerprint}").ConfigureAwait(false);
        return ExitCodes.Ok;
    }

    /// <summary>Reads the written package as an install would (default limits); null when it passes, else the reason.</summary>
    private static async Task<string?> CheckPackageAsync(string path, AddonContent packed, CancellationToken ct)
    {
        if (new FileInfo(path).Length > (long)AddonPackageLimits.DefaultMaxPackageMiB * 1024 * 1024)
        {
            return $"larger than {AddonPackageLimits.DefaultMaxPackageMiB} MiB";
        }
        var staging = Path.Combine(Path.GetTempPath(), "snugshelf-pack-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var file = File.OpenRead(path);
            return await AddonPackageReader.ExtractAsync(file, staging, AddonPackageLimits.Default, ct).ConfigureAwait(false) switch
            {
                AddonPackageRefused refused => refused.Reason,
                AddonPackageExtracted extracted when extracted.Content.Digest != packed.Digest => "content digest",
                _ => null,
            };
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    private static async Task<(AddonSigningKey? Key, int Failed)> ReadSigningKeyAsync(string path, TextWriter error, CancellationToken ct)
    {
        var text = await ReadTextAsync(path, error, ct).ConfigureAwait(false);
        if (text is null)
        {
            return (null, ExitCodes.DataError);
        }
        if (!AddonSigningKey.TryParse(text, out var key))
        {
            await error.WriteLineAsync($"error: {path} is not a base64 PKCS#8 Ed25519 private key.").ConfigureAwait(false);
            return (null, ExitCodes.DataError);
        }
        return (key, ExitCodes.Ok);
    }

    private static async Task<string?> ReadTextAsync(string path, TextWriter error, CancellationToken ct)
    {
        try
        {
            return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"error: {path} cannot be read: {e.Message}").ConfigureAwait(false);
            return null;
        }
    }

    private static async Task<int?> WriteNewAsync(string path, string base64, bool ownerOnly, TextWriter error, CancellationToken ct)
    {
        try
        {
            await using var file = OpenNew(path, ownerOnly);
            await using var writer = new StreamWriter(file);
            await writer.WriteAsync((base64 + "\n").AsMemory(), ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(path) || Directory.Exists(path)
                ? await ExistsAsync(path, error).ConfigureAwait(false)
                : await CannotCreateAsync(path, e, error).ConfigureAwait(false);
        }
    }

    private static FileStream OpenNew(string path, bool ownerOnly)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (ownerOnly && !OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnly;
        }
        return new FileStream(path, options);
    }

    private static async Task<int> ExistsAsync(string path, TextWriter error)
    {
        await error.WriteLineAsync($"error: {path} already exists; nothing was written.").ConfigureAwait(false);
        return ExitCodes.CannotCreate;
    }

    private static async Task<int> UnreadableFolderAsync(Exception e, TextWriter error)
    {
        await error.WriteLineAsync($"error: the addon folder cannot be read: {e.Message}").ConfigureAwait(false);
        return ExitCodes.DataError;
    }

    private static async Task<int> CannotCreateAsync(string path, Exception e, TextWriter error)
    {
        await error.WriteLineAsync($"error: {path} cannot be created: {e.Message}").ConfigureAwait(false);
        return ExitCodes.CannotCreate;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), PathComparison);

    private static bool IsInside(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, PathComparison);

    /// <summary>Positional arguments and options that each take one value, given at most once; every option not optional is required.</summary>
    private sealed record Arguments(IReadOnlyList<string> Positional, IReadOnlyDictionary<string, string> Options)
    {
        public static bool TryParse(IReadOnlyList<string> args, int positionalCount, IReadOnlyList<string> options, out Arguments parsed,
            IReadOnlyList<string>? optional = null)
        {
            parsed = new Arguments([], new Dictionary<string, string>());
            var positional = new List<string>();
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < args.Count; i++)
            {
                if (args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    if (!(options.Contains(args[i]) || optional?.Contains(args[i]) == true) || values.ContainsKey(args[i]) || i + 1 >= args.Count || args[i + 1].Length == 0)
                    {
                        return false;
                    }
                    values[args[i]] = args[++i];
                }
                else if (args[i].Length == 0)
                {
                    return false;
                }
                else
                {
                    positional.Add(args[i]);
                }
            }
            if (positional.Count != positionalCount || !options.All(values.ContainsKey))
            {
                return false;
            }
            parsed = new Arguments(positional, values);
            return true;
        }
    }
}
