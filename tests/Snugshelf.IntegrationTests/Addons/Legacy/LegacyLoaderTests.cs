using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>
/// The load checks of contract 1.8.0: first-party registrations and the delay of a timer's first run, each refusal with its
/// reason. <see cref="LegacyCaseAddon"/> runs the case its file <c>case</c> names. Both providers.
/// </summary>
public sealed class LegacyLoaderTests(PostgresFixture postgres)
{
    private const string CaseId = "snugshelf.legacycase";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlyDictionary<string, string> Refusals = new Dictionary<string, string>
    {
        ["undeclared operation"] = "legacy operation 'getItem': the server does not declare it for this addon.",
        ["operation of another addon"] = "legacy operation 'getOther': the server does not declare it for this addon.",
        ["operation twice"] = "legacy operation 'getCase' is registered twice.",
        ["unlisted operation"] = "'setCase' is registered but not listed in contributes.legacyOperations.",
        ["source of a foreign type"] = "library CSP source 'img-src img.example.org' for 'youtube': the library type is not one of this addon's.",
        ["source with an unknown directive"] = "library CSP source 'img.example.org': directive 99 is unknown.",
        ["source that is no host"] = "library CSP source 'https://img.example.org' is not a host (lowercase host name, optional '*.' and port, no scheme or path).",
        ["source with a line break"] = "library CSP source 'img.example.org\n' is not a host (lowercase host name, optional '*.' and port, no scheme or path).",
        ["source twice"] = "library CSP source 'comics: img-src img.example.org' is registered twice.",
        ["unlisted source"] = "'frame-src img.example.org' is registered but not listed in contributes.csp.",
        ["negative first run"] = "timer 'tick': the first run after -00:00:01 is outside 00:00:00..00:30:00.",
        ["late first run"] = "timer 'tick': the first run after 00:30:01 is outside 00:00:00..00:30:00.",
        ["first run of a short timer"] = "timer 'tick': interval 00:00:30 is outside 00:01:00..1.00:00:00.",
    };

    private static readonly IReadOnlyDictionary<string, string> ThirdPartyRefusals = new Dictionary<string, string>
    {
        ["valid operation"] = "legacy operation 'getCase': only a first-party addon (snugshelf.*) answers operations of the server.",
        ["valid sources"] = "library CSP source 'img.example.org': only a first-party addon (snugshelf.*) adds sources to every page.",
    };

    public static TheoryData<DatabaseKind, string> RefusalNames() => Names(Refusals.Keys);

    public static TheoryData<DatabaseKind, string> ThirdPartyNames() => Names(ThirdPartyRefusals.Keys);

    private static TheoryData<DatabaseKind, string> Names(IEnumerable<string> names)
    {
        var data = new TheoryData<DatabaseKind, string>();
        foreach (var name in names)
        {
            data.Add(DatabaseKind.Postgres, name);
            data.Add(DatabaseKind.Sqlite, name);
        }
        return data;
    }

    private static JsonObject Contributes() => new()
    {
        ["libraryTypes"] = new JsonArray("comics"),
        ["engines"] = new JsonArray("page-reader"),
        ["timers"] = new JsonArray("tick", "tock"),
        ["csp"] = new JsonArray("img-src img.example.org"),
        ["legacyOperations"] = new JsonArray("getCase"),
    };

    private const string Label = """{ "libraryTypes.comics": "Comics" }""";

    private static void Declare(IServiceCollection services)
    {
        services.AddSingleton<ILegacyEndpoints>(new Declared(CaseId, "getCase", "setCase"));
        services.AddSingleton<ILegacyEndpoints>(new Declared("snugshelf.other", "getOther"));
    }

