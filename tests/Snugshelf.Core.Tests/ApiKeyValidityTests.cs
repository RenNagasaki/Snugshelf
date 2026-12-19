using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Tests;

public sealed class ApiKeyValidityTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_key_of_the_current_generation_of_an_active_user_with_an_unrevoked_device_is_valid() =>
        Assert.True(ApiKey.IsValid(deletedAt: null, keyGeneration: 3, userGeneration: 3, userDisabled: false, userIsSystem: false, deviceAccessRevokedAt: null));

    [Theory]
    [InlineData(true, 3, 3, false, false, false)]
    [InlineData(false, 2, 3, false, false, false)]
    [InlineData(false, 4, 3, false, false, false)]
    [InlineData(false, 3, 3, true, false, false)]
    [InlineData(false, 3, 3, false, true, false)]
    [InlineData(false, 3, 3, false, false, true)]
    public void Any_single_broken_condition_makes_the_key_invalid(bool deleted, long keyGeneration, long userGeneration, bool disabled, bool isSystem, bool deviceRevoked) =>
        Assert.False(ApiKey.IsValid(deleted ? At : null, keyGeneration, userGeneration, disabled, isSystem, deviceRevoked ? At : null));
}
