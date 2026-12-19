using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Tests;

/// <summary>Bausteine der Anmeldung ohne Host: Argon2id, JWT-Prüfung und der Speicher des Reuse-Intervalls.</summary>
public sealed class AuthUnitTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Start);

    private static Argon2idPasswordHasher Hasher(int memoryKib = 64, int iterations = 1) =>
        new(Options.Create(new PasswordHashOptions { MemoryKib = memoryKib, Iterations = iterations }));

    [Fact]
    public void Argon2id_hash_verifies_only_the_right_password_and_carries_its_parameters()
    {
        var hasher = Hasher();
        var hash = hasher.Hash("correct horse");

        Assert.StartsWith("$argon2id$v=19$m=64,t=1,p=1$", hash, StringComparison.Ordinal);
        Assert.True(hasher.Verify("correct horse", hash));
        Assert.False(hasher.Verify("Correct horse", hash));
        Assert.NotEqual(hash, hasher.Hash("correct horse"));
        Assert.False(hasher.NeedsRehash(hash));
        // Andere Parameter prüfen alte Hashes weiter, schlagen aber das Ersetzen vor.
        var stronger = Hasher(memoryKib: 128, iterations: 2);
        Assert.True(stronger.Verify("correct horse", hash));
        Assert.True(stronger.NeedsRehash(hash));
    }

    [Fact]
    public void Default_parameters_hash_fast_enough_for_a_login()
    {
        // Die übrigen Tests hashen mit kleinen Parametern. Dieser läuft mit den echten (OWASP), damit die CI auf amd64
        // eine langsame oder hängende Argon2-Umsetzung findet (e2e in einer Pipeline vom 2026-11-19 hing in POST /setup).
        var hasher = new Argon2idPasswordHasher(Options.Create(new PasswordHashOptions()));
        hasher.Hash("warm up");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var hash = hasher.Hash("correct horse");
        watch.Stop();

        var info = $"{watch.ElapsedMilliseconds} ms, {RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} CPUs, "
            + $"Vector<byte>.Count {System.Numerics.Vector<byte>.Count}, accelerated {System.Numerics.Vector.IsHardwareAccelerated}, "
            + $"AVX2 {System.Runtime.Intrinsics.X86.Avx2.IsSupported}, SSE4.1 {System.Runtime.Intrinsics.X86.Sse41.IsSupported}";
        TestContext.Current.TestOutputHelper?.WriteLine(info);
        Assert.True(hasher.Verify("correct horse", hash));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), info);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("$argon2id$v=19$m=64,t=1,p=1$broken")]
    [InlineData("plain-text")]
    public void Missing_or_broken_hash_never_verifies(string? hash) =>
        Assert.False(Hasher().Verify("correct horse", hash));

    [Fact]
    public async Task Access_token_round_trips_and_expires_on_the_fake_clock()
    {
        var keys = new FixedKeys();
        var service = new AccessTokenService(keys, _clock);
        var user = new User { Name = "alice", NameKey = "ALICE", Role = UserRole.Admin, TokenGeneration = 3 };
        var device = Guid.CreateVersion7();

        var (token, expiresAt) = service.Issue(user, device);
        var (status, claims) = await service.ValidateAsync(token);

        Assert.Equal(AccessTokenStatus.Valid, status);
        Assert.Equal(new AccessTokenClaims(user.Id, "admin", 3, device, Start.ToUnixTimeMilliseconds(), expiresAt), claims);
        Assert.Equal(Start + AccessTokenService.Lifetime, expiresAt);

        _clock.Advance(AccessTokenService.Lifetime);
        Assert.Equal(AccessTokenStatus.Expired, (await service.ValidateAsync(token)).Status);
    }

    [Fact]
    public async Task Unknown_kid_and_tampered_tokens_are_rejected()
    {
        var keys = new FixedKeys();
        var service = new AccessTokenService(keys, _clock);
        var (token, _) = service.Issue(new User { Name = "a", NameKey = "A" }, Guid.CreateVersion7());

        var parts = token.Split('.');
        var tampered = parts[0] + "." + parts[1].Replace('A', 'B') + "." + parts[2];
        Assert.Equal(AccessTokenStatus.Invalid, (await service.ValidateAsync(tampered)).Status);
        Assert.Equal(AccessTokenStatus.Invalid, (await service.ValidateAsync("garbage")).Status);

        keys.Rotate();
        Assert.Equal(AccessTokenStatus.UnknownKey, (await service.ValidateAsync(token)).Status);
    }

    [Fact]
    public void Reuse_cache_keeps_the_successor_only_for_the_interval_and_drops_it_per_user()
    {
        var cache = new RefreshReuseCache(_clock);
        var user = Guid.CreateVersion7();
        var replaced = Guid.CreateVersion7();
        cache.Put(replaced, new RefreshReuseCache.Entry(Guid.CreateVersion7(), "next", Start, Guid.CreateVersion7(), Guid.CreateVersion7(), user, Start.AddSeconds(30)));

        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.NotNull(cache.Find(replaced));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(cache.Find(replaced));

        cache.Put(replaced, new RefreshReuseCache.Entry(Guid.CreateVersion7(), "next", Start, Guid.CreateVersion7(), Guid.CreateVersion7(), user, _clock.GetUtcNow().AddSeconds(30)));
        cache.RemoveUser(user);
        Assert.Equal(0, cache.Count);
    }

    [Theory]
    [InlineData("alice", null)]
    [InlineData("  Ålice  ", null)]
    [InlineData("", "user.name_invalid")]
    [InlineData("a\u0007b", "user.name_invalid")]
    public void Names_are_checked(string name, string? expected) => Assert.Equal(expected, AccountRules.CheckName(name));

    [Fact]
    public void Name_key_ignores_case_whitespace_and_composition() =>
        Assert.Equal(User.NormalizeName(" Ålice "), User.NormalizeName("ålice"));

    private sealed class FixedKeys : ISigningKeys
    {
        private SigningKey _key = New();

        public SigningKey Current(SigningKeyPurpose purpose) => _key;

        public SigningKey? Find(SigningKeyPurpose purpose, string kid) => kid == _key.Kid ? _key : null;

        public IReadOnlyList<SigningKey> Valid(SigningKeyPurpose purpose) => [_key];

        public void Rotate() => _key = New();

        private static SigningKey New() => new(Guid.NewGuid().ToString("N")[..12], RandomNumberGenerator.GetBytes(32), Start, null);
    }
}
