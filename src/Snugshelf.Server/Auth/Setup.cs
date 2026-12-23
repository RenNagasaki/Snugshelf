using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Http;
using Snugshelf.Server.Keys;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Auth;

/// <summary>Herkunft des Setup-Tokens (§11, D18).</summary>
public enum SetupTokenSource
{
    None,

    /// <summary><c>Setup:Token</c> bzw. <c>_FILE</c>: hat Vorrang, es wird keine Datei geschrieben.</summary>
    Settings,

    /// <summary>Vom Server erzeugt, steht im Log und in <c>/config/setup-token</c>.</summary>
    File,
}

/// <summary>
/// Das Setup-Token im Speicher, solange es keinen Admin gibt (D18). Der Vergleich läuft in konstanter Zeit. Nach dem
/// Commit des ersten Admins löscht <see cref="Complete"/> Token und Datei, danach ist <c>/setup</c> dauerhaft 403.
/// </summary>
public sealed class SetupTokenStore
{
    public const string FileName = "setup-token";

    private readonly Lock _sync = new();
    private byte[]? _hash;
    private string? _filePath;

    public SetupTokenSource Source { get; private set; }

    public bool IsOpen
    {
        get
        {
            lock (_sync)
                return _hash is not null;
        }
    }

    public void Open(string token, SetupTokenSource source, string? filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        lock (_sync)
        {
            _hash = Hash(token);
            Source = source;
            _filePath = filePath;
        }
    }

    public bool Matches(string? candidate)
    {
        byte[]? expected;
        lock (_sync)
            expected = _hash;
        // Immer hashen und vergleichen, auch ohne Token: gleiche Zeit für jeden Fall.
        var actual = Hash(candidate ?? string.Empty);
        return CryptographicOperations.FixedTimeEquals(actual, expected ?? new byte[actual.Length]) && expected is not null && candidate is not null;
    }

