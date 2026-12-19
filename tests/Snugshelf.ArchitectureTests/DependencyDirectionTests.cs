using NetArchTest.Rules;

namespace Snugshelf.ArchitectureTests;

public class DependencyDirectionTests
{
    [Fact]
    public void Every_source_project_is_classified_in_Layering()
    {
        var unknown = RepoPaths.SourceProjectGraph().Keys.Except(Layering.AllProjects).ToArray();
        var missing = Layering.AllProjects.Except(RepoPaths.SourceProjectGraph().Keys).ToArray();

        Assert.Empty(unknown);
        Assert.Empty(missing);
    }

    [Fact]
    public void Project_references_follow_the_dependency_direction()
    {
        Assert.Empty(Layering.Violations(RepoPaths.SourceProjectGraph()));
    }

    [Fact]
    public void Core_has_no_infrastructure_or_upper_layer_dependency()
    {
        var types = Types.InAssembly(ArchitectureRules.Load(Layering.Core));

        Assert.Empty(ArchitectureRules.TypesDependingOn(types, ArchitectureRules.CoreForbiddenNamespaces));
    }

    [Fact]
    public void Addon_abstractions_expose_no_infrastructure_or_solution_type()
    {
        var types = Types.InAssembly(ArchitectureRules.Load(Layering.AddonsAbstractions));

        Assert.Empty(ArchitectureRules.TypesDependingOn(types, ArchitectureRules.AbstractionsForbiddenNamespaces));
    }

    public static TheoryData<string> ProjectsWithoutProviderAccess()
    {
        var data = new TheoryData<string>();
        foreach (var project in Layering.AllProjects.Where(p => p is not (Layering.DataPostgres or Layering.DataSqlite or Layering.Server)))
        {
            data.Add(project);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ProjectsWithoutProviderAccess))]
    public void Only_providers_and_host_use_provider_specific_types(string project)
    {
        var types = Types.InAssembly(ArchitectureRules.Load(project));

        Assert.Empty(ArchitectureRules.TypesDependingOn(types, ArchitectureRules.ProviderNamespaces));
    }

    public static TheoryData<string> ModuleProjects() => [.. Layering.Modules];

    [Theory]
    [MemberData(nameof(ModuleProjects))]
    public void Modules_do_not_depend_on_each_other_or_the_host(string module)
    {
        var others = Layering.Modules.Where(m => m != module).Append(Layering.Server);
        var types = Types.InAssembly(ArchitectureRules.Load(module));

        Assert.Empty(ArchitectureRules.TypesDependingOn(types, others));
    }
}
