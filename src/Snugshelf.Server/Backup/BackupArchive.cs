using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Konscious.Security.Cryptography;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Backup;

/// <summary>
/// Manifest eines Archivs (D50, ARCHITECTURE §9 „Schlüssel“): steht unverschlüsselt am Anfang, damit <c>db restore</c>
/// Provider und Schema-Stand vor dem Entschlüsseln prüft. Bei verschlüsselten Archiven geht es als Associated Data in
/// AES-GCM ein, ein geändertes Manifest lässt die Entschlüsselung scheitern.
/// </summary>
/// <param name="Kind"><see cref="BackupArchiveKind"/> als Text (<c>backup</c>, <c>pre-restore</c>).</param>
/// <param name="Migrations">Angewandte Migrationen der gesicherten DB, aufsteigend. Der Restore vergleicht sie nach dem Einspielen.</param>
/// <param name="DataAsOf">E-7: Datenstand, wenn die DB beim Backup eine Restore-Marke <c>Ready</c> trug (älter als <paramref name="CreatedAt"/>).</param>
/// <param name="Addons">The archive carries <c>/config/addons</c> (M8, entries <c>addons/&lt;path&gt;</c>, possibly none). Absent in archives written before M8.</param>
public sealed record BackupManifest(
    int FormatVersion,
    string Kind,
    string Provider,
    string? LastMigration,
    IReadOnlyList<string> Migrations,
    string ImageVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DataAsOf,
    bool Encrypted,
    string DumpFile,
    bool Addons = false)
{
    /// <summary>Datenstand des Archivs: <see cref="DataAsOf"/>, sonst der Zeitpunkt des Backups. Wird <c>ArchivedAt</c> der Marke.</summary>
    public DateTimeOffset DataTimestamp => DataAsOf ?? CreatedAt;
}

public enum BackupArchiveKind
{
    /// <summary>Backup-Job, <c>db backup</c>, vor jeder Migration. Rotation nach <c>Backup:KeepCount</c>.</summary>
    Backup,

    /// <summary>Sicherung vor einem Restore (D55), die jüngsten 3 bleiben, außerhalb von <c>Backup:KeepCount</c>.</summary>
    PreRestore,
}

/// <summary>Archiv unlesbar, verändert oder falsche Passphrase. Die Meldung ist für Betreiber.</summary>
public sealed class BackupArchiveException : Exception
{
    public BackupArchiveException()
    {
    }

    public BackupArchiveException(string message)
        : base(message)
    {
    }

    public BackupArchiveException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Argon2id-Parameter für neue Archive. Sie stehen im Archiv-Header, ältere Archive bleiben mit ihren lesbar.</summary>
public sealed record BackupKdfParameters(int MemoryKib, int Iterations, int Parallelism)
{
    /// <summary>OWASP-Empfehlung für Argon2id (46 MiB, 1 Durchlauf, 1 Lane).</summary>
    public static BackupKdfParameters Default { get; } = new(46 * 1024, 1, 1);
}

/// <summary>
/// Archivformat (Format-Version 1): Magic, Manifest (Länge + JSON), dann der Inhalt als gzip-komprimiertes tar mit der
/// Dump-Datei, <c>keys/…</c>, <c>avatars/…</c> (D155, flat files of <c>/config/avatars</c>) und, with the manifest flag
/// <c>addons</c>, <c>addons/…</c> (nested paths below <c>/config/addons</c>, M8). Mit Passphrase folgt nach dem Manifest ein Header (Format-Version, KDF-Parameter, Salt)
/// und der Inhalt in AES-256-GCM-Blöcken: Schlüssel per Argon2id aus Passphrase und Salt, Nonce aus Blocknummer und
/// Schluss-Kennung (ein abgeschnittenes Archiv fällt auf), Associated Data = SHA-256 über Magic, Manifest und Header.
/// </summary>
public static class BackupArchive
{
    public const int FormatVersion = 1;

    public const string KeysFolder = "keys";

    public const string AvatarsFolder = "avatars";

    public const string AddonsFolder = "addons";

    public const string FileExtension = ".snugshelf-backup";

    private static readonly byte[] Magic = "SNUGSHELF-BACKUP\n"u8.ToArray();

