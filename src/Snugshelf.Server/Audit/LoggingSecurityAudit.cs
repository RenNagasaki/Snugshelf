using Snugshelf.Core.Security;

namespace Snugshelf.Server.Audit;

/// <summary>
/// Platzhalter für <see cref="ISecurityAudit"/> bis M0 T10 (Tabelle <c>SecurityAudit</c>): schreibt den Eintrag nur ins Log.
/// </summary>
public sealed partial class LoggingSecurityAudit(ILogger<LoggingSecurityAudit> logger) : ISecurityAudit
{
    public Task WriteAsync(SecurityAuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        LogEntry(logger, entry.Kind, entry.UserId, entry.ActorId, entry.Detail.ToJsonString());
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Security audit {Kind} (user {UserId}, actor {ActorId}): {Detail}")]
    private static partial void LogEntry(ILogger logger, SecurityAuditKind kind, Guid? userId, Guid? actorId, string detail);
}
