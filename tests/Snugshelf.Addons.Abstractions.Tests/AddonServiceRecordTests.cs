using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Abstractions.Tests;

public sealed class AddonServiceRecordTests
{
    [Fact]
    public void A_refusal_shows_its_refused_code_and_the_pending_actions()
    {
        var refused = new AddonServiceException(AddonServiceCodes.Busy, "In use.") { RefusedCode = AddonServiceRefusals.ActionsPending, PendingActions = 1200 };
        var plain = new AddonServiceException(AddonServiceCodes.Conflict, "Changed.");

        Assert.Equal(
            ["Snugshelf.Addons.Abstractions.Services.AddonServiceException: In use.", "RefusedCode: service.actions_pending", "PendingActions: 1200"],
            refused.ToString().Split(Environment.NewLine));
        Assert.Equal("Snugshelf.Addons.Abstractions.Services.AddonServiceException: Changed.", plain.ToString());
    }

    [Fact]
    public void A_created_service_keeps_its_webhook_secret_out_of_its_text()
    {
        var service = new ServiceRecord(Guid.Empty, "shop", "Shop", "http://shop.example.org", "{}", [ServiceRules.RequestBackend], true, true, 1);

        Assert.Equal($"ServiceCreated {{ Service = {service} }}", new ServiceCreated(service, "plain-secret").ToString());
    }
}
