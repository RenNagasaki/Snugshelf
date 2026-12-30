using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

/// <summary>Instances through the operations: answers, order of the checks, refusals of the host and what is reported.</summary>
public sealed class ArrInstanceOperationTests
{
    private const string Mapped = """{"pathMappings":[{"from":"/movies","to":"/media/movies"}],"removeEntryAfterDelete":false}""";

    private static readonly Guid One = OperationRig.Id(1);

    private readonly OperationRig _rig = new();

    private Task<string> UpdateAsync(string body) => _rig.AdminAsync(ArrOperations.UpdateArrInstance, body, ("id", One));

    private void AddRadarr() => _rig.Host.Add(1, ArrNames.Radarr, "Radarr", "http://one", Mapped);

    private static AddonServiceException Busy(string refused, int? pending = null) => new(AddonServiceCodes.Busy) { RefusedCode = refused, PendingActions = pending };

    [Fact]
    public async Task Create_stores_the_checked_values_and_shows_the_webhook_secret_once()
    {
        var answer = await _rig.AdminAsync(ArrOperations.CreateArrInstance, """
            {"kind":"radarr","name":"  Movies  ","baseUrl":" http://one:7878/radarr/ ","apiKey":" key-1 ",
             "pathMappings":[{"from":"/movies/","to":"/media//movies/"},{"from":"D:\\Films\\","to":"/media/films"}]}
            """);

        Assert.Equal("201 /api/v1/integrations/arr/0193a000-0000-7000-8000-000000000100 " + OperationRig.OneLine("""
            {"instance":{"id":"0193a000-0000-7000-8000-000000000100","kind":"radarr","name":"Movies","baseUrl":"http://one:7878/radarr",
            "pathMappings":[{"from":"/movies","to":"/media/movies"},{"from":"D:\\Films","to":"/media/films"}],"removeEntryAfterDelete":false,
            "hasWebhookSecret":true,"createdAt":"2026-12-30T12:00:00+00:00","targets":[]},"webhookSecret":"secret-1"}
            """), answer);
        var stored = Assert.Single(_rig.Host.Services);
        Assert.Equal(("radarr", """{"pathMappings":[{"from":"/movies","to":"/media/movies"},{"from":"D:\\Films","to":"/media/films"}],"removeEntryAfterDelete":false}""", "key-1"),
            (stored.Kind, stored.SettingsJson, _rig.Host.Keys[stored.Id]));
        Assert.Equal([new ServiceSecretAudit("webhook-secret-issued", OperationRig.Admin)], _rig.Host.Audits);
        Assert.Empty(_rig.Events.Lines);
    }

    [Theory]
    [InlineData("""{}""", "400 arr.kind_invalid")]
    [InlineData("""{"kind":7,"apiKey":"k","name":"A","baseUrl":"http://one"}""", "400 arr.kind_invalid")]
    [InlineData("""{"kind":"sonarr","apiKey":"  "}""", "400 arr.api_key_required")]
    [InlineData("""{"kind":"sonarr","apiKey":"k","name":" ","baseUrl":"nope"}""", "400 arr.name_invalid.length max=200")]
    [InlineData("""{"kind":"sonarr","apiKey":"k","name":"A","baseUrl":"ftp://one","pathMappings":[{"from":"x","to":"y"}]}""", "400 arr.url_invalid")]
    [InlineData("""{"kind":"sonarr","apiKey":"k","name":"A","baseUrl":"http://one?a=b"}""", "400 arr.url_invalid")]
    [InlineData("""{"kind":"sonarr","apiKey":"k","name":"A","baseUrl":"http://user:pw@one"}""", "400 arr.url_invalid")]
    [InlineData("""{"kind":"sonarr","apiKey":"k","name":"A","baseUrl":"http://one","pathMappings":[null]}""", "400 arr.path_mapping_invalid")]
    [InlineData("""{"kind":"sonarr","apiKey":"k","name":"A","baseUrl":"http://one","pathMappings":[{"from":"tv","to":"/media/tv"}]}""", "400 arr.path_mapping_invalid")]
    [InlineData("""{"kind":"sonarr","apiKey":"k","name":"A","baseUrl":"http://one","pathMappings":[{"from":"/tv","to":"/media/../etc"}]}""", "400 arr.path_mapping_invalid")]
    [InlineData("""{"kind":"sonarr","apiKey":"k","name":"A","baseUrl":"http://one","pathMappings":[{"from":"/tv","to":"/a"},{"from":"/tv/","to":"/b"}]}""",
        "400 arr.path_mapping_invalid.admin_duplicate path=/tv")]
    public async Task Create_refuses_the_first_broken_value_and_writes_nothing(string body, string expected)
    {
        Assert.Equal(expected, await _rig.AdminAsync(ArrOperations.CreateArrInstance, body));
        Assert.Empty(_rig.Host.Calls);
    }