    private const int ChunkSize = 1024 * 1024;
    private const int TagSize = 16;
    private const int NonceSize = 12;
    private const int SaltSize = 16;
    private const int MaxHeaderLength = 64 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Schreibt ein Archiv aus <paramref name="dumpFile"/> und den Dateien in <paramref name="keysDirectory"/> und
    /// <paramref name="avatarsDirectory"/> (beide dürfen fehlen). With <see cref="BackupManifest.Addons"/> also the tree of
    /// <paramref name="addonsDirectory"/>, streamed from the folder, without <c>packages/</c>, top-level <c>.</c>-folders and first-party folders
    /// (<c>snugshelf.*</c>, reinstalled from the image after a restore, D175).
    /// </summary>
    public static async Task WriteAsync(
        Stream destination, BackupManifest manifest, string dumpFile, string? keysDirectory, string? avatarsDirectory, string? addonsDirectory,
        string? passphrase, BackupKdfParameters? kdf, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Encrypted != !string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("Manifest.Encrypted must match the passphrase.", nameof(manifest));

        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        await destination.WriteAsync(Magic, cancellationToken).ConfigureAwait(false);
        await WriteBlockAsync(destination, manifestBytes, cancellationToken).ConfigureAwait(false);

        Stream payload = destination;
        if (!string.IsNullOrEmpty(passphrase))
        {
            var header = new EncryptionHeader(FormatVersion, "argon2id", (kdf ?? BackupKdfParameters.Default).MemoryKib,
                (kdf ?? BackupKdfParameters.Default).Iterations, (kdf ?? BackupKdfParameters.Default).Parallelism,
                RandomNumberGenerator.GetBytes(SaltSize), ChunkSize);
            var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header, Json);
            await WriteBlockAsync(destination, headerBytes, cancellationToken).ConfigureAwait(false);
            payload = new EncryptingStream(destination, DeriveKey(passphrase, header), AssociatedData(manifestBytes, headerBytes));
        }

