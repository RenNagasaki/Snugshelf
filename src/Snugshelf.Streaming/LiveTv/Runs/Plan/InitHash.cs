using System.Security.Cryptography;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>Identity of an init segment (plan D-9): first 16 lowercase hex of SHA-256 over the init file bytes; part of the init URL.</summary>
public static class InitHash
{
    public const int Length = 16;

    public static string Of(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes))[..Length];
}
