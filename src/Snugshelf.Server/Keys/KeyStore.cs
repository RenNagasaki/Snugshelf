using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Keys;

/// <summary>Die Schlüssel in <c>/config/keys</c> lassen sich nicht lesen oder schreiben. Der Start bricht ab.</summary>
public sealed class KeyStoreException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Eigene Schlüssel in <c>/config/keys</c> (ARCHITECTURE §9 „Schlüssel“, M0 T8): JWT- und HMAC-Ring mit <c>kid</c>,
/// per Data Protection verschlüsselt, alle <see cref="RotationInterval"/> rotiert mit <see cref="Overlap"/>, dazu der
/// Pseudonym-Schlüssel (D37), der nie rotiert. Jede Änderung läuft unter dem In-Process-Lock <c>keys</c> und schreibt
/// atomar. Gelesen wird aus einem unveränderlichen Stand im Speicher, ohne Lock.
/// </summary>
public sealed partial class KeyStore : ISigningKeys, IKeyRotation, IPseudonymizer
{
    public static readonly TimeSpan RotationInterval = TimeSpan.FromDays(90);

    public static readonly TimeSpan Overlap = TimeSpan.FromHours(48);

    /// <summary>Lock-Schlüssel für <see cref="IJobLock"/>, auch für <c>backup</c> beim Lesen von <c>/config/keys</c> (M1).</summary>
    public const string LockKey = Snugshelf.Core.Data.JobLockKeys.Keys;

    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly IDataProtector _protector;
    private readonly IJobLock _locks;
    private readonly TimeProvider _time;
    private readonly ILogger<KeyStore> _logger;
    private readonly Lazy<string> _directory;
    private volatile SigningRing? _signing;
    private volatile byte[]? _pseudonym;

    /// <summary>
    /// Über <see cref="SettingsLoadResult"/>, weil der Timer-Scheduler den Store auch ohne gültige Konfiguration baut
    /// (OpenAPI-Export ohne Startschritte). Der Ordner wird erst beim ersten Zugriff gebraucht.
    /// </summary>
    public KeyStore(IDataProtectionProvider dataProtection, IJobLock locks, TimeProvider time, SettingsLoadResult settings, ILogger<KeyStore> logger)
        : this(dataProtection, locks, time, new Lazy<string>(() => KeyFiles.DirectoryFor(
            (settings?.Settings ?? throw new InvalidSettingsException(settings?.Errors ?? [])).Paths.Config)), logger)
    {
    }

    internal KeyStore(IDataProtectionProvider dataProtection, IJobLock locks, TimeProvider time, string directory, ILogger<KeyStore> logger)
        : this(dataProtection, locks, time, new Lazy<string>(directory), logger)
    {
    }

    private KeyStore(IDataProtectionProvider dataProtection, IJobLock locks, TimeProvider time, Lazy<string> directory, ILogger<KeyStore> logger)
    {
        ArgumentNullException.ThrowIfNull(dataProtection);
        _protector = dataProtection.CreateProtector(KeyFiles.ProtectorPurpose);
        _locks = locks;
        _time = time;
        _logger = logger;
        _directory = directory;
    }

    public string Directory => _directory.Value;

    /// <summary>Nur für Tests: läuft vor dem <c>rename</c> jeder Schlüsseldatei (Abbruch-Test).</summary>
    internal Action<string>? BeforeCommit { get; set; }

    private string SigningPath => Path.Combine(Directory, KeyFiles.Signing);

    private string PseudonymPath => Path.Combine(Directory, KeyFiles.Pseudonym);

    private SigningRing Ring => _signing ?? throw new InvalidOperationException("Keys are not loaded yet (startup).");