        try
        {
            await using var gzip = new GZipStream(payload, CompressionLevel.Fastest, leaveOpen: true);
            await using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
            {
                await tar.WriteEntryAsync(dumpFile, manifest.DumpFile, cancellationToken).ConfigureAwait(false);
                await WriteFolderAsync(tar, keysDirectory, KeysFolder, cancellationToken).ConfigureAwait(false);
                await WriteFolderAsync(tar, avatarsDirectory, AvatarsFolder, cancellationToken).ConfigureAwait(false);
                if (manifest.Addons)
                    await WriteAddonsAsync(tar, addonsDirectory, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!ReferenceEquals(payload, destination))
                await payload.DisposeAsync().ConfigureAwait(false);
        }
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteFolderAsync(TarWriter tar, string? directory, string folder, CancellationToken cancellationToken)
    {
        if (directory is null || !Directory.Exists(directory))
            return;
        foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
            await tar.WriteEntryAsync(file, folder + "/" + Path.GetFileName(file), cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAddonsAsync(TarWriter tar, string? directory, CancellationToken cancellationToken)
    {
        if (directory is null || !Directory.Exists(directory))
            return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var files = Directory.EnumerateFiles(directory, "*", options)
            .Select(file => Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(relative => IsArchivedAddonPath(relative) && !relative.StartsWith(AddonManifestParser.ReservedIdPrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        foreach (var relative in files)
            await tar.WriteEntryAsync(Path.Combine(directory, relative), AddonsFolder + "/" + relative, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A path below <c>/config/addons</c> the archive may hold: relative, <c>/</c>-separated, no empty, <c>.</c> or <c>..</c>
    /// segment, no backslash or colon, and not inside <c>packages/</c> or a top-level <c>.</c>-folder (staging).
    /// </summary>
    internal static bool IsArchivedAddonPath(string relative)
    {
        if (relative.Length == 0 || relative.Contains('\\', StringComparison.Ordinal) || relative.Contains(':', StringComparison.Ordinal))
            return false;
        var segments = relative.Split('/');
        if (segments.Length < 2 || segments[0] == AddonLoader.PackagesFolder || segments[0].StartsWith('.'))
            return false;
        return segments.All(segment => segment.Length > 0 && segment is not ("." or ".."));
    }

    /// <summary>Liest nur das Manifest (unverschlüsselt, auch ohne Passphrase).</summary>
    public static async Task<BackupManifest> ReadManifestAsync(string archive, CancellationToken cancellationToken)
    {
        await using var stream = OpenRead(archive);
        return (await ReadManifestAsync(stream, cancellationToken).ConfigureAwait(false)).Manifest;
    }

    /// <summary>
    /// Entpackt das Archiv nach <paramref name="targetDirectory"/> (Dump-Datei, <c>keys/</c>, <c>avatars/</c>). Prüft vorher die
    /// Authentizität jedes Blocks, ein falsches Passwort oder ein verändertes Manifest scheitert mit klarer Meldung.
    /// </summary>
    public static async Task<BackupManifest> ExtractAsync(string archive, string targetDirectory, string? passphrase, CancellationToken cancellationToken)
    {
        await using var stream = OpenRead(archive);
        var (manifest, manifestBytes) = await ReadManifestAsync(stream, cancellationToken).ConfigureAwait(false);
        Stream payload = stream;
        if (manifest.Encrypted)
        {
            if (string.IsNullOrEmpty(passphrase))
                throw new BackupArchiveException("The archive is encrypted. Give its passphrase (--passphrase-file or Backup:Passphrase_FILE).");
            var headerBytes = await ReadBlockAsync(stream, MaxHeaderLength, "encryption header", cancellationToken).ConfigureAwait(false);
            var header = JsonSerializer.Deserialize<EncryptionHeader>(headerBytes, Json)
                ?? throw new BackupArchiveException("The encryption header of the archive is empty.");
            if (header.Version != FormatVersion || header.Kdf != "argon2id" || header.Salt is not { Length: SaltSize } || header.ChunkSize is <= 0 or > 64 * ChunkSize)
                throw new BackupArchiveException("The encryption header of the archive is not supported.");
            payload = new DecryptingStream(stream, DeriveKey(passphrase, header), AssociatedData(manifestBytes, headerBytes), header.ChunkSize);
        }

        Directory.CreateDirectory(targetDirectory);
        Directory.CreateDirectory(Path.Combine(targetDirectory, KeysFolder));
        Directory.CreateDirectory(Path.Combine(targetDirectory, AvatarsFolder));
        if (manifest.Addons)
            Directory.CreateDirectory(Path.Combine(targetDirectory, AddonsFolder));
        try
        {
            await using var gzip = new GZipStream(payload, CompressionMode.Decompress, leaveOpen: true);
            await using var tar = new TarReader(gzip, leaveOpen: true);
            var sawDump = false;
            while (await tar.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false) is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    throw new BackupArchiveException($"Unexpected entry '{entry.Name}' in the archive.");
                var target = SafeTarget(targetDirectory, entry.Name, manifest.DumpFile);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await entry.ExtractToFileAsync(target, overwrite: false, cancellationToken).ConfigureAwait(false);
                sawDump |= entry.Name == manifest.DumpFile;
            }
            if (!sawDump)
                throw new BackupArchiveException($"The archive does not contain {manifest.DumpFile}.");
            // Bis zum Ende lesen: Erst der letzte Block bestätigt, dass nichts abgeschnitten wurde.
            await payload.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or FormatException)
        {
            throw new BackupArchiveException($"The archive is damaged: {e.Message}", e);
        }
        finally
        {
            if (!ReferenceEquals(payload, stream))
                await payload.DisposeAsync().ConfigureAwait(false);
        }
        return manifest;
    }

    private static FileStream OpenRead(string archive)
    {
        try
        {
            return new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new BackupArchiveException($"Cannot open the archive {archive}: {e.Message}", e);
        }
    }

    private static async Task<(BackupManifest Manifest, byte[] Bytes)> ReadManifestAsync(Stream stream, CancellationToken cancellationToken)
    {
        var magic = new byte[Magic.Length];
        if (await ReadFullyAsync(stream, magic, cancellationToken).ConfigureAwait(false) != magic.Length || !magic.AsSpan().SequenceEqual(Magic))
            throw new BackupArchiveException("This is not a Snugshelf backup archive.");
        var bytes = await ReadBlockAsync(stream, MaxHeaderLength, "manifest", cancellationToken).ConfigureAwait(false);
        BackupManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(bytes, Json);
        }
        catch (JsonException e)
        {
            throw new BackupArchiveException($"The manifest of the archive is unreadable: {e.Message}", e);
        }
        if (manifest is null || string.IsNullOrEmpty(manifest.Provider) || string.IsNullOrEmpty(manifest.DumpFile) || manifest.Migrations is null)
            throw new BackupArchiveException("The manifest of the archive is incomplete.");
        if (manifest.FormatVersion != FormatVersion)
            throw new BackupArchiveException($"Archive format {manifest.FormatVersion} is not supported by this version (format {FormatVersion}).");
        return (manifest, bytes);
    }

    /// <summary>
    /// Nur die erwarteten Namen: die Dump-Datei, flache Dateien unter <c>keys/</c> und <c>avatars/</c> und nested paths under
    /// <c>addons/</c> that pass <see cref="IsArchivedAddonPath"/>; never a path leaving the target.
    /// </summary>
    private static string SafeTarget(string root, string name, string dumpFile)
    {
        if (name == dumpFile && dumpFile == Path.GetFileName(dumpFile))
            return Path.Combine(root, dumpFile);
        const string addonsPrefix = AddonsFolder + "/";
        if (name.StartsWith(addonsPrefix, StringComparison.Ordinal))
        {
            var relative = name[addonsPrefix.Length..];
            if (!IsArchivedAddonPath(relative) || Path.IsPathRooted(relative))
                throw new BackupArchiveException($"Unexpected entry '{name}' in the archive.");
            var folder = Path.GetFullPath(Path.Combine(root, AddonsFolder));
            var target = Path.GetFullPath(Path.Combine(folder, Path.Combine(relative.Split('/'))));
            if (!target.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new BackupArchiveException($"Unexpected entry '{name}' in the archive.");
            return target;
        }
        foreach (var folder in (ReadOnlySpan<string>)[KeysFolder, AvatarsFolder])
        {
            var prefix = folder + "/";
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var file = name[prefix.Length..];
            if (file.Length > 0 && file == Path.GetFileName(file) && file is not ("." or ".."))
                return Path.Combine(root, folder, file);
        }
        throw new BackupArchiveException($"Unexpected entry '{name}' in the archive.");
    }

    private static async Task WriteBlockAsync(Stream stream, byte[] block, CancellationToken cancellationToken)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, block.Length);
        await stream.WriteAsync(length, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(block, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadBlockAsync(Stream stream, int maxLength, string what, CancellationToken cancellationToken)
    {
        var length = new byte[4];
        if (await ReadFullyAsync(stream, length, cancellationToken).ConfigureAwait(false) != 4)
            throw new BackupArchiveException($"The archive ends before its {what}.");
        var size = BinaryPrimitives.ReadInt32BigEndian(length);
        if (size <= 0 || size > maxLength)
            throw new BackupArchiveException($"The {what} of the archive has an invalid length.");
        var block = new byte[size];
        if (await ReadFullyAsync(stream, block, cancellationToken).ConfigureAwait(false) != size)
            throw new BackupArchiveException($"The archive ends inside its {what}.");
        return block;
    }

    private static async Task<int> ReadFullyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[total..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }

    private static byte[] DeriveKey(string passphrase, EncryptionHeader header)
    {
        if (header.MemoryKib is < 8 or > 4 * 1024 * 1024 || header.Iterations is < 1 or > 100 || header.Parallelism is < 1 or > 64)
            throw new BackupArchiveException("The key derivation parameters of the archive are out of range.");
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(passphrase))
        {
            Salt = header.Salt,
            MemorySize = header.MemoryKib,
            Iterations = header.Iterations,
            DegreeOfParallelism = header.Parallelism,
        };
        return argon.GetBytes(32);
    }

    private static byte[] AssociatedData(byte[] manifest, byte[] header)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Magic);
        hash.AppendData(manifest);
        hash.AppendData(header);
        return hash.GetHashAndReset();
    }

    private static void Nonce(Span<byte> nonce, long counter, bool last)
    {
        nonce.Clear();
        nonce[0] = last ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64BigEndian(nonce[4..], counter);
    }

    private sealed record EncryptionHeader(int Version, string Kdf, int MemoryKib, int Iterations, int Parallelism, byte[] Salt, int ChunkSize);

    /// <summary>Schreibt Blöcke fester Größe, der letzte (ggf. leere) trägt die Schluss-Kennung, erst beim Dispose.</summary>
    private sealed class EncryptingStream(Stream inner, byte[] key, byte[] associatedData) : Stream
    {
        private readonly AesGcm _aes = new(key, TagSize);
        private readonly byte[] _buffer = new byte[ChunkSize];
        private int _filled;
        private long _counter;
        private bool _finished;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                if (_filled == _buffer.Length)
                    EmitChunk(last: false);
                var take = Math.Min(buffer.Length, _buffer.Length - _filled);
                buffer[..take].CopyTo(_buffer.AsSpan(_filled));
                _filled += take;
                buffer = buffer[take..];
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        private void EmitChunk(bool last)
        {
            Span<byte> nonce = stackalloc byte[NonceSize];
            Nonce(nonce, _counter++, last);
            var cipher = new byte[4 + _filled + TagSize];
            BinaryPrimitives.WriteInt32BigEndian(cipher, _filled);
            _aes.Encrypt(nonce, _buffer.AsSpan(0, _filled), cipher.AsSpan(4, _filled), cipher.AsSpan(4 + _filled, TagSize), associatedData);
            inner.Write(cipher);
            _filled = 0;
        }

        public override void Flush()
        {
            // Blöcke gehen erst voll oder beim Dispose hinaus, sonst hinge die Blockgrenze an den Flush-Aufrufen.
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_finished)
            {
                _finished = true;
                EmitChunk(last: true);
                inner.Flush();
                _aes.Dispose();
            }
            base.Dispose(disposing);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class DecryptingStream(Stream inner, byte[] key, byte[] associatedData, int chunkSize) : Stream
    {
        private readonly AesGcm _aes = new(key, TagSize);
        private byte[] _plain = [];
        private int _offset;
        private long _counter;
        private bool _sawLast;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            while (_offset == _plain.Length)
            {
                if (_sawLast)
                    return 0;
                NextChunk();
            }
            var take = Math.Min(buffer.Length, _plain.Length - _offset);
            _plain.AsSpan(_offset, take).CopyTo(buffer);
            _offset += take;
            return take;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer.AsSpan(offset, count)));

        private void NextChunk()
        {
            Span<byte> lengthBytes = stackalloc byte[4];
            if (ReadUpTo(lengthBytes) != 4)
                throw new BackupArchiveException("The archive is truncated (its last encrypted block is missing).");
            var length = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);
            if (length < 0 || length > chunkSize)
                throw new BackupArchiveException("The archive is damaged (invalid block length).");
            var cipher = new byte[length + TagSize];
            if (ReadUpTo(cipher) != cipher.Length)
                throw new BackupArchiveException("The archive is truncated.");
            var plain = new byte[length];
            Span<byte> nonce = stackalloc byte[NonceSize];
            // Die Schluss-Kennung steckt in der Nonce: Erst mit „nicht letzter“ Block versuchen, dann mit „letzter“.
            Nonce(nonce, _counter, last: false);
            if (!TryDecrypt(nonce, cipher, plain))
            {
                Nonce(nonce, _counter, last: true);
                if (!TryDecrypt(nonce, cipher, plain))
                {
                    throw new BackupArchiveException(_counter == 0
                        ? "Cannot decrypt the archive: wrong passphrase, or the archive or its manifest was modified."
                        : "Cannot decrypt the archive: it was modified or is damaged.");
                }
                _sawLast = true;
            }
            _counter++;
            _plain = plain;
            _offset = 0;
        }

        private bool TryDecrypt(ReadOnlySpan<byte> nonce, byte[] cipher, byte[] plain)
        {
            try
            {
                _aes.Decrypt(nonce, cipher.AsSpan(0, plain.Length), cipher.AsSpan(plain.Length, TagSize), plain, associatedData);
                return true;
            }
            catch (AuthenticationTagMismatchException)
            {
                return false;
            }
        }

        private int ReadUpTo(Span<byte> target)
        {
            var total = 0;
            while (total < target.Length)
            {
                var read = inner.Read(target[total..]);
                if (read == 0)
                    break;
                total += read;
            }
            return total;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _aes.Dispose();
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
