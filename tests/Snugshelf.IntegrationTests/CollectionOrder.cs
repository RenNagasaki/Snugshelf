using Snugshelf.IntegrationTests;
using Xunit.Sdk;
using Xunit.v3;

[assembly: TestCollectionOrderer(typeof(StartFirstCollectionOrderer))]

namespace Snugshelf.IntegrationTests;

/// <summary>
/// Marks a collection definition whose collection starts before all others. For long collections that mostly wait: started
/// in the random default order they could start last and end the run alone.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class StartFirstAttribute : Attribute;

/// <summary>Collections marked <see cref="StartFirstAttribute"/> first, everything else in the default order of xUnit.</summary>
public sealed class StartFirstCollectionOrderer : ITestCollectionOrderer
{
    public IReadOnlyCollection<TTestCollection> OrderTestCollections<TTestCollection>(IReadOnlyCollection<TTestCollection> testCollections)
        where TTestCollection : ITestCollection
    {
        var ordered = DefaultTestCollectionOrderer.Instance.OrderTestCollections(testCollections);
        return [.. ordered.Where(c => StartsFirst(c)), .. ordered.Where(c => !StartsFirst(c))];
    }

    private static bool StartsFirst(ITestCollection collection) =>
        collection is IXunitTestCollection { CollectionDefinition: { } definition } && definition.IsDefined(typeof(StartFirstAttribute), false);
}
