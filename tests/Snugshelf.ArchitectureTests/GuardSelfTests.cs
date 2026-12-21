using NetArchTest.Rules;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Gegenprobe zu den Architekturtests: Ein absichtlicher Verstoß muss gefunden werden,
/// sonst prüfen die Regeln oben nichts (z. B. weil eine Assembly leer ist).
/// </summary>
public class GuardSelfTests
{
    private const string ViolationsNamespace = "Snugshelf.ArchitectureTests.Violations";

    [Fact]
    public void Raw_sql_scanner_finds_every_deliberate_call()
    {
        var hits = RawSqlScanner.Scan(
            typeof(Violations.DeliberateRawSql).Assembly.Location,
            t => t.Namespace == ViolationsNamespace);

        Assert.Contains(hits, h => h.EndsWith("RelationalDatabaseFacadeExtensions.ExecuteSqlRawAsync", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.EndsWith("RelationalQueryableExtensions.FromSqlRaw", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains(".set_CommandText", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains(".ExecuteNonQuery", StringComparison.Ordinal));
    }

    [Fact]
    public void Item_query_scanner_finds_a_deliberate_direct_reader()
    {
        var hits = ItemQueryScanner.Scan(
            typeof(Violations.DeliberateItemQuery).Assembly.Location,
            t => t.Namespace == ViolationsNamespace);

        Assert.Contains(typeof(Violations.DeliberateItemQuery).FullName!, hits);
        Assert.DoesNotContain(typeof(Violations.DeliberateItemQuery).FullName!, ItemVisibilityTests.AllowedDirectReaders.Keys);
    }

    [Fact]
    public void Provider_rule_finds_deliberate_npgsql_dependency()
    {
        var types = Types.InAssembly(typeof(Violations.DeliberateProviderDependency).Assembly)
            .That().ResideInNamespace(ViolationsNamespace);

        var failing = ArchitectureRules.TypesDependingOn(types, ArchitectureRules.ProviderNamespaces);

        Assert.Contains(typeof(Violations.DeliberateProviderDependency).FullName!, failing);
    }

    [Fact]
    public void Core_rule_finds_deliberate_ef_core_dependency()
    {
        var types = Types.InAssembly(typeof(Violations.DeliberateRawSql).Assembly)
            .That().ResideInNamespace(ViolationsNamespace);

        var failing = ArchitectureRules.TypesDependingOn(types, ArchitectureRules.CoreForbiddenNamespaces);

        Assert.Contains(typeof(Violations.DeliberateRawSql).FullName!, failing);
    }

    [Fact]
    public void Abstractions_rule_finds_deliberate_ef_core_dependency()
    {
        var types = Types.InAssembly(typeof(Violations.DeliberateRawSql).Assembly)
            .That().ResideInNamespace(ViolationsNamespace);

        var failing = ArchitectureRules.TypesDependingOn(types, ArchitectureRules.AbstractionsForbiddenNamespaces);

        Assert.Contains(typeof(Violations.DeliberateRawSql).FullName!, failing);
    }

    [Theory]
    [InlineData(Layering.Core, Layering.Data)]
    [InlineData(Layering.Data, Layering.DataPostgres)]
    [InlineData("Snugshelf.Import", "Snugshelf.Streaming")]
    [InlineData("Snugshelf.Cleanup", Layering.Server)]
    [InlineData("Snugshelf.Scanning", Layering.DataSqlite)]
    [InlineData(Layering.AddonsAbstractions, Layering.Core)]
    [InlineData("Snugshelf.Scanning", Layering.AddonsAbstractions)]
    [InlineData(Layering.LibraryTypesVideo, Layering.Server)]
    public void Layering_flags_a_forbidden_reference(string from, string to)
    {
        var graph = RepoPaths.SourceProjectGraph().ToDictionary(kv => kv.Key, kv => kv.Value);
        graph[from] = [.. graph[from], to];

        var violations = Layering.Violations(graph);

        Assert.Contains($"{from} → {to} ist nicht erlaubt", violations);
    }

    [Fact]
    public void Layering_flags_an_unclassified_project()
    {
        var graph = RepoPaths.SourceProjectGraph().ToDictionary(kv => kv.Key, kv => kv.Value);
        graph["Snugshelf.Music"] = [Layering.Data];

        Assert.Contains(Layering.Violations(graph), v => v.StartsWith("Snugshelf.Music:", StringComparison.Ordinal));
    }
}