    private async Task<(FirstPartyHost First, ItemHost Host)> StartCaseAsync(DatabaseKind kind, string name)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        var folder = Path.Combine(first.Db.Root, "case-source");
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        File.Copy(typeof(LegacyLoaderTests).Assembly.Location, Path.Combine(folder, "Snugshelf.IntegrationTests.dll"));
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), Label, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, LegacyCaseAddon.CaseFile), name, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = CaseId,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.8 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(LegacyCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Legacy case" },
            ["contributes"] = Contributes(),
        }.ToJsonString(), Ct);
        var bundle = first.Bundle(TestPackages.Build(folder, new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey }));
        return (first, await first.StartAsync(bundle, Declare));
    }

    [Theory]
    [MemberData(nameof(RefusalNames))]
    public async Task A_refused_first_party_registration_fails_the_addon_with_its_reason(DatabaseKind kind, string name)
    {
        var (first, host) = await StartCaseAsync(kind, name);
        await using var _ = host;

        var state = await first.StateAsync(CaseId);
        Assert.Equal((AddonStatus.Failed, Refusals[name]), (state.Status, state.Reason));
        Assert.Equal(CaseId, Assert.Single(await host.NoticesAsync(AddonErrors.LoadFailed)).Scope);
        Assert.Null(host.Host.Services.GetRequiredService<AddonRegistry>().Find(CaseId));
    }

    [Theory]
    [MemberData(nameof(ThirdPartyNames))]
    public async Task A_third_party_addon_that_uses_the_first_party_builder_is_refused(DatabaseKind kind, string name)
    {
        var (db, addon) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(LegacyCaseAddon), Contributes(),
            new Dictionary<string, string> { ["en"] = Label }, ">=1.8 <2");
        await File.WriteAllTextAsync(Path.Combine(AddonFixtures.Folder(db, addon), LegacyCaseAddon.CaseFile), name, Ct);

        await using var host = await AddonFixtures.StartAsync(db, Declare);

        await LoaderTests.AssertFailedAsync(host, addon, ThirdPartyRefusals[name], AddonFixture.Library);
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, "valid operation")]
    [InlineData(DatabaseKind.Sqlite, "valid operation")]
    [InlineData(DatabaseKind.Postgres, "valid sources")]
    [InlineData(DatabaseKind.Sqlite, "valid sources")]
    [InlineData(DatabaseKind.Postgres, "first run at both ends")]
    [InlineData(DatabaseKind.Sqlite, "first run at both ends")]
    public async Task Valid_first_party_registrations_load(DatabaseKind kind, string name)
    {
        var (first, host) = await StartCaseAsync(kind, name);
        await using var _ = host;

        var state = await first.StateAsync(CaseId);
        Assert.Equal((AddonStatus.Loaded, null), (state.Status, state.Reason));
    }

    [Fact]
    public void An_operation_has_one_owner_and_the_owner_is_a_first_party_addon()
    {
        var twice = Assert.Throws<InvalidOperationException>(() => new LegacyOperations([new Declared("snugshelf.a", "getCase"), new Declared("snugshelf.b", "getCase")]));
        var foreign = Assert.Throws<InvalidOperationException>(() => new LegacyOperations([new Declared("org.example.a", "getCase")]));
        var operations = new LegacyOperations([new Declared("snugshelf.a", "getCase", "setCase"), new Declared("snugshelf.b", "getOther")]);

        Assert.Equal("The legacy operation 'getCase' is declared twice.", twice.Message);
        Assert.Equal("Legacy operations are declared for 'org.example.a', which is no first-party addon.", foreign.Message);
        Assert.Equal(["getCase", "setCase"], operations.For("snugshelf.a").Order(StringComparer.Ordinal));
        Assert.Empty(operations.For("snugshelf.c"));
        Assert.Equal("snugshelf.b", operations.Get("getOther").AddonId);
    }

    private sealed class Declared(string addonId, params string[] operations) : ILegacyEndpoints
    {
        public string AddonId => addonId;

        public IReadOnlyList<LegacyOperation> Operations { get; } = [.. operations.Select(o => new LegacyOperation(o))];

        public void Map(RouteGroupBuilder api)
        {
        }
    }
}

/// <summary>Library type <c>comics</c> plus the registration the file <see cref="CaseFile"/> of the addon folder names.</summary>
public sealed class LegacyCaseAddon : IAddon
{
    public const string CaseFile = "case";

    private const string Host = "img.example.org";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    private static readonly Dictionary<string, Action<IFirstPartyBuilder>> Cases = new()
    {
        ["valid operation"] = b => b.HandleLegacy("getCase", NothingAsync),
        ["undeclared operation"] = b => b.HandleLegacy("getItem", NothingAsync),
        ["operation of another addon"] = b => b.HandleLegacy("getOther", NothingAsync),
        ["operation twice"] = b =>
        {
            b.HandleLegacy("getCase", NothingAsync);
            b.HandleLegacy("getCase", NothingAsync);
        },
        ["unlisted operation"] = b => b.HandleLegacy("setCase", NothingAsync),
        ["valid sources"] = b => b.AddLibraryCspSource("comics", AddonCspDirective.ImgSrc, Host),
        ["source of a foreign type"] = b => b.AddLibraryCspSource("youtube", AddonCspDirective.ImgSrc, Host),
        ["source with an unknown directive"] = b => b.AddLibraryCspSource("comics", (AddonCspDirective)99, Host),
        ["source that is no host"] = b => b.AddLibraryCspSource("comics", AddonCspDirective.ImgSrc, "https://" + Host),
        ["source with a line break"] = b => b.AddLibraryCspSource("comics", AddonCspDirective.ImgSrc, Host + "\n"),
        ["source twice"] = b =>
        {
            b.AddLibraryCspSource("comics", AddonCspDirective.ImgSrc, Host);
            b.AddLibraryCspSource("comics", AddonCspDirective.ImgSrc, Host);
        },
        ["unlisted source"] = b => b.AddLibraryCspSource("comics", AddonCspDirective.FrameSrc, Host),
        ["negative first run"] = b => b.AddTimer<Tick>("tick", Interval, TimeSpan.FromSeconds(-1)),
        ["late first run"] = b => b.AddTimer<Tick>("tick", Interval, Interval + TimeSpan.FromSeconds(1)),
        ["first run of a short timer"] = b => b.AddTimer<Tick>("tick", TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1)),
        ["first run at both ends"] = b =>
        {
            b.AddTimer<Tick>("tick", Interval, TimeSpan.Zero);
            b.AddTimer<Tick>("tock", Interval, Interval);
        },
    };

    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddLibraryType<ComicsType>("comics");
        Cases[File.ReadAllText(Path.Combine(builder.Context.Folder, CaseFile))]((IFirstPartyBuilder)builder);
    }

    private static Task<AddonResult> NothingAsync(AddonLegacyRequest request) => Task.FromResult(AddonResult.NoContent());

    private sealed class Tick : IAddonTimer
    {
        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
