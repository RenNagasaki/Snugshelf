using System.Reflection;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Abstractions.Tests;

/// <summary>
/// The contract's dependency baseline (D160): addons built against the abstractions must run on every newer server, so
/// the package requests the lowest supported Microsoft.Extensions version, never the server's current one.
/// </summary>
public sealed class BaselineTests
{
    private static readonly string[] SharedPackages =
    [
        "Microsoft.Extensions.DependencyInjection.Abstractions",
        "Microsoft.Extensions.Options",
        "Microsoft.Extensions.Logging.Abstractions",
    ];

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Snugshelf.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Snugshelf.slnx not found");
    }

    [Fact]
    public void Shared_packages_are_requested_at_the_10_0_0_baseline()
    {
        var lockFile = Path.Combine(RepoRoot(), "src", "Snugshelf.Addons.Abstractions", "packages.lock.json");
        var dependencies = JsonNode.Parse(File.ReadAllText(lockFile))!["dependencies"]!["net10.0"]!.AsObject();

        var requested = SharedPackages.Select(p => (p, dependencies[p]?["type"]?.GetValue<string>(), dependencies[p]?["requested"]?.GetValue<string>()));

        Assert.Equal(SharedPackages.Select(p => (p, (string?)"Direct", (string?)"[10.0.0, )")), requested);
    }

    [Fact]
    public void Contract_version_is_1_9_0_independent_of_the_server()
    {
        var assembly = typeof(ContractInfo).Assembly;

        Assert.Equal(
            (new Version(1, 9, 0, 0), "1.9.0"),
            (assembly.GetName().Version, assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]));
    }

    [Fact]
    public void Contract_version_constant_matches_the_assembly_version()
    {
        var informational = typeof(ContractInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];

        Assert.Equal(("1.9.0", "1.9.0"), (ContractInfo.Version, informational));
    }

    [Fact]
    public void Members_an_addon_built_for_1_7_calls_keep_their_signature()
    {
        var problem = typeof(AddonResult).GetMethod(nameof(AddonResult.Problem), [typeof(string), typeof(int), typeof(string)]);
        var timer = typeof(IAddonBuilder).GetMethod(nameof(IAddonBuilder.AddTimer), 1, [typeof(string), typeof(TimeSpan)]);
        var housekeeping = typeof(AddonHousekeepingContext).GetConstructor([typeof(DateTimeOffset), typeof(IAddonStore)]);

        Assert.Equal((typeof(AddonResult), typeof(void), true), (problem?.ReturnType, timer?.ReturnType, housekeeping?.IsPublic));
    }

    [Fact]
    public void Members_an_addon_built_for_1_8_calls_or_implements_keep_their_signature()
    {
        var list = typeof(ILibraryQuery).GetMethod(nameof(ILibraryQuery.ListAsync), [typeof(AddonViewer), typeof(CancellationToken)]);
        var get = typeof(ILibraryQuery).GetMethod(nameof(ILibraryQuery.GetAsync), [typeof(AddonViewer), typeof(Guid), typeof(CancellationToken)]);
        var image = typeof(IProviderImages).GetMethod(nameof(IProviderImages.GetAsync), [typeof(string), typeof(string), typeof(CancellationToken)]);
        var page = typeof(ICatalogueProvider).GetMethod(nameof(ICatalogueProvider.ListAsync), [typeof(CatalogueListQuery), typeof(CancellationToken)]);

        Assert.Equal(
            (typeof(Task<IReadOnlyList<LibrarySummary>>), typeof(Task<LibrarySummary?>), typeof(Task<byte[]?>), typeof(Task<CataloguePage?>)),
            (list?.ReturnType, get?.ReturnType, image?.ReturnType, page?.ReturnType));
        Assert.Equal(
            [("Language", typeof(string)), ("LibrarySettings", typeof(JsonObject)), ("ListKey", typeof(string)), ("Page", typeof(int)), ("TimeZone", typeof(string))],
            typeof(CatalogueListQuery).GetProperties().Select(p => (p.Name, p.PropertyType)).OrderBy(p => p.Name, StringComparer.Ordinal));
        Assert.NotNull(typeof(CatalogueListQuery).GetConstructor([]));
    }

    [Fact]
    public void An_images_type_built_for_1_8_implements_every_member_without_a_default()
    {
        var required = typeof(IProviderImages).GetMethods().Where(m => m.IsAbstract).Select(m => m.Name).Order(StringComparer.Ordinal);

        Assert.Equal(["GetAsync", "get_Sizes"], required);
    }

    [Fact]
    public void References_no_server_data_or_web_assembly()
    {
        string[] forbidden = ["Snugshelf.", "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Npgsql", "Microsoft.Data.Sqlite"];

        var hits = typeof(ContractInfo).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(n => forbidden.Any(f => n.StartsWith(f, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(hits);
    }
}
