using System.Reflection;
using NetArchTest.Rules;

namespace Snugshelf.ArchitectureTests;

/// <summary>Gemeinsame Regeln, damit Prüfung und Gegenprobe denselben Code nutzen.</summary>
public static class ArchitectureRules
{
    /// <summary>Namespaces, die nur Data.Postgres, Data.Sqlite und der Server kennen dürfen.</summary>
    public static readonly string[] ProviderNamespaces =
    [
        "Npgsql",
        "Microsoft.Data.Sqlite",
        "Microsoft.EntityFrameworkCore.Sqlite",
        "Microsoft.EntityFrameworkCore.Storage.ValueConversion.Internal.Sqlite",
        Layering.DataPostgres,
        Layering.DataSqlite,
    ];

    /// <summary>Namespaces, die Core nie kennen darf: Infrastruktur und alle anderen Snugshelf-Projekte.</summary>
    public static readonly string[] CoreForbiddenNamespaces =
    [
        "Microsoft.EntityFrameworkCore",
        "Microsoft.AspNetCore",
        "Npgsql",
        "Microsoft.Data.Sqlite",
        Layering.Data,
        Layering.Server,
        .. Layering.Modules,
    ];

    /// <summary>ADDONS.md 2.1 "Never exposed": no EF Core, web host, provider or solution type crosses the addon contract.</summary>
    public static readonly string[] AbstractionsForbiddenNamespaces =
    [
        "Microsoft.EntityFrameworkCore",
        "Microsoft.AspNetCore",
        "Npgsql",
        "Microsoft.Data.Sqlite",
        Layering.Core,
        Layering.Data,
        Layering.Server,
        .. Layering.Modules,
    ];

    public static Assembly Load(string project) => Assembly.LoadFrom(AssemblyPath(project));

    public static string AssemblyPath(string project) => Path.Combine(AppContext.BaseDirectory, project + ".dll");

    /// <summary>Typen, die einen der Namespaces nutzen, als Liste ihrer Namen (leer = in Ordnung).</summary>
    public static IReadOnlyList<string> TypesDependingOn(Types types, IEnumerable<string> namespaces) =>
        Failing(types.ShouldNot(), namespaces);

    /// <inheritdoc cref="TypesDependingOn(Types, IEnumerable{string})"/>
    public static IReadOnlyList<string> TypesDependingOn(PredicateList types, IEnumerable<string> namespaces) =>
        Failing(types.ShouldNot(), namespaces);

    private static IReadOnlyList<string> Failing(Conditions shouldNot, IEnumerable<string> namespaces)
    {
        var result = shouldNot.HaveDependencyOnAny([.. namespaces]).GetResult();
        return result.IsSuccessful ? [] : [.. (result.FailingTypeNames ?? [])];
    }
}
