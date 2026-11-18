using Snugshelf.Server;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Startup;

// 0) CLI-Unterbefehle zweigen vor dem Aufbau des Hosts ab (ARCHITECTURE §9, D41).
if (CliDispatcher.IsCommand(args))
    return await CliDispatcher.RunAsync(args, Console.Out, Console.Error);

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.UseSnugshelfSources();
builder.AddSnugshelf();

await using var app = builder.Build();
app.UseSnugshelf();

// OpenAPI-Export beim Build (dotnet-getdocument): Der Host läuft ohne Port, Ordner und Startschritte zählen nicht.
// So von Microsoft für die Build-Zeit-Erzeugung empfohlen. WebApplicationFactory läuft mit ihren Test-Ordnern durch.
if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider")
{
    await app.RunAsync();
    return ExitCodes.Ok;
}

// 1) bis 3) prüfen und aufräumen, 16) Port öffnen.
var preflight = StartupSequence.RunPreflight(app.Services);
if (preflight != ExitCodes.Ok)
    return preflight;

await app.RunAsync();
return ExitCodes.Ok;

/// <summary>Einstiegspunkt, öffentlich für <c>WebApplicationFactory</c> in den Tests.</summary>
public partial class Program;
