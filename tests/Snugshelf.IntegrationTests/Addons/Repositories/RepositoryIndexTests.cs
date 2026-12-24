using System.Text;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Tests.Addons.Packages;

namespace Snugshelf.IntegrationTests.Addons.Repositories;

/// <summary>The schema of ADDONS.md 7.2 as <see cref="AddonRepositoryIndex.Parse"/> validates it (no host needed).</summary>
public sealed class RepositoryIndexTests
{
    private static readonly string KeyA = TestPackages.PublicKey(TestPackages.Key(1));

    private const string Entry =
        """{ "id": "org.example.books", "version": "1.4.0", "contract": ">=1.2 <2", "url": "https://example.org/b.snugaddon", "sha256": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "size": 10 }""";

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    public static TheoryData<string, string> InvalidIndexes => new()
    {
        { "not json", "{" },
        { "not an object", "[]" },
        { "name missing", """{ "addons": [] }""" },
        { "name empty", """{ "name": "", "addons": [] }""" },
        { "name too long", $$"""{ "name": "{{new string('n', 201)}}", "addons": [] }""" },
        { "addons missing", """{ "name": "R" }""" },
        { "addons not an array", """{ "name": "R", "addons": {} }""" },
        { "publisherKeys not an array", """{ "name": "R", "publisherKeys": {}, "addons": [] }""" },
        { "key not ed25519", """{ "name": "R", "publisherKeys": [ { "id": "k", "ed25519": "MCowBQYDK2VwAyEA" } ], "addons": [] }""" },
        { "key id twice", $$"""{ "name": "R", "publisherKeys": [ { "id": "k", "ed25519": "{{KeyA}}" }, { "id": "k", "ed25519": "{{KeyA}}" } ], "addons": [] }""" },
        { "entry id invalid", """{ "name": "R", "addons": [ { "id": "Books", "version": "1.0.0", "contract": ">=1.0", "url": "https://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 1 } ] }""" },
        { "entry version invalid", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "one", "contract": ">=1.0", "url": "https://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 1 } ] }""" },
        { "entry contract invalid", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "1.0.0", "contract": "1.x", "url": "https://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 1 } ] }""" },
        { "entry minServerVersion invalid", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "1.0.0", "contract": ">=1.0", "minServerVersion": "soon", "url": "https://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 1 } ] }""" },
        { "entry url http", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "1.0.0", "contract": ">=1.0", "url": "http://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 1 } ] }""" },
        { "entry sha256 short", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "1.0.0", "contract": ">=1.0", "url": "https://e.org/a", "sha256": "00", "size": 1 } ] }""" },
        { "entry sha256 not hex", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "1.0.0", "contract": ">=1.0", "url": "https://e.org/a", "sha256": "000000000000000000000000000000000000000000000000000000000000000g", "size": 1 } ] }""" },
        { "entry size zero", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "1.0.0", "contract": ">=1.0", "url": "https://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 0 } ] }""" },
        { "entry size missing", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "1.0.0", "contract": ">=1.0", "url": "https://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000" } ] }""" },
        { "entry signatureKey unknown", """{ "name": "R", "addons": [ { "id": "org.e.a", "version": "1.0.0", "contract": ">=1.0", "url": "https://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 1, "signatureKey": "k" } ] }""" },
        { "entry twice", $$"""{ "name": "R", "addons": [ {{Entry}}, {{Entry.Replace("1.4.0", "1.4.0+build", StringComparison.Ordinal)}} ] }""" },
        { "entry id not a string", """{ "name": "R", "addons": [ { "id": 5, "version": "1.0.0", "contract": ">=1.0", "url": "https://e.org/a", "sha256": "0000000000000000000000000000000000000000000000000000000000000000", "size": 1 } ] }""" },
    };

    [Theory]
    [MemberData(nameof(InvalidIndexes))]
    public void An_index_breaking_the_schema_is_refused(string name, string json)
    {
        var refused = Record.Exception(() => AddonRepositoryIndex.Parse(Json(json)));

        Assert.True(refused is AddonRepositoryIndexException, $"{name}: {refused?.GetType().Name ?? "accepted"}");
    }

    [Fact]
    public void A_valid_index_reads_name_keys_and_entries_with_the_hash_in_lowercase()
    {
        var json = $$"""
            { "name": "Example addons", "publisherKeys": [ { "id": "example-2026", "ed25519": "{{KeyA}}" } ],
              "addons": [ { "id": "org.example.books", "version": "1.4.0", "contract": ">=1.2 <2", "minServerVersion": "0.1.0",
                            "url": "https://example.org/b.snugaddon", "sha256": "{{new string('A', 64)}}", "size": 1840211, "signatureKey": "example-2026" } ] }
            """;

        var index = AddonRepositoryIndex.Parse(Json(json));

        var entry = Assert.Single(index.Addons);
        Assert.Equal(("Example addons", "example-2026", TestPackages.TrustedKey(TestPackages.Key(1)).Fingerprint),
            (index.Name, Assert.Single(index.PublisherKeys).Id, index.KeyOf(entry)!.Fingerprint));
        Assert.Equal(("org.example.books", "1.4.0", ">=1.2 <2", "0.1.0", "https://example.org/b.snugaddon", new string('a', 64), 1840211L),
            (entry.Id, entry.Version, entry.Contract, entry.MinServerVersion, entry.Url.AbsoluteUri, entry.Sha256, entry.Size));
    }

    [Fact]
    public void An_index_without_publisher_keys_is_valid()
    {
        var index = AddonRepositoryIndex.Parse(Json($$"""{ "name": "R", "addons": [ {{Entry}} ] }"""));

        Assert.Equal((0, 1), (index.PublisherKeys.Count, index.Addons.Count));
    }

    [Theory]
    [InlineData(">=1.0 <2", null, null)]
    [InlineData(">=1.7 <2", null, "contract")]
    [InlineData(">=1.0 <1.6", null, "contract")]
    [InlineData(">=1.0 <2", "0.0.1", null)]
    [InlineData(">=1.0 <2", "999.0.0", "server_version")]
    public void Compatibility_checks_the_contract_range_and_minServerVersion(string contract, string? minServerVersion, string? reason)
    {
        var entry = new AddonIndexEntry("org.e.a", "1.0.0", default, contract, minServerVersion, new Uri("https://e.org/a"), new string('0', 64), 1, null);

        Assert.Equal(reason, AddonEntryCompatibility.Check(entry, "1.6.0", "0.1.0"));
    }
}
