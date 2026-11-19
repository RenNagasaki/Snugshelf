using Snugshelf.Core.Events;

namespace Snugshelf.Server.Cli;

/// <summary>
/// Event-Bus der CLI-Befehle: Ein eigener Prozess hat keine SSE-Clients, Hinweise erscheinen beim nächsten Laden von
/// <c>/admin/notices</c>.
/// </summary>
internal sealed class CliEventBus : IEventBus
{
    public static readonly CliEventBus Instance = new();

    public void Publish(IDomainEvent domainEvent)
    {
    }

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent => new Unsubscribe();

    private sealed class Unsubscribe : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
