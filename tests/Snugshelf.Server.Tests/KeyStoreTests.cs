using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Server.Keys;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Schlüsselverwaltung (M0 T8, ARCHITECTURE §9 „Schlüssel“): Rotation und Überlappung mit Fake-Clock, Neustart behält
/// die Schlüssel, Dateien sind nie halb geschrieben, unlesbare Dateien werden nie still ersetzt, Pseudonym-Schlüssel
/// rotiert nie.
/// </summary>
public sealed class KeyStoreTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "snugshelf-keys", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(Start);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string KeyDirectory => Path.Combine(_root, "keys");

    private string SigningPath => Path.Combine(KeyDirectory, KeyFiles.Signing);

    private string PseudonymPath => Path.Combine(KeyDirectory, KeyFiles.Pseudonym);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    /// <summary>Wie ein Neustart: neuer Data-Protection-Provider über demselben Ordner, neuer Store.</summary>
    private KeyStore NewStore(InProcessJobLock? locks = null) => new(
        DataProtectionProvider.Create(new DirectoryInfo(KeyDirectory), b => b.SetApplicationName(KeyServices.ApplicationName)),
        locks ?? new InProcessJobLock(),
        _clock,
        KeyDirectory,
        NullLogger<KeyStore>.Instance);

    private async Task<KeyStore> LoadedStoreAsync()
    {
        var store = NewStore();
        await store.LoadAsync(Ct);
        return store;
    }

    [Fact]
    public async Task First_start_creates_both_files_and_a_restart_keeps_every_key()
    {
        var first = await LoadedStoreAsync();
        var token = first.Current(SigningKeyPurpose.AccessToken);
        var media = first.Current(SigningKeyPurpose.MediaUrl);
        var pseudonym = first.Pseudonymize(PseudonymPurpose.Audit, Guid.Empty);

        Assert.True(File.Exists(SigningPath));
        Assert.True(File.Exists(PseudonymPath));
        Assert.NotEqual(token.Kid, media.Kid);
        Assert.Equal(KeyFiles.KeyBytes, token.Material.Length);

        var restarted = await LoadedStoreAsync();
        AssertSameKey(token, restarted.Current(SigningKeyPurpose.AccessToken));
        AssertSameKey(media, restarted.Current(SigningKeyPurpose.MediaUrl));
        Assert.Equal(pseudonym, restarted.Pseudonymize(PseudonymPurpose.Audit, Guid.Empty));
    }

    [Fact]
    public async Task Key_files_hold_no_plain_key_material()
    {
        var store = await LoadedStoreAsync();
        var material = Convert.ToBase64String(store.Current(SigningKeyPurpose.AccessToken).Material.Span);

        var onDisk = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(SigningPath, Ct));

        Assert.DoesNotContain(material, onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain("accessToken", onDisk, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rotation_is_due_after_ninety_days_and_the_previous_key_stays_valid_for_48_hours()
    {
        var store = await LoadedStoreAsync();
        var old = store.Current(SigningKeyPurpose.AccessToken);
        var oldMedia = store.Current(SigningKeyPurpose.MediaUrl);

        _clock.Advance(KeyStore.RotationInterval - TimeSpan.FromMinutes(1));
        Assert.Null(await store.RotateIfDueAsync(Ct));
        Assert.Equal(old.Kid, store.Current(SigningKeyPurpose.AccessToken).Kid);

        _clock.Advance(TimeSpan.FromMinutes(1));
        var result = await store.RotateIfDueAsync(Ct);
        Assert.NotNull(result);
        Assert.Equal(result.AccessTokenKid, store.Current(SigningKeyPurpose.AccessToken).Kid);
        Assert.Equal(result.MediaUrlKid, store.Current(SigningKeyPurpose.MediaUrl).Kid);
        Assert.NotEqual(old.Kid, result.AccessTokenKid);
        Assert.NotEqual(oldMedia.Kid, result.MediaUrlKid);

        // Überlappung: Der alte Schlüssel prüft noch, signiert aber nicht mehr.
        _clock.Advance(KeyStore.Overlap - TimeSpan.FromSeconds(1));
        Assert.Equal(old.Kid, store.Find(SigningKeyPurpose.AccessToken, old.Kid)?.Kid);
        Assert.Equal(oldMedia.Kid, store.Find(SigningKeyPurpose.MediaUrl, oldMedia.Kid)?.Kid);
        Assert.Equal([result.AccessTokenKid, old.Kid], store.Valid(SigningKeyPurpose.AccessToken).Select(k => k.Kid));

        // Nach 48 h ungültig, auch ohne dass der Timer schon aufgeräumt hat.
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(store.Find(SigningKeyPurpose.AccessToken, old.Kid));
        Assert.Null(store.Find(SigningKeyPurpose.MediaUrl, oldMedia.Kid));
        Assert.Equal([result.AccessTokenKid], store.Valid(SigningKeyPurpose.AccessToken).Select(k => k.Kid));
    }

    [Fact]
    public async Task Overlap_survives_a_restart_and_the_timer_removes_expired_keys_from_the_file()
    {
        var store = await LoadedStoreAsync();
        var old = store.Current(SigningKeyPurpose.AccessToken);
        _clock.Advance(KeyStore.RotationInterval);
        await store.RotateIfDueAsync(Ct);

        _clock.Advance(TimeSpan.FromHours(1));
        var restarted = await LoadedStoreAsync();
        Assert.NotNull(restarted.Find(SigningKeyPurpose.AccessToken, old.Kid));

        _clock.Advance(KeyStore.Overlap);
        Assert.Null(await restarted.RotateIfDueAsync(Ct));
        var afterPrune = await LoadedStoreAsync();
        Assert.Single(afterPrune.Valid(SigningKeyPurpose.AccessToken));
        Assert.Null(afterPrune.Find(SigningKeyPurpose.AccessToken, old.Kid));
    }

    [Fact]
    public async Task Immediate_rotation_invalidates_previous_keys_at_once()
    {
        var store = await LoadedStoreAsync();
        var old = store.Current(SigningKeyPurpose.AccessToken);
        var oldMedia = store.Current(SigningKeyPurpose.MediaUrl);

        var result = await store.RotateAsync(KeyRotationMode.Immediate, Ct);

        Assert.Null(store.Find(SigningKeyPurpose.AccessToken, old.Kid));
        Assert.Null(store.Find(SigningKeyPurpose.MediaUrl, oldMedia.Kid));
        Assert.Equal(result.AccessTokenKid, Assert.Single(store.Valid(SigningKeyPurpose.AccessToken)).Kid);
    }

    [Fact]
    public async Task Pseudonym_key_never_rotates_and_pseudonyms_depend_on_purpose_and_user()
    {
        var store = await LoadedStoreAsync();
        var user = Guid.CreateVersion7();
        var audit = store.Pseudonymize(PseudonymPurpose.Audit, user);
        var pseudonymFile = await File.ReadAllBytesAsync(PseudonymPath, Ct);

        await store.RotateAsync(KeyRotationMode.Immediate, Ct);
        _clock.Advance(KeyStore.RotationInterval);
        await store.RotateIfDueAsync(Ct);

        Assert.Equal(audit, store.Pseudonymize(PseudonymPurpose.Audit, user));
        Assert.Equal(pseudonymFile, await File.ReadAllBytesAsync(PseudonymPath, Ct));
        Assert.NotEqual(audit, store.Pseudonymize(PseudonymPurpose.PlayEvent, user));
        Assert.NotEqual(audit, store.Pseudonymize(PseudonymPurpose.Audit, Guid.CreateVersion7()));
        Assert.DoesNotContain(user.ToString(), audit, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Interrupted_write_leaves_the_previous_file_intact()
    {
        var store = await LoadedStoreAsync();
        var old = store.Current(SigningKeyPurpose.AccessToken);
        var before = await File.ReadAllBytesAsync(SigningPath, Ct);
        string? temp = null;
        store.BeforeCommit = path =>
        {
            temp = path;
            throw new IOException("simulated crash before rename");
        };

        await Assert.ThrowsAsync<IOException>(() => store.RotateAsync(KeyRotationMode.Overlapping, Ct));

        Assert.NotNull(temp);
        Assert.False(File.Exists(temp));
        Assert.Equal(before, await File.ReadAllBytesAsync(SigningPath, Ct));
        // Der Stand im Speicher bleibt beim alten, genau wie die Datei.
        Assert.Equal(old.Kid, store.Current(SigningKeyPurpose.AccessToken).Kid);
        AssertSameKey(old, (await LoadedStoreAsync()).Current(SigningKeyPurpose.AccessToken));
    }

    [Fact]
    public async Task Leftover_temp_file_of_a_killed_process_is_ignored_and_removed()
    {
        var store = await LoadedStoreAsync();
        var old = store.Current(SigningKeyPurpose.AccessToken);
        var leftover = Path.Combine(KeyDirectory, "." + KeyFiles.Signing + ".dead" + AtomicFile.TempSuffix);
        await File.WriteAllBytesAsync(leftover, Encoding.UTF8.GetBytes("{\"version\":1,\"accessTo"), Ct);

        var restarted = await LoadedStoreAsync();

        AssertSameKey(old, restarted.Current(SigningKeyPurpose.AccessToken));
        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task Damaged_file_stops_the_load_and_is_left_untouched()
    {
        await LoadedStoreAsync();
        var bytes = await File.ReadAllBytesAsync(SigningPath, Ct);
        var truncated = bytes[..(bytes.Length / 2)];
        await File.WriteAllBytesAsync(SigningPath, truncated, Ct);

        var e = await Assert.ThrowsAsync<KeyStoreException>(() => NewStore().LoadAsync(Ct));

        Assert.Contains(KeyFiles.Signing, e.Message, StringComparison.Ordinal);
        Assert.Equal(truncated, await File.ReadAllBytesAsync(SigningPath, Ct));
    }

    [Fact]
    public async Task Missing_data_protection_ring_stops_the_load_instead_of_creating_new_keys()
    {
        await LoadedStoreAsync();
        var pseudonym = await File.ReadAllBytesAsync(PseudonymPath, Ct);
        foreach (var ring in Directory.EnumerateFiles(KeyDirectory, "*.xml"))
            File.Delete(ring);

        var e = await Assert.ThrowsAsync<KeyStoreException>(() => NewStore().LoadAsync(Ct));

        Assert.Contains("Data Protection", e.Message, StringComparison.Ordinal);
        Assert.Equal(pseudonym, await File.ReadAllBytesAsync(PseudonymPath, Ct));
    }

    [Fact]
    public async Task Rotation_waits_for_the_keys_lock()
    {
        var locks = new InProcessJobLock();
        var store = NewStore(locks);
        await store.LoadAsync(Ct);
        var old = store.Current(SigningKeyPurpose.AccessToken).Kid;

        Task<KeyRotationResult> rotation;
        await using (await locks.AcquireAsync(KeyStore.LockKey, Ct))
        {
            rotation = store.RotateAsync(KeyRotationMode.Overlapping, Ct);
            await Task.Delay(50, Ct);
            Assert.False(rotation.IsCompleted);
            Assert.Equal(old, store.Current(SigningKeyPurpose.AccessToken).Kid);
        }

        Assert.NotEqual(old, (await rotation).AccessTokenKid);
    }

    [Fact]
    public async Task Timer_audits_keys_rotated_with_source_timer_only_when_it_rotates()
    {
        var store = await LoadedStoreAsync();
        var audit = new RecordingAudit();
        using var services = new ServiceCollection().AddSingleton<ISecurityAudit>(audit).BuildServiceProvider();
        var timer = new KeyRotationTimer(store, services);

        await timer.RunAsync(Ct);
        Assert.Empty(audit.Entries);

        _clock.Advance(KeyStore.RotationInterval);
        await timer.RunAsync(Ct);

        var entry = Assert.Single(audit.Entries);
        Assert.Equal(SecurityAuditKind.KeysRotated, entry.Kind);
        Assert.Equal("timer", (string?)entry.Detail["source"]);
        Assert.Equal(store.Current(SigningKeyPurpose.AccessToken).Kid, (string?)entry.Detail["accessTokenKid"]);
        Assert.Equal(store.Current(SigningKeyPurpose.MediaUrl).Kid, (string?)entry.Detail["mediaUrlKid"]);
        Assert.Equal(KeyRotationTimer.TimerName, timer.Name);
    }

    [Fact]
    public void Reading_before_load_fails_loudly()
    {
        var store = NewStore();

        Assert.Throws<InvalidOperationException>(() => store.Current(SigningKeyPurpose.AccessToken));
        Assert.Throws<InvalidOperationException>(() => store.Pseudonymize(PseudonymPurpose.Audit, Guid.Empty));
    }

    private static void AssertSameKey(SigningKey expected, SigningKey actual)
    {
        Assert.Equal(expected.Kid, actual.Kid);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.True(expected.Material.Span.SequenceEqual(actual.Material.Span));
    }

    private sealed class RecordingAudit : ISecurityAudit
    {
        public List<SecurityAuditEntry> Entries { get; } = [];

        public Task WriteAsync(SecurityAuditEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
