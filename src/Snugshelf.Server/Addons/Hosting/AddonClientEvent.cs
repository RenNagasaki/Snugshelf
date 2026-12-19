using System.Text.Json;
using Snugshelf.Core.Events;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// A client event of an addon type <c>&lt;addonId&gt;:&lt;name&gt;</c> (ADDONS.md 3 "Client events"); <see cref="Data"/> is
/// the payload as JSON. Who sees it decides the type's rule through <c>IClientEventRuleSource</c>.
/// </summary>
public sealed record AddonClientEvent(string EventType, JsonElement Payload) : IClientEvent
{
    public object Data => Payload;
}
