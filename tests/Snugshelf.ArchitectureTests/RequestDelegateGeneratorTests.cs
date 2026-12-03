namespace Snugshelf.ArchitectureTests;

/// <summary>A <c>Map*(..., Delegate)</c> call left in the IL is compiled and JITted in every host (serialized starts,
/// 2026-12-03); with <c>EnableRequestDelegateGenerator</c> the generated interceptors replace those call sites.</summary>
public class RequestDelegateGeneratorTests
{
    private const string MappingExtensions = "Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions";

    public static TheoryData<string> AllProjects() => [.. Layering.AllProjects];

    [Theory]
    [MemberData(nameof(AllProjects))]
    public void Endpoints_use_generated_request_delegates(string project)
    {
        var hits = IlCallScanner.Scan(ArchitectureRules.AssemblyPath(project), target =>
            target.DeclaringType.FullName == MappingExtensions && target.Parameters.Any(p => p.ParameterType.FullName == "System.Delegate"));
        Assert.True(hits.Count == 0, $"{hits.Count} endpoint mappings compiled at runtime:\n" + string.Join('\n', hits));
    }
}
