using Snugshelf.Core.Problems;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Registries;

namespace Snugshelf.Integrations.Tests.Arr;

/// <summary>
/// The server text and the body field of a refused request override of the built-in request backend (D173): the field is
/// the <c>createRequest</c> body path of the refused value, the text the site key with its limit.
/// </summary>
public sealed class ArrOverrideRefusalTests
{
    public static TheoryData<string, string, string, int?> Refused => new()
    {
        { """{"qualityProfileId":0}""", "qualityProfileId", "problems.request.invalid.requests_profile", null },
        { """{"rootFolderPath":"   "}""", "rootFolderPath", "problems.request.invalid.requests_root_folder", ArrTargetSettings.MaxRootFolderLength },
        { $$"""{"rootFolderPath":"/{{new string('a', ArrTargetSettings.MaxRootFolderLength)}}"}""", "rootFolderPath", "problems.request.invalid.requests_root_folder", ArrTargetSettings.MaxRootFolderLength },
        { """{"tags":[3,-1]}""", "tags", "problems.request.invalid.requests_tags", ArrTargetValidation.MaxOverrideTags },
        { $$"""{"tags":[{{string.Join(',', Enumerable.Range(1, ArrTargetValidation.MaxOverrideTags + 1))}}]}""", "tags", "problems.request.invalid.requests_tags", ArrTargetValidation.MaxOverrideTags },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_refused_value_names_its_body_field_and_limit(string json, string field, string key, int? max)
    {
        var refusal = ArrTargetValidation.ExplainOverrides(json);

        var text = max is { } limit ? ProblemText.Of(key, ("max", limit)) : ProblemText.Of(key);
        Assert.NotNull(refusal);
        Assert.Equal((key, field), (refusal.Text.Key, refusal.Field?.Name));
        Assert.Equal(text.Arguments?.ToDictionary(), refusal.Text.Arguments?.ToDictionary());
        Assert.Equal(refusal.Text, refusal.Field!.Text);
    }

    [Fact]
    public void Overrides_that_are_no_object_have_a_text_but_no_field()
    {
        Assert.Equal(new BuiltInRefusal(ProblemText.Of("problems.request.invalid.requests_overrides_json")), ArrTargetValidation.ExplainOverrides("[1]"));
    }

    [Fact]
    public void Accepted_overrides_explain_nothing()
    {
        Assert.Null(ArrTargetValidation.ExplainOverrides("""{"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3]}"""));
        Assert.Null(ArrTargetValidation.ExplainOverrides("{}"));
    }
}
