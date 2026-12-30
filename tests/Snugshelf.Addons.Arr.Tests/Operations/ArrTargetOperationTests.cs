using System.Net;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>Request targets through the operations: live checks against the fixtures, their order, conflicts and what is reported.</summary>
public sealed class ArrTargetOperationTests
{
    private const string Valid = """{"name":"HD","qualityProfileId":6,"rootFolderPath":"/movies"}""";

    private const string ValidChange = """{"name":"HD","qualityProfileId":6,"rootFolderPath":"/movies","version":0}""";

    private static readonly Guid One = OperationRig.Id(1);

    private static readonly Guid Two = OperationRig.Id(2);

    private readonly OperationRig _rig = new();

    private readonly ServiceRecord _radarr;

    private readonly ServiceRecord _sonarr;

    public ArrTargetOperationTests()
    {
        _radarr = _rig.Host.Add(1, ArrNames.Radarr, "Radarr", "http://one", """{"pathMappings":[{"from":"/movies","to":"/media/movies"}],"removeEntryAfterDelete":false}""");
        _sonarr = _rig.Host.Add(2, ArrNames.Sonarr, "Sonarr", "http://two", """{"pathMappings":[{"from":"/tv","to":"/media/tv"}],"removeEntryAfterDelete":false}""");
    }

    private Task<string> CreateAsync(string body, Guid? instance = null) => _rig.AdminAsync(ArrOperations.CreateArrRequestTarget, body, ("id", instance ?? One));

    private Task<string> UpdateAsync(string body, int target = 11) => _rig.AdminAsync(ArrOperations.UpdateArrRequestTarget, body, ("targetId", OperationRig.Id(target)));

    private Task<string> DeleteAsync(int target) => _rig.AdminAsync(ArrOperations.DeleteArrRequestTarget, null, ("targetId", OperationRig.Id(target)));

    private void AddTarget(int number = 11, string name = "HD") => _rig.Host.AddTarget(number, _radarr, name, """{"qualityProfileId":6,"rootFolderPath":"/movies"}""");

    [Fact]
    public async Task A_new_target_takes_the_defaults_of_its_kind_and_the_root_as_the_instance_spells_it()
    {
        var answer = await CreateAsync("""{"name":" HD ","is4K":true,"isDefault":true,"qualityProfileId":6,"rootFolderPath":"/movies/","tags":[5,3,5]}""");

        Assert.Equal("201 /api/v1/integrations/arr/targets/0193a000-0000-7000-8000-000000000100 " + OperationRig.OneLine("""
            {"id":"0193a000-0000-7000-8000-000000000100","instanceId":"0193a000-0000-7000-8000-000000000001","kind":"radarr","name":"HD","is4K":true,"isDefault":true,
            "qualityProfileId":6,"rootFolderPath":"/movies","tags":[3,5],"minimumAvailability":"released","seriesType":null,"seasonFolders":null,"animeQualityProfileId":null,
            "animeRootFolderPath":null,"animeTags":[],"searchOnAdd":true,"version":0,"warnings":[],"createdAt":"2026-12-30T12:00:00+00:00","tagRequestsWithUser":false}
            """), answer);
        var stored = Assert.Single(_rig.Host.Targets);
        Assert.Equal(("movie", "uhd", true,
                """{"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3,5],"minimumAvailability":"released","animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}"""),
            (stored.ContentKind, stored.Quality, stored.IsDefault, stored.SettingsJson));
        Assert.Equal([$"holdings {One}"], _rig.Events.Lines);
        Assert.Equal(["one GET /api/v3/qualityprofile", "one GET /api/v3/rootfolder", "one GET /api/v3/tag"], _rig.Arr.Requests);
        Assert.Equal(["Get", "ListTargets", "ReadSecret", "CreateTarget", "ListLibraries"], _rig.Host.Calls);
    }

    [Fact]
    public async Task A_series_target_keeps_its_anime_fields_and_warns_about_a_root_outside_the_libraries()
    {
        var answer = await CreateAsync("""{"name":"HD","qualityProfileId":4,"rootFolderPath":"/tv","animeQualityProfileId":8,"animeRootFolderPath":"/anime","animeTags":[2]}""", Two);

        Assert.Contains(OperationRig.OneLine("""
            "is4K":false,"isDefault":false,"qualityProfileId":4,"rootFolderPath":"/tv","tags":[],"minimumAvailability":null,"seriesType":"standard","seasonFolders":true,
            "animeQualityProfileId":8,"animeRootFolderPath":"/anime","animeTags":[2],"searchOnAdd":true,"version":0,"warnings":["arr.target_root_outside_libraries"]
            """), answer, StringComparison.Ordinal);
        Assert.Equal("series", Assert.Single(_rig.Host.Targets).ContentKind);
    }

