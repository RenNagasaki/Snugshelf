using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;

namespace Snugshelf.Server.Tests;

/// <summary>API key format (D138 decision 2): <c>snk1_</c> plus 43 base64url characters of 256 random bits, stored as SHA-256 hex.</summary>
public sealed class ApiKeyFormatTests
{
    [Fact]
    public void Generated_keys_are_well_formed_48_characters_and_differ()
    {
        var keys = Enumerable.Range(0, 200).Select(_ => ApiKeyText.Generate()).ToList();

        Assert.All(keys, k => Assert.Matches("^snk1_[A-Za-z0-9_-]{43}$", k));
        Assert.All(keys, k => Assert.True(ApiKeyText.IsWellFormed(k), k));
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(48, ApiKeyFormat.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("eyJhbGciOiJFUzI1NiIsImtpZCI6IjEifQ.eyJzdWIiOiIxIn0.c2lnbmF0dXJlc2lnbmF0dXJlc2lnbmF0dXJl")]
    [InlineData("snk2_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("SNK1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]
    [InlineData("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/")]
    [InlineData("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA.")]
    [InlineData("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA ")]
    public void Malformed_values_are_rejected(string value)
    {
        Assert.False(ApiKeyText.IsWellFormed(value));
    }

    [Fact]
    public void The_reference_values_of_the_boundaries_are_as_named()
    {
        Assert.Equal(42, "snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA".Length - ApiKeyFormat.Prefix.Length);
        Assert.Equal(44, "snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA".Length - ApiKeyFormat.Prefix.Length);
        Assert.True(ApiKeyText.IsWellFormed("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));
        Assert.False(ApiKeyText.IsWellFormed(null));
    }

    [Fact]
    public void The_hash_is_the_sha256_hex_of_the_key()
    {
        const string key = "snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

        var hash = ApiKeyText.Hash(key);

        Assert.Equal(AuthService.HashToken(key), hash);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.NotEqual(hash, ApiKeyText.Hash("snk1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB"));
    }
}
