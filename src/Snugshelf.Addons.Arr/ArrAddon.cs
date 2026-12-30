using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Arr;

public sealed class ArrAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var firstParty = (IFirstPartyBuilder)builder;

        ClientRegistration.Register(firstParty);
        ManagerRegistration.Register(firstParty);
        RequestsRegistration.Register(firstParty);
        OperationsRegistration.Register(firstParty);
    }
}
