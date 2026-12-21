using System.Buffers.Binary;
using System.Text;
using SteamIdPatcher.Core;
using Xunit;

namespace SteamIdPatcher.Tests;

/// <summary>
/// Tests for the BND4 container reader using a synthetic fake BND4 file
/// (see <see cref="FakeBnd4Builder"/>), laid out to match the header/record
/// layout observed in a real DS2 save.
/// </summary>
/// <remarks>
/// Synthetic fixtures only: they validate the parser's round-trips
/// independently of the exact real-game constants (header/record sizes, entry
/// stride, name base). Verification against a real file with the
/// disassembly-derived constants is a parent/integration step once the
/// constants agent reports — see the PENDING-CONSTANT notes on
/// <see cref="Bnd4"/> and <see cref="Bnd4Layout"/>.
/// </remarks>
public class Bnd4Tests
{
    private static byte[] FakeFile() => FakeBnd4Builder.Build(
        ("USER_DATA000", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }),
        ("USER_DATA001", new byte[] { 9, 9, 9 }));

    [Fact]
    public void Parse_FakeFile_EntriesHaveCorrectNamesOffsetsAndSizes()
    {
        byte[] raw = FakeFile();

        Bnd4File file = Bnd4.Parse(raw);

        Assert.Equal(2, file.Entries.Count);
        Assert.Equal("USER_DATA000", file.Entries[0].Name);
        Assert.Equal("USER_DATA001", file.Entries[1].Name);
        Assert.Equal(8, file.Entries[0].Size);
        Assert.Equal(3, file.Entries[1].Size);
        Assert.Equal(file.Entries[0].DataOffset + file.Entries[0].Size, file.Entries[1].DataOffset);
        Assert.Equal(file.Entries[1].DataOffset + file.Entries[1].Size, raw.Length);
        Assert.Equal(raw, file.RawBytes);
        Assert.NotSame(raw, file.RawBytes);
    }

    [Fact]
    public void GetEntryRaw_ByIndexAndByName_ReturnsPayloadCopies()
    {
        Bnd4File file = Bnd4.Parse(FakeFile());

        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, Bnd4.GetEntryRaw(file, 0));
        Assert.Equal(new byte[] { 9, 9, 9 }, Bnd4.GetEntryRaw(file, "USER_DATA001"));
    }

    [Fact]
    public void Parse_BadMagic_ThrowsInvalidData()
    {
        byte[] raw = FakeFile();
        raw[0] = (byte)'X';

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => Bnd4.Parse(raw));
        Assert.Contains("Not a valid BND4", ex.Message);
    }

    [Fact]
    public void Parse_Empty_ThrowsInvalidData()
    {
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => Bnd4.Parse(ReadOnlySpan<byte>.Empty));
        Assert.Contains("Not a valid BND4", ex.Message);
    }

    [Fact]
    public void Parse_TruncatedHeader_ThrowsInvalidData()
    {
        byte[] truncated = FakeFile()[..10]; // magic plus part of the count field

        Assert.Throws<InvalidDataException>(() => Bnd4.Parse(truncated));
    }

    [Fact]
    public void Parse_TruncatedEntryTable_ThrowsInvalidData()
    {
        byte[] truncated = FakeFile()[..100]; // header + part of the first record

        Assert.Throws<InvalidDataException>(() => Bnd4.Parse(truncated));
    }

    [Fact]
    public void Parse_TruncatedEntryPayload_ThrowsInvalidData()
    {
        byte[] raw = FakeFile();
        byte[] truncated = raw[..^1]; // last entry's payload runs past EOF

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => Bnd4.Parse(truncated));
        Assert.Contains("outside the data", ex.Message);
    }

    [Fact]
    public void GetEntryRaw_UnknownName_ThrowsInvalidData()
    {
        Bnd4File file = Bnd4.Parse(FakeFile());

        Assert.Throws<InvalidDataException>(() => Bnd4.GetEntryRaw(file, "NO_SUCH_ENTRY"));
    }

    [Fact]
    public void GetEntryRaw_IndexOutOfRange_ThrowsArgumentOutOfRange()
    {
        Bnd4File file = Bnd4.Parse(FakeFile());

        Assert.Throws<ArgumentOutOfRangeException>(() => Bnd4.GetEntryRaw(file, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => Bnd4.GetEntryRaw(file, -1));
    }
}

/// <summary>
/// Builds a minimal fake BND4 file using the layout the parser defaults to
/// (the layout observed in a real DS2 save): 64-byte header
/// (<c>&lt;4sIII</c> + entries-offset field + version string), 32-byte
/// <c>&lt;IiQIIQ</c> records (size at +8, data offset at +16, name offset at
/// +20), UTF-16LE null-terminated names, then the entry payloads packed.
/// Synthetic test fixture builder only — not shipped engine code.
/// </summary>
internal static class FakeBnd4Builder
{
    public const int HeaderSize = 64;
    public const int EntryStride = 32;

    public static byte[] Build(params (string Name, byte[] Payload)[] entries)
    {
        int namesOffset = HeaderSize + entries.Length * EntryStride;

        var nameOffsets = new int[entries.Length];

        // Compute name/data offsets in one pass.
        int cursor = namesOffset;
        for (int i = 0; i < entries.Length; i++)
        {
            nameOffsets[i] = cursor;
            cursor += (entries[i].Name.Length + 1) * 2;
        }

        int dataOffset = cursor;
        var dataOffsets = new int[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            dataOffsets[i] = dataOffset;
            dataOffset += entries[i].Payload.Length;
        }

        byte[] file = new byte[dataOffset];

        // Header (mirrors the real file's field values where known).
        "BND4"u8.CopyTo(file.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 65536);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)entries.Length);
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(16), HeaderSize);
        Encoding.ASCII.GetBytes("14e503cb").CopyTo(file.AsSpan(24));
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(32), EntryStride);
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(40), dataOffsets.Length > 0 ? dataOffsets[0] : dataOffset);
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(48), 8193);

        // Records + names + payloads.
        for (int i = 0; i < entries.Length; i++)
        {
            int record = HeaderSize + i * EntryStride;
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(record), 80);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(record + 4), -1);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(record + 8), (ulong)entries[i].Payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(record + 16), (uint)dataOffsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(record + 20), (uint)nameOffsets[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(record + 24), 0);

            Encoding.Unicode.GetBytes(entries[i].Name).CopyTo(file.AsSpan(nameOffsets[i]));
            entries[i].Payload.CopyTo(file.AsSpan(dataOffsets[i]));
        }

        return file;
    }
}