    [Theory]
    [InlineData("""{"name":" ","seriesType":"anime"}""", "400 arr.target_name_invalid.length max=200")]
    [InlineData("""{"name":"HD","seriesType":"anime"}""", "400 arr.target_field_invalid.series_fields")]
    [InlineData("""{"name":"HD","minimumAvailability":9}""", "400 arr.target_field_invalid.unknown_value")]
    [InlineData("""{"name":"HD","rootFolderPath":"/movies"}""", "400 arr.target_profile_invalid.required")]
    [InlineData("""{"name":"HD","qualityProfileId":6}""", "400 arr.target_root_invalid.required max=2048")]
    [InlineData("""{"name":"HD","qualityProfileId":99,"rootFolderPath":"/nope"}""", "400 arr.target_name_taken")]
    public async Task Everything_that_needs_no_instance_is_refused_first(string body, string expected)
    {
        AddTarget();

        Assert.Equal(expected, await CreateAsync(body));
        Assert.Empty(_rig.Arr.Requests);
        Assert.Empty(_rig.Events.Lines);
    }

    [Theory]
    [InlineData("""{"name":"S","qualityProfileId":4,"rootFolderPath":"/tv","minimumAvailability":"announced"}""", "400 arr.target_field_invalid.movie_fields")]
    [InlineData("""{"name":"S","qualityProfileId":99,"rootFolderPath":"/nope","tags":[42]}""", "400 arr.target_profile_invalid")]
    [InlineData("""{"name":"S","qualityProfileId":4,"rootFolderPath":"/tv","animeQualityProfileId":99}""", "400 arr.target_profile_invalid")]
    [InlineData("""{"name":"S","qualityProfileId":4,"rootFolderPath":"/nope","tags":[42]}""", "400 arr.target_root_invalid")]
    [InlineData("""{"name":"S","qualityProfileId":4,"rootFolderPath":"/tv","animeRootFolderPath":"/nope"}""", "400 arr.target_root_invalid")]
    [InlineData("""{"name":"S","qualityProfileId":4,"rootFolderPath":"/tv","tags":[2,42]}""", "400 arr.target_tag_invalid")]
    [InlineData("""{"name":"S","qualityProfileId":4,"rootFolderPath":"/tv","animeTags":[3]}""", "400 arr.target_tag_invalid")]
    public async Task A_value_that_does_not_fit_the_instance_is_refused(string body, string expected)
    {
        Assert.Equal(expected, await CreateAsync(body, Two));
        Assert.Empty(_rig.Host.Targets);
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task An_instance_that_cannot_be_asked_is_a_bad_gateway()
    {
        _rig.Arr.On("one GET /api/v3/tag", status: HttpStatusCode.Unauthorized);
        Assert.Equal("502 arr.unauthorized", await CreateAsync(Valid));

        _rig.Arr.On("one GET /api/v3/tag", "<html>");
        Assert.Equal("502 arr.bad_response", await CreateAsync(Valid));

        _rig.Host.Keys[One] = null;
        Assert.Equal("502 arr.api_key_unreadable", await CreateAsync(Valid));

        Assert.Empty(_rig.Host.Targets);
        Assert.Empty(_rig.Events.Lines);
    }

    [Theory]
    [InlineData(AddonServiceCodes.Invalid, AddonServiceRefusals.TargetNameTaken, "400 arr.target_name_taken")]
    [InlineData(AddonServiceCodes.Conflict, AddonServiceRefusals.TargetDefaultConflict, "409 arr.target_conflict")]
    [InlineData(AddonServiceCodes.Conflict, null, "409 item.conflict")]
    public async Task A_parallel_save_that_won_refuses_this_one_without_another_try(string code, string? refused, string expected)
    {
        AddTarget(name: "Other");
        _rig.Host.BeforeWrite = () => throw new AddonServiceException(code) { RefusedCode = refused };

        Assert.Equal(expected, await CreateAsync(Valid));
        Assert.Equal(expected, await UpdateAsync(ValidChange));

        Assert.Equal((1, 1), (_rig.Host.Calls.Count(c => c == "CreateTarget"), _rig.Host.Calls.Count(c => c == "UpdateTarget")));
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task An_update_replaces_the_whole_target()
    {
        _rig.Host.AddTarget(11, _radarr, "HD",
            """{"qualityProfileId":6,"rootFolderPath":"/movies","tags":[3],"minimumAvailability":"announced","searchOnAdd":false,"tagRequestsWithUser":true}""",
            ServiceRules.Uhd, isDefault: true);

        var answer = await UpdateAsync("""{"name":"HD","qualityProfileId":9,"rootFolderPath":"/movies","version":0}""");

        Assert.Equal(OperationRig.OneLine("""
            200 {"id":"0193a000-0000-7000-8000-000000000011","instanceId":"0193a000-0000-7000-8000-000000000001","kind":"radarr","name":"HD","is4K":false,"isDefault":false,
            "qualityProfileId":9,"rootFolderPath":"/movies","tags":[],"minimumAvailability":"released","seriesType":null,"seasonFolders":null,"animeQualityProfileId":null,
            "animeRootFolderPath":null,"animeTags":[],"searchOnAdd":true,"version":1,"warnings":[],"createdAt":"2026-12-30T12:00:00+00:00","tagRequestsWithUser":false}
            """), answer);
        Assert.Equal([$"holdings {One}"], _rig.Events.Lines);
    }

    [Fact]
    public async Task An_update_needs_the_current_version_before_anything_else_is_checked()
    {
        AddTarget();
        AddTarget(12, "4K");

        Assert.Equal("400 arr.target_field_invalid.version_required", await UpdateAsync("""{"name":" "}"""));
        Assert.Equal("409 item.conflict", await UpdateAsync("""{"name":" ","version":7}"""));
        Assert.Equal("400 arr.target_name_taken", await UpdateAsync("""{"name":"4K","qualityProfileId":99,"rootFolderPath":"/nope","version":0}"""));
        Assert.Empty(_rig.Arr.Requests);
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task A_target_of_an_unknown_service_is_not_found()
    {
        _rig.Host.AddTarget(31, _radarr with { Id = OperationRig.Id(66) }, "Foreign", "{}");

        Assert.Equal("404 arr.target_not_found", await UpdateAsync(ValidChange, 31));
        Assert.Equal("404 arr.target_not_found", await DeleteAsync(31));
        Assert.Equal(["Foreign"], _rig.Host.Targets.Select(t => t.Name));
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task A_target_that_goes_during_the_call_is_not_found()
    {
        AddTarget();
        _rig.Host.BeforeWrite = _rig.Host.Targets.Clear;

        Assert.Equal("404 arr.target_not_found", await UpdateAsync(ValidChange));
        AddTarget();
        Assert.Equal("404 arr.target_not_found", await DeleteAsync(11));
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task Deleting_a_target_finds_it_in_any_instance_and_reports_the_holdings()
    {
        AddTarget();
        _rig.Host.AddTarget(21, _sonarr, "Shows", "{}");

        Assert.Equal("204", await DeleteAsync(21));

        Assert.Equal(["HD"], _rig.Host.Targets.Select(t => t.Name));
        Assert.Equal([$"holdings {Two}"], _rig.Events.Lines);
    }

    [Fact]
    public async Task The_api_key_is_in_no_answer_and_no_log_line()
    {
        _rig.Arr.On("one GET /api/v3/tag", $$"""[{"errorMessage":"key {{ArrFixture.ApiKey}} is wrong"}]""", status: HttpStatusCode.BadRequest);
        string[] answers =
        [
            await CreateAsync(Valid),
            await _rig.AdminAsync(ArrOperations.TestArrInstance, null, ("id", One)),
            await _rig.AdminAsync(ArrOperations.GetArrInstance, null, ("id", One)),
        ];

        Assert.Equal("502 arr.bad_response", answers[0]);
        Assert.Contains("key *** is wrong", answers[1], StringComparison.Ordinal);
        Assert.All(answers.Concat(_rig.Log), text => Assert.DoesNotContain(ArrFixture.ApiKey, text, StringComparison.Ordinal));
    }
}
