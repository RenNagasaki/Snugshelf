using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Spike.Addons.Abstractions;
using Spike.Host;

if (args is ["--control", var controlFolder])
    return Control.Run(controlFolder);
if (args is not ["--addons", var addonsRoot, "--db", var databasePath] || !Directory.Exists(addonsRoot))
{
    Console.Error.WriteLine("usage: Spike.Host --addons <folder> --db <file> | --control <addon folder>");
    return 2;
}

Console.WriteLine("SHARED " + string.Join(",", AddonLoadContext.SharedNames));
var hostNewtonsoft = typeof(JsonConvert).Assembly;
var ct = CancellationToken.None;

SpikeData data;
try
{
    data = await SpikeData.CreateAsync(databasePath, ct);
}
catch (Exception e)
{
    Console.Error.WriteLine("setup: database failed: " + e.GetType().Name);
    return 2;
}

try
{
    var checks = new Checks();
    var old = LoadedAddon.Load("old", Path.Combine(addonsRoot, "old"), data);
    var @new = LoadedAddon.Load("new", Path.Combine(addonsRoot, "new"), data);
    var future = LoadedAddon.Load("future", Path.Combine(addonsRoot, "future"), data);
    LoadedAddon[] loaded = [old, @new];
    foreach (var addon in loaded.Where(a => a.Error is not null))
        Console.WriteLine($"NOTE {addon.Name} failed at {addon.FailedStep}: {LoadedAddon.Describe(addon.Error!)}");

    // C1 type identity
    {
        var values = new List<string>();
        var ok = true;
        foreach (var addon in loaded)
        {
            var assignable = addon.EntryType is not null && typeof(IAddon).IsAssignableFrom(addon.EntryType);
            var contract = addon.EntryType?.GetInterface(nameof(IAddon))?.Assembly;
            var sameInstance = contract is not null && ReferenceEquals(contract, typeof(IAddon).Assembly);
            var copy = addon.Context.Assemblies.Any(a => a.GetName().Name == "Spike.Addons.Abstractions");
            ok &= assignable && sameInstance && !copy;
            values.Add($"{addon.Name}: assignable={assignable} abstractions={Checks.Where(contract)} copyInAddonContext={copy}");
        }
        checks.Report("C1", "type identity", ok, string.Join("; ", values));
    }

    // C2 version conflict
    {
        var values = new List<string> { "host: " + Checks.Where(hostNewtonsoft) };
        var ok = Checks.Where(hostNewtonsoft) == "13.0.0.0@Default";
        foreach (var (addon, version) in new[] { (old, "12.0.0.0"), (@new, "13.0.0.0") })
        {
            if (addon.Probe is null)
            {
                ok = false;
                values.Add(addon.Name + ": not loaded");
                continue;
            }
            var assembly = addon.Probe.NewtonsoftAssembly;
            var json = addon.Probe.SerializeSample(new SampleValue(addon.Name, 3));
            var expectedJson = $"{{\"Name\":\"{addon.Name}\",\"Count\":3}}";
            var own = !ReferenceEquals(assembly, hostNewtonsoft);
            ok &= Checks.Where(assembly) == $"{version}@addon:{addon.Name}" && own && json == expectedJson;
            values.Add($"{addon.Name}: {Checks.Where(assembly)} ownCopy={own} json={json}");
        }
        checks.Report("C2", "version conflict", ok, string.Join("; ", values));
    }

    // C3 control: the old addon in the default context
    {
        var (ok, value) = Control.Spawn(old.Folder);
        checks.Report("C3", "control without own context", ok, value);
    }

    // C4 shared Microsoft.Extensions and System.Text.Json
    {
        var values = new List<string>();
        var ok = old.Probe is not null;
        if (old.Probe is { } probe)
        {
            foreach (var assembly in probe.SharedAssemblies)
            {
                var where = Checks.Where(assembly);
                ok &= where == "10.0.0.0@Default";
                values.Add(assembly.GetName().Name + "=" + where);
            }
            var shipped = Path.Combine(old.Folder, "Microsoft.Extensions.DependencyInjection.Abstractions.dll");
            var shippedVersion = File.Exists(shipped) ? AssemblyName.GetAssemblyName(shipped).Version?.ToString() : "none";
            ok &= shippedVersion == "9.0.0.0";
            values.Add("shippedDiAbstractions=" + shippedVersion);
            var options = probe.Options is IOptions<SampleOptions> typed ? typed.Value.Greeting : "<other type>";
            ok &= options == "old";
            values.Add("IOptions<SampleOptions>.Greeting=" + options);
            var jsonType = probe.JsonOptions.GetType() == typeof(JsonSerializerOptions);
            ok &= jsonType;
            values.Add("JsonSerializerOptions host type=" + jsonType);
        }
        var stray = new[] { old, @new }
            .SelectMany(a => a.Context.Assemblies.Select(x => a.Name + ":" + x.GetName().Name))
            .Where(n => n.Contains(":Microsoft.Extensions.", StringComparison.Ordinal) || n.EndsWith(":System.Text.Json", StringComparison.Ordinal))
            .ToList();
        ok &= stray.Count == 0;
        values.Add("inAddonContexts=" + (stray.Count == 0 ? "none" : string.Join(",", stray)));
        checks.Report("C4", "shared Microsoft.Extensions and System.Text.Json", ok, string.Join("; ", values));
    }

    // C5 data access through the stub IItemQuery
    {
        var values = new List<string>();
        var ok = true;
        foreach (var addon in loaded)
        {
            if (addon.Probe is null)
            {
                ok = false;
                values.Add(addon.Name + ": not loaded");
                continue;
            }
            var known = await addon.Probe.ReadTitlesAsync(data.KnownViewer, ct);
            var unknown = await addon.Probe.ReadTitlesAsync(Guid.NewGuid(), ct);
            ok &= known.SequenceEqual(SpikeData.ExpectedTitles) && unknown.Count == 0;
            values.Add($"{addon.Name}: known=[{string.Join(",", known)}] unknown=[{string.Join(",", unknown)}]");
        }
        checks.Report("C5", "data access", ok, string.Join("; ", values));
    }

    // C6 no EF type crosses the contract
    var hostFolder = AppContext.BaseDirectory;
    var abstractionsDll = Path.Combine(hostFolder, "Spike.Addons.Abstractions.dll");
    {
        var addonDlls = new[] { old, @new, future }.SelectMany(a => Directory.GetFiles(a.Folder, "*.dll")).ToList();
        var search = addonDlls.Concat(Directory.GetFiles(hostFolder, "Spike.*.dll")).ToList();
        var references = ContractScan.ForbiddenReferences([abstractionsDll, .. addonDlls], search);
        var signatures = ContractScan.ForbiddenSignatures(typeof(IAddon).Assembly);
        var requests = new[] { old, @new, future }
            .SelectMany(a => a.Context.Requests.Where(ContractScan.IsForbidden).Select(r => a.Name + ":" + r)).ToList();
        var ok = references.Count == 0 && signatures.Count == 0 && requests.Count == 0;
        checks.Report("C6", "no EF type crosses the contract", ok,
            $"scanned={addonDlls.Count + 1} dlls referenceHits={references.Count} signatureHits={signatures.Count} addonContextRequests={requests.Count}"
            + (ok ? "" : " " + string.Join(" | ", references.Concat(signatures).Concat(requests))));
    }

    // C7 negative control: the leaky fixture must be caught
    {
        var leakyFolder = Path.Combine(addonsRoot, "leaky");
        var leakyDll = Path.Combine(leakyFolder, "Spike.Addon.Leaky.dll");
        var references = ContractScan.ForbiddenReferences([leakyDll], Directory.GetFiles(leakyFolder, "*.dll"));
        var scanContext = new AddonLoadContext("scan:leaky", leakyDll);
        var signatures = ContractScan.ForbiddenSignatures(scanContext.LoadFromAssemblyPath(leakyDll));
        var dataHit = references.Any(r => r.EndsWith("-> Snugshelf.Data", StringComparison.Ordinal));
        var efHit = references.Any(r => r.Contains("-> Snugshelf.Data -> Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        var signatureHit = signatures.Any(s => s.Contains("SnugshelfDbContext", StringComparison.Ordinal));
        checks.Report("C7", "negative control of C6", dataHit && efHit && signatureHit,
            $"referenceHits=[{string.Join(" | ", references)}] (Snugshelf.Data={dataHit}, EF transitive={efHit}) signatureHits=[{string.Join(" | ", signatures.Distinct())}]");
    }

    // C8 newer shared assembly
    {
        var failedEarly = future.Error is not null && future.FailedStep is "load" or "type" or "configure";
        var othersIntact = checks.Passed("C1") && checks.Passed("C2") && checks.Passed("C4") && checks.Passed("C5");
        var value = future.Error is null
            ? "future loaded and configured"
            : $"future failed at step={future.FailedStep} error={LoadedAddon.Describe(future.Error)}";
        checks.Report("C8", "newer shared assembly", failedEarly && othersIntact, value + $"; old and new intact={othersIntact}");
    }

    return checks.AllPassed ? 0 : 1;
}
finally
{
    SpikeData.Release();
}

internal sealed class Checks
{
    private readonly Dictionary<string, bool> _results = [];

    public bool AllPassed => _results.Values.All(v => v);

    public bool Passed(string id) => _results.TryGetValue(id, out var ok) && ok;

    public void Report(string id, string what, bool ok, string values)
    {
        _results[id] = ok;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {id} {what}: {values}");
    }

    public static string Where(Assembly? assembly) =>
        assembly is null ? "none" : $"{assembly.GetName().Version}@{AssemblyLoadContext.GetLoadContext(assembly)?.Name}";
}

/// <summary>C3: loads the old addon into the default context in a child process, without an own context.</summary>
internal static class Control
{
    private const string Prefix = "CONTROL ";

    public static int Run(string folder)
    {
        var loaded = false;
        try
        {
            var assembly = Assembly.LoadFrom(Path.Combine(folder, "Spike.Addon.Old.dll"));
            loaded = assembly.GetName().Name == "Spike.Addon.Old" && AssemblyLoadContext.GetLoadContext(assembly) == AssemblyLoadContext.Default;
            var entry = assembly.GetTypes().Single(t => typeof(IAddon).IsAssignableFrom(t));
            var builder = new AddonBuilder(new EmptyQuery());
            ((IAddon)Activator.CreateInstance(entry)!).Configure(builder);
            var probe = builder.Services.BuildServiceProvider().GetRequiredService<IAddonProbe>();
            Console.WriteLine($"{Prefix}loaded={loaded} newtonsoft={Checks.Where(probe.NewtonsoftAssembly)}");
        }
        catch (Exception e)
        {
            Console.WriteLine($"{Prefix}loaded={loaded} error={LoadedAddon.Describe(e)}");
        }
        return 0;
    }

    public static (bool Ok, string Value) Spawn(string folder)
    {
        var self = typeof(Control).Assembly.Location;
        var processPath = Environment.ProcessPath!;
        var start = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(processPath) == "dotnet")
            start.ArgumentList.Add(self);
        start.ArgumentList.Add("--control");
        start.ArgumentList.Add(folder);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(Prefix, StringComparison.Ordinal));
        if (line is null)
            return (false, $"no control line, exit={process.ExitCode}");
        var value = line[Prefix.Length..];
        var loaded = value.Contains("loaded=True", StringComparison.Ordinal);
        var higher = value.Contains("newtonsoft=13.0.0.0@Default", StringComparison.Ordinal);
        var loadError = (value.Contains("FileLoadException", StringComparison.Ordinal) || value.Contains("FileNotFoundException", StringComparison.Ordinal))
            && value.Contains("file=Newtonsoft.Json", StringComparison.Ordinal);
        return (loaded && (higher || loadError), value);
    }

    private sealed class EmptyQuery : IItemQuery
    {
        public async IAsyncEnumerable<ItemSummary> VisibleItemsAsync(Guid viewerId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
