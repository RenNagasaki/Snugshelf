using System.Buffers.Binary;
using System.Net;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Import.Registries;
using Snugshelf.IntegrationTests.Addons.FirstParty;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Registries;
using Snugshelf.Metadata.Discover;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Addons built for older contracts on this server. 1.8: the FirstParty fixture with its catalogue provider <c>shelfdb</c>, whose
/// assembly references the contract as 1.8.0.0 and names none of the members 1.9 added. 1.9: <see cref="RegistryCaseAddon"/> with a
/// request backend and a media manager, whose assembly references the contract as 1.9.0.0 and whose types call none of the members
/// 1.10 added. 1.10: <see cref="ImportCaseAddon"/> with an import source whose outage names a code only, the constructor before the
/// reasons of 1.11. Both providers.
/// </summary>
public sealed class OlderContractAddonTests(PostgresFixture postgres)
{
    private const string ContractAssembly = "Snugshelf.Addons.Abstractions";
    private const string EntryAssembly = "Snugshelf.Addons.Fixtures.FirstParty.dll";

    private static readonly string[] MembersOf19 = ["get_PhotoSize", "get_TimeZone", "set_TimeZone", "AnyWithSettingAsync"];

    private static readonly string[] MembersOf110 =
    [
        "ListLibrariesAsync", "get_CreatedAt", "set_CreatedAt", "get_RefusedCode", "set_RefusedCode", "get_PendingActions", "set_PendingActions",
    ];

