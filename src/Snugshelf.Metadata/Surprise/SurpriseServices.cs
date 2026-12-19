using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Metadata.Surprise;

/// <summary>Registration of "Ueberrasch mich" (D155).</summary>
public static class SurpriseServices
{
    public static IServiceCollection AddSnugshelfSurprise(this IServiceCollection services) => services.AddSingleton<SurpriseService>();
}
