using Snugshelf.Integrations.Requests;

namespace Snugshelf.Integrations.Tests;

/// <summary>
/// The advanced request fields the core packs (decision 4): stored requests of the kinds <c>sonarr</c> and
/// <c>radarr</c> hold exactly this JSON as their overrides.
/// </summary>
public sealed class RequestAdvancedFieldsTests
{
    [Fact]
    public void The_packed_fields_are_the_json_a_backend_validates_and_stores_as_overrides()
    {
        var fields = new RequestAdvancedFields { QualityProfileId = 4, RootFolderPath = "/tv", Tags = [7, 2] };

        Assert.Equal("""{"qualityProfileId":4,"rootFolderPath":"/tv","tags":[7,2]}""", fields.Write());
        Assert.Equal("""{"tags":[]}""", new RequestAdvancedFields { Tags = [] }.Write());
    }

    [Fact]
    public void No_field_is_empty_and_writes_an_empty_object()
    {
        Assert.True(new RequestAdvancedFields().IsEmpty);
        Assert.False(new RequestAdvancedFields { Tags = [] }.IsEmpty);
        Assert.Equal("{}", new RequestAdvancedFields().Write());
    }

    [Fact]
    public void A_stored_value_reads_back_with_unknown_keys_ignored()
    {
        var read = RequestAdvancedFields.Parse("""{"rootFolderPath":"/anime","qualityProfileId":8,"tags":[3],"searchOnAdd":true}""")!;

        Assert.Equal((8, "/anime"), (read.QualityProfileId, read.RootFolderPath));
        Assert.Equal([3], read.Tags!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("{broken")]
    [InlineData("""{"qualityProfileId":"four"}""")]
    public void Unreadable_json_is_null(string? json) => Assert.Null(RequestAdvancedFields.Parse(json));
}
