using System;
using System.Text;
using SteamIdPatcher.Core;

namespace SteamIdPatcher.Tests;

public class ChecksumsTests
{
    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static string DigestHex(string algo, byte[] data)
        => Checksums.ToHex(Checksums.Compute(algo, data));

    [Fact]
    public void Md5OfAbcMatchesKnownVector()
    {
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", DigestHex("md5", Ascii("abc")));
    }

    [Fact]
    public void Sha1OfAbcMatchesKnownVector()
    {
        Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", DigestHex("sha1", Ascii("abc")));
    }

    [Fact]
    public void Sha256OfAbcMatchesKnownVector()
    {
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            DigestHex("sha256", Ascii("abc")));
    }

    [Fact]
    public void Crc32Of123456789IsKnownCheckValue()
    {
        Assert.Equal(0xCBF43926u, Checksums.Crc32(Ascii("123456789")));
    }

    [Fact]
    public void ComputeCrc32ReturnsFourByteLittleEndian()
    {
        byte[] crc = Checksums.Compute("crc32", Ascii("123456789"));

        Assert.Equal(4, crc.Length);
        // 0xCBF43926 little-endian.
        Assert.Equal("2639f4cb", Checksums.ToHex(crc));
    }

    [Fact]
    public void EmptyInputChecksums()
    {
        Assert.Equal(0u, Checksums.Crc32(ReadOnlySpan<byte>.Empty));
        Assert.Equal("d41d8cd98f00b204e9800998ecf8427e", DigestHex("md5", []));
    }

    [Theory]
    [InlineData("MD5")]
    [InlineData("Md5")]
    [InlineData("SHA1")]
    [InlineData("Sha256")]
    [InlineData("CRC32")]
    public void AlgoNamesAreCaseInsensitive(string algo)
    {
        byte[] expected = Checksums.Compute(algo.ToLowerInvariant(), Ascii("abc"));
        byte[] actual = Checksums.Compute(algo, Ascii("abc"));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void UnknownAlgoThrowsArgumentException()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => Checksums.Compute("sha512", Ascii("abc")));
        Assert.Contains("sha512", ex.Message);
    }

    [Theory]
    [InlineData((string)null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NullOrEmptyAlgoThrowsArgumentException(string? algo)
    {
        Assert.Throws<ArgumentException>(() => Checksums.Compute(algo!, Ascii("abc")));
    }

    [Fact]
    public void ToHexIsLowercase()
    {
        Assert.Equal("ab00ff10", Checksums.ToHex([0xAB, 0x00, 0xFF, 0x10]));
        Assert.Equal("", Checksums.ToHex([]));
    }

    [Fact]
    public void ToHexNullThrows()
    {
        Assert.Throws<ArgumentNullException>(() => Checksums.ToHex(null!));
    }

    private static byte[] HundredBytes()
    {
        byte[] data = new byte[100];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)i;
        }

        return data;
    }

    [Fact]
    public void SliceRangeNegativeEndExcludesTailBytes()
    {
        byte[] data = HundredBytes();

        // [4, -16] = bytes 4 .. Length-16 (exclusive end), i.e. 4..84.
        byte[] slice = Checksums.SliceRange(data, 4, -16);

        Assert.Equal(80, slice.Length);
        Assert.Equal(data[4..84], slice);
        Assert.Equal((byte)4, slice[0]);
        Assert.Equal((byte)83, slice[^1]);
    }

    [Fact]
    public void SliceRangeMinusOneMeansToEnd()
    {
        byte[] data = HundredBytes();

        byte[] slice = Checksums.SliceRange(data, 4, -1);

        Assert.Equal(96, slice.Length);
        Assert.Equal(data[4..], slice);
    }

    [Fact]
    public void SliceRangePositiveEndIsExclusive()
    {
        byte[] data = HundredBytes();

        Assert.Equal(data[2..10], Checksums.SliceRange(data, 2, 10));
        Assert.Empty(Checksums.SliceRange(data, 5, 5));
        Assert.Equal(data, Checksums.SliceRange(data, 0, -1));
    }

    [Fact]
    public void SliceRangeReturnsACopy()
    {
        byte[] data = HundredBytes();

        byte[] slice = Checksums.SliceRange(data, 0, -1);
        slice[0] = 0xFF;

        Assert.Equal((byte)0, data[0]);
    }

    [Theory]
    [InlineData(-1, 10)]     // negative start
    [InlineData(101, -1)]    // start beyond end of data
    [InlineData(0, 101)]     // positive end beyond data
    [InlineData(0, -101)]    // negative end resolves before 0
    [InlineData(50, 10)]     // end before start
    [InlineData(50, -60)]    // negative end resolves to 40, before start 50
    public void SliceRangeOutOfBoundsThrows(int start, int end)
    {
        byte[] data = HundredBytes();

        Assert.Throws<ArgumentOutOfRangeException>(() => Checksums.SliceRange(data, start, end));
    }

    [Fact]
    public void SliceRangeNullDataThrows()
    {
        Assert.Throws<ArgumentNullException>(() => Checksums.SliceRange(null!, 0, -1));
    }
}
