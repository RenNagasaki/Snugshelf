using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Snugshelf.Core.Notices;
using Snugshelf.Data.Notices;
using Snugshelf.Server.Api;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Database;
using Snugshelf.Server.Events;
using Snugshelf.Server.Health;
using Snugshelf.Server.Http;
using Snugshelf.Server.Keys;
using Snugshelf.Server.Logging;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server;

/// <summary>Verdrahtung des Hosts: Dienste und Pipeline. <c>Program</c> ruft nur das hier und die Startschritte auf.</summary>
public static class SnugshelfHost
{
    public const string ApiPrefix = "/api/v1";
    public const string OpenApiDocument = "v1";

    public static WebApplicationBuilder AddSnugshelf(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;

        // Startschritt 1: Einstellungen aus der fertigen Konfiguration (inkl. Test-Overrides), geprüft vor Schritt 2.
        services.AddSingleton(sp => SettingsLoader.Load(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton(sp =>
        {
            var result = sp.GetRequiredService<SettingsLoadResult>();
            return result.Settings ?? throw new InvalidSettingsException(result.Errors);
        });

        services.AddSnugshelfLogging(builder.Environment);
        services.AddSingleton<IConfigureOptions<KestrelServerOptions>, KestrelSetup>();
        services.Configure<HostOptions>(o => o.ShutdownTimeout = ShutdownCoordinator.ShutdownTimeout);

        services.AddSingleton<IReadiness, Readiness>();
        services.AddHostedService<ShutdownCoordinator>();
        services.AddSnugshelfHealth();
        services.AddSnugshelfDatabase();

        services.AddSnugshelfKeys();
        services.AddSnugshelfAuth();
        services.AddSnugshelfEvents();
        services.AddSingleton<AdminNoticeService>();
        services.AddSingleton<IAdminNotices>(sp => sp.GetRequiredService<AdminNoticeService>());
        // Startschritt 15 (Timer): Hosted Services starten nach den Startschritten, vor dem Port.
        services.AddHostedService<TimerScheduler>();

        services.AddSingleton<ISystemInfo, SystemInfo>();
        // Enums als camelCase-Text, in der API wie im Event-Stream.
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ProblemCodes.Apply);
        services.AddOpenApi(OpenApiDocument, o => o.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "Snugshelf API",
                Version = OpenApiDocument,
                License = new OpenApiLicense { Name = SystemInfo.License, Identifier = SystemInfo.License },
            };
            // Kein Server-Eintrag: Die Adresse hängt vom Betreiber ab (Reverse Proxy, Http:BaseUrl).
            document.Servers = [];
            return Task.CompletedTask;
        }));

        return builder;
    }

    public static WebApplication UseSnugshelf(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseSnugshelfRequestLogging();
        app.UseAuthentication();
        app.UseAuthorization();

        // Health immer ohne Http:BaseUrl (§9).
        app.MapSnugshelfHealth();

        var api = app.MapGroup(ApiPrefix);
        api.MapSystemEndpoints();
        api.MapEventStreamEndpoints();
        api.MapAdminNoticeEndpoints();
        app.MapOpenApi(ApiPrefix + "/openapi.json").AllowAnonymous();

        return app;
    }
}
