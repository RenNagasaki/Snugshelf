using System.Text;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Install;

/// <summary>
/// Criterion "Inspection refuses": every refusal answers its code, status and reason key and leaves no staging folder
/// and no version folder behind (both providers). <c>Addons:MaxPackageMiB</c> is 1 for every case.
/// </summary>
public sealed class InspectRefusalTests(PostgresFixture postgres)
{
    private sealed record RefusalCase(int Status, string Code, string? TextKey, Func<InstallHost, Task<AddonOutcome<AddonInspection>>> Run);

    private static readonly Dictionary<string, RefusalCase> Cases = new(StringComparer.Ordinal)
    {
        ["hash_mismatch"] = new(400, AddonInstallErrors.HashMismatch, null,
            h => h.InspectAsync(InstallHost.Package(h.Source()), sha256: new string('0', 64))),
        ["signature_mismatch"] = new(400, AddonInstallErrors.SignatureInvalid, null, async h =>
        {
            var key = TestPackages.Key(7);
            await h.TrustAsync(key);
            return await h.InspectAsync(InstallHost.Package(h.Source(), new TestPackageOptions { SignatureJson = TestPackages.SignatureJsonFor("other text\n", key) }));
        }),
        ["signature_malformed"] = new(400, AddonInstallErrors.SignatureInvalid, null,
            h => h.InspectAsync(InstallHost.Package(h.Source(), new TestPackageOptions { SignatureJson = "{\"key\":\"x\"}" }))),
        ["absolute_path"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.path",
            h => h.InspectAsync(InstallHost.Package(h.Source(), Extra(TestPackageEntry.File("/etc/x.txt", "x"))))),
        ["dot_dot"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.path",
            h => h.InspectAsync(InstallHost.Package(h.Source(), Extra(TestPackageEntry.File("../x.txt", "x"))))),
        ["link"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.link",
            h => h.InspectAsync(InstallHost.Package(h.Source(), Extra(TestPackageEntry.Link("lib/link", "/etc/passwd"))))),
        ["duplicate"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.duplicate",
            h => h.InspectAsync(InstallHost.Package(h.Source(), Extra(TestPackageEntry.File("LIB/data.txt", "x"))))),
        ["package_too_large"] = new(413, AddonInstallErrors.PackageTooLarge, null,
            h => h.InspectAsync(InstallHost.Package(h.Source(), Extra(new TestPackageEntry("noise.bin", Noise(1024 * 1024 + 4096)))))),
        ["extracted_size"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.extracted_size",
            h => h.InspectAsync(InstallHost.Package(h.Source(), Extra(TestPackageEntry.Oversize("big.bin", 4 * 1024 * 1024 + 1))))),
        ["not_a_zip"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.archive",
            h => h.InspectAsync(Encoding.UTF8.GetBytes("this is no zip archive"))),
        ["manifest_missing"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.manifest_missing",
            h => h.InspectAsync(InstallHost.Package(h.Source(), new TestPackageOptions { OmitManifest = true }))),
        ["manifest_names"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.manifest",
            h => h.InspectAsync(InstallHost.Package(h.Source(change: m => m.Remove("names"))))),
        ["manifest_version_path"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.manifest",
            h => h.InspectAsync(InstallHost.Package(h.Source(version: "1.0.0-a/../../x")))),
        ["contributes_size"] = new(400, AddonInstallErrors.PackageInvalid, "problems.addon.package_invalid.contributes_size",
            h => h.InspectAsync(InstallHost.Package(h.Source(change: m => m["contributes"] = new JsonObject
            {
                ["libraryTypes"] = new JsonArray([.. Enumerable.Range(0, 1500).Select(i => (JsonNode?)JsonValue.Create($"type-{i:D5}"))]),
            })))),
        ["contract"] = new(400, AddonInstallErrors.Incompatible, "problems.addon.incompatible.contract",
            h => h.InspectAsync(InstallHost.Package(h.Source(change: m => m["contract"] = ">=2.0 <3")))),
        ["server_version"] = new(400, AddonInstallErrors.Incompatible, "problems.addon.incompatible.server_version",
            h => h.InspectAsync(InstallHost.Package(h.Source(change: m => m["minServerVersion"] = "999.0.0")))),
        ["license"] = new(400, AddonInstallErrors.Incompatible, "problems.addon.incompatible.license",
            h => h.InspectAsync(InstallHost.Package(h.Source(change: m => m["license"] = "Proprietary")))),
        ["reserved_id"] = new(400, AddonInstallErrors.IdReserved, null,
            h => h.InspectAsync(InstallHost.Package(h.Source(addonId: "snugshelf.video")))),
        ["downgrade"] = new(409, AddonInstallErrors.VersionNotNewer, null, async h =>
        {
            await h.InstallAsync(InstallHost.Package(h.Source("1.0.0")));
            return await h.InspectAsync(InstallHost.Package(h.Source("0.9.0")));
        }),
        ["same_version"] = new(409, AddonInstallErrors.VersionNotNewer, null, async h =>
        {
            await h.InstallAsync(InstallHost.Package(h.Source("1.0.0")));
            return await h.InspectAsync(InstallHost.Package(h.Source("1.0.0")));
        }),
        ["remove_pending"] = new(409, AddonInstallErrors.RemovePending, null, async h =>
        {
            await h.InstallAsync(InstallHost.Package(h.Source("1.0.0")));
            await h.ChangeStateAsync(r => r.RemovePending = true);
            return await h.InspectAsync(InstallHost.Package(h.Source("2.0.0")));
        }),
    };

    public static TheoryData<DatabaseKind, string> Refusals()
    {
        var data = new TheoryData<DatabaseKind, string>();
        foreach (var kind in new AllDatabaseKinds())
        {
            foreach (var name in Cases.Keys)
                data.Add(kind, name);
        }
        return data;
    }

    private static TestPackageOptions Extra(TestPackageEntry entry) => new() { ExtraEntries = [entry] };

    private static byte[] Noise(int length)
    {
        var bytes = new byte[length];
        new Random(4711).NextBytes(bytes);
        return bytes;
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task An_inspection_refuses_with_its_code_and_reason_and_leaves_no_folder(DatabaseKind kind, string name)
    {
        var refusal = Cases[name];
        await using var host = await InstallHost.StartAsync(kind, postgres, settings: ("Addons:MaxPackageMiB", "1"));

        var outcome = await refusal.Run(host);

        Assert.Null(outcome.Value);
        Assert.Equal((refusal.Status, refusal.Code, refusal.TextKey), (outcome.Problem!.Status, outcome.Problem.Code, outcome.Problem.Text?.Key));
        Assert.Empty(host.Staged());
        // Only the version a case installed first may exist.
        var row = await host.FindStateAsync();
        var installed = row is null ? null : $"{row.AddonId}/{row.InstalledVersion}";
        Assert.All(host.Tree().Where(p => p != ".staging"), p =>
            Assert.True(installed is not null && (p == row!.AddonId || p == installed || p.StartsWith(installed + "/", StringComparison.Ordinal)), p));
    }
}
