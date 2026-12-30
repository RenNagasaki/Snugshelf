using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Abstractions.Tests.Providers;

/// <summary>The name rules and records of metadata and catalogue providers (contract 1.4.0, D169).</summary>
public sealed class ProviderContractTests
{
    [Theory]
    [InlineData("tmdb", true)]
    [InlineData("a.b-c", true)]
    [InlineData("0db", true)]
    [InlineData("Tmdb", false)]
    [InlineData(".tmdb", false)]
    [InlineData("-tmdb", false)]
    [InlineData("tm:db", false)]
    [InlineData("tm_db", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Provider_ids_are_short_lower_case_names_with_dots_and_dashes(string? id, bool valid) =>
        Assert.Equal(valid, ProviderRules.IsValidId(id));

    [Fact]
    public void Lengths_end_at_32_for_ids_and_names_and_64_for_keys()
    {
        var id = "a" + new string('b', 31);
        var key = "a" + new string('b', 63);

        Assert.Equal(
            (true, false, true, false, true, false),
            (ProviderRules.IsValidId(id), ProviderRules.IsValidId(id + "b"), ProviderRules.IsValidKey(key), ProviderRules.IsValidKey(key + "b"),
                ProviderRules.IsValidName(id), ProviderRules.IsValidName(id + "b")));
    }

    [Theory]
    [InlineData("new-books", true)]
    [InlineData("now-playing.movie", true)]
    [InlineData("New_Books", false)]
    [InlineData("new books", false)]
    public void List_and_label_keys_allow_dots_up_to_64_characters(string key, bool valid) =>
        Assert.Equal(valid, ProviderRules.IsValidKey(key));

    [Theory]
    [InlineData("aired", true)]
    [InlineData("dvd-2", true)]
    [InlineData("my.aired", false)]
    [InlineData("Aired", false)]
    public void Ordering_and_size_names_have_no_dot_so_the_provider_is_everything_before_the_last_one(string name, bool valid) =>
        Assert.Equal(valid, ProviderRules.IsValidName(name));

    [Fact]
    public void Image_keys_are_one_path_segment_of_at_most_200_characters()
    {
        Assert.True(ProviderRules.IsValidImageKey("p1.png"));
        Assert.True(ProviderRules.IsValidImageKey(new string('k', 200)));
        Assert.False(ProviderRules.IsValidImageKey(new string('k', 201)));
        Assert.False(ProviderRules.IsValidImageKey("a/b.png"));
        Assert.False(ProviderRules.IsValidImageKey("a:b"));
        Assert.True(ProviderRules.IsValidExternalId("a:b"));
    }

    [Fact]
    public void An_image_names_exactly_one_source()
    {
        var local = Path.Combine(Path.GetTempPath(), "poster.jpg");

        Assert.Equal((local, null, null), Sources(new MetadataImage(MetadataImageKinds.Poster, localPath: local)));
        Assert.Equal((null, "p1.png", null), Sources(new MetadataImage(MetadataImageKinds.Poster, key: "p1.png")));
        Assert.Equal((null, null, "https://example.org/a.jpg"), Sources(new MetadataImage(MetadataImageKinds.Poster, url: new Uri("https://example.org/a.jpg"))));
        Assert.Throws<ArgumentException>(() => new MetadataImage(MetadataImageKinds.Poster));
        Assert.Throws<ArgumentException>(() => new MetadataImage(MetadataImageKinds.Poster, key: "p1.png", url: new Uri("https://example.org/a.jpg")));
        Assert.Throws<ArgumentException>(() => new MetadataImage(MetadataImageKinds.Poster, localPath: "poster.jpg"));
        Assert.Throws<ArgumentException>(() => new MetadataImage(MetadataImageKinds.Poster, key: "a/b.png"));
        Assert.Throws<ArgumentException>(() => new MetadataImage(MetadataImageKinds.Poster, url: new Uri("ftp://example.org/a.jpg")));
        Assert.Throws<ArgumentException>(() => new MetadataImage("", key: "p1.png"));

        static (string?, string?, string?) Sources(MetadataImage image) => (image.LocalPath, image.Key, image.Url?.ToString());
    }

    [Fact]
    public void A_provider_with_only_the_required_members_has_the_documented_defaults()
    {
        IMetadataProvider provider = new MinimalProvider();

        Assert.Equal(
            (true, 0, 0, false, true, true, false),
            (provider.IsActive, provider.IdentityKeys.Count, provider.Orderings.Count, provider.SupportsSearch, provider.Images is null,
                provider.IsValidId("x", "a:b"), provider.IsValidId("x", "a b")));
    }

    [Fact]
    public void Images_of_contract_1_8_name_no_photo_size()
    {
        IProviderImages images = new OldImages();

        Assert.Null(images.PhotoSize);
    }

    [Fact]
    public async Task A_provider_without_file_members_reads_no_files_owns_its_keys_and_has_no_season_from_files()
    {
        IMetadataProvider provider = new MinimalProvider();
        var query = new MetadataQuery { Kind = "season", Title = "Season 1", Language = "en-US", RatingCountry = "US", Folders = ["/media/show"] };

        var season = await provider.GetSeasonFromFilesAsync(query, 1, TestContext.Current.CancellationToken);

        Assert.Equal((false, (string?)null, (MetadataResult?)null), (provider.ReadsFiles, provider.KeyOwner, season));
    }

    [Fact]
    public void A_library_type_of_contract_1_3_without_default_providers_names_none()
    {
        ILibraryType type = new OldType();

        Assert.Empty(type.DefaultMetadataProviders);
    }

    private sealed class MinimalProvider : IMetadataProvider
    {
        public IReadOnlyList<string> Kinds { get; } = ["movie"];

        public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataMatch?>(null);

        public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataResult?>(null);
    }

    private sealed class OldImages : IProviderImages
    {
        public IReadOnlyList<string> Sizes { get; } = ["small", "large"];

        public Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }

    private sealed class OldType : ILibraryType
    {
        public string Name => "old";

        public IReadOnlyList<KindDescriptor> Kinds { get; } = [];

        public bool HasFolders => true;

        public bool HasItems => false;

        public ParsedPath? ParsePath(string relativePath) => null;

        public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

        public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

        public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => null;

        public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
    }
}
