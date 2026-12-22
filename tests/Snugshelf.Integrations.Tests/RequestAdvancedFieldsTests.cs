using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Requests;

namespace Snugshelf.Integrations.Tests;

/// <summary>
/// The advanced request fields the core packs (decision 4): the *arr backend reads exactly this JSON as its overrides, so
/// both write the same text for the same values and read each other's.
/// </summary>
public sealed class RequestAdvancedFieldsTests
{
    [Fact]
    public void The_packed_fields_are_the_json_the_arr_backend_writes_for_its_overrides()
    {
        var fields = new RequestAdvancedFields { QualityProfileId = 4, RootFolderPath = "/tv", Tags = [7, 2] };

        Assert.Equal("""{"qualityProfileId":4,"rootFolderPath":"/tv","tags":[7,2]}""", fields.Write());
        Assert.Equal(new ArrRequestOverrides { QualityProfileId = 4, RootFolderPath = "/tv", Tags = [7, 2] }.Write(), fields.Write());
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
