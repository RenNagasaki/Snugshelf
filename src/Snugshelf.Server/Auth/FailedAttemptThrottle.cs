using System.Collections.Concurrent;
using System.Net;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Auth;

/// <summary>
/// Progressive Verzögerung nach Fehlversuchen (§11, D42): statt einer harten Kontosperre, mit der ein Angreifer jeden
/// User aussperren könnte, wächst die Wartezeit je Schlüssel. Login und Passwort-Prüfungen zählen je (User, IP), die
/// Code-Endpunkte (<c>/auth/reset</c>, <c>/auth/invite</c>) je IP. Der Endpunkt fragt vor der Prüfung
/// <see cref="RetryAfter"/> und antwortet dann mit 429 <c>auth.too_many_attempts</c> (<see cref="ThrottledProblem"/>).
/// Der Zähler liegt im Speicher, ein Neustart setzt ihn zurück.
/// </summary>
public interface IFailedAttemptThrottle
{
    /// <summary>Wartezeit bis zum nächsten erlaubten Versuch, <c>null</c> heißt sofort.</summary>
    TimeSpan? RetryAfter(string key);

    void RecordFailure(string key);

    /// <summary>Ein gelungener Versuch setzt den Schlüssel zurück.</summary>
    void RecordSuccess(string key);
}

/// <summary>Ergebnis von <see cref="PasswordChecks.VerifyPassword"/>: <see cref="RetryAfter"/> gesetzt = gedrosselt (429).</summary>
public readonly record struct PasswordCheck(bool Valid, TimeSpan? RetryAfter);

/// <summary>Gedrosselte Passwortprüfung eines angemeldeten Users (eigener Passwortwechsel, <c>keys/rotate</c>).</summary>
public static class PasswordChecks
{
    /// <summary>
    /// Fragt die Drosselung je (User, IP) vor der Prüfung, zählt einen Fehlversuch bzw. setzt den Zähler nach einem
    /// Erfolg zurück. Ein falsches Passwort beantwortet der Aufrufer mit 403, nicht 401: Das Access-Token ist gültig.
    /// </summary>
    public static PasswordCheck VerifyPassword(this IFailedAttemptThrottle throttle, IPasswordHasher hasher, User user, string password, IPAddress? address)
    {
        ArgumentNullException.ThrowIfNull(throttle);
        ArgumentNullException.ThrowIfNull(hasher);
        ArgumentNullException.ThrowIfNull(user);
        var key = FailedAttemptKeys.UserAndAddress(user.Name, address);
        if (throttle.RetryAfter(key) is { } wait)
            return new PasswordCheck(false, wait);
        if (!hasher.Verify(password, user.PasswordHash))
        {
            throttle.RecordFailure(key);
            return new PasswordCheck(false, null);
        }
        throttle.RecordSuccess(key);
        return new PasswordCheck(true, null);
    }
}

/// <summary>Schlüssel für <see cref="IFailedAttemptThrottle"/>.</summary>
public static class FailedAttemptKeys
{
    /// <summary>Login und Passwort-Prüfung: Name ohne Groß- und Kleinschreibung, IPv6 als /64.</summary>
    public static string UserAndAddress(string userName, IPAddress? address)
    {
        ArgumentNullException.ThrowIfNull(userName);
        return "user:" + userName.Trim().ToUpperInvariant() + "|" + NetworkPolicy.PartitionKey(address);
    }

    /// <summary>Code-Endpunkte: vor der Prüfung steht kein User fest.</summary>
    public static string Address(IPAddress? address) => "ip:" + NetworkPolicy.PartitionKey(address);

    /// <summary>Unknown or malformed API keys per client partition (D138), not shared with the code endpoints.</summary>
    public static string ApiKey(IPAddress? address) => "apikey:" + NetworkPolicy.PartitionKey(address);

    /// <summary>Wrong user codes of a signed-in user per client partition (device code lookup, approve, deny, D138).</summary>
    public static string DeviceCode(Guid userId, IPAddress? address) =>
        "devicecode:" + userId.ToString("N") + "|" + NetworkPolicy.PartitionKey(address);

