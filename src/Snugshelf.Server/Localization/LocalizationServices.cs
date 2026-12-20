using Snugshelf.Data.Notifications;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Localization;

public static class LocalizationServices
{
    /// <summary>Request language, server texts, label formatters, notification kind texts and localized problem details (VIEWS.md 9).</summary>
    public static IServiceCollection AddSnugshelfLocalization(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton(_ => ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly));
        services.AddSingleton<IServerTexts>(sp => new ServerTexts(
            sp.GetRequiredService<ServerTextCatalogue>(),
            fallBackToEnglish: sp.GetRequiredService<IHostEnvironment>().IsProduction()));
        services.AddSingleton<ILabelFormatter>(sp => new LabelFormatter(
            sp.GetRequiredService<IServerTexts>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<SettingsLoadResult>().TimeZone ?? TimeZoneInfo.Utc));
        services.AddSingleton<ILocalizedProblems, LocalizedProblems>();
        services.AddSingleton<NotificationTexts>();
        services.AddSingleton<INotificationTexts>(sp => sp.GetRequiredService<NotificationTexts>());
        services.AddSingleton<INotificationLines>(sp => sp.GetRequiredService<NotificationTexts>());
        services.AddScoped<IRequestLanguage, HttpRequestLanguage>();
        return services;
    }
}
