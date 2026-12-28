using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;

namespace Snugshelf.Server.Addons.Hosting;

public sealed class AddonNotices(AddonContext context, IAdminNotices notices) : IAddonNotices
{
    public Task RaiseAsync(string code, JsonObject? detail = null, CancellationToken cancellationToken = default)
    {
        AddonTransactionScope.ThrowIfActive();
        if (!AddonNames.IsValidLocalName(code))
            throw new ArgumentException($"Notice code '{code}' does not match {AddonNames.LocalNamePattern}.", nameof(code));
        return notices.RaiseAsync(AdminNoticeSeverity.Warning, context.Id + "." + code, context.Id,
            AddonNoticeText.Truncate(detail?.ToJsonString() ?? string.Empty), cancellationToken);
    }
}
