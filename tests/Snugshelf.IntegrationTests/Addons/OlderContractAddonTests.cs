using System.Buffers.Binary;
using System.Net;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// An addon built for contract 1.8 on this server: the FirstParty fixture with its catalogue provider <c>shelfdb</c>, whose
/// assembly references the contract as 1.8.0.0 and names none of the members 1.9 added. Both providers.
/// </summary>
public sealed class OlderContractAddonTests(PostgresFixture postgres)
{
    private const string ContractAssembly = "Snugshelf.Addons.Abstractions";
    private const string EntryAssembly = "Snugshelf.Addons.Fixtures.FirstParty.dll";

    private static readonly string[] MembersOf19 = ["get_PhotoSize", "get_TimeZone", "set_TimeZone", "AnyWithSettingAsync"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_built_for_1_8_loads_and_its_list_and_images_work(DatabaseKind kind)
    {
        var first = await FirstPartyHost.CreateAsync(kind, postgres);
        var folder = first.Source();
        var assembly = Path.Combine(folder, EntryAssembly);
        await File.WriteAllBytesAsync(assembly, ReferencingContract(await File.ReadAllBytesAsync(assembly, Ct), new Version(1, 8, 0, 0)), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "shelf-catalogue"), "", Ct);
        var manifestPath = Path.Combine(folder, "addon.json");
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath, Ct))!;
        manifest["contributes"]!["catalogueProviders"] = new JsonArray("shelfdb");
        await File.WriteAllTextAsync(manifestPath, manifest.ToJsonString(), Ct);
        var (reference, members) = ReadContractUse(assembly);
        Assert.Equal((new Version(1, 8, 0, 0), ">=1.8 <2"), (reference, (string?)manifest["contract"]));
        Assert.Empty(members.Intersect(MembersOf19));
        Assert.Contains("ListAsync", members);

        await using var host = await first.StartAsync(first.Bundle(TestPackages.Build(folder, new TestPackageOptions { SigningKey = FirstPartyHost.BundleKey })));

        var state = await first.StateAsync();
        Assert.Equal((AddonStatus.Loaded, null), (state.Status, state.Reason));
        var page = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, "/discover?provider=shelfdb&list=arrivals"));
        var title = Assert.Single(page["items"]!.AsArray())!;
        Assert.Equal(("shelfdb:atlas", 2020), ((string?)title["catalogueId"], (int)title["year"]!));
        Assert.StartsWith("Atlas (", (string?)title["title"], StringComparison.Ordinal);

        var poster = (string)title["posterUrl"]!;
        Assert.StartsWith("api/v1/images/provider/shelfdb/atlas.png?", poster, StringComparison.Ordinal);
        using var image = await host.Client.GetAsync(new Uri("/" + poster, UriKind.Relative), Ct);
        Assert.Equal((HttpStatusCode.OK, "image/png"), (image.StatusCode, image.Content.Headers.ContentType?.MediaType));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], (await image.Content.ReadAsByteArrayAsync(Ct))[..4]);
        Assert.Null(host.Host.Services.GetRequiredService<ICatalogueProviders>().Find("shelfdb")!.Images!.PhotoSize);
    }

    /// <summary>
    /// The assembly with <paramref name="version"/> in its reference to the contract. The compiler binds members by name and
    /// signature, so for code that uses only older members this is what a build against that version gives.
    /// </summary>
    private static byte[] ReferencingContract(byte[] assembly, Version version)
    {
        using var pe = new PEReader(new MemoryStream(assembly));
        var metadata = pe.GetMetadataReader();
        var handle = metadata.AssemblyReferences.Single(r => metadata.GetString(metadata.GetAssemblyReference(r).Name) == ContractAssembly);
        // ECMA-335 II.22.5: a row starts with the four 16-bit parts of the version.
        var row = pe.PEHeaders.MetadataStartOffset + metadata.GetTableMetadataOffset(TableIndex.AssemblyRef)
            + (MetadataTokens.GetRowNumber(handle) - 1) * metadata.GetTableRowSize(TableIndex.AssemblyRef);
        var patched = assembly.ToArray();
        foreach (var (part, i) in new[] { version.Major, version.Minor, version.Build, version.Revision }.Select((p, i) => (p, i)))
            BinaryPrimitives.WriteUInt16LittleEndian(patched.AsSpan(row + i * 2), (ushort)part);
        return patched;
    }

    /// <summary>The referenced contract version and the names of every member the assembly defines or calls.</summary>
    private static (Version Contract, IReadOnlySet<string> Members) ReadContractUse(string path)
    {
        using var pe = new PEReader(File.OpenRead(path));
        var metadata = pe.GetMetadataReader();
        var contract = metadata.AssemblyReferences.Select(metadata.GetAssemblyReference).Single(r => metadata.GetString(r.Name) == ContractAssembly).Version;
        return (contract, metadata.MemberReferences.Select(m => metadata.GetString(metadata.GetMemberReference(m).Name))
            .Concat(metadata.MethodDefinitions.Select(m => metadata.GetString(metadata.GetMethodDefinition(m).Name))).ToHashSet(StringComparer.Ordinal));
    }
}
