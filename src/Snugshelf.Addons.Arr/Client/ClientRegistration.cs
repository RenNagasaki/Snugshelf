using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Arr;

internal static class ClientRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<ArrBudget>();
        builder.Services.AddSingleton<ArrApi>();
        builder.Services.AddSingleton<ArrEntryLoader>();
    }
}