    /// <summary>Erster Admin angelegt (oder schon vorhanden): Token verwerfen, Datei löschen.</summary>
    public void Complete(string configPath)
    {
        lock (_sync)
        {
            _hash = null;
            Source = SetupTokenSource.None;
            var path = _filePath ?? Path.Combine(configPath, FileName);
            _filePath = null;
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}

/// <summary>
/// Startschritt 13 (ARCHITECTURE §9, §11, D18): nur solange es keinen Admin gibt. Mit <c>Setup:AdminUser</c> und
/// <c>Setup:AdminPassword</c> legt der Server den Admin selbst an, sonst öffnet er <c>/setup</c> mit einem
/// Setup-Token (aus den Einstellungen oder neu erzeugt, ins Log und nach <c>/config/setup-token</c>). Gibt es schon
/// einen Admin, ignoriert er die Variablen (mit Hinweis im Log) und überschreibt nie ein Passwort.
/// </summary>
public static partial class SetupBootstrap
{
    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        var settings = services.GetRequiredService<SnugshelfSettings>();
        var store = services.GetRequiredService<SetupTokenStore>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Snugshelf.Setup");
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var setup = settings.Setup;
        var envAdmin = !string.IsNullOrWhiteSpace(setup.AdminUser);
        if (await SetupService.AdminExistsAsync(db, cancellationToken).ConfigureAwait(false))
        {
            if (envAdmin)
                LogEnvAdminIgnored(logger);
            store.Complete(settings.Paths.Config);
            return ExitCodes.Ok;
        }

        if (envAdmin)
        {
            var created = await services.GetRequiredService<SetupService>()
                .CreateAdminAsync(setup.AdminUser!, setup.AdminPassword!, "settings", null, cancellationToken).ConfigureAwait(false);
            if (created.Code is not null)
            {
                LogEnvAdminFailed(logger, created.Code);
                return ExitCodes.Config;
            }
            LogEnvAdminCreated(logger, created.UserId!.Value);
            store.Complete(settings.Paths.Config);
            return ExitCodes.Ok;
        }

        if (!string.IsNullOrWhiteSpace(setup.Token))
        {
            store.Open(setup.Token.Trim(), SetupTokenSource.Settings, null);
            LogSetupOpenWithSettingsToken(logger);
            return ExitCodes.Ok;
        }

        // Ein Token aus einem früheren Start ohne fertige Einrichtung gilt weiter.
        var path = Path.Combine(settings.Paths.Config, SetupTokenStore.FileName);
        var token = File.Exists(path) ? (await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)).Trim() : string.Empty;
        if (token.Length < 20)
        {
            token = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));
            AtomicFile.Write(path, Encoding.UTF8.GetBytes(token + "\n"));
        }
        store.Open(token, SetupTokenSource.File, path);
        LogSetupToken(logger, token, path);
        return ExitCodes.Ok;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "An admin exists, Setup:AdminUser and Setup:AdminPassword are ignored")]
    private static partial void LogEnvAdminIgnored(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: the admin from Setup:AdminUser could not be created ({Code})")]
    private static partial void LogEnvAdminFailed(ILogger logger, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Admin {UserId} created from Setup:AdminUser")]
    private static partial void LogEnvAdminCreated(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No admin yet: first-time setup is open with the token from Setup:Token")]
    private static partial void LogSetupOpenWithSettingsToken(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No admin yet: first-time setup token {SetupToken} (also in {Path})")]
    private static partial void LogSetupToken(ILogger logger, string setupToken, string path);
}

/// <summary>Ergebnis des Anlegens: <see cref="UserId"/> oder ein Fehlercode mit Status.</summary>
public sealed record SetupResult(Guid? UserId, int Status = StatusCodes.Status201Created, string? Code = null, string? Title = null, TimeSpan? RetryAfter = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => Title;
}

/// <summary><c>POST /setup</c> und das Anlegen des ersten Admins (D18), serialisiert unter dem Lock <c>admin-set</c> (D38).</summary>
public sealed class SetupService(
    IServiceProvider services,
    SnugshelfSettings settings,
    SetupTokenStore store,
    IPasswordHasher hasher,
    IFailedAttemptThrottle throttle,
    IJobLock locks,
    TimeProvider time)
{
    /// <summary>Lock-Schlüssel für alles, was die Menge der aktiven Admins ändert (D38).</summary>
    public const string AdminSetLock = Snugshelf.Core.Data.JobLockKeys.AdminSet;

    public static Task<bool> AdminExistsAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Users.AnyAsync(u => u.Role == UserRole.Admin && !u.IsSystem, cancellationToken);
    }

    public async Task<SetupResult> SetupAsync(string? setupToken, string? userName, string? password, IPAddress? address, CancellationToken cancellationToken)
    {
        var throttleKey = FailedAttemptKeys.Address(address);
        if (throttle.RetryAfter(throttleKey) is { } wait)
            return new SetupResult(null, StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, ThrottledProblem.Title, wait, ThrottledProblem.Text(wait));
        if (!store.Matches(setupToken))
        {
            throttle.RecordFailure(throttleKey);
            return store.IsOpen
                ? new SetupResult(null, StatusCodes.Status403Forbidden, ProblemCodes.SetupTokenInvalid, "Missing or wrong setup token.")
                : new SetupResult(null, StatusCodes.Status403Forbidden, ProblemCodes.SetupCompleted, "First-time setup is not available.");
        }
        throttle.RecordSuccess(throttleKey);
        var result = await CreateAdminAsync(userName, password, "token", address?.ToString(), cancellationToken).ConfigureAwait(false);
        if (result.Code is null)
            store.Complete(settings.Paths.Config);
        return result;
    }

    /// <summary>Legt den ersten Admin an. 403 <c>setup.completed</c>, wenn es schon einen gibt.</summary>
    public async Task<SetupResult> CreateAdminAsync(string? userName, string? password, string source, string? ip, CancellationToken cancellationToken)
    {
        if (AccountRules.CheckName(userName) is { } nameError)
            return new SetupResult(null, StatusCodes.Status400BadRequest, nameError, AccountRules.NameRuleText, Text: AccountRules.NameRule);
        if (AccountRules.CheckPassword(password) is { } passwordError)
            return new SetupResult(null, StatusCodes.Status400BadRequest, passwordError, AccountRules.PasswordRuleText, Text: AccountRules.PasswordRule);

        await using var adminSet = await locks.AcquireAsync(AdminSetLock, cancellationToken).ConfigureAwait(false);
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await AdminExistsAsync(db, cancellationToken).ConfigureAwait(false))
            return new SetupResult(null, StatusCodes.Status403Forbidden, ProblemCodes.SetupCompleted, "First-time setup is not available.");
        var nameKey = User.NormalizeName(userName!);
        if (await db.Users.AnyAsync(u => u.NameKey == nameKey, cancellationToken).ConfigureAwait(false))
            return new SetupResult(null, StatusCodes.Status409Conflict, ProblemCodes.NameTaken, "The user name is taken.");

        var now = time.GetUtcNow();
        var user = new User
        {
            Name = userName!.Trim(),
            NameKey = nameKey,
            PasswordHash = hasher.Hash(password!),
            Role = UserRole.Admin,
            CanRequest = true,
            CreatedAt = now,
        };
        db.Users.Add(user);
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.SetupCompleted, new JsonObject { ["source"] = source }, user.Id, Ip: ip), now);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SetupResult(user.Id);
    }
}
