using System.Reflection;
using System.Text.RegularExpressions;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Work package criterion 1 of the neutral core tables: the replaced *arr and YouTube tables, columns and symbols are gone
/// from the sources and from the model snapshots of both providers. Whole-word tokens, so the kept DTOs
/// <c>YouTubeVideoStateInput</c>/<c>View</c>, the operation id <c>setYouTubeVideoState</c> and the stored JSON property
/// <c>arrEntryId</c> do not match; migrations keep the old names by design.
/// </summary>
public sealed partial class NeutralCoreTablesTests
{
    // The Data Protection purpose keeps its old text (work package decision 7): changing it makes every stored API key unreadable.
    private const string KeptPurpose = "\"Snugshelf.Integrations.ArrInstance.ApiKey\"";

    private static readonly string[] Snapshots =
    [
        "src/Snugshelf.Data.Postgres/Migrations/SnugshelfDbContextModelSnapshot.cs",
        "src/Snugshelf.Data.Sqlite/Migrations/SnugshelfDbContextModelSnapshot.cs",
    ];

    private static readonly string[] ReplacedTables = ["ArrInstance", "ArrRequestTarget", "ArrLibraryEntry", "ArrUnmonitorPending", "YouTubeVideoState"];

    [Fact]
    public void No_source_outside_the_migrations_names_a_replaced_table_column_or_symbol()
    {
        var root = RepoPaths.Root;
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!InScope(relative))
                continue;
            violations.AddRange(Scan(File.ReadAllText(file)).Select(line => $"{relative}:{line}"));
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void The_scan_reports_every_line_of_the_fixture()
    {
        var fixture = File.ReadAllText(Path.Combine(RepoPaths.Root, "tests", "Snugshelf.ArchitectureTests", "NeutralCoreTables.fixture.txt"));

        Assert.Equal([2, 3, 4, 5, 6, 7, 8, 9], Scan(fixture));
    }

    [Theory]
    [InlineData("src/Snugshelf.Core/Entities/ExternalService.cs", true)]
    [InlineData("src/Snugshelf.Integrations/Sync/HoldingsSync.cs", true)]
    [InlineData("src/Snugshelf.Data.Postgres/Migrations/20261218164900_NeutralCoreTables.cs", false)]
    [InlineData("src/Snugshelf.Data.Sqlite/Migrations/SnugshelfDbContextModelSnapshot.cs", false)]
    [InlineData("src/Snugshelf.Server/obj/Debug/net10.0/Generated.cs", false)]
    [InlineData("src/Snugshelf.Server/bin/Debug/net10.0/Generated.cs", false)]
    public void The_source_scope_is_src_without_migrations_and_build_output(string path, bool inScope) => Assert.Equal(inScope, InScope(path));

