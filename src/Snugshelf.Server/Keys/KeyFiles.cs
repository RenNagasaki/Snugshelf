using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Snugshelf.Core.Security;

namespace Snugshelf.Server.Keys;

/// <summary>
/// Die eigenen Schlüsseldateien in <c>/config/keys</c> neben dem Data-Protection-Ring (ARCHITECTURE §9 „Schlüssel“).
/// Inhalt ist JSON, per Data Protection verschlüsselt. Endung nicht <c>.xml</c>, denn der Ring liest jede XML-Datei
/// im Ordner als Schlüssel.
/// </summary>
internal static class KeyFiles
{
    /// <summary>JWT- und HMAC-Ring, rotiert gemeinsam.</summary>
    public const string Signing = "signing.protected";

    /// <summary>Pseudonym-Schlüssel (D37), einmal geschrieben, nie rotiert.</summary>
    public const string Pseudonym = "pseudonym.protected";

    /// <summary>Zweck für <see cref="IDataProtectionProvider.CreateProtector(string)"/>. Ändern macht alle Dateien unlesbar.</summary>
    public const string ProtectorPurpose = "Snugshelf.Keys.v1";

    /// <summary>256 Bit für HS256 und HMAC-SHA256.</summary>
    public const int KeyBytes = 32;

    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string DirectoryFor(string configPath) => Path.Combine(configPath, "keys");

    public static byte[] Serialize(SigningRing ring)
    {
        var file = new SigningFile(FormatVersion, ring.AccessToken.Select(ToDto).ToList(), ring.MediaUrl.Select(ToDto).ToList());
        return JsonSerializer.SerializeToUtf8Bytes(file, Json);
    }

    public static SigningRing DeserializeSigning(byte[] json)
    {
        var file = Parse<SigningFile>(json, f => f.Version);
        return new SigningRing(ToRing(file.AccessToken, nameof(file.AccessToken)), ToRing(file.MediaUrl, nameof(file.MediaUrl)));
    }

    public static byte[] Serialize(byte[] pseudonymKey, DateTimeOffset createdAt) =>
        JsonSerializer.SerializeToUtf8Bytes(new PseudonymFile(FormatVersion, Convert.ToBase64String(pseudonymKey), createdAt), Json);

    public static byte[] DeserializePseudonym(byte[] json)
    {
        var file = Parse<PseudonymFile>(json, f => f.Version);
        var key = Convert.FromBase64String(file.Key ?? throw new InvalidDataException("no key"));
        return key.Length >= KeyBytes ? key : throw new InvalidDataException("key too short");
    }

    public static SigningKey NewKey(DateTimeOffset createdAt) =>
        new(System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(9)), RandomNumberGenerator.GetBytes(KeyBytes), createdAt, null);

    private static T Parse<T>(byte[] json, Func<T, int> version)
    {
        var file = JsonSerializer.Deserialize<T>(json, Json) ?? throw new InvalidDataException("empty");
        return version(file) == FormatVersion ? file : throw new InvalidDataException($"unknown format version {version(file)}");
    }

    private static KeyDto ToDto(SigningKey key) => new(key.Kid, Convert.ToBase64String(key.Material.Span), key.CreatedAt, key.RetiresAt);

    private static List<SigningKey> ToRing(List<KeyDto>? keys, string name)
    {
        if (keys is not { Count: > 0 })
            throw new InvalidDataException($"{name}: no keys");
        var ring = keys.Select(k => new SigningKey(
            string.IsNullOrWhiteSpace(k.Kid) ? throw new InvalidDataException($"{name}: key without kid") : k.Kid,
            Convert.FromBase64String(k.Key ?? throw new InvalidDataException($"{name}: key without material")),
            k.CreatedAt,
            k.RetiresAt)).ToList();
        if (ring.Count(k => k.RetiresAt is null) != 1)
            throw new InvalidDataException($"{name}: expected exactly one current key");
        if (ring.Any(k => k.Material.Length < KeyBytes))
            throw new InvalidDataException($"{name}: key too short");
        if (ring.Select(k => k.Kid).Distinct(StringComparer.Ordinal).Count() != ring.Count)
            throw new InvalidDataException($"{name}: duplicate kid");
        return ring;
    }

    private sealed record SigningFile(int Version, List<KeyDto>? AccessToken, List<KeyDto>? MediaUrl);

    private sealed record KeyDto(string? Kid, string? Key, DateTimeOffset CreatedAt, DateTimeOffset? RetiresAt);

    private sealed record PseudonymFile(int Version, string? Key, DateTimeOffset CreatedAt);
}

/// <summary>Unveränderlicher Stand beider Ringe. Je Ring genau ein aktueller Schlüssel (<c>RetiresAt</c> leer).</summary>
internal sealed record SigningRing(IReadOnlyList<SigningKey> AccessToken, IReadOnlyList<SigningKey> MediaUrl)
{
    public IReadOnlyList<SigningKey> For(SigningKeyPurpose purpose) => purpose switch
    {
        SigningKeyPurpose.AccessToken => AccessToken,
        SigningKeyPurpose.MediaUrl => MediaUrl,
        _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, null),
    };

    public SigningKey Current(SigningKeyPurpose purpose) => For(purpose).Single(k => k.RetiresAt is null);

    public static SigningRing Create(DateTimeOffset now) => new([KeyFiles.NewKey(now)], [KeyFiles.NewKey(now)]);

    /// <summary>Neue aktuelle Schlüssel. Überlappend bleibt der bisherige bis <c>now + overlap</c>, sofort fällt alles Alte weg.</summary>
    public SigningRing Rotate(DateTimeOffset now, TimeSpan? overlap) => new(Rotate(AccessToken, now, overlap), Rotate(MediaUrl, now, overlap));

    /// <summary>Ohne abgelaufene Schlüssel, <c>null</c>, wenn es keine gibt.</summary>
    public SigningRing? WithoutExpired(DateTimeOffset now) =>
        AccessToken.Concat(MediaUrl).All(k => k.IsValidAt(now))
            ? null
            : new SigningRing(AccessToken.Where(k => k.IsValidAt(now)).ToList(), MediaUrl.Where(k => k.IsValidAt(now)).ToList());

    private static List<SigningKey> Rotate(IReadOnlyList<SigningKey> ring, DateTimeOffset now, TimeSpan? overlap)
    {
        var next = new List<SigningKey> { KeyFiles.NewKey(now) };
        if (overlap is { } keep)
        {
            next.AddRange(ring
                .Where(k => k.IsValidAt(now))
                .Select(k => k.RetiresAt is null ? k with { RetiresAt = now + keep } : k));
        }
        return next;
    }
}
