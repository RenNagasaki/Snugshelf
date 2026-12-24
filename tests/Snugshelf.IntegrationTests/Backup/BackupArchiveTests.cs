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
        await BackupArchive.WriteAsync(stream, Manifest(passphrase is not null), dump, keys, avatars, null, passphrase, FastKdf, Ct);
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
    [InlineData(null)]
    [InlineData("correct horse")]
    public async Task Round_trip_with_addons_keeps_nested_paths_without_packages_and_dot_folders(string? passphrase)
    {
        var addons = Directory.CreateDirectory(Path.Combine(_root, "addons-src")).FullName;
        var version = Directory.CreateDirectory(Path.Combine(addons, "org.example.a", "1.0.0", "translations")).FullName;
        await File.WriteAllTextAsync(Path.Combine(addons, "org.example.a", "1.0.0", "addon.json"), "{}", Ct);
        await File.WriteAllBytesAsync(Path.Combine(version, "de.json"), [4, 5], Ct);
        await File.WriteAllBytesAsync(Path.Combine(addons, "org.example.a", "1.0.0", ".hidden"), [6], Ct);
        Directory.CreateDirectory(Path.Combine(addons, "packages"));
        await File.WriteAllBytesAsync(Path.Combine(addons, "packages", "org.example.b.zip"), [1], Ct);
        Directory.CreateDirectory(Path.Combine(addons, ".staging", "x"));
        await File.WriteAllBytesAsync(Path.Combine(addons, ".staging", "x", "addon.json"), [2], Ct);
        await File.WriteAllBytesAsync(Path.Combine(addons, "stray.txt"), [3], Ct);
        var dump = Path.Combine(_root, "dump.bin");
        await File.WriteAllBytesAsync(dump, [1, 2, 3], Ct);
        var archive = Path.Combine(_root, "addons" + BackupArchive.FileExtension);
        await using (var stream = File.Create(archive))
            await BackupArchive.WriteAsync(stream, Manifest(passphrase is not null) with { Addons = true }, dump, null, null, addons, passphrase, FastKdf, Ct);
        var target = Path.Combine(_root, "out");

        var manifest = await BackupArchive.ExtractAsync(archive, target, passphrase, Ct);

        Assert.True(manifest.Addons);
        var root = Path.Combine(target, BackupArchive.AddonsFolder);
        Assert.Equal(
            ["org.example.a/1.0.0/.hidden", "org.example.a/1.0.0/addon.json", "org.example.a/1.0.0/translations/de.json"],
            Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal));
        Assert.Equal([4, 5], await File.ReadAllBytesAsync(Path.Combine(root, "org.example.a", "1.0.0", "translations", "de.json"), Ct));
    }

    [Fact]
    public async Task Addons_are_left_out_without_the_manifest_flag()
    {
        var addons = Directory.CreateDirectory(Path.Combine(_root, "addons-src", "org.example.a", "1.0.0")).FullName;
        await File.WriteAllTextAsync(Path.Combine(addons, "addon.json"), "{}", Ct);
        var dump = Path.Combine(_root, "dump.bin");
        await File.WriteAllBytesAsync(dump, [1], Ct);
        var archive = Path.Combine(_root, "old" + BackupArchive.FileExtension);
        await using (var stream = File.Create(archive))
            await BackupArchive.WriteAsync(stream, Manifest(false), dump, null, null, Path.Combine(_root, "addons-src"), null, FastKdf, Ct);
        var target = Path.Combine(_root, "out");

        var manifest = await BackupArchive.ExtractAsync(archive, target, null, Ct);

        Assert.False(manifest.Addons);
        Assert.False(Directory.Exists(Path.Combine(target, BackupArchive.AddonsFolder)));
    }

    [Theory]
    [InlineData("keys/../../escape")]
    [InlineData("avatars/../../escape")]
    [InlineData("avatars/sub/escape")]
    [InlineData("addons/../x")]
    [InlineData("addons/../../escape")]
    [InlineData("addons/org.example.a/1.0.0/../../../../escape")]
    [InlineData("addons//escape")]
    [InlineData("addons/org.example.a/./addon.json")]
    [InlineData("addons/org.example.a\\..\\..\\escape")]
    [InlineData("addons/C:/escape")]
    [InlineData("addons/packages/org.example.a.zip")]
    [InlineData("addons/.staging/addon.json")]
    [InlineData("addons/top-level-file")]
    public async Task Entries_outside_dump_keys_avatars_and_addon_paths_are_rejected(string name)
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
