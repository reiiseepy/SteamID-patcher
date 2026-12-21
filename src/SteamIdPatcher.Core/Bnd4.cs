using System.Buffers.Binary;
using System.Text;

namespace SteamIdPatcher.Core;

/// <summary>
/// One entry of a BND4 container: its (UTF-16LE) name and the absolute
/// offset/size of its data payload inside the raw file bytes.
/// </summary>
/// <param name="Name">Entry name decoded from UTF-16LE at the entry's name offset.</param>
/// <param name="DataOffset">Absolute byte offset of the entry payload in the file.</param>
/// <param name="Size">Length in bytes of the entry payload.</param>
public sealed record Bnd4Entry(string Name, long DataOffset, long Size);

/// <summary>
/// A parsed BND4 file: the complete raw bytes plus the entry table.
/// </summary>
/// <remarks>
/// <see cref="RawBytes"/> is retained verbatim so callers can splice a
/// replacement entry payload into a copy of the file (see
/// <see cref="FromSoftSave.ReplaceBytesInRawFile"/>) while every other byte —
/// header, records, names, other entries — stays byte-identical. This type
/// deliberately does not rebuild/rewrite the container.
/// </remarks>
/// <param name="RawBytes">A copy of the complete file bytes that were parsed.</param>
/// <param name="Entries">The entry table, in file order.</param>
public sealed record Bnd4File(byte[] RawBytes, IReadOnlyList<Bnd4Entry> Entries);

/// <summary>
/// Configurable byte layout of a BND4 file. The defaults describe the layout
/// observed in a real Dark Souls II save (<c>DS2SOFS0000.sl2</c>); see the
/// PENDING-CONSTANT notes on <see cref="Bnd4"/>.
/// </summary>
/// <param name="EntryCountOffset">
/// Offset of the little-endian <c>uint32</c> entry-count field (12 in the real file;
/// the fourth field of the reference header struct <c>&lt;4sIII</c>: magic, then three
/// uint32 fields, the last of which is the count = 23 = <c>0x17</c>).
/// </param>
/// <param name="EntriesOffsetFieldOffset">
/// Offset of a little-endian <c>uint64</c> field holding the absolute offset of the
/// entry-record table (16 in the real file, value 64). Set to a negative value to
/// ignore the field and always use <paramref name="FixedEntriesOffset"/>.
/// </param>
/// <param name="FixedEntriesOffset">
/// Entry-table offset used when <paramref name="EntriesOffsetFieldOffset"/> is
/// disabled or contains zero.
/// </param>
/// <param name="EntryStride">Size in bytes of one entry record (32 in the real file).</param>
/// <param name="SizeFieldOffset">
/// Offset of the little-endian <c>uint64</c> entry-payload-size field within a record
/// (8 in the real file).
/// </param>
/// <param name="DataOffsetFieldOffset">
/// Offset of the little-endian <c>uint32</c> absolute data-offset field within a
/// record (16 in the real file).
/// </param>
/// <param name="NameOffsetFieldOffset">
/// Offset of the little-endian <c>uint32</c> absolute name-offset field within a
/// record (20 in the real file).
/// </param>
public sealed record Bnd4Layout(
    int EntryCountOffset = 12,
    int EntriesOffsetFieldOffset = 16,
    long FixedEntriesOffset = 64,
    int EntryStride = 32,
    int SizeFieldOffset = 8,
    int DataOffsetFieldOffset = 16,
    int NameOffsetFieldOffset = 20)
{
    /// <summary>The layout matching the real DS2 <c>.sl2</c> file inspected for this implementation.</summary>
    public static Bnd4Layout Default { get; } = new();
}