    private static readonly string[] TypesOf110 = [nameof(ServiceCreated), nameof(ServiceSecretAudit), nameof(ServiceLibrary), nameof(AddonServiceRefusals)];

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

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_built_for_1_9_loads_and_its_backend_and_manager_work(DatabaseKind kind)
    {
        const string Id = "org.example.older";
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, Id, "1.0.0"));
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        var assembly = Path.Combine(folder, "Snugshelf.IntegrationTests.dll");
        await File.WriteAllBytesAsync(assembly,
            ReferencingContract(await File.ReadAllBytesAsync(typeof(RegistryCaseAddon).Assembly.Location, Ct), new Version(1, 9, 0, 0)), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), "{\"requestBackends.shop\":\"Shop\",\"mediaManagers.shop\":\"Shop\"}", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, RegistryCaseSpec.FileName),
            JsonSerializer.Serialize(new RegistryCaseSpec(["shop"], ["shop"]), RegistryCaseSpec.Json), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, RegistryCaseSpec.ModeFile), "ok", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = Id,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.9 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(RegistryCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Older" },
            ["contributes"] = new JsonObject { ["requestBackends"] = new JsonArray("shop"), ["mediaManagers"] = new JsonArray("shop") },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, Id, "1.0.0");
        Assert.Equal(new Version(1, 9, 0, 0), ReadContractUse(assembly).Contract);
        var used = ContractMembersUsedBy(assembly, typeof(RegistryCaseAddon), typeof(RegistryCaseBackend<>), typeof(RegistryCaseManager<>), typeof(CaseSnapshot));
        Assert.Contains((nameof(RequestSendOutcome), "Sent"), used);
        Assert.Contains((nameof(OwnershipResult), "Owned"), used);
        Assert.DoesNotContain(used, u => MembersOf110.Contains(u.Member) || TypesOf110.Contains(u.Type));

        await using var host = await AddonFixtures.StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal((AddonStatus.Loaded, null), (state.Status, state.Reason));
        var services = host.Host.Services.GetRequiredService<AddonRegistry>().Find(Id)!.Services.GetRequiredService<IAddonServices>();
        var service = await services.CreateAsync(new ServiceInput("shop", "Shop", "http://shop.example.org", "{}"), Ct);
        var target = await services.CreateTargetAsync(service.Id, new ServiceTargetInput(ServiceRules.Movie, "Main", ServiceRules.Standard, true, "{}"), Ct);
        var backend = host.Host.Services.GetRequiredService<IRequestBackends>().For(Id, "shop")!;
        var manager = host.Host.Services.GetRequiredService<IMediaManagers>().For(Id, "shop")!;

        var sent = await backend.SendAsync(new RequestSendContext
        {
            RequestId = Guid.CreateVersion7(), ContentKind = ServiceRules.Movie, CatalogueProviderId = "tmdb", CatalogueKey = "603",
            Quality = ServiceRules.Standard, Service = service, TargetSettingsJson = target.SettingsJson, UserId = host.AdminId, UserName = "admin",
        }, Ct);
        var snapshot = await manager.LoadSnapshotAsync([service], ServiceRules.Movie, Ct);
        var owner = Assert.Single(await snapshot.ResolveAsync([new OwnershipQuery("/media/movies/a.mkv", new Dictionary<string, string>())], Ct));
        var deleted = await manager.DeleteFileAsync(service, "42", "f-1", Ct);

        Assert.Equal((true, "42"), (sent.Success, sent.EntryKey));
        Assert.Equal((OwnershipStatus.Owned, (Guid?)service.Id, "42"), (owner.Status, owner.ServiceId, owner.EntryKey));
        Assert.True(deleted.Value);
        await using var context = await host.ContextAsync();
        Assert.False(await context.AdminNotices.AnyAsync(n => n.Code == AddonErrors.HandlerFailed, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_import_addon_built_for_1_10_loads_and_its_outage_without_a_reason_keeps_its_own_code(DatabaseKind kind)
    {
        const string Id = "org.example.older";
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var folder = AddonFixtures.Folder(db, new AddonFixture(AppContext.BaseDirectory, Id, "1.0.0"));
        Directory.CreateDirectory(Path.Combine(folder, "translations"));
        var assembly = Path.Combine(folder, "Snugshelf.IntegrationTests.dll");
        await File.WriteAllBytesAsync(assembly,
            ReferencingContract(await File.ReadAllBytesAsync(typeof(ImportCaseAddon).Assembly.Location, Ct), new Version(1, 10, 0, 0)), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "translations", "en.json"), "{\"importSources.shop\":\"Shop\"}", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, ImportCaseSpec.FileName),
            JsonSerializer.Serialize(new ImportCaseSpec(["shop"], ["shop"]), ImportCaseSpec.Json), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, ImportCaseSpec.ModeFile), ImportCaseModes.Own, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "addon.json"), new JsonObject
        {
            ["id"] = Id,
            ["version"] = "1.0.0",
            ["contract"] = ">=1.10 <2",
            ["entry"] = new JsonObject { ["assembly"] = "Snugshelf.IntegrationTests.dll", ["type"] = typeof(ImportCaseAddon).FullName },
            ["license"] = "MIT",
            ["names"] = new JsonObject { ["en"] = "Older" },
            ["contributes"] = new JsonObject { ["importSources"] = new JsonArray("shop") },
        }.ToJsonString(), Ct);
        await AddonFixtures.AddStateAsync(db, Id, "1.0.0");
        Assert.Equal(new Version(1, 10, 0, 0), ReadContractUse(assembly).Contract);
        var used = ContractMembersUsedBy(assembly, typeof(ImportCaseAddon), typeof(ImportCaseSource<>));
        Assert.Equal([".ctor(String)"], used.Where(u => u.Type == nameof(ImportSourceUnavailableException)).Select(u => u.Member));

        await using var host = await AddonFixtures.StartAsync(db);

        var state = await AddonFixtures.StateAsync(db, Id);
        Assert.Equal((AddonStatus.Loaded, null), (state.Status, state.Reason));
        var snapshot = await host.Host.Services.GetRequiredService<IImportSourceSnapshots>().TakeAsync(Ct);
        Assert.True(host.Host.Services.GetRequiredService<IImportSources>().TryGet($"{Id}:shop", snapshot, out var handle));
        var connection = new SourceConnection(new Uri("http://shop.example.org"), "token");
        var test = await Assert.ThrowsAsync<SourceUnavailableException>(() => handle.Source.TestAsync(connection, Ct));
        var pin = await Assert.ThrowsAsync<SourceUnavailableException>(() => handle.SelfImport!.CreatePinAsync(Ct));

        Assert.Equal((Id + ".offline", "The shop is offline.", Id + ".offline"), (test.Code, test.Message, pin.Code));
        await using var context = await host.ContextAsync();
        Assert.False(await context.AdminNotices.AnyAsync(n => n.Code == AddonErrors.HandlerFailed, Ct));
    }

    /// <summary>
    /// The contract members the methods of <paramref name="types"/> and their nested types call: a member counts when its metadata
    /// token stands in the IL of a method body. A constructor carries the type of its first parameter, so overloads differ.
    /// </summary>
    private static HashSet<(string Type, string Member)> ContractMembersUsedBy(string path, params Type[] types)
    {
        using var pe = new PEReader(File.OpenRead(path));
        var metadata = pe.GetMetadataReader();
        var names = types.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var bodies = metadata.TypeDefinitions.Where(t => names.Contains(OutermostName(metadata, t)))
            .SelectMany(t => metadata.GetTypeDefinition(t).GetMethods()).Select(m => metadata.GetMethodDefinition(m).RelativeVirtualAddress)
            .Where(address => address != 0).Select(address => pe.GetMethodBody(address).GetILBytes()!).ToList();
        HashSet<(string, string)> used = [];
        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference)
                continue;
            var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            if (!metadata.GetString(type.Namespace).StartsWith(ContractAssembly, StringComparison.Ordinal))
                continue;
            var token = BitConverter.GetBytes(MetadataTokens.GetToken(handle));
            if (bodies.Any(il => il.AsSpan().IndexOf(token) >= 0))
                used.Add((metadata.GetString(type.Name), NameOf(metadata, member)));
        }
        return used;
    }

    private static string NameOf(MetadataReader metadata, MemberReference member)
    {
        var name = metadata.GetString(member.Name);
        if (name != ".ctor")
            return name;
        var signature = metadata.GetBlobReader(member.Signature);
        signature.ReadSignatureHeader();
        var parameters = signature.ReadCompressedInteger();
        signature.ReadSignatureTypeCode();
        return parameters == 0 ? ".ctor()" : $".ctor({signature.ReadSignatureTypeCode()})";
    }

    private static string OutermostName(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var type = metadata.GetTypeDefinition(handle);
        while (!type.GetDeclaringType().IsNil)
            type = metadata.GetTypeDefinition(type.GetDeclaringType());
        return metadata.GetString(type.Name);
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
