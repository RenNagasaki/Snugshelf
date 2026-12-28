using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.IntegrationTests.Addons.HostWiring;

/// <summary>What the host's builder records for the members of contract 1.8.0, and the manifest key <c>legacyOperations</c>.</summary>
public sealed class FirstPartyBuilderTests
{
    private sealed class Tick : IAddonTimer
    {
        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public void The_builder_records_legacy_handlers_library_sources_deleting_callbacks_and_the_first_run_delay()
    {
        var builder = new AddonBuilder(new AddonContext("snugshelf.wiring", "1.0.0", "folder", NullLoggerFactory.Instance, TimeProvider.System));
        IAddonBuilder contract = builder;
        var firstParty = Assert.IsAssignableFrom<IFirstPartyBuilder>(contract);
        Func<AddonLegacyRequest, Task<AddonResult>> handler = _ => Task.FromResult(AddonResult.NoContent());
        Func<AddonUserDeleting, CancellationToken, Task<AddonAfterCommitAction?>> deleting = (_, _) => Task.FromResult<AddonAfterCommitAction?>(null);

        firstParty.HandleLegacy("getWiring", handler);
        firstParty.AddLibraryCspSource("reels", AddonCspDirective.ImgSrc, "img.example.org");
        firstParty.AddCspSource(AddonCspDirective.FrameSrc, "frame.example.org");
        firstParty.OnUserDeleting(deleting);
        firstParty.AddTimer<Tick>("plain", TimeSpan.FromMinutes(30));
        firstParty.AddTimer<Tick>("early", TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(2));

        var recorded = builder.Contributions;
        Assert.Equal([new AddonLegacyOperationRegistration("getWiring", handler)], recorded.LegacyOperations);
        Assert.Equal([("reels", "img-src img.example.org")], recorded.LibraryCspSources.Select(s => (s.LibraryType, s.Source.ToString())));
        Assert.Equal(["frame-src frame.example.org"], recorded.CspSources.Select(s => s.ToString()));
        Assert.Equal([deleting], recorded.UserDeletingCallbacks);
        Assert.Equal([("plain", 30d, 30d), ("early", 30d, 2d)],
            recorded.Timers.Select(t => (t.Name, t.Interval.TotalMinutes, t.FirstRunAfter.TotalMinutes)));
    }

    [Fact]
    public void A_manifest_may_list_legacy_operations()
    {
        var manifest = AddonManifestParser.ParsePackage("""
            {
              "id": "snugshelf.wiring", "version": "1.0.0", "contract": ">=1.8 <2",
              "entry": { "assembly": "Wiring.dll", "type": "Wiring.Addon" }, "names": { "en": "Wiring" },
              "contributes": { "legacyOperations": ["getWiring", "setWiring"] }
            }
            """, _ => true);

        Assert.Equal(["getWiring", "setWiring"], manifest.Contributed(AddonContributes.LegacyOperations));
    }
}
