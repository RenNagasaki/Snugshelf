using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Sonarr and Radarr are the addon <c>snugshelf.arr</c>: in <c>src</c> their names and the word "arr" of the *arr codes, types
/// and stored values appear in identifiers and string literals of C# files and in JSON files only in the files below, each for
/// the reason of its group (<see cref="NameMentions"/>). A new file needs a decision which group it belongs to, never just a line.
/// </summary>
public sealed partial class ManagerMentions
{
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["the addon"] = ["src/Snugshelf.Addons.Arr/"],
        ["the host operations with schemas, codes and registration"] =
        [
            "src/Snugshelf.Server/Api/Arr/",
            "src/Snugshelf.Server/SnugshelfHost.cs",
        ],
        ["arrKind of a library, from its content kind"] = ["src/Snugshelf.Server/Libraries/LibraryService.cs"],
        ["the rule vocabulary deleteViaArr and inArrMonitored with its evaluation and audit names"] =
        [
            "src/Snugshelf.Cleanup/Rules/CleanupMatcher.cs",
            "src/Snugshelf.Cleanup/Rules/CleanupSnapshots.cs",
            "src/Snugshelf.Core/Cleanup/CleanupConditions.cs",
            "src/Snugshelf.Core/Cleanup/CleanupVocabulary.cs",
            "src/Snugshelf.Core/Entities/Cleanup.cs",
        ],
        ["the codes cleanup.arr_*, cleanup.rule.arr_* and arr.instance_busy and the stored keys of a deletion"] =
        [
            "src/Snugshelf.Cleanup/Actions/DeleteViaManager/",
            "src/Snugshelf.Cleanup/Rules/CleanupEvaluator.cs",
            "src/Snugshelf.Cleanup/Rules/ManagerDependentRules.cs",
            "src/Snugshelf.Cleanup/Rules/ManagerOwnership.cs",
            "src/Snugshelf.Cleanup/Runs/CleanupStepLoop.cs",
            "src/Snugshelf.Core/Cleanup/CleanupContracts.cs",
            "src/Snugshelf.Core/Cleanup/ServiceChangeCodes.cs",
            "src/Snugshelf.Data/Cleanup/CleanupCandidates.cs",
            "src/Snugshelf.Data/Cleanup/CleanupFileRemovals.cs",
        ],
        ["the one-time ownership check with its marker ArrOwnershipCheckedAt"] =
        [
            "src/Snugshelf.Cleanup/CleanupModule.cs",
            "src/Snugshelf.Cleanup/Runs/ArrOwnershipUpgradeStep.cs",
            "src/Snugshelf.Core/Entities/ServerSettings.cs",
        ],
        ["the timer arr-library-sync"] =
        [
            "src/Snugshelf.Integrations/IntegrationsModule.cs",
            "src/Snugshelf.Integrations/Sync/ArrLibrarySyncOptions.cs",
            "src/Snugshelf.Integrations/Sync/HoldingsSync.cs",
        ],
        ["the API record ArrOption of the request options"] =
        [
            "src/Snugshelf.Core/Requests/RequestContracts.cs",
            "src/Snugshelf.Integrations/Requests/RequestViews.cs",
        ],
        ["the failure codes of stored requests"] =
        [
            "src/Snugshelf.Core/Requests/RequestErrors.cs",
            "src/Snugshelf.Integrations/Sync/RequestSync.cs",
        ],
        ["the old audit kind"] = ["src/Snugshelf.Core/Security/ISecurityAudit.cs"],
        ["the Data Protection purpose of stored service secrets"] = ["src/Snugshelf.Data/Integrations/ServiceSecretProtection.cs"],
        ["the core texts of the codes"] =
        [
            "src/Snugshelf.Server/Localization/Texts/de/problems.cleanup.json",
            "src/Snugshelf.Server/Localization/Texts/de/problems.requests.json",
            "src/Snugshelf.Server/Localization/Texts/en/problems.cleanup.json",
            "src/Snugshelf.Server/Localization/Texts/en/problems.requests.json",
        ],
        ["OpenAPI descriptions of other operations"] =
        [
            "src/Snugshelf.Server/Api/CleanupRuleEndpoints.cs",
            "src/Snugshelf.Server/Api/DiscoverEndpoints.cs",
            "src/Snugshelf.Server/Api/RequestEndpoints.cs",
        ],
        ["migrations"] =
        [
            "src/Snugshelf.Data.Postgres/Migrations/",
            "src/Snugshelf.Data.Sqlite/Migrations/",
        ],
    };

    [Fact]
    public void Only_the_listed_files_name_arr_and_every_entry_is_needed() => NameMentions.AssertOnlyIn(Name(), Allowed);

    [Theory]
    [InlineData("src/Snugshelf.Integrations/Arr/ArrClient.cs", "public sealed class ArrClient(IArrApi api);")]
    [InlineData("src/Snugshelf.Integrations/Requests/RequestService.cs", "if (service.Kind == \"radarr\") return;")]
    [InlineData("src/Snugshelf.Server/Addons/Registries/ContractServices.cs", "const string Owner = \"snugshelf.arr\";")]
    [InlineData("src/Snugshelf.Server/Localization/Texts/en/labels.json", "\"labels.service\": \"Sonarr\"")]
    public void A_mention_in_any_other_file_is_a_violation(string file, string line)
    {
        var mentions = NameMentions.Lines(Name(), file, "\n" + line).Select(l => (file, l)).ToList();

        Assert.Equal([$"not listed: {file}:2"], NameMentions.Violations(mentions, Allowed).Where(v => v.StartsWith("not listed", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_scan_reports_names_types_codes_and_stored_values_and_no_other_word()
    {
        const string Sample = """
            var a = "sonarr"; // sonarr
            // Sonarr, Radarr, *arr
            var b = RadarrKind; var c = "http://my-radarr:7878";
            services.AddSingleton<IArrClient>();
            const string D = "snugshelf.arr";
            var e = "arr.not_found"; var f = "arr_entry_gone";
            var g = "deleteViaArr"; library.ArrKind = null;
            log.Warning("The *arr instance is gone.");
            var h = "RADARR_URL"; var i = _arr;
            var j = new Array[3]; var k = items.ToArray(); var l = "arrival"; var m = Arrange();
            var n = barrier + carry + narrow + warranty + "array" + ARRAY; // arr
            """;

        Assert.Equal([1, 3, 4, 5, 6, 7, 8, 9], NameMentions.Lines(Name(), "a.cs", Sample));
        Assert.Equal([2, 3], NameMentions.Lines(Name(), "a.json", "{\n\"a\": \"Sonarr\",\n\"problems.arr.x\": \"\",\n\"c\": \"arrival\"\n}"));
    }

    [GeneratedRegex("[Ss]onarr|SONARR|[Rr]adarr|RADARR|(?<![A-Za-z])[Aa]rr(?![a-z])|(?<=[a-z]|\\bI)Arr(?![a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
