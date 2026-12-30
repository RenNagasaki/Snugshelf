using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Tests;

public sealed class MetadataRecordTests
{
    [Fact]
    public void Original_language_survives_clone_and_the_first_source_wins()
    {
        var first = new MetadataRecord { OriginalLanguage = "ja" };
        var empty = new MetadataRecord();
        empty.FillFrom(first);
        var other = new MetadataRecord { OriginalLanguage = "en" };
        other.FillFrom(first);

        Assert.Equal("ja", first.Clone().OriginalLanguage);
        Assert.Equal("ja", empty.OriginalLanguage);
        Assert.Equal("en", other.OriginalLanguage);
    }
}
