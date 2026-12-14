using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Snugshelf.ArchitectureTests.Addons;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// The contract boundary of ADDONS.md 11: neither the abstractions nor a fixture addon reaches EF Core, ASP.NET Core, a
/// database provider or a host assembly; the <c>Leaky</c> fixture is the negative control.
/// </summary>
public class AddonContractTests
{
    private const string FixturePrefix = "Snugshelf.Addons.Fixtures.";

    public static TheoryData<string> CleanFixtures() => [.. Fixtures().Keys.Where(n => n != "Leaky").Order(StringComparer.Ordinal)];

    [Fact]
    public void Every_fixture_project_is_scanned()
    {
        var projects = Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "tests"), FixturePrefix + "*")
            .Select(d => Path.GetFileName(d)[FixturePrefix.Length..])
            .Where(n => n != "Shared")
            .Order(StringComparer.Ordinal);

        Assert.Equal(projects, Fixtures().Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_abstractions_reference_no_host_assembly()
    {
        var abstractions = ArchitectureRules.AssemblyPath(AddonContractScan.Abstractions);

        Assert.Empty(AddonContractScan.ForbiddenReferences([abstractions], HostDlls()));
    }

    [Fact]
    public void The_abstractions_expose_no_host_type()
    {
        Assert.Empty(AddonContractScan.ForbiddenSignatures(ArchitectureRules.AssemblyPath(AddonContractScan.Abstractions)));
    }

    [Theory]
    [MemberData(nameof(CleanFixtures))]
    public void A_fixture_addon_reaches_no_host_assembly(string fixture)
    {
        var folder = Fixtures()[fixture];
        var main = MainDll(fixture);
        var shipped = Directory.GetFiles(folder, "*.dll");

        Assert.Contains(main, shipped);
        Assert.Empty(AddonContractScan.ForbiddenReferences(shipped, shipped.Concat(HostDlls())));
        Assert.Empty(AddonContractScan.ForbiddenFiles(folder, FixturePrefix + fixture));
        Assert.Empty(AddonContractScan.ForbiddenSignatures(main));
        AssertNeverLoaded(fixture);
    }

    [Fact]
    public void The_scan_finds_the_leaky_fixture()
    {
        var folder = Fixtures()["Leaky"];
        var main = MainDll("Leaky");

        var references = AddonContractScan.ForbiddenReferences([main], Directory.GetFiles(folder, "*.dll"));

        Assert.Contains("Snugshelf.Addons.Fixtures.Leaky -> Snugshelf.Data", references);
        Assert.Contains("Snugshelf.Addons.Fixtures.Leaky -> Snugshelf.Data -> Microsoft.EntityFrameworkCore", references);
        Assert.Contains("Snugshelf.Data", AddonContractScan.ForbiddenFiles(folder, FixturePrefix + "Leaky"));
        Assert.Equal(["LeakyAddon.Pass : SnugshelfDbContext (Snugshelf.Data)"], AddonContractScan.ForbiddenSignatures(main));
        AssertNeverLoaded("Leaky");
    }

    [Fact]
    public void The_signature_scan_sees_through_generics_arrays_constraints_and_protected_members()
    {
        var hits = AddonContractScan.ForbiddenSignatures(typeof(AddonContractTests).Assembly.Location)
            .Where(h => h.Contains(nameof(SignatureSample), StringComparison.Ordinal));

        Assert.Equal(
            [
                "SignatureSample.Constrained : DbContext (Microsoft.EntityFrameworkCore)",
                "SignatureSample.Contexts : DbContext (Microsoft.EntityFrameworkCore)",
                "SignatureSample.Inherited : DbContext (Microsoft.EntityFrameworkCore)",
                "SignatureSample.get_Contexts : DbContext (Microsoft.EntityFrameworkCore)",
                "Snugshelf.ArchitectureTests.AddonContractTests/SignatureSample : DbContext (Microsoft.EntityFrameworkCore)",
            ],
            hits);
    }

    private static Dictionary<string, string> Fixtures() =>
        typeof(AddonFixturePaths).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);

    private static string MainDll(string fixture) => Path.Combine(Fixtures()[fixture], FixturePrefix + fixture + ".dll");

    // The host's copies of the shared assemblies, so references through Microsoft.Extensions are followed too.
    private static string[] HostDlls() => Directory.GetFiles(AppContext.BaseDirectory, "*.dll");

    private static void AssertNeverLoaded(string fixture) =>
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name == FixturePrefix + fixture);

    /// <summary>Exposes a provider type in every shape the scan must see; never instantiated.</summary>
    public abstract class SignatureSample : List<DbContext>
    {
        protected DbContext? Inherited;

        internal DbContext? Hidden { get; set; }

        public IReadOnlyList<DbContext[]> Contexts => [];

        public static void Constrained<T>()
            where T : DbContext
        {
        }

        internal static DbContext? Internal() => null;
    }
}
