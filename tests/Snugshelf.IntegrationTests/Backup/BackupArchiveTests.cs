using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Snugshelf.Server.Backup;

namespace Snugshelf.IntegrationTests.Backup;

/// <summary>Archivformat ohne DB: Manifest, Verschlüsselung (Argon2id + AES-GCM), Schutz gegen Kürzen und fremde Pfade.</summary>
public sealed class BackupArchiveTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly BackupKdfParameters FastKdf = new(1024, 1, 1);

    private readonly string _root = Directory.CreateTempSubdirectory("snugshelf-archive-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static BackupManifest Manifest(bool encrypted) =>
        new(BackupArchive.FormatVersion, "backup", "sqlite", "m2", ["m1", "m2"], "1.0.0", DateTimeOffset.UtcNow, null, encrypted, "database.sqlite");

    private async Task<string> WriteAsync(string? passphrase, int dumpBytes = 3 * 1024 * 1024)
    {
        var dump = Path.Combine(_root, "dump.bin");
        await File.WriteAllBytesAsync(dump, Enumerable.Range(0, dumpBytes).Select(i => (byte)(i * 31)).ToArray(), Ct);
        var keys = Directory.CreateDirectory(Path.Combine(_root, "keys-src")).FullName;
        await File.WriteAllTextAsync(Path.Combine(keys, "key-1.xml"), "<key/>", Ct);
        var avatars = Directory.CreateDirectory(Path.Combine(_root, "avatars-src")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(avatars, "logo-0123abcd.webp"), [7, 8, 9], Ct);
        var archive = Path.Combine(_root, $"a-{Guid.NewGuid():N}{BackupArchive.FileExtension}");
        await using var stream = File.Create(archive);
        await BackupArchive.WriteAsync(stream, Manifest(passphrase is not null), dump, keys, avatars, passphrase, FastKdf, Ct);
        return archive;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("correct horse")]
    public async Task Round_trip_restores_dump_keys_and_avatars(string? passphrase)
    {
        var archive = await WriteAsync(passphrase);
        var target = Path.Combine(_root, "out");

        var manifest = await BackupArchive.ExtractAsync(archive, target, passphrase, Ct);

        Assert.Equal(["m1", "m2"], manifest.Migrations);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(_root, "dump.bin"), Ct), await File.ReadAllBytesAsync(Path.Combine(target, "database.sqlite"), Ct));
        Assert.Equal("<key/>", await File.ReadAllTextAsync(Path.Combine(target, "keys", "key-1.xml"), Ct));
        Assert.Equal([7, 8, 9], await File.ReadAllBytesAsync(Path.Combine(target, "avatars", "logo-0123abcd.webp"), Ct));
    }

    [Fact]
    public async Task Truncated_encrypted_archive_is_detected()
    {
        var archive = await WriteAsync("pw");
        var bytes = await File.ReadAllBytesAsync(archive, Ct);
        // Den letzten Block (Schluss-Kennung) abschneiden, die Blöcke davor bleiben gültig.
        var cut = Path.Combine(_root, "cut" + BackupArchive.FileExtension);
        await File.WriteAllBytesAsync(cut, bytes.AsSpan(0, bytes.Length - 20).ToArray(), Ct);

        var error = await Assert.ThrowsAsync<BackupArchiveException>(() => BackupArchive.ExtractAsync(cut, Path.Combine(_root, "out"), "pw", Ct));
        Assert.Contains("truncated", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changed_byte_in_an_encrypted_block_fails()
    {
        var archive = await WriteAsync("pw");
        var bytes = await File.ReadAllBytesAsync(archive, Ct);
        bytes[^100] ^= 0x01;
        await File.WriteAllBytesAsync(archive, bytes, Ct);

        await Assert.ThrowsAsync<BackupArchiveException>(() => BackupArchive.ExtractAsync(archive, Path.Combine(_root, "out"), "pw", Ct));
    }

    [Theory]
    [InlineData("keys/../../escape")]
    [InlineData("avatars/../../escape")]
    [InlineData("avatars/sub/escape")]
    public async Task Entries_outside_dump_keys_and_avatars_are_rejected(string name)
    {
        var archive = Path.Combine(_root, "evil" + BackupArchive.FileExtension);
        await using (var stream = File.Create(archive))
        {
            await stream.WriteAsync("SNUGSHELF-BACKUP\n"u8.ToArray(), Ct);
            var manifest = JsonSerializer.SerializeToUtf8Bytes(Manifest(false), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, manifest.Length);
            await stream.WriteAsync(length, Ct);
            await stream.WriteAsync(manifest, Ct);
            await using var gzip = new GZipStream(stream, CompressionLevel.Fastest);
            await using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream([1, 2, 3]) };
            await tar.WriteEntryAsync(entry, Ct);
        }

        var error = await Assert.ThrowsAsync<BackupArchiveException>(() => BackupArchive.ExtractAsync(archive, Path.Combine(_root, "out"), null, Ct));
        Assert.Contains("Unexpected entry", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "escape")));
    }

    [Fact]
    public async Task Not_an_archive_is_rejected_clearly()
    {
        var file = Path.Combine(_root, "plain.txt");
        await File.WriteAllTextAsync(file, "hello", Ct);

        var error = await Assert.ThrowsAsync<BackupArchiveException>(() => BackupArchive.ReadManifestAsync(file, Ct));
        Assert.Contains("not a Snugshelf backup", error.Message, StringComparison.Ordinal);
    }
}
