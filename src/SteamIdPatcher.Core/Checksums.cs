using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SteamIdPatcher.Core;

/// <summary>
/// Checksum helpers for profile checksum post-steps (SPEC §5/§7): CRC32, MD5, SHA-1 and SHA-256.
/// No external dependencies; CRC32 (IEEE 802.3, polynomial 0xEDB88320) is implemented here with a
/// generated table.
/// </summary>
public static class Checksums
{
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    /// <summary>
    /// Computes the checksum named by <paramref name="algo"/> over <paramref name="data"/>.
    /// </summary>
    /// <param name="algo">
    /// Case-insensitive algorithm name: <c>crc32</c> (returned as 4-byte little-endian),
    /// <c>md5</c>, <c>sha1</c> or <c>sha256</c>.
    /// </param>
    /// <param name="data">Bytes to checksum.</param>
    /// <returns>The raw checksum bytes (4 bytes for <c>crc32</c>, digest length otherwise).</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="algo"/> is null/empty or names an unsupported algorithm.
    /// </exception>
    public static byte[] Compute(string algo, ReadOnlySpan<byte> data)
    {
        if (string.IsNullOrWhiteSpace(algo))
        {
            throw new ArgumentException(
                "Checksum algorithm must not be null or empty. Supported algorithms: crc32, md5, sha1, sha256.",
                nameof(algo));
        }

        switch (algo.Trim().ToLowerInvariant())
        {
            case "crc32":
            {
                byte[] result = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(result, Crc32(data));
                return result;
            }
            case "md5":
                return MD5.HashData(data);
            case "sha1":
                return SHA1.HashData(data);
            case "sha256":
                return SHA256.HashData(data);
            default:
                throw new ArgumentException(
                    $"Unknown checksum algorithm '{algo}'. Supported algorithms: crc32, md5, sha1, sha256.",
                    nameof(algo));
        }
    }

    /// <summary>
    /// Computes the IEEE CRC32 of <paramref name="data"/> (same variant as PNG/ZIP:
    /// reflected, polynomial 0xEDB88320, initial value and final XOR 0xFFFFFFFF).
    /// </summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        foreach (byte b in data)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFF_FFFFu;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        const uint polynomial = 0xEDB8_8320u;

        for (uint i = 0; i < table.Length; i++)
        {
            uint entry = i;
            for (int bit = 0; bit < 8; bit++)
            {
                entry = (entry & 1) != 0
                    ? (entry >> 1) ^ polynomial
                    : entry >> 1;
            }

            table[i] = entry;
        }

        return table;
    }

    /// <summary>Returns the lowercase hex rendering of <paramref name="bytes"/>.</summary>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="bytes"/> is null.</exception>
    public static string ToHex(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// Returns a copy of the sub-range of <paramref name="data"/> described by a profile checksum
    /// range such as <c>[4, -16]</c> (SPEC §7).
    /// </summary>
    /// <remarks>
    /// <para>Semantics: <paramref name="start"/> is a zero-based inclusive index. The end is
    /// exclusive and is resolved as follows:</para>
    /// <list type="bullet">
    /// <item><c>end == -1</c> means "to the end of the data" (effective end = <c>data.Length</c>).
    /// This is a sentinel, not Python-style -1.</item>
    /// <item>Any other negative <c>end</c> means <c>data.Length + end</c> (e.g. <c>-16</c> =
    /// <c>data.Length - 16</c>, so <c>[4, -16]</c> = bytes <c>4 .. Length-16</c> exclusive-end).</item>
    /// <item>Non-negative <c>end</c> is used as-is (exclusive).</item>
    /// </list>
    /// <para>A negative <paramref name="start"/> is not interpreted relative to the end; it is
    /// rejected. Empty ranges (effective end == start) return an empty array.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="data"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="start"/> is negative or beyond the data, when the resolved end
    /// is beyond the data, or when the resolved end precedes <paramref name="start"/>.
    /// </exception>
    public static byte[] SliceRange(byte[] data, int start, int end)
    {
        ArgumentNullException.ThrowIfNull(data);

        if (start < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(start), start,
                $"SliceRange start must be >= 0 (got {start}).");
        }

        if (start > data.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(start), start,
                $"SliceRange start {start} is beyond the end of the data (length {data.Length}).");
        }

        int effectiveEnd;
        if (end == -1)
        {
            effectiveEnd = data.Length;
        }
        else if (end < 0)
        {
            effectiveEnd = data.Length + end;
        }
        else
        {
            effectiveEnd = end;
        }

        if (effectiveEnd > data.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(end), end,
                $"SliceRange end {end} is beyond the end of the data (length {data.Length}).");
        }

        if (effectiveEnd < start)
        {
            throw new ArgumentOutOfRangeException(nameof(end), end,
                $"SliceRange end {end} resolves to {effectiveEnd}, which is before start {start}.");
        }

        return data.AsSpan(start, effectiveEnd - start).ToArray();
    }
}