    [Fact]
    public void The_model_snapshots_of_both_providers_hold_no_replaced_table_or_column()
    {
        foreach (var snapshot in Snapshots)
        {
            var text = File.ReadAllText(Path.Combine(RepoPaths.Root, snapshot));
            Assert.Empty(SnapshotViolations(text).Select(v => $"{snapshot}: {v}"));
            Assert.Contains("\"Snugshelf.Core.Entities.ExternalService\"", text, StringComparison.Ordinal);
            Assert.Contains("\"TargetSettings\"", MediaRequestBlock(text), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_snapshot_check_reports_old_tables_and_the_old_request_columns()
    {
        const string old = """
                    modelBuilder.Entity("Snugshelf.Core.Entities.ArrInstance", b =>
                        {
                            b.ToTable("ArrInstance", (string)null);
                        });

                    modelBuilder.Entity("Snugshelf.Core.Entities.MediaRequest", b =>
                        {
                            b.Property<Guid?>("ArrInstanceId")
                                .HasColumnType("uuid");

                            b.Property<int?>("ArrEntryId")
                                .HasColumnType("integer");

                            b.Property<int?>("QualityProfileId")
                                .HasColumnType("integer");

                            b.Property<string>("RootFolderPath")
                                .HasColumnType("character varying(2048)");

                            b.Property<string>("Tags")
                                .HasColumnType("character varying(4000)");

                            b.ToTable("MediaRequest", (string)null);
                        });
            """;

        Assert.Equal(
            ["entity ArrInstance", "table ArrInstance", "column ArrInstanceId", "column ArrEntryId", "MediaRequest.QualityProfileId", "MediaRequest.RootFolderPath",
                "MediaRequest.Tags"],
            SnapshotViolations(old));
    }

    [Fact]
    public void The_replaced_members_no_longer_exist()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        Assert.Null(typeof(ILibraryTypeHandler).GetProperty("ArrKind", all));
        Assert.Empty(typeof(JobLockKeys).GetMember("ArrRequest", all));
        Assert.DoesNotContain("DeleteViaArr", Enum.GetNames<CleanupAction>());
        Assert.Contains(nameof(CleanupAction.DeleteViaManager), Enum.GetNames<CleanupAction>());
        Assert.Empty(typeof(CleanupConditionFields).GetMember("InArrMonitored", all));
        Assert.Equal("inArrMonitored", CleanupConditionFields.ManagerMonitored);
        foreach (var property in new[] { "QualityProfileId", "RootFolderPath", "Tags", "ArrInstanceId", "ArrEntryId" })
            Assert.Null(typeof(MediaRequest).GetProperty(property, all));
        Assert.DoesNotContain(typeof(MediaRequest).Assembly.GetTypes(), t => ReplacedTables.Contains(t.Name) || t.Name == "LibraryArrKinds");
    }

    private static bool InScope(string relative) =>
        relative.StartsWith("src/", StringComparison.Ordinal)
        && !relative.Contains("/Migrations/", StringComparison.Ordinal)
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal);

    private static List<int> Scan(string text)
    {
        var lines = text.Replace(KeptPurpose, "", StringComparison.Ordinal).Split('\n');
        return [.. Enumerable.Range(0, lines.Length).Where(i => RemovedName().IsMatch(lines[i])).Select(i => i + 1)];
    }

    private static List<string> SnapshotViolations(string snapshot)
    {
        var violations = new List<string>();
        foreach (var table in ReplacedTables)
        {
            if (snapshot.Contains($"\"Snugshelf.Core.Entities.{table}\"", StringComparison.Ordinal))
                violations.Add("entity " + table);
            if (snapshot.Contains($"ToTable(\"{table}\"", StringComparison.Ordinal))
                violations.Add("table " + table);
        }
        foreach (var column in new[] { "ArrInstanceId", "ArrEntryId" })
        {
            if (snapshot.Contains($"(\"{column}\")", StringComparison.Ordinal))
                violations.Add("column " + column);
        }
        var request = MediaRequestBlock(snapshot);
        foreach (var column in new[] { "QualityProfileId", "RootFolderPath", "Tags" })
        {
            if (request.Contains($"(\"{column}\")", StringComparison.Ordinal))
                violations.Add("MediaRequest." + column);
        }
        return violations;
    }

    private static string MediaRequestBlock(string snapshot)
    {
        var start = snapshot.IndexOf("Entity(\"Snugshelf.Core.Entities.MediaRequest\", b =>", StringComparison.Ordinal);
        Assert.True(start >= 0, "MediaRequest not in the snapshot");
        var end = snapshot.IndexOf("ToTable(\"MediaRequest\"", start, StringComparison.Ordinal);
        Assert.True(end > start, "MediaRequest has no ToTable in the snapshot");
        return snapshot[start..end];
    }

    [GeneratedRegex("""\b(ArrInstances?|ArrRequestTargets?|ArrLibraryEntry|ArrLibraryEntries|ArrUnmonitorPendings?|YouTubeVideoStates?|ArrInstanceId|LibraryArrKinds|IArrInstanceChangeParticipant|InArrMonitored|JobLockKeys\.ArrRequest|CleanupAction\.DeleteViaArr)\b""")]
    private static partial Regex RemovedName();
}
