using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// The host registries are the only way to the registered library types and notification kinds (D168 (2), (4)): no file
/// outside them injects every library type handler or reads the static notification kind list. Source scans, because an
/// injected <c>IEnumerable</c> is a constructor signature and the static list a property read that IL scans miss in
/// lambdas; each with a negative control.
/// </summary>
public sealed partial class RegistrySourceScans
{
    private static readonly Scan LibraryTypeHandlers = new(
        "every library type handler",
        HandlersPattern(),
        ["src/Snugshelf.Core/Libraries/", "src/Snugshelf.Core/Items/Kinds/", "src/Snugshelf.Server/Addons/Registries/ContractLibraryTypes.cs"]);

    private static readonly Scan StaticNotificationKinds = new(
        "the static notification kind list",
        NotificationKindsPattern(),
        ["src/Snugshelf.Core/Notifications/", "src/Snugshelf.Data/Notifications/NotificationServices.cs",
            "src/Snugshelf.Server/Addons/Registries/AddonNotificationKinds.cs"]);

    [Fact]
    public void No_file_outside_the_library_type_registry_injects_every_handler()
    {
        Assert.Empty(Violations(LibraryTypeHandlers));
    }

    [Fact]
    public void No_file_outside_the_notification_kind_registry_reads_the_static_list()
    {
        Assert.Empty(Violations(StaticNotificationKinds));
    }

    [Fact]
    public void The_scans_find_each_form_in_a_sample_and_respect_their_scope()
    {
        const string Sample = """
            public sealed class A(IEnumerable<ILibraryTypeHandler> handlers) { }
            var all = services.GetServices<ILibraryTypeHandler>();
            var one = sp.GetService<IEnumerable< ILibraryTypeHandler >>();
            if (NotificationKinds.Core.Contains(kind)) { }
            var list = Snugshelf.Core.Notifications.NotificationKinds.Core;
            IReadOnlyList<ILibraryTypeHandler> fine = registry.All;
            var other = NotificationKinds.YouTubeVideo;
            """;

        Assert.Equal([1, 2, 3], LibraryTypeHandlers.Lines(Sample));
        Assert.Equal([4, 5], StaticNotificationKinds.Lines(Sample));
        Assert.False(LibraryTypeHandlers.InScope("src/Snugshelf.Core/Items/Kinds/ItemKindRegistry.cs"));
        Assert.True(LibraryTypeHandlers.InScope("src/Snugshelf.Scanning/LibraryScanner.cs"));
        Assert.False(LibraryTypeHandlers.InScope("src/Snugshelf.Server/obj/Debug/net10.0/Generated.cs"));
        Assert.False(StaticNotificationKinds.InScope("src/Snugshelf.Core/Notifications/NotificationContracts.cs"));
        Assert.True(StaticNotificationKinds.InScope("src/Snugshelf.Data/Notifications/NotificationPublisher.cs"));
        Assert.False(StaticNotificationKinds.InScope("src/Snugshelf.Data/Notifications/NotificationServices.cs"));
        Assert.False(StaticNotificationKinds.InScope("src/Snugshelf.Server/Addons/Registries/AddonNotificationKinds.cs"));
    }

    private static List<string> Violations(Scan scan)
    {
        var root = RepoPaths.Root;
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (scan.InScope(relative))
                violations.AddRange(scan.Lines(File.ReadAllText(file)).Select(line => $"{relative}:{line}: {scan.Name}"));
        }
        return violations;
    }

    private sealed record Scan(string Name, Regex Pattern, IReadOnlyList<string> Allowed)
    {
        public bool InScope(string relative) =>
            !Allowed.Any(a => relative.StartsWith(a, StringComparison.Ordinal))
            && !relative.Contains("/bin/", StringComparison.Ordinal)
            && !relative.Contains("/obj/", StringComparison.Ordinal);

        public List<int> Lines(string text) =>
            [.. text.Split('\n').Select((line, index) => (line, index)).Where(l => Pattern.IsMatch(l.line)).Select(l => l.index + 1)];
    }

    [GeneratedRegex(@"IEnumerable<\s*ILibraryTypeHandler\s*>|GetServices<\s*ILibraryTypeHandler\s*>")]
    private static partial Regex HandlersPattern();

    [GeneratedRegex(@"\bNotificationKinds\.Core\b")]
    private static partial Regex NotificationKindsPattern();
}