    [Theory]
    [InlineData(200, 50, 200, "201")]
    [InlineData(201, 50, 200, "400 arr.name_invalid.length max=200")]
    [InlineData(200, 51, 200, "400 arr.path_mapping_invalid.too_many max=50")]
    [InlineData(200, 50, 201, "400 arr.api_key_required.too_long max=200")]
    public async Task Names_mappings_and_keys_have_a_limit(int name, int mappings, int key, string expected)
    {
        var paths = string.Join(',', Enumerable.Range(0, mappings).Select(i => $$"""{"from":"/m{{i}}","to":"/media/m{{i}}"}"""));

        var answer = await _rig.AdminAsync(ArrOperations.CreateArrInstance,
            $$"""{"kind":"radarr","name":"{{new string('n', name)}}","baseUrl":"http://one","apiKey":"{{new string('k', key)}}","pathMappings":[{{paths}}]}""");

        Assert.Equal(expected, answer.StartsWith("201 ", StringComparison.Ordinal) ? "201" : answer);
    }

    [Fact]
    public async Task Path_mappings_have_a_limit_all_together()
    {
        var answer = await _rig.AdminAsync(ArrOperations.CreateArrInstance,
            $$"""{"kind":"radarr","name":"A","baseUrl":"http://one","apiKey":"k","pathMappings":[{"from":"/{{new string('a', 8000)}}","to":"/media"}]}""");

        Assert.Equal("400 arr.path_mapping_invalid.too_long", answer);
    }

