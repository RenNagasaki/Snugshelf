using System.Net;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Tests;

/// <summary>Progressive Verzögerung nach Fehlversuchen (§11, D42), mit Fake-Clock.</summary>
public sealed class FailedAttemptThrottleTests
{
    private static readonly IPAddress Attacker = IPAddress.Parse("198.51.100.9");

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void First_attempts_are_free_then_the_delay_doubles_up_to_the_cap()
    {
        Assert.Equal(TimeSpan.Zero, FailedAttemptThrottle.DelayAfter(FailedAttemptThrottle.FreeAttempts));
        Assert.Equal(TimeSpan.FromSeconds(1), FailedAttemptThrottle.DelayAfter(FailedAttemptThrottle.FreeAttempts + 1));
        Assert.Equal(TimeSpan.FromSeconds(2), FailedAttemptThrottle.DelayAfter(FailedAttemptThrottle.FreeAttempts + 2));
        Assert.Equal(TimeSpan.FromSeconds(4), FailedAttemptThrottle.DelayAfter(FailedAttemptThrottle.FreeAttempts + 3));
        Assert.Equal(FailedAttemptThrottle.MaxDelay, FailedAttemptThrottle.DelayAfter(1000));
    }

    [Fact]
    public void Twenty_wrong_codes_end_in_a_growing_wait()
    {
        var throttle = new FailedAttemptThrottle(_time);
        var key = FailedAttemptKeys.Address(Attacker);
        var waits = new List<TimeSpan>();

        for (var i = 0; i < 20; i++)
        {
            // Der Angreifer wartet jeweils genau so lange, wie verlangt.
            if (throttle.RetryAfter(key) is { } wait)
            {
                waits.Add(wait);
                _time.Advance(wait);
            }
            Assert.Null(throttle.RetryAfter(key));
            throttle.RecordFailure(key);
        }

        Assert.Equal(20 - FailedAttemptThrottle.FreeAttempts - 1, waits.Count);
        Assert.True(waits.SequenceEqual(waits.Order()), "waits never shrink");
        Assert.Equal(FailedAttemptThrottle.MaxDelay, waits[^1]);
        Assert.True(waits.Aggregate(TimeSpan.Zero, (a, b) => a + b) > TimeSpan.FromMinutes(30));
    }

    [Fact]
    public void Success_resets_the_key()
    {
        var throttle = new FailedAttemptThrottle(_time);
        var key = FailedAttemptKeys.UserAndAddress("Alice", Attacker);
        for (var i = 0; i < 6; i++)
            throttle.RecordFailure(key);
        Assert.NotNull(throttle.RetryAfter(key));

        throttle.RecordSuccess(key);

        Assert.Null(throttle.RetryAfter(key));
    }

    [Fact]
    public void Failures_are_forgotten_after_an_hour()
    {
        var throttle = new FailedAttemptThrottle(_time);
        var key = FailedAttemptKeys.Address(Attacker);
        for (var i = 0; i < 10; i++)
            throttle.RecordFailure(key);

        _time.Advance(FailedAttemptThrottle.Forget);
        throttle.RecordFailure(key);

        Assert.Null(throttle.RetryAfter(key));
    }

    [Fact]
    public void Keys_separate_users_and_addresses()
    {
        var throttle = new FailedAttemptThrottle(_time);
        for (var i = 0; i < 6; i++)
            throttle.RecordFailure(FailedAttemptKeys.UserAndAddress("alice", Attacker));

        // Ein Angreifer sperrt Alice nicht für andere Adressen aus (keine harte Kontosperre).
        Assert.NotNull(throttle.RetryAfter(FailedAttemptKeys.UserAndAddress(" ALICE ", Attacker)));
        Assert.Null(throttle.RetryAfter(FailedAttemptKeys.UserAndAddress("alice", IPAddress.Parse("198.51.100.10"))));
        Assert.Null(throttle.RetryAfter(FailedAttemptKeys.UserAndAddress("bob", Attacker)));
    }

    [Fact]
    public void Ipv6_addresses_of_one_64_share_a_key()
    {
        Assert.Equal(
            FailedAttemptKeys.Address(IPAddress.Parse("2001:db8:5:6::1")),
            FailedAttemptKeys.Address(IPAddress.Parse("2001:db8:5:6:ffff::2")));
    }

    [Fact]
    public void Memory_stays_bounded()
    {
        var throttle = new FailedAttemptThrottle(_time);
        for (var i = 0; i < FailedAttemptThrottle.MaxEntries + 10; i++)
            throttle.RecordFailure("k" + i);

        Assert.True(throttle.Count <= FailedAttemptThrottle.MaxEntries);
    }

    [Fact]
    public void Api_key_and_device_code_keys_differ_from_the_address_key_and_from_each_other()
    {
        var user = Guid.Parse("0191a2b3-c4d5-7e6f-8091-a2b3c4d5e6f7");
        var keys = new[]
        {
            FailedAttemptKeys.Address(Attacker),
            FailedAttemptKeys.ApiKey(Attacker),
            FailedAttemptKeys.DeviceCode(user, Attacker),
            FailedAttemptKeys.DeviceCodeAddress(Attacker),
        };

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("apikey:198.51.100.9", keys[1]);
        Assert.Equal("devicecode:0191a2b3c4d57e6f8091a2b3c4d5e6f7|198.51.100.9", keys[2]);
        Assert.Equal("devicecode-ip:198.51.100.9", keys[3]);
    }

    [Fact]
    public void Api_key_and_device_code_keys_share_one_ipv6_64()
    {
        var a = IPAddress.Parse("2001:db8:5:6::1");
        var b = IPAddress.Parse("2001:db8:5:6:ffff::2");

        Assert.Equal(FailedAttemptKeys.ApiKey(a), FailedAttemptKeys.ApiKey(b));
        Assert.Equal(FailedAttemptKeys.DeviceCodeAddress(a), FailedAttemptKeys.DeviceCodeAddress(b));
        Assert.Equal("apikey:2001:db8:5:6::/64", FailedAttemptKeys.ApiKey(a));
    }
}
