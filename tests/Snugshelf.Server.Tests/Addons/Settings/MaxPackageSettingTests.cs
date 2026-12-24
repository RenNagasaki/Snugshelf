using Snugshelf.Core.Configuration;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Tests.Addons.Settings;

/// <summary><c>Addons:MaxPackageMiB</c> (ADDONS.md 7.3): default 100, accepted from 1 to 2048 MiB.</summary>
public sealed class MaxPackageSettingTests
{
    private static List<string> PackageErrors(int? value)
    {
        var settings = new SnugshelfSettings();
        if (value is { } v)
            settings.Addons.MaxPackageMiB = v;
        var errors = new List<string>();
        SettingsValidator.Validate(settings, errors);
        return [.. errors.Where(e => e.StartsWith("Addons:MaxPackageMiB", StringComparison.Ordinal))];
    }

    [Fact]
    public void The_default_is_100_and_valid()
    {
        Assert.Equal(100, new SnugshelfSettings().Addons.MaxPackageMiB);
        Assert.Empty(PackageErrors(null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2048)]
    public void The_bounds_are_accepted(int value) => Assert.Empty(PackageErrors(value));

    [Theory]
    [InlineData(0)]
    [InlineData(2049)]
    public void Values_outside_the_bounds_are_refused(int value) =>
        Assert.Equal([$"Addons:MaxPackageMiB: must be between 1 and 2048 (is {value})."], PackageErrors(value));
}