/// <summary>
/// Minimal, strict reader for FromSoftware BND4 containers (DS2/DS3/Elden Ring
/// style <c>.sl2</c> saves): validates the <c>BND4</c> magic, reads the entry
/// count, walks the entry-record table and decodes the UTF-16LE entry names.
/// Entry payloads are returned raw — decrypting them is
/// <see cref="FromSoftSave"/>'s job.
/// </summary>
/// <remarks>
/// <para><b>PENDING-CONSTANT assumptions</b> (parent: verify against the
/// disassembly agent's constants before wiring a real-game profile; every item
/// below was instead cross-checked against the first ~1.5 KB of a real DS2 save,
/// read read-only):</para>
/// <list type="bullet">
/// <item>Header: struct <c>&lt;4sIII</c> — magic <c>BND4</c> at 0, three LE uint32
/// fields at 4, 8 and 12; the field at 12 is the entry count (real file: 23).
/// Bytes 16..63 are a wider header extension the reference does not describe;
/// this parser only uses the <c>uint64</c> at 16 as the entry-table offset
/// (real file: 64). The remaining extension fields (an 8-byte ASCII version
/// string at 24, <c>uint64</c> values 32 / 1408 / 8193 / 0 at 32/40/48/56) are
/// ignored and preserved verbatim in <see cref="Bnd4File.RawBytes"/>.
/// <b>PENDING:</b> exact semantics of header bytes 4..11 and 24..63.</item>
/// <item>Entry records: 32-byte stride starting at the entries offset (64);
/// record struct <c>&lt;IiQIIQ</c> — <c>uint32</c> at +0 (value 80 for every real
/// entry; semantics unknown, <b>PENDING</b>), <c>int32</c> at +4 (−1 for every
/// real entry; semantics unknown, <b>PENDING</b>), <c>uint64</c> payload size at
/// +8, <c>uint32</c> absolute data offset at +16, <c>uint32</c> absolute name
/// offset at +20, <c>uint64</c> at +24 (0 in the real file; <b>PENDING</b>).
/// Size/data-offset/name-offset semantics are evidenced by the real file: e.g.
/// entry sizes exactly equal the gaps between successive data offsets, the last
/// entry ends exactly at EOF, and name offsets step by the UTF-16LE name
/// lengths (26 bytes for <c>USER_DATA000</c> …).</item>
/// <item>Names: UTF-16LE, null-terminated, at the absolute name offset
/// (not relative to a names region). <b>PENDING:</b> whether any other BND4
/// variant uses a relative name base — <see cref="Bnd4Layout"/> can be adjusted
/// if the disassembly reports one.</item>
/// </list>
/// <para>All offsets/sizes are bounds-checked against the input length;
/// violations throw <see cref="InvalidDataException"/> naming the offending
/// offsets. Full container rebuild/write is intentionally out of scope.</para>
/// </remarks>
public static class Bnd4
{
    /// <summary>The required magic bytes at offset 0.</summary>
    public const string Magic = "BND4";

    /// <summary>
    /// Parses a BND4 file from its complete bytes using the
    /// <see cref="Bnd4Layout.Default"/> layout.
    /// </summary>
    /// <param name="data">The complete file contents.</param>
    /// <returns>The parsed file: raw bytes plus the entry table.</returns>
    /// <exception cref="InvalidDataException">
    /// The data is empty, does not start with <c>BND4</c>, is truncated, or an
    /// entry record / name / payload offset or size lies outside the data.
    /// </exception>
    public static Bnd4File Parse(ReadOnlySpan<byte> data) => Parse(data, Bnd4Layout.Default);

    /// <summary>
    /// Parses a BND4 file from its complete bytes using an explicit layout.
    /// </summary>
    /// <param name="data">The complete file contents.</param>
    /// <param name="layout">The byte layout to parse with.</param>
    /// <returns>The parsed file: raw bytes plus the entry table.</returns>
    /// <exception cref="InvalidDataException">
    /// The data is empty, does not start with <c>BND4</c>, is truncated, or an
    /// entry record / name / payload offset or size lies outside the data.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The layout itself is nonsensical (non-positive stride or record field
    /// offsets outside the stride).
    /// </exception>
    public static Bnd4File Parse(ReadOnlySpan<byte> data, Bnd4Layout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ValidateLayout(layout);

        if (data.Length < Magic.Length || !data[..Magic.Length].SequenceEqual("BND4"u8))
        {
            throw new InvalidDataException(
                "Not a valid BND4 file: expected 'BND4' magic at offset 0" +
                (data.Length == 0 ? " but the data is empty." : $", got 0x{Convert.ToHexString(data[..Math.Min(4, data.Length)])}."));
        }

        if (data.Length < layout.EntryCountOffset + 4)
        {
            throw new InvalidDataException(
                $"Not a valid BND4 file: truncated header — entry count field at offset {layout.EntryCountOffset} " +
                $"needs 4 bytes but the data is only {data.Length} bytes long.");
        }

        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(data[layout.EntryCountOffset..]);

        long entriesOffset = ResolveEntriesOffset(data, layout);
        long tableBytes = (long)entryCount * layout.EntryStride;
        if (entriesOffset > data.Length || tableBytes > data.Length - entriesOffset)
        {
            throw new InvalidDataException(
                $"Not a valid BND4 file: truncated entry table — {entryCount} entries of {layout.EntryStride} bytes " +
                $"at offset {entriesOffset} end at {entriesOffset + tableBytes}, beyond the data length {data.Length}.");
        }

        var entries = new List<Bnd4Entry>(entryCount > int.MaxValue ? int.MaxValue : (int)entryCount);
        for (uint i = 0; i < entryCount; i++)
        {
            long recordOffset = entriesOffset + (long)i * layout.EntryStride;

            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(
                data.Slice(checked((int)(recordOffset + layout.SizeFieldOffset)), 8));
            uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(
                data.Slice(checked((int)(recordOffset + layout.DataOffsetFieldOffset)), 4));
            uint nameOffset = BinaryPrimitives.ReadUInt32LittleEndian(
                data.Slice(checked((int)(recordOffset + layout.NameOffsetFieldOffset)), 4));

            if (dataOffset > data.Length || size > (ulong)data.Length - dataOffset)
            {
                throw new InvalidDataException(
                    $"Not a valid BND4 file: entry {i} payload at offset {dataOffset} with size {size} " +
                    $"lies outside the data (length {data.Length}).");
            }

            string name = ReadName(data, nameOffset, entryIndex: i);
            entries.Add(new Bnd4Entry(name, dataOffset, checked((long)size)));
        }

        return new Bnd4File(data.ToArray(), entries);
    }

