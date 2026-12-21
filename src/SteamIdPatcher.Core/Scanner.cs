using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SteamIdPatcher.Core;

/// <summary>
/// One occurrence of a SteamID in one particular encoding.
/// </summary>
/// <param name="Encoding">Encoding name, exactly one of the names documented on <see cref="Scanner"/>.</param>
/// <param name="Offset">Zero-based byte offset of the match in the scanned data.</param>
/// <param name="Length">Length in bytes of the match.</param>
public sealed record IdMatch(string Encoding, long Offset, int Length);

/// <summary>
/// Scans raw bytes for a source <see cref="SteamId"/> represented in every encoding a save
/// file may plausibly use (SPEC §3).
/// </summary>
/// <remarks>
/// <para>Supported encoding names (exact strings):</para>
/// <list type="bullet">
/// <item><c>u64le</c> — 8-byte little-endian SteamID64.</item>
/// <item><c>u64be</c> — 8-byte big-endian SteamID64.</item>
/// <item><c>u32le</c> — 4-byte little-endian account ID.</item>
/// <item><c>u32be</c> — 4-byte big-endian account ID.</item>
/// <item><c>ascii_dec</c> — decimal SteamID64 as ASCII digits.</item>
/// <item><c>utf16le_dec</c> — decimal SteamID64 as UTF-16LE.</item>
/// <item><c>hex_string</c> — lowercase hex of the 8-byte little-endian SteamID64 bytes, as ASCII
/// (16 characters). This is a deliberate, documented choice: a hex string of an integer is
/// ambiguous (byte-swapped or not, upper/lower case), so we pin it to the little-endian byte
/// order — the in-file binary form games actually store — rendered in lowercase.</item>
/// <item><c>steamid3_ascii</c> — <c>[U:1:N]</c> as ASCII.</item>
/// <item><c>utf16le_steamid3</c> — <c>[U:1:N]</c> as UTF-16LE.</item>
/// </list>
/// <para>
/// Every encoding is reported independently: e.g. a <c>u64le</c> hit necessarily also contains a
/// <c>u32le</c> hit for the account ID at the same offset, and both are returned. Results are
/// sorted by offset ascending, then by encoding name (ordinal) for determinism.
/// </para>
/// <para>
/// False positives (SPEC §11): short patterns (especially the 4-byte account-ID encodings) will
/// match coincidental byte sequences inside unrelated binary data. A match is a candidate, not
/// proof that the bytes are a SteamID. Callers must show the matches to the user and let them
/// confirm before patching, and should prefer profile-defined offsets when a profile provides
/// them. Never guess silently.
/// </para>
/// </remarks>
public static class Scanner
{
    public const string EncodingU64Le = "u64le";
    public const string EncodingU64Be = "u64be";
    public const string EncodingU32Le = "u32le";
    public const string EncodingU32Be = "u32be";
    public const string EncodingAsciiDec = "ascii_dec";
    public const string EncodingUtf16LeDec = "utf16le_dec";
    public const string EncodingHexString = "hex_string";
    public const string EncodingSteamId3Ascii = "steamid3_ascii";
    public const string EncodingUtf16LeSteamId3 = "utf16le_steamid3";

    /// <summary>All encoding names recognised by this scanner, in canonical order.</summary>
    public static IReadOnlyList<string> AllEncodings { get; } =
    [
        EncodingU64Le,
        EncodingU64Be,
        EncodingU32Le,
        EncodingU32Be,
        EncodingAsciiDec,
        EncodingUtf16LeDec,
        EncodingHexString,
        EncodingSteamId3Ascii,
        EncodingUtf16LeSteamId3,
    ];

    private enum BoundaryKind
    {
        None,
        AsciiDigit,
        AsciiHex,
    }

    private readonly record struct Pattern(string Encoding, byte[] Bytes, BoundaryKind Boundary);

    /// <summary>
    /// Finds every occurrence of <paramref name="source"/> in <paramref name="data"/> across all
    /// supported encodings. Empty data (or no matches) yields an empty list; this never throws
    /// for non-matching input.
    /// </summary>
    /// <remarks>
    /// Warning: results may include coincidental false positives, especially for the 4-byte
    /// account-ID encodings (SPEC §11). The user must confirm matches before patching.
    /// </remarks>
    public static IReadOnlyList<IdMatch> Scan(ReadOnlySpan<byte> data, SteamId source)
        => ScanForEncodings(data, source, AllEncodings);

