using System.Text.Json;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Core.Tests;

/// <summary>Verträge der Lösch-Regeln (M4 Welle 0b): Bedingungsbaum, Rangfolgen, Job-Parameter, <c>DeletedFileIds</c> beim Zusammenführen.</summary>
public sealed class CleanupContractsTests
{
    private static CleanupConditionNode Parse(string json) => CleanupConditions.Parse(json);

    [Fact]
    public void A_valid_tree_passes_and_lists_its_fields()
    {
        var tree = Parse("""
            {"group":"and","children":[
              {"field":"addedDaysAgo","op":">","value":90},
              {"group":"or","children":[{"field":"watchedBy","op":"=","value":"allUsers"},{"field":"lastPlayedDaysAgo","op":"never"}]},
              {"field":"genre","op":"notIn","value":["Kids"]}]}
            """);
        Assert.Null(CleanupConditions.Validate(tree));
        Assert.Equal(["addedDaysAgo", "watchedBy", "lastPlayedDaysAgo", "genre"], CleanupConditions.Fields(tree));
        Assert.Contains(CleanupConditions.Fields(tree), CleanupConditionFields.History.Contains);
    }

    [Theory]
    [InlineData("""{"group":"xor","children":[]}""", "group")]
    [InlineData("""{"group":"and","children":[{"field":"nope","op":">","value":1}]}""", "children[0].field")]
    [InlineData("""{"group":"and","children":[{"field":"addedDaysAgo","op":"=","value":1}]}""", "children[0].op")]
    [InlineData("""{"group":"and","children":[{"field":"addedDaysAgo","op":">","value":"x"}]}""", "children[0].value")]
    [InlineData("""{"group":"and","children":[{"field":"addedDaysAgo","op":">","value":-1}]}""", "children[0].value")]
    [InlineData("""{"group":"and","children":[{"field":"watchedBy","op":"=","value":"someone"}]}""", "children[0].value")]
    [InlineData("""{"group":"and","children":[{"field":"lastPlayedDaysAgo","op":"never","value":3}]}""", "children[0].value")]
    [InlineData("""{"group":"and","children":[{"field":"tag","op":"in","value":[]}]}""", "children[0].value")]
    [InlineData("""{"field":"addedDaysAgo","op":">","value":1,"children":[]}""", "")]
    public void Invalid_trees_name_the_path(string json, string path)
    {
        var error = CleanupConditions.Validate(Parse(json));
        Assert.NotNull(error);
        Assert.Equal(path, error.Path);
    }

    [Fact]
    public void Depth_is_limited()
    {
        var leaf = new CleanupConditionNode(Field: "addedDaysAgo", Op: ">", Value: JsonDocument.Parse("1").RootElement);
        var node = leaf;
        for (var i = 0; i < CleanupConditions.MaxDepth; i++)
            node = new CleanupConditionNode(CleanupConditionOps.And, [node]);
        Assert.NotNull(CleanupConditions.Validate(node));
    }

    [Fact]
    public void Empty_or_missing_json_is_an_empty_and_group()
    {
        Assert.Equal(CleanupConditionOps.And, Parse("{}").Group);
        Assert.Empty(Parse("").Children!);
        Assert.Null(CleanupConditions.Validate(Parse("{}")));
    }

    [Fact]
    public void Gentleness_follows_the_documented_order()
    {
        Assert.Equal(CleanupAction.NotifyOnly, CleanupActions.Gentlest([CleanupAction.DeleteFiles, CleanupAction.NotifyOnly, CleanupAction.MoveToTrash]));
        Assert.Equal(CleanupAction.DeleteViaManager, CleanupActions.Gentlest([CleanupAction.DeleteFiles, CleanupAction.DeleteViaManager]));
        Assert.True(CleanupSteps.IsBefore(CleanupStep.FilesDeleted, CleanupStep.Unmonitored));
        Assert.False(CleanupSteps.IsBefore(CleanupStep.Done, CleanupStep.Verified));
    }

    [Fact]
    public void Runs_without_rule_have_one_fixed_target_per_trigger()
    {
        var resume = CleanupRunJobParameters.ForTrigger(CleanupRunTrigger.Resume);
        var unmonitor = CleanupRunJobParameters.ForTrigger(CleanupRunTrigger.UnmonitorOnly);
        Assert.Equal(JobTargetTypes.CleanupTrigger, resume.TargetType);
        Assert.NotEqual(resume.TargetId, unmonitor.TargetId);
        Assert.Contains("\"trigger\":\"UnmonitorOnly\"", unmonitor.Parameters, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => CleanupRunJobParameters.ForTrigger(CleanupRunTrigger.Schedule));
        Assert.Contains(JobKinds.CleanupRun, JobKinds.OnePerTarget);
        Assert.Contains(JobKinds.CleanupRun, JobKinds.RunExclusive);
    }

    [Fact]
    public void Deleted_file_ids_are_united_even_into_a_full_scan()
    {
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7();
        var full = new ScanJobParameters();
        var partial = new ScanJobParameters(["/m/a"], ScanTriggers.Cleanup, [a]);
        var merged = ScanJobParameters.Merge(full, partial);
        Assert.Null(merged.Folders);
        Assert.Equal([a], merged.DeletedFileIds);
        var both = ScanJobParameters.Merge(partial, new ScanJobParameters(["/m/b"], ScanTriggers.Cleanup, [b, a]));
        Assert.Equal(["/m/a", "/m/b"], both.Folders);
        Assert.Equal([a, b], both.DeletedFileIds);
        Assert.Null(ScanJobParameters.Merge(full, new ScanJobParameters(["/x"])).DeletedFileIds);
    }

    [Fact]
    public void Files_deleted_round_trips()
    {
        var file = new CleanupDeletedFile(Guid.CreateVersion7(), "/m/a.mkv", 42, "7", Guid.CreateVersion7(), "3");
        Assert.Equal([file], CleanupFiles.Read(CleanupFiles.Write([file])));
        Assert.Empty(CleanupFiles.Read("[]"));
        Assert.Contains(CleanupErrors.RunDiscarded, CleanupErrors.All);
        Assert.Contains(CleanupDryRunReasons.NoLibrary, CleanupErrors.All);
    }

    [Theory]
    [InlineData("arrFileId")]
    [InlineData("INSTANCEID")]
    [InlineData("ArrEntryId")]
    public void Files_deleted_with_a_key_name_of_an_older_version_are_legacy(string name)
    {
        var id = Guid.CreateVersion7();
        var json = $$"""[{"mediaFileId":"{{id}}","path":"/m/a.mkv","size":42},{"mediaFileId":"{{id}}","path":"/m/b.mkv","size":7,"{{name}}":5}]""";

        var files = CleanupFiles.Read(json);

        Assert.Equal([(false, (string?)null), (true, null)], files.Select(f => (f.LegacyKeys, f.FileKey)));
        Assert.Equal(["/m/a.mkv", "/m/b.mkv"], files.Select(f => f.Path));
    }

    [Fact]
    public void Files_deleted_fit_the_column_up_to_its_length()
    {
        var empty = CleanupFiles.Write([new CleanupDeletedFile(Guid.Empty, "", 1)]).Length;
        var fitting = new CleanupDeletedFile(Guid.Empty, new string('p', CleanupCandidate.MaxFilesDeletedLength - empty), 1);

        Assert.True(CleanupFiles.Fits([fitting]));
        Assert.False(CleanupFiles.Fits([fitting with { Path = fitting.Path + "p" }]));
    }
}
