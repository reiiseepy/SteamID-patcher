using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using SteamIdPatcher.Core;

namespace SteamIdPatcher.Tests;

public class ScannerTests
{
    // 76561197960265728 + 52079950 (the SPEC §3 example account).
    private static readonly SteamId Source = new(76561198012345678UL);

    private const ulong AccountId = 52079950UL;

    private static byte[] U64Le()
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, Source.Value64);
        return bytes;
    }

    private static byte[] U64Be()
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, Source.Value64);
        return bytes;
    }

    private static byte[] U32Le()
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)AccountId);
        return bytes;
    }

    private static byte[] U32Be()
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)AccountId);
        return bytes;
    }

    private static string DecimalString() => Source.Value64.ToString();

    private static string HexString() => Convert.ToHexString(U64Le()).ToLowerInvariant();

    /// <summary>Builds data: 3 filler bytes, payload at offset 3, 2 filler bytes.</summary>
    private static byte[] Fixture(byte[] payload)
    {
        byte[] data = new byte[3 + payload.Length + 2];
        data[0] = 0xAB;
        data[1] = 0xAB;
        data[2] = 0xAB;
        payload.CopyTo(data, 3);
        data[^2] = 0xCD;
        data[^1] = 0xCD;
        return data;
    }

    private static IReadOnlyList<IdMatch> ScanOnly(byte[] data, string encoding)
        => Scanner.ScanForEncodings(data, Source, [encoding]);

    [Fact]
    public void FindsU64LeAtKnownOffset()
    {
        byte[] data = Fixture(U64Le());

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "u64le");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(8, match.Length);
        Assert.Equal("u64le", match.Encoding);
    }

    [Fact]
    public void FindsU64BeAtKnownOffset()
    {
        byte[] data = Fixture(U64Be());

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "u64be");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(8, match.Length);
    }

    [Fact]
    public void FindsU32LeAccountIdAtKnownOffset()
    {
        byte[] data = Fixture(U32Le());

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "u32le");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(4, match.Length);
    }

    [Fact]
    public void FindsU32BeAccountIdAtKnownOffset()
    {
        byte[] data = Fixture(U32Be());

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "u32be");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(4, match.Length);
    }

    [Fact]
    public void FindsAsciiDecimalAtKnownOffset()
    {
        byte[] data = Fixture(Encoding.ASCII.GetBytes(DecimalString()));

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "ascii_dec");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(DecimalString().Length, match.Length);
    }

    [Fact]
    public void FindsUtf16LeDecimalAtKnownOffset()
    {
        byte[] payload = Encoding.Unicode.GetBytes(DecimalString());
        byte[] data = Fixture(payload);

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "utf16le_dec");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(payload.Length, match.Length);
    }

    [Fact]
    public void FindsHexStringAtKnownOffset()
    {
        string hex = HexString();
        Assert.Equal(16, hex.Length);
        byte[] data = Fixture(Encoding.ASCII.GetBytes(hex));

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "hex_string");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(16, match.Length);
    }

    [Fact]
    public void FindsSteamId3AsciiAtKnownOffset()
    {
        byte[] payload = Encoding.ASCII.GetBytes("[U:1:52079950]");
        byte[] data = Fixture(payload);

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "steamid3_ascii");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(payload.Length, match.Length);
    }

    [Fact]
    public void FindsUtf16LeSteamId3AtKnownOffset()
    {
        byte[] payload = Encoding.Unicode.GetBytes("[U:1:52079950]");
        byte[] data = Fixture(payload);

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "utf16le_steamid3");

        IdMatch match = Assert.Single(matches);
        Assert.Equal(3L, match.Offset);
        Assert.Equal(payload.Length, match.Length);
    }

    [Fact]
    public void U64LeHitAlsoReportsContainedU32LeHitAtSameOffset()
    {
        byte[] data = Fixture(U64Le());

        IReadOnlyList<IdMatch> matches = Scanner.Scan(data, Source);

        Assert.Contains(matches, m => m.Encoding == "u64le" && m.Offset == 3 && m.Length == 8);
        // The low 4 bytes of a u64le SteamID64 are exactly the little-endian account ID.
        Assert.Contains(matches, m => m.Encoding == "u32le" && m.Offset == 3 && m.Length == 4);
    }

    [Fact]
    public void AsciiDecimalInsideLongerDigitRunDoesNotMatch()
    {
        // 18-digit number whose last 17 digits are the decimal SteamID64.
        byte[] prefixed = Encoding.ASCII.GetBytes("9" + DecimalString());
        Assert.Empty(ScanOnly(prefixed, "ascii_dec"));

        // 18-digit number whose first 17 digits are the decimal SteamID64.
        byte[] suffixed = Encoding.ASCII.GetBytes(DecimalString() + "9");
        Assert.Empty(ScanOnly(suffixed, "ascii_dec"));
    }

    [Fact]
    public void AsciiDecimalAtFileEdgesAndBesideNonDigitsMatches()
    {
        // Whole file is exactly the ID (both edges).
        IReadOnlyList<IdMatch> exact = ScanOnly(Encoding.ASCII.GetBytes(DecimalString()), "ascii_dec");
        IdMatch exactMatch = Assert.Single(exact);
        Assert.Equal(0L, exactMatch.Offset);

        // Surrounded by non-digit characters.
        byte[] surrounded = Encoding.ASCII.GetBytes(" " + DecimalString() + "\"");
        IReadOnlyList<IdMatch> matches = ScanOnly(surrounded, "ascii_dec");
        IdMatch match = Assert.Single(matches);
        Assert.Equal(1L, match.Offset);
    }

    [Fact]
    public void HexStringInsideLongerHexRunDoesNotMatch()
    {
        string hex = HexString();

        Assert.Empty(ScanOnly(Encoding.ASCII.GetBytes("a" + hex), "hex_string"));
        Assert.Empty(ScanOnly(Encoding.ASCII.GetBytes(hex + "F"), "hex_string"));
    }

    [Fact]
    public void MultipleOccurrencesAreAllReported()
    {
        byte[] payload = U64Le();
        byte[] data = new byte[3 + payload.Length + 2 + payload.Length + 1];
        Array.Fill(data, (byte)0xEE);
        payload.CopyTo(data, 3);
        int secondOffset = 3 + payload.Length + 2;
        payload.CopyTo(data, secondOffset);

        IReadOnlyList<IdMatch> matches = ScanOnly(data, "u64le");

        Assert.Equal(2, matches.Count);
        Assert.Equal(3L, matches[0].Offset);
        Assert.Equal((long)secondOffset, matches[1].Offset);
    }

    [Fact]
    public void ScanForEncodingsFiltersByEncodingName()
    {
        byte[] ascii = Encoding.ASCII.GetBytes(DecimalString());
        byte[] data = new byte[2 + U64Le().Length + 2 + ascii.Length + 2];
        Array.Fill(data, (byte)0xEE);
        U64Le().CopyTo(data, 2);
        ascii.CopyTo(data, 2 + U64Le().Length + 2);

        IReadOnlyList<IdMatch> onlyAscii = Scanner.ScanForEncodings(data, Source, ["ascii_dec"]);
        Assert.NotEmpty(onlyAscii);
        Assert.All(onlyAscii, m => Assert.Equal("ascii_dec", m.Encoding));

        IReadOnlyList<IdMatch> onlyU64Le = Scanner.ScanForEncodings(data, Source, ["u64le"]);
        Assert.NotEmpty(onlyU64Le);
        Assert.All(onlyU64Le, m => Assert.Equal("u64le", m.Encoding));
    }

    [Fact]
    public void ResultsAreSortedByOffsetThenEncoding()
    {
        byte[] data = Fixture(U64Le());

        IReadOnlyList<IdMatch> matches = Scanner.Scan(data, Source);

        Assert.True(matches.Count > 1);
        for (int i = 1; i < matches.Count; i++)
        {
            bool ordered = matches[i - 1].Offset < matches[i].Offset
                || (matches[i - 1].Offset == matches[i].Offset
                    && string.CompareOrdinal(matches[i - 1].Encoding, matches[i].Encoding) <= 0);
            Assert.True(ordered, $"matches[{i - 1}] and matches[{i}] are out of order");
        }
    }

    [Fact]
    public void EmptyDataReturnsNoMatches()
    {
        Assert.Empty(Scanner.Scan(ReadOnlySpan<byte>.Empty, Source));
        Assert.Empty(Scanner.Scan(Array.Empty<byte>(), Source));
        Assert.Empty(Scanner.ScanForEncodings(ReadOnlySpan<byte>.Empty, Source, ["u64le", "ascii_dec"]));
    }

    [Fact]
    public void DataWithNoOccurrenceReturnsNoMatches()
    {
        byte[] data = new byte[64];
        Array.Fill(data, (byte)0xEE);

        Assert.Empty(Scanner.Scan(data, Source));
    }

    [Fact]
    public void UnknownEncodingNameContributesNoMatches()
    {
        byte[] data = Fixture(U64Le());

        Assert.Empty(ScanOnly(data, "not_an_encoding"));
    }
}