    /// <summary>
    /// Convenience overload forwarding to <see cref="Scan(ReadOnlySpan{byte}, SteamId)"/>.
    /// </summary>
    public static IReadOnlyList<IdMatch> Scan(byte[] data, SteamId source)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Scan((ReadOnlySpan<byte>)data, source);
    }

    /// <summary>
    /// Finds every occurrence of <paramref name="source"/> in <paramref name="data"/>, restricted
    /// to the named <paramref name="encodings"/>. Encoding names are matched case-insensitively
    /// (surrounding whitespace is ignored); unknown names simply contribute no matches.
    /// </summary>
    /// <remarks>
    /// Warning: results may include coincidental false positives, especially for the 4-byte
    /// account-ID encodings (SPEC §11). The user must confirm matches before patching.
    /// </remarks>
    public static IReadOnlyList<IdMatch> ScanForEncodings(
        ReadOnlySpan<byte> data,
        SteamId source,
        IEnumerable<string> encodings)
    {
        ArgumentNullException.ThrowIfNull(encodings);

        if (data.IsEmpty)
        {
            return [];
        }

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? name in encodings)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                wanted.Add(name.Trim());
            }
        }

        if (wanted.Count == 0)
        {
            return [];
        }

        var results = new List<IdMatch>();
        foreach (Pattern pattern in BuildPatterns(source))
        {
            if (!wanted.Contains(pattern.Encoding))
            {
                continue;
            }

            FindAll(data, pattern, results);
        }

        results.Sort(static (a, b) =>
        {
            int byOffset = a.Offset.CompareTo(b.Offset);
            return byOffset != 0 ? byOffset : string.CompareOrdinal(a.Encoding, b.Encoding);
        });

        return results;
    }

    private static List<Pattern> BuildPatterns(SteamId source)
    {
        byte[] u64Le = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(u64Le, source.Value64);

        byte[] u64Be = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(u64Be, source.Value64);

        byte[] u32Le = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32Le, source.AccountId);

        byte[] u32Be = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(u32Be, source.AccountId);

        string decimalString = source.ToDecimalString();
        if (string.IsNullOrEmpty(decimalString))
        {
            decimalString = source.Value64.ToString(CultureInfo.InvariantCulture);
        }

        string steamId3String = source.ToSteamId3String();
        if (string.IsNullOrEmpty(steamId3String))
        {
            steamId3String = $"[U:1:{source.AccountId.ToString(CultureInfo.InvariantCulture)}]";
        }

        // hex_string: lowercase hex of the 8-byte little-endian SteamID64 bytes, as ASCII
        // (see class remarks for why this byte order/casing was chosen).
        byte[] hexString = Encoding.ASCII.GetBytes(Convert.ToHexString(u64Le).ToLowerInvariant());

        return
        [
            new Pattern(EncodingU64Le, u64Le, BoundaryKind.None),
            new Pattern(EncodingU64Be, u64Be, BoundaryKind.None),
            new Pattern(EncodingU32Le, u32Le, BoundaryKind.None),
            new Pattern(EncodingU32Be, u32Be, BoundaryKind.None),
            new Pattern(EncodingAsciiDec, Encoding.ASCII.GetBytes(decimalString), BoundaryKind.AsciiDigit),
            new Pattern(EncodingUtf16LeDec, Encoding.Unicode.GetBytes(decimalString), BoundaryKind.None),
            new Pattern(EncodingHexString, hexString, BoundaryKind.AsciiHex),
            new Pattern(EncodingSteamId3Ascii, Encoding.ASCII.GetBytes(steamId3String), BoundaryKind.None),
            new Pattern(EncodingUtf16LeSteamId3, Encoding.Unicode.GetBytes(steamId3String), BoundaryKind.None),
        ];
    }

    private static void FindAll(ReadOnlySpan<byte> data, Pattern pattern, List<IdMatch> results)
    {
        ReadOnlySpan<byte> needle = pattern.Bytes;
        if (needle.IsEmpty || needle.Length > data.Length)
        {
            return;
        }

        int searchFrom = 0;
        while (searchFrom <= data.Length - needle.Length)
        {
            int relative = data[searchFrom..].IndexOf(needle);
            if (relative < 0)
            {
                return;
            }

            int offset = searchFrom + relative;
            if (PassesBoundary(data, offset, needle.Length, pattern.Boundary))
            {
                results.Add(new IdMatch(pattern.Encoding, offset, needle.Length));
            }

            // Advance by one byte so overlapping occurrences are also found.
            searchFrom = offset + 1;
        }
    }

    private static bool PassesBoundary(ReadOnlySpan<byte> data, int offset, int length, BoundaryKind boundary)
    {
        if (boundary == BoundaryKind.None)
        {
            return true;
        }

        bool beforeOk = offset == 0 || !IsBoundaryBlockingByte(data[offset - 1], boundary);
        int end = offset + length;
        bool afterOk = end == data.Length || !IsBoundaryBlockingByte(data[end], boundary);
        return beforeOk && afterOk;
    }

    private static bool IsAsciiDigit(byte b) => b >= (byte)'0' && b <= (byte)'9';

    private static bool IsAsciiHexDigit(byte b) =>
        IsAsciiDigit(b)
        || (b >= (byte)'a' && b <= (byte)'f')
        || (b >= (byte)'A' && b <= (byte)'F');

    private static bool IsBoundaryBlockingByte(byte b, BoundaryKind boundary) => boundary switch
    {
        BoundaryKind.AsciiDigit => IsAsciiDigit(b),
        BoundaryKind.AsciiHex => IsAsciiHexDigit(b),
        _ => false,
    };
}