    /// <summary>Wrong user codes per client partition over all users (D138).</summary>
    public static string DeviceCodeAddress(IPAddress? address) => "devicecode-ip:" + NetworkPolicy.PartitionKey(address);
}

public sealed class FailedAttemptThrottle(TimeProvider time) : IFailedAttemptThrottle
{
    /// <summary>So viele Fehlversuche bleiben ohne Wartezeit (Tippfehler).</summary>
    public const int FreeAttempts = 3;

    public static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(5);

    /// <summary>So lange nach dem letzten Fehlversuch gilt ein Schlüssel als vergessen.</summary>
    public static readonly TimeSpan Forget = TimeSpan.FromHours(1);

    internal const int MaxEntries = 100_000;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Wartezeit nach <paramref name="failures"/> Fehlversuchen: 0, 0, 0, 1 s, 2 s, 4 s … bis 5 min.</summary>
    public static TimeSpan DelayAfter(int failures)
    {
        if (failures <= FreeAttempts)
            return TimeSpan.Zero;
        var exponent = Math.Min(failures - FreeAttempts - 1, 20);
        var seconds = Math.Min(1L << exponent, (long)MaxDelay.TotalSeconds);
        return TimeSpan.FromSeconds(seconds);
    }

    public TimeSpan? RetryAfter(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!_entries.TryGetValue(key, out var entry))
            return null;
        var now = time.GetUtcNow();
        lock (entry.Sync)
        {
            if (now - entry.LastFailure >= Forget)
                return null;
            var wait = entry.LastFailure + DelayAfter(entry.Failures) - now;
            return wait > TimeSpan.Zero ? wait : null;
        }
    }

    public void RecordFailure(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var now = time.GetUtcNow();
        if (_entries.Count >= MaxEntries)
            Prune(now);
        var entry = _entries.GetOrAdd(key, _ => new Entry());
        lock (entry.Sync)
        {
            if (entry.Failures > 0 && now - entry.LastFailure >= Forget)
                entry.Failures = 0;
            entry.Failures++;
            entry.LastFailure = now;
        }
    }

    public void RecordSuccess(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        _entries.TryRemove(key, out _);
    }

    internal int Count => _entries.Count;

    /// <summary>Vergessene Schlüssel entfernen, reicht das nicht, die ältere Hälfte.</summary>
    private void Prune(DateTimeOffset now)
    {
        foreach (var (key, entry) in _entries)
        {
            if (now - entry.LastFailure >= Forget)
                _entries.TryRemove(key, out _);
        }
        if (_entries.Count < MaxEntries)
            return;
        foreach (var key in _entries.OrderBy(e => e.Value.LastFailure).Take(_entries.Count / 2).Select(e => e.Key).ToList())
            _entries.TryRemove(key, out _);
    }

    private sealed class Entry
    {
        public Lock Sync { get; } = new();

        public int Failures { get; set; }

        public DateTimeOffset LastFailure { get; set; }
    }
}

/// <summary>Antwort eines gedrosselten Versuchs: 429 <c>auth.too_many_attempts</c> mit <c>Retry-After</c>.</summary>
public static class ThrottledProblem
{
    public const string Title = "Too many failed attempts. Try again later.";

    public static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Create(HttpContext context, TimeSpan retryAfter)
    {
        ArgumentNullException.ThrowIfNull(context);
        ApiProblem.SetRetryAfter(context.Response, retryAfter);
        return ApiProblem.Create(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, Title, text: Text(retryAfter));
    }

    /// <summary>The text naming the seconds of <c>Retry-After</c> (<see cref="ApiProblem.RetryAfterSeconds"/>).</summary>
    public static ProblemText Text(TimeSpan retryAfter) =>
        ProblemText.Of("problems.auth.too_many_attempts.retry_after", ("seconds", ApiProblem.RetryAfterSeconds(retryAfter)));
}
