namespace Snugshelf.ArchitectureTests;

public class RawSqlTests
{
    public static TheoryData<string> ProjectsWithoutRawSql()
    {
        var data = new TheoryData<string>();
        foreach (var project in Layering.AllProjects.Where(p => !Layering.RawSqlAllowed.Contains(p)))
        {
            data.Add(project);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ProjectsWithoutRawSql))]
    public void Raw_sql_only_in_provider_projects(string project)
    {
        Assert.Empty(RawSqlScanner.Scan(ArchitectureRules.AssemblyPath(project)));
    }
}