    /// <summary>
    /// Returns the entry at <paramref name="index"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the entry table.</exception>
    public static Bnd4Entry GetEntry(Bnd4File file, int index)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (index < 0 || index >= file.Entries.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index), index,
                $"Entry index {index} is outside the entry table (count {file.Entries.Count}).");
        }

        return file.Entries[index];
    }

    /// <summary>
    /// Returns the first entry with the given (ordinal, case-sensitive) name.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> or <paramref name="name"/> is null.</exception>
    /// <exception cref="InvalidDataException">No entry has that name.</exception>
    public static Bnd4Entry GetEntry(Bnd4File file, string name)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(name);

        foreach (Bnd4Entry entry in file.Entries)
        {
            if (string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        throw new InvalidDataException($"BND4 entry '{name}' was not found (entries: {string.Join(", ", file.Entries.Select(e => e.Name))}).");
    }

    /// <summary>
    /// Returns a copy of the raw payload bytes of the entry at <paramref name="index"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the entry table.</exception>
    /// <exception cref="InvalidDataException">The entry payload lies outside <see cref="Bnd4File.RawBytes"/>.</exception>
    public static byte[] GetEntryRaw(Bnd4File file, int index)
    {
        Bnd4Entry entry = GetEntry(file, index);
        return SliceEntry(file, entry);
    }

    /// <summary>
    /// Returns a copy of the raw payload bytes of the first entry with the
    /// given (ordinal, case-sensitive) name.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> or <paramref name="name"/> is null.</exception>
    /// <exception cref="InvalidDataException">
    /// No entry has that name, or the entry payload lies outside <see cref="Bnd4File.RawBytes"/>.
    /// </exception>
    public static byte[] GetEntryRaw(Bnd4File file, string name)
    {
        Bnd4Entry entry = GetEntry(file, name);
        return SliceEntry(file, entry);
    }

    private static byte[] SliceEntry(Bnd4File file, Bnd4Entry entry)
    {
        byte[] raw = file.RawBytes;
        if (entry.DataOffset < 0 || entry.Size < 0 || entry.DataOffset > raw.Length || entry.Size > raw.Length - entry.DataOffset)
        {
            throw new InvalidDataException(
                $"BND4 entry '{entry.Name}' payload at offset {entry.DataOffset} with size {entry.Size} " +
                $"lies outside the raw data (length {raw.Length}).");
        }

        return raw.AsSpan(checked((int)entry.DataOffset), checked((int)entry.Size)).ToArray();
    }

    private static long ResolveEntriesOffset(ReadOnlySpan<byte> data, Bnd4Layout layout)
    {
        if (layout.EntriesOffsetFieldOffset >= 0 && data.Length >= layout.EntriesOffsetFieldOffset + 8)
        {
            ulong fieldValue = BinaryPrimitives.ReadUInt64LittleEndian(data[layout.EntriesOffsetFieldOffset..]);
            if (fieldValue != 0)
            {
                return checked((long)fieldValue);
            }
        }

        return layout.FixedEntriesOffset;
    }

    private static string ReadName(ReadOnlySpan<byte> data, uint nameOffset, uint entryIndex)
    {
        long offset = nameOffset;
        if (offset >= data.Length)
        {
            throw new InvalidDataException(
                $"Not a valid BND4 file: entry {entryIndex} name offset {nameOffset} lies outside the data (length {data.Length}).");
        }

        long end = offset;
        while (true)
        {
            if (end + 2 > data.Length)
            {
                throw new InvalidDataException(
                    $"Not a valid BND4 file: entry {entryIndex} name at offset {nameOffset} is not null-terminated before end of data (length {data.Length}).");
            }

            if (BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(checked((int)end), 2)) == 0)
            {
                break;
            }

            end += 2;
        }

        return Encoding.Unicode.GetString(data.Slice(checked((int)offset), checked((int)(end - offset))));
    }

    private static void ValidateLayout(Bnd4Layout layout)
    {
        if (layout.EntryCountOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(layout), "EntryCountOffset must be >= 0.");
        }

        if (layout.EntryStride <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(layout), "EntryStride must be positive.");
        }

        int needed = Math.Max(layout.SizeFieldOffset + 8, Math.Max(layout.DataOffsetFieldOffset + 4, layout.NameOffsetFieldOffset + 4));
        if (layout.SizeFieldOffset < 0 || layout.DataOffsetFieldOffset < 0 || layout.NameOffsetFieldOffset < 0 || needed > layout.EntryStride)
        {
            throw new ArgumentOutOfRangeException(
                nameof(layout),
                $"Entry record field offsets (size at {layout.SizeFieldOffset}, data at {layout.DataOffsetFieldOffset}, name at {layout.NameOffsetFieldOffset}) must fit within the {layout.EntryStride}-byte stride.");
        }

        if (layout.FixedEntriesOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(layout), "FixedEntriesOffset must be >= 0.");
        }
    }
}
