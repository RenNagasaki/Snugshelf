using System.Text;
using System.Text.Json;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Packages;

/// <summary>
/// The version a build gives a package (ADDONS.md 7.5): a version ending in <c>dev</c> or <c>local</c> names no single
/// build, so it gets <c>.c&lt;8 hex digits&gt;</c> of the content digest and other content is always another version.
/// </summary>
public static class AddonPackageVersion
{
    private const int SuffixDigits = 8;

    /// <summary>The version to stamp for the unstamped content of <paramref name="folder"/>.</summary>
    public static async Task<string> ForFolderAsync(string folder, string version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (!version.EndsWith("dev", StringComparison.Ordinal) && !version.EndsWith("local", StringComparison.Ordinal))
        {
            return version;
        }
        var content = await AddonContentDigest.FromFolderAsync(folder, ct).ConfigureAwait(false);
        return $"{version}.c{content.Digest[..SuffixDigits]}";
    }

    /// <summary>
    /// The <c>addon.json</c> of <paramref name="folder"/> with <paramref name="version"/> as its version and every other
    /// character unchanged. Expects a manifest that passed <see cref="AddonManifestParser.ReadForInstall"/>.
    /// </summary>
    public static async Task<string> StampAsync(string folder, string version, CancellationToken ct)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(folder, AddonContentDigest.ManifestFile), ct).ConfigureAwait(false);
        return Stamp(Encoding.UTF8.GetBytes(text), JsonSerializer.SerializeToUtf8Bytes(version));
    }

    private static string Stamp(ReadOnlySpan<byte> json, ReadOnlySpan<byte> version)
    {
        using var stamped = new MemoryStream(json.Length + version.Length);
        var reader = new Utf8JsonReader(json);
        var copied = 0;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1 || !reader.ValueTextEquals("version"u8))
            {
                continue;
            }
            reader.Read();
            stamped.Write(json[copied..(int)reader.TokenStartIndex]);
            stamped.Write(version);
            copied = (int)reader.BytesConsumed;
        }
        stamped.Write(json[copied..]);
        return Encoding.UTF8.GetString(stamped.GetBuffer(), 0, (int)stamped.Length);
    }
}