    /// <summary>
    /// Lädt die Schlüssel bzw. legt fehlende an (Start, nach dem Start-Lock). Eine vorhandene, aber unlesbare Datei
    /// wird nie ersetzt: Ein neuer Pseudonym-Schlüssel passte nicht mehr zu alten Pseudonymen.
    /// </summary>
    /// <exception cref="KeyStoreException">Ordner oder Datei unlesbar bzw. nicht schreibbar.</exception>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await using var held = await _locks.AcquireAsync(LockKey, cancellationToken).ConfigureAwait(false);
        try
        {
            CreateDirectory();
            var leftovers = AtomicFile.RemoveLeftovers(Directory);
            if (leftovers > 0)
                LogLeftoversRemoved(_logger, leftovers, Directory);

            var signingExisted = File.Exists(SigningPath);
            _pseudonym = LoadOrCreatePseudonym(signingExisted);
            _signing = LoadOrCreateSigning();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new KeyStoreException($"Key directory {Directory} is not usable: {e.Message}", e);
        }
    }

    public SigningKey Current(SigningKeyPurpose purpose) => Ring.Current(purpose);

    public SigningKey? Find(SigningKeyPurpose purpose, string kid)
    {
        var now = _time.GetUtcNow();
        return Ring.For(purpose).FirstOrDefault(k => string.Equals(k.Kid, kid, StringComparison.Ordinal) && k.IsValidAt(now));
    }

    public IReadOnlyList<SigningKey> Valid(SigningKeyPurpose purpose)
    {
        var now = _time.GetUtcNow();
        return Ring.For(purpose).Where(k => k.IsValidAt(now)).OrderBy(k => k.RetiresAt is null ? 0 : 1).ToList();
    }

    public string Pseudonymize(PseudonymPurpose purpose, Guid userId)
    {
        var key = _pseudonym ?? throw new InvalidOperationException("Keys are not loaded yet (startup).");
        var label = purpose switch
        {
            PseudonymPurpose.Audit => "audit",
            PseudonymPurpose.PlayEvent => "playevent",
            _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, null),
        };
        var hash = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{label}:{userId:D}"));
        return System.Buffers.Text.Base64Url.EncodeToString(hash);
    }

    public async Task<KeyRotationResult> RotateAsync(KeyRotationMode mode, CancellationToken cancellationToken)
    {
        await using var held = await _locks.AcquireAsync(LockKey, cancellationToken).ConfigureAwait(false);
        return RotateLocked(mode);
    }

    /// <summary>
    /// Für den Timer <c>key-rotation</c>: rotiert überlappend, sobald einer der aktuellen Schlüssel
    /// <see cref="RotationInterval"/> alt ist, und entfernt abgelaufene. <c>null</c>, wenn nicht rotiert wurde.
    /// </summary>
    public async Task<KeyRotationResult?> RotateIfDueAsync(CancellationToken cancellationToken)
    {
        await using var held = await _locks.AcquireAsync(LockKey, cancellationToken).ConfigureAwait(false);
        var ring = Ring;
        var now = _time.GetUtcNow();
        var due = Enum.GetValues<SigningKeyPurpose>().Any(p => ring.Current(p).CreatedAt + RotationInterval <= now);
        if (due)
            return RotateLocked(KeyRotationMode.Overlapping);

        if (ring.WithoutExpired(now) is { } pruned)
        {
            WriteSigning(pruned);
            _signing = pruned;
            LogExpiredRemoved(_logger);
        }
        return null;
    }

    private KeyRotationResult RotateLocked(KeyRotationMode mode)
    {
        var now = _time.GetUtcNow();
        var next = Ring.Rotate(now, mode == KeyRotationMode.Overlapping ? Overlap : null);
        WriteSigning(next);
        _signing = next;
        var result = new KeyRotationResult(next.Current(SigningKeyPurpose.AccessToken).Kid, next.Current(SigningKeyPurpose.MediaUrl).Kid, now);
        LogRotated(_logger, mode, result.AccessTokenKid, result.MediaUrlKid);
        return result;
    }

    private byte[] LoadOrCreatePseudonym(bool signingExisted)
    {
        if (File.Exists(PseudonymPath))
            return Read(PseudonymPath, KeyFiles.DeserializePseudonym);

        var key = RandomNumberGenerator.GetBytes(KeyFiles.KeyBytes);
        Write(PseudonymPath, KeyFiles.Serialize(key, _time.GetUtcNow()));
        if (signingExisted)
            LogPseudonymRecreated(_logger, PseudonymPath);
        else
            LogCreated(_logger, KeyFiles.Pseudonym);
        return key;
    }

    private SigningRing LoadOrCreateSigning()
    {
        if (File.Exists(SigningPath))
            return Read(SigningPath, KeyFiles.DeserializeSigning);

        var ring = SigningRing.Create(_time.GetUtcNow());
        WriteSigning(ring);
        LogCreated(_logger, KeyFiles.Signing);
        return ring;
    }

    private T Read<T>(string path, Func<byte[], T> parse)
    {
        byte[] plain;
        try
        {
            plain = _protector.Unprotect(File.ReadAllBytes(path));
        }
        catch (CryptographicException e)
        {
            throw new KeyStoreException(
                $"{path} cannot be decrypted. The Data Protection key ring in {Directory} is missing, damaged or from another installation. " +
                "Restore /config/keys from the same backup as the database. The file is left untouched.", e);
        }
        try
        {
            return parse(plain);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or FormatException)
        {
            throw new KeyStoreException($"{path} is damaged ({e.Message}). Restore /config/keys from a backup. The file is left untouched.", e);
        }
    }

    private void WriteSigning(SigningRing ring) => Write(SigningPath, KeyFiles.Serialize(ring));

    private void Write(string path, byte[] plain)
    {
        try
        {
            AtomicFile.Write(path, _protector.Protect(plain), BeforeCommit);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private void CreateDirectory()
    {
        if (OperatingSystem.IsWindows())
            System.IO.Directory.CreateDirectory(Directory);
        else
            System.IO.Directory.CreateDirectory(Directory, OwnerOnlyDirectory);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Created key file {File}")]
    private static partial void LogCreated(ILogger logger, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pseudonym key {Path} was missing and has been recreated. Pseudonyms written before no longer match new ones")]
    private static partial void LogPseudonymRecreated(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} leftover temporary files from an interrupted write in {Directory}")]
    private static partial void LogLeftoversRemoved(ILogger logger, int count, string directory);

    [LoggerMessage(Level = LogLevel.Information, Message = "Keys rotated ({Mode}): access token kid {AccessTokenKid}, media URL kid {MediaUrlKid}")]
    private static partial void LogRotated(ILogger logger, KeyRotationMode mode, string accessTokenKid, string mediaUrlKid);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed expired signing keys after the overlap")]
    private static partial void LogExpiredRemoved(ILogger logger);
}