    [Theory]
    [InlineData("cleanup.run_in_progress")]
    [InlineData("arr.instance_busy")]
    public async Task A_service_in_use_refuses_every_change_with_its_own_code(string code)
    {
        AddRadarr();
        _rig.Host.BeforeWrite = () => throw Busy(code);

        Assert.Equal($"409 {code}", await _rig.AdminAsync(ArrOperations.CreateArrInstance, """{"kind":"radarr","name":"A","baseUrl":"http://one","apiKey":"k"}"""));
        Assert.Equal($"409 {code}", await UpdateAsync("""{"name":"Radarr","baseUrl":"http://other"}"""));
        Assert.Equal($"409 {code}", await _rig.AdminAsync(ArrOperations.DeleteArrInstance, null, ("id", One)));
        Assert.Equal(["Create", "Get", "Update", "Delete"], _rig.Host.Calls);
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task Update_keeps_what_the_body_leaves_out_except_the_mappings()
    {
        _rig.Host.Add(1, ArrNames.Radarr, "Radarr", "http://one", """{"pathMappings":[{"from":"/movies","to":"/media/movies"}],"removeEntryAfterDelete":true}""");

        var answer = await UpdateAsync("""{"name":"Films","baseUrl":"http://one","apiKey":" "}""");

        Assert.Equal(OperationRig.OneLine("""
            200 {"id":"0193a000-0000-7000-8000-000000000001","kind":"radarr","name":"Films","baseUrl":"http://one","pathMappings":[],
            "removeEntryAfterDelete":true,"hasWebhookSecret":true,"createdAt":"2026-12-30T12:00:00+00:00","targets":[]}
            """), answer);
        Assert.Equal(ArrFixture.ApiKey, _rig.Host.Keys[One]);
    }

    [Theory]
    [InlineData("""{"name":"Films","baseUrl":"http://one/","apiKey":"new","pathMappings":[{"from":"/movies/","to":"/media/movies"}]}""", false)]
    [InlineData("""{"name":"Radarr","baseUrl":"http://one:7878","pathMappings":[{"from":"/movies","to":"/media/movies"}]}""", true)]
    [InlineData("""{"name":"Radarr","baseUrl":"http://one","pathMappings":[{"from":"/films","to":"/media/movies"}]}""", true)]
    [InlineData("""{"name":"Radarr","baseUrl":"http://one","pathMappings":[{"from":"/movies","to":"/media/movies"}],"removeEntryAfterDelete":true}""", true)]
    public async Task Only_a_change_of_url_mappings_or_entry_removal_reports_the_holdings(string body, bool reported)
    {
        AddRadarr();

        Assert.StartsWith("200 ", await UpdateAsync(body), StringComparison.Ordinal);

        Assert.Equal(reported ? [$"holdings {One}"] : [], _rig.Events.Lines);
    }

    [Theory]
    [InlineData("\"sonarr\"")]
    [InlineData("9")]
    public async Task The_kind_is_fixed(string kind)
    {
        AddRadarr();

        Assert.Equal("400 arr.kind_invalid.fixed", await UpdateAsync($$"""{"kind":{{kind}},"name":" ","baseUrl":""}"""));
        Assert.Equal(["Get"], _rig.Host.Calls);
    }

    [Fact]
    public async Task An_update_after_two_conflicts_keeps_the_change_of_the_other()
    {
        AddRadarr();
        var writes = 0;
        _rig.Host.BeforeWrite = () =>
        {
            if (++writes < 3)
                _rig.Host.Change(One, s => s with { SettingsJson = """{"pathMappings":[],"removeEntryAfterDelete":true}""" });
        };

        var answer = await UpdateAsync("""{"name":"Films","baseUrl":"http://one"}""");

        Assert.Contains("\"name\":\"Films\"", answer, StringComparison.Ordinal);
        Assert.Contains("\"removeEntryAfterDelete\":true", answer, StringComparison.Ordinal);
        Assert.Equal(["Get", "Update", "Get", "Update", "Get", "Update", "ListTargets"], _rig.Host.Calls);
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task Three_conflicts_in_a_row_are_a_conflict()
    {
        AddRadarr();
        _rig.Host.BeforeWrite = () => throw new AddonServiceException(AddonServiceCodes.Conflict);

        Assert.Equal("409 item.conflict", await UpdateAsync("""{"name":"Films","baseUrl":"http://other"}"""));
        Assert.Equal("409 item.conflict", await _rig.AdminAsync(ArrOperations.RenewArrWebhookSecret, null, ("id", One)));
        Assert.Equal("409 item.conflict", await _rig.AdminAsync(ArrOperations.DeleteArrInstance, null, ("id", One)));

        Assert.Equal((3, 3, 3),
            (_rig.Host.Calls.Count(c => c == "Update"), _rig.Host.Calls.Count(c => c == "IssueWebhookSecret"), _rig.Host.Calls.Count(c => c == "Delete")));
        Assert.Empty(_rig.Events.Lines);
        Assert.Empty(_rig.Host.Audits);
    }

    [Fact]
    public async Task A_refusal_the_checks_rule_out_stays_a_failure_of_the_addon()
    {
        AddRadarr();
        _rig.Host.BeforeWrite = () => throw new AddonServiceException(AddonServiceCodes.Invalid);

        var failure = await Assert.ThrowsAsync<AddonServiceException>(() => UpdateAsync("""{"name":"Films","baseUrl":"http://one"}"""));

        Assert.Equal(AddonServiceCodes.Invalid, failure.Code);
    }

    [Fact]
    public async Task Delete_names_the_open_unmonitor_duties_and_answers_without_a_body()
    {
        AddRadarr();
        _rig.Host.BeforeWrite = () => throw Busy(AddonServiceRefusals.ActionsPending, 4);
        Assert.Equal("409 arr.unmonitor_pending.count count=4", await _rig.AdminAsync(ArrOperations.DeleteArrInstance, null, ("id", One)));

        _rig.Host.BeforeWrite = null;
        Assert.Equal("204", await _rig.AdminAsync(ArrOperations.DeleteArrInstance, null, ("id", One)));

        Assert.Empty(_rig.Host.Services);
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task Renewing_the_secret_is_audited_with_the_admin()
    {
        AddRadarr();

        Assert.Equal("""200 {"webhookSecret":"secret-1"}""", await _rig.AdminAsync(ArrOperations.RenewArrWebhookSecret, null, ("id", One)));

        Assert.Equal([new ServiceSecretAudit("webhook-secret-issued", OperationRig.Admin)], _rig.Host.Audits);
    }

    [Theory]
    [InlineData(ArrOperations.GetArrInstance, null)]
    [InlineData(ArrOperations.UpdateArrInstance, "{}")]
    [InlineData(ArrOperations.DeleteArrInstance, null)]
    [InlineData(ArrOperations.TestArrInstance, null)]
    [InlineData(ArrOperations.RenewArrWebhookSecret, null)]
    [InlineData(ArrOperations.CreateArrRequestTarget, "{}")]
    public async Task An_unknown_instance_is_not_found(string operation, string? body) =>
        Assert.Equal("404 arr.not_found", await _rig.AdminAsync(operation, body, ("id", OperationRig.Id(77))));

    [Fact]
    public async Task An_instance_deleted_during_an_update_is_not_found()
    {
        AddRadarr();
        _rig.Host.BeforeWrite = _rig.Host.Services.Clear;

        Assert.Equal("404 arr.not_found", await UpdateAsync("""{"name":"Films","baseUrl":"http://other"}"""));
        Assert.Empty(_rig.Events.Lines);
    }

    [Fact]
    public async Task The_list_is_by_name_and_shows_targets_standard_first_then_the_default()
    {
        var sonarr = _rig.Host.Add(2, ArrNames.Sonarr, "beta", "http://two", """{"pathMappings":[{"from":"/tv","to":"/media/tv"}],"removeEntryAfterDelete":true}""");
        var radarr = _rig.Host.Add(1, ArrNames.Radarr, "Alpha", "http://one", Mapped);
        _rig.Host.AddTarget(11, radarr, "a", """{"qualityProfileId":9,"rootFolderPath":"/movies","minimumAvailability":"released"}""", ServiceRules.Uhd, isDefault: true);
        _rig.Host.AddTarget(12, radarr, "b", """{"qualityProfileId":6,"rootFolderPath":"/movies"}""");
        _rig.Host.AddTarget(13, radarr, "c",
            """{"qualityProfileId":6,"rootFolderPath":"/movies/sub","tags":[3,5],"minimumAvailability":"inCinemas","searchOnAdd":false,"tagRequestsWithUser":true}""", isDefault: true);
        _rig.Host.AddTarget(21, sonarr, "Shows", OperationRig.OneLine("""
            {"qualityProfileId":4,"rootFolderPath":"/tv","tags":[7],"seriesType":"daily","seasonFolders":false,
            "animeQualityProfileId":8,"animeRootFolderPath":"/anime","animeTags":[2],"searchOnAdd":true}
            """));

        var answer = await _rig.AdminAsync(ArrOperations.ListArrInstances);

        Assert.Equal(OperationRig.OneLine("""
            200 [{"id":"0193a000-0000-7000-8000-000000000001","kind":"radarr","name":"Alpha","baseUrl":"http://one","pathMappings":[{"from":"/movies","to":"/media/movies"}],
            "removeEntryAfterDelete":false,"hasWebhookSecret":true,"createdAt":"2026-12-30T12:00:00+00:00","targets":[
            {"id":"0193a000-0000-7000-8000-000000000013","instanceId":"0193a000-0000-7000-8000-000000000001","kind":"radarr","name":"c","is4K":false,"isDefault":true,
            "qualityProfileId":6,"rootFolderPath":"/movies/sub","tags":[3,5],"minimumAvailability":"inCinemas","seriesType":null,"seasonFolders":null,"animeQualityProfileId":null,
            "animeRootFolderPath":null,"animeTags":[],"searchOnAdd":false,"version":0,"warnings":[],"createdAt":"2026-12-30T12:00:00+00:00","tagRequestsWithUser":true},
            {"id":"0193a000-0000-7000-8000-000000000012","instanceId":"0193a000-0000-7000-8000-000000000001","kind":"radarr","name":"b","is4K":false,"isDefault":false,
            "qualityProfileId":6,"rootFolderPath":"/movies","tags":[],"minimumAvailability":null,"seriesType":null,"seasonFolders":null,"animeQualityProfileId":null,
            "animeRootFolderPath":null,"animeTags":[],"searchOnAdd":true,"version":0,"warnings":[],"createdAt":"2026-12-30T12:00:00+00:00","tagRequestsWithUser":false},
            {"id":"0193a000-0000-7000-8000-000000000011","instanceId":"0193a000-0000-7000-8000-000000000001","kind":"radarr","name":"a","is4K":true,"isDefault":true,
            "qualityProfileId":9,"rootFolderPath":"/movies","tags":[],"minimumAvailability":"released","seriesType":null,"seasonFolders":null,"animeQualityProfileId":null,
            "animeRootFolderPath":null,"animeTags":[],"searchOnAdd":true,"version":0,"warnings":[],"createdAt":"2026-12-30T12:00:00+00:00","tagRequestsWithUser":false}]},
            {"id":"0193a000-0000-7000-8000-000000000002","kind":"sonarr","name":"beta","baseUrl":"http://two","pathMappings":[{"from":"/tv","to":"/media/tv"}],
            "removeEntryAfterDelete":true,"hasWebhookSecret":true,"createdAt":"2026-12-30T12:00:00+00:00","targets":[
            {"id":"0193a000-0000-7000-8000-000000000021","instanceId":"0193a000-0000-7000-8000-000000000002","kind":"sonarr","name":"Shows","is4K":false,"isDefault":false,
            "qualityProfileId":4,"rootFolderPath":"/tv","tags":[7],"minimumAvailability":null,"seriesType":"daily","seasonFolders":false,"animeQualityProfileId":8,
            "animeRootFolderPath":"/anime","animeTags":[2],"searchOnAdd":true,"version":0,"warnings":["arr.target_root_outside_libraries"],
            "createdAt":"2026-12-30T12:00:00+00:00","tagRequestsWithUser":false}]}]
            """), answer);
        Assert.Equal(["List", "ListTargets", "ListTargets", "ListLibraries"], _rig.Host.Calls);
    }

    [Fact]
    public async Task Coverage_names_the_instances_of_the_kind_per_library()
    {
        AddRadarr();
        _rig.Host.Add(2, ArrNames.Sonarr, "Sonarr", "http://two", """{"pathMappings":[{"from":"/tv","to":"/media/tv"}],"removeEntryAfterDelete":false}""");
        _rig.Host.Add(3, ArrNames.Sonarr, "Dead", "http://three");

        Assert.Equal(OperationRig.OneLine("""
            200 [{"libraryId":"0193a000-0000-7000-8000-000000000801","kind":"radarr","instanceIds":["0193a000-0000-7000-8000-000000000001"],"complete":true},
            {"libraryId":"0193a000-0000-7000-8000-000000000802","kind":"sonarr","instanceIds":["0193a000-0000-7000-8000-000000000002"],"complete":false},
            {"libraryId":"0193a000-0000-7000-8000-000000000803","kind":null,"instanceIds":[],"complete":true}]
            """), await _rig.AdminAsync(ArrOperations.ListArrLibraryCoverage));
    }
}
