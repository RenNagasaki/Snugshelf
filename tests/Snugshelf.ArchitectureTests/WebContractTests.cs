using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Requests;
using Snugshelf.Data.Cleanup;
using Snugshelf.Server.Addons;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Api.Arr;
using Snugshelf.Server.Libraries;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// The backend side of the WebUI contract: every code the WebUI must translate and the cleanup vocabulary, written to
/// <c>WebContract/web-contract.json</c>. The WebUI tests (<c>web/tests/backend-contract.test.ts</c>) check the locales and
/// <c>web/src/cleanup/testVocabulary.json</c> against this file, so no .NET test reads <c>web/</c> and a frontend-only
/// change never needs the .NET run.
/// </summary>
public sealed class WebContractTests
{
    private const string UpdateVariable = "SNUGSHELF_UPDATE_FIXTURES";

    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Fixture => Path.Combine(RepoPaths.Root, "tests", "Snugshelf.ArchitectureTests", "WebContract", "web-contract.json");

    // No Distinct: a duplicate code must reach the WebUI test, which counts the texts (only the cleanup list merges on purpose).
    private static string[] Sorted(IEnumerable<string> codes) => codes.Order(StringComparer.Ordinal).ToArray();

    // The integrations page shows these through libraries.json, the owner of `arr.*` texts (web/CLAUDE.md).
    private static readonly string[] ArrTargetErrors =
    [
        ArrProblemCodes.TargetNotFound,
        ArrProblemCodes.TargetNameInvalid,
        ArrProblemCodes.TargetNameTaken,
        ArrProblemCodes.TargetProfileInvalid,
        ArrProblemCodes.TargetRootInvalid,
        ArrProblemCodes.TargetTagInvalid,
        ArrProblemCodes.TargetFieldInvalid,
        ArrProblemCodes.TargetConflict,
        ArrProblemCodes.TargetRootOutsideLibraries,
        ArrProblemCodes.InstanceBusy,
    ];

    private static object Contract() => new
    {
        Cleanup = new
        {
            Errors = Sorted(CleanupErrors.All.Append(CleanupDataErrors.TrashLeft).Append(CleanupDryRunReasons.LibraryTypeUnavailable).Distinct()),
            MetadataErrors = Sorted([CleanupDataErrors.ItemProtected]),
            LibrariesErrors = Sorted([ArrProblemCodes.UnmonitorPending, ArrProblemCodes.EntryNotFound, "library.busy", LibraryService.TypeUnavailableCode, .. ArrTargetErrors]),
        },
        // metadata.json owns the item.* and metadata.* texts of the fix-match dialog (D169 (5)).
        Metadata = new { Errors = Sorted([ItemErrors.NoProvider]) },
        LiveTv = new { Errors = Sorted(LiveTvErrors.All), Notices = Sorted(LiveTvNotices.All) },
        Playback = new
        {
            Errors = Sorted(PlaybackErrors.All),
            Notices = Sorted(PlaybackNotices.All),
            Reasons = Sorted(PlaybackReasons.All),
        },
        Requests = new
        {
            Errors = Sorted(RequestErrors.All),
            Notices = Sorted([RequestErrors.SendFailedNotice]),
        },
        Users = new { Errors = Sorted([RequestErrors.QuotaInvalid, RequestErrors.GuestNoRequests]) },
        // addons.json owns every addon.* text but addon.data_deleted (requests.json) and the store codes addons only see.
        Addons = new
        {
            Errors = Sorted([.. AddonInstallErrors.All, AddonErrors.NotFound, AddonErrors.Failed]),
            Notices = Sorted([
                AddonErrors.LoadFailed, AddonErrors.FolderWithoutState, AddonErrors.HandlerFailed, AddonErrors.UpdateAvailable,
                AddonErrors.UpdateFailed, AddonErrors.AwaitingConfirmation, AddonErrors.PackageRefused, AddonErrors.RepositoryUnreachable,
                AddonErrors.FirstPartyInvalid,
            ]),
        },
        CleanupVocabulary = CleanupConditions.Vocabulary,
    };

    [Fact]
    public void Web_contract_fixture_is_the_backend_state()
    {
        var expected = JsonSerializer.Serialize(Contract(), ApiJson) + "\n";
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Fixture)!);
            File.WriteAllText(Fixture, expected);
        }
        Assert.True(File.Exists(Fixture), $"{Fixture} is missing, rewrite it with {UpdateVariable}=1.");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(File.ReadAllText(Fixture))),
            $"{Fixture} differs from the backend codes or the cleanup vocabulary, rewrite it with {UpdateVariable}=1, then add the texts in every locale.");
    }
}
