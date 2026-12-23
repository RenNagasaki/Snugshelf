using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Snugshelf.Server.Auth;

/// <summary>Passwort-Hashes mit Argon2id (§11) im PHC-Format, die Parameter stehen im Hash.</summary>
public interface IPasswordHasher
{
    string Hash(string password);

    /// <summary>
    /// Prüft in annähernd gleicher Zeit, auch ohne gespeicherten Hash (<paramref name="hash"/> leer oder <c>null</c>
    /// prüft gegen einen Platzhalter und gibt <c>false</c>), damit die Antwortzeit keinen Namen verrät.
    /// </summary>
    bool Verify(string password, string? hash);

    /// <summary>Der Hash nutzt ältere Parameter und sollte nach einer gelungenen Prüfung ersetzt werden.</summary>
    bool NeedsRehash(string hash);
}

/// <summary>
/// Parameter für neue Hashes. Standard nach OWASP (19 MiB, 2 Durchläufe, 1 Lane). Keine Einstellung in §9, Tests
/// setzen sie per <c>services.Configure</c> herab.
/// </summary>
public sealed class PasswordHashOptions
{
    public int MemoryKib { get; set; } = 19 * 1024;

    public int Iterations { get; set; } = 2;

    public int Parallelism { get; set; } = 1;
}

public sealed class Argon2idPasswordHasher : IPasswordHasher
{
    private const string Prefix = "$argon2id$v=19$";
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    private readonly PasswordHashOptions _options;
    private readonly Lazy<string> _placeholder;

    public Argon2idPasswordHasher(IOptions<PasswordHashOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _placeholder = new Lazy<string>(() => Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(16))));
    }

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var parameters = new Parameters(_options.MemoryKib, _options.Iterations, _options.Parallelism);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Compute(password, salt, parameters, HashBytes);
        return string.Create(CultureInfo.InvariantCulture,
            $"{Prefix}m={parameters.MemoryKib},t={parameters.Iterations},p={parameters.Parallelism}${Encode(salt)}${Encode(hash)}");
    }

    public bool Verify(string password, string? hash)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (string.IsNullOrEmpty(hash) || !TryParse(hash, out var parameters, out var salt, out var expected))
        {
            TryParse(_placeholder.Value, out parameters, out salt, out expected);
            Compute(password, salt, parameters, expected.Length);
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(Compute(password, salt, parameters, expected.Length), expected);
    }

    public bool NeedsRehash(string hash) =>
        !TryParse(hash, out var parameters, out _, out _)
        || parameters != new Parameters(_options.MemoryKib, _options.Iterations, _options.Parallelism);

    private static byte[] Compute(string password, byte[] salt, Parameters parameters, int length)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = parameters.MemoryKib,
            Iterations = parameters.Iterations,
            DegreeOfParallelism = parameters.Parallelism,
        };
        return argon.GetBytes(length);
    }

    private static bool TryParse(string text, out Parameters parameters, out byte[] salt, out byte[] hash)
    {
        parameters = default;
        salt = [];
        hash = [];
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        var parts = text[Prefix.Length..].Split('$');
        if (parts.Length != 3)
            return false;
        var values = parts[0].Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0, StringComparer.Ordinal);
        if (!values.TryGetValue("m", out var m) || !values.TryGetValue("t", out var t) || !values.TryGetValue("p", out var p)
            || m < 8 || t < 1 || p < 1)
            return false;
        try
        {
            salt = Decode(parts[1]);
            hash = Decode(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }
        parameters = new Parameters(m, t, p);
        return salt.Length >= 8 && hash.Length >= 16;
    }

    // PHC: Base64 ohne Auffüllung.
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] Decode(string text) => Convert.FromBase64String(text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='));

    private readonly record struct Parameters(int MemoryKib, int Iterations, int Parallelism);
}

/// <summary>Regeln für Namen und Passwörter neuer Konten (Setup, Einladung, Passwortwechsel).</summary>
public static class AccountRules
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 1024;

    /// <summary>Titel der 400er zu <see cref="CheckPassword"/> und <see cref="CheckName"/>.</summary>
    public static readonly string PasswordRuleText = $"The password must have {MinPasswordLength} to {MaxPasswordLength} characters.";

    public static readonly string NameRuleText = $"The user name must have 1 to {Core.Entities.User.MaxNameLength} characters without control characters.";

    /// <summary>The server texts of <see cref="PasswordRuleText"/> and <see cref="NameRuleText"/> (D173).</summary>
    public static readonly Core.Problems.ProblemText PasswordRule =
        Core.Problems.ProblemText.Of("problems.auth.password_invalid.length", ("min", MinPasswordLength), ("max", MaxPasswordLength));

    public static readonly Core.Problems.ProblemText NameRule =
        Core.Problems.ProblemText.Of("problems.user.name_invalid.auth_length", ("max", Core.Entities.User.MaxNameLength));

    /// <summary>Fehlercode oder <c>null</c>.</summary>
    public static string? CheckPassword(string? password) =>
        password is null || password.Length < MinPasswordLength || password.Length > MaxPasswordLength ? Http.ProblemCodes.PasswordInvalid : null;

    /// <summary>Fehlercode oder <c>null</c>: 1 bis 64 Zeichen nach dem Trimmen, keine Steuerzeichen.</summary>
    public static string? CheckName(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > Core.Entities.User.MaxNameLength || trimmed.Any(char.IsControl)
            ? Http.ProblemCodes.NameInvalid
            : null;
    }
}
