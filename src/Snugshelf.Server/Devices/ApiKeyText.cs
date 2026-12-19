using System.Buffers.Text;
using System.Security.Cryptography;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Devices;

/// <summary>Generating, checking and hashing API keys in the format of <see cref="ApiKeyFormat"/> (D138 decision 2).</summary>
public static class ApiKeyText
{
    public static string Generate() =>
        ApiKeyFormat.Prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(ApiKeyFormat.RandomBytes));

    /// <summary>Prefix, exact length and base64url characters only; says nothing about whether the key exists.</summary>
    public static bool IsWellFormed(string? value)
    {
        if (value is null || value.Length != ApiKeyFormat.Length || !value.StartsWith(ApiKeyFormat.Prefix, StringComparison.Ordinal))
            return false;
        foreach (var c in value.AsSpan(ApiKeyFormat.Prefix.Length))
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                return false;
        }
        return true;
    }

    /// <summary>SHA-256 hex, as <c>ApiKey.Hash</c> stores it.</summary>
    public static string Hash(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return AuthService.HashToken(key);
    }
}
