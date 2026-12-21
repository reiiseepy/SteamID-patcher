using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SteamIdPatcher.Core;
using Xunit;

namespace SteamIdPatcher.Tests;

public sealed class PatcherTests : IDisposable
{
    // Both accounts have 8-digit account IDs, so SteamID3 text forms have
    // the same length and can be patched in place.
    private static readonly SteamId Source = SteamId.FromAccountId(52079950);
    private static readonly SteamId Target = SteamId.FromAccountId(87654321);
    private static readonly SteamId Other = SteamId.FromAccountId(111222333);

    private readonly string _root;

    public PatcherTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"steamid-patcher-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (!Directory.Exists(_root))
                return;

            foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Test cleanup is best-effort; temp directories are disposable.
        }
    }

    // ---- byte-builder helpers -------------------------------------------------

    private static byte[] Le64(ulong value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Be64(ulong value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Le32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Be32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] Utf16(string text) => Encoding.Unicode.GetBytes(text);

    /// <summary>Builds a byte buffer segment by segment, reporting each segment's offset.</summary>
    private sealed class Layout
    {
        private readonly List<byte> _bytes = new();

        public int Add(byte[] segment)
        {
            int offset = _bytes.Count;
            _bytes.AddRange(segment);
            return offset;
        }

        public byte[] ToArray() => _bytes.ToArray();
    }

    private static byte[] Slice(byte[] bytes, int offset, int length) =>
        bytes.AsSpan(offset, length).ToArray();

    /// <summary>
    /// A save-file fixture containing the source ID as ASCII decimal and as
    /// u32le, surrounded by filler that cannot accidentally match any encoding.
    /// </summary>
    private static (byte[] Bytes, int AsciiOffset, int U32Offset) BuildSaveFixture(SteamId id)
    {
        var layout = new Layout();
        layout.Add(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
        int asciiOffset = layout.Add(Ascii(id.ToDecimalString()));
        layout.Add(new byte[] { 0xAB, 0xCD, 0x00, 0xFF });
        int u32Offset = layout.Add(Le32(id.AccountId));
        layout.Add(new byte[] { 0x42, 0x42, 0x42 });
        return (layout.ToArray(), asciiOffset, u32Offset);
    }

    private string WriteSave(string relativePath, byte[] contents)
    {
        string path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, contents);
        return path;
    }

    private string[] SnapshotFiles() =>
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

    // ---- PatchBytes ------------------------------------------------------------

    [Fact]
    public void PatchBytes_ReplacesU64LeAsciiAndU32Le_AndLeavesOtherIdsUntouched()
    {
        var layout = new Layout();
        layout.Add(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
        int u64Offset = layout.Add(Le64(Source.Value64));
        layout.Add(new byte[] { 1, 2, 3 });
        int asciiOffset = layout.Add(Ascii(Source.ToDecimalString()));
        layout.Add(new byte[] { 4, 5 });
        int u32Offset = layout.Add(Le32(Source.AccountId));
        int otherU64Offset = layout.Add(Le64(Other.Value64));
        int otherAsciiOffset = layout.Add(Ascii(Other.ToDecimalString()));
        layout.Add(new byte[] { 0xFF });
        byte[] original = layout.ToArray();

        var confirmed = new List<IdMatch>
        {
            new("u64le", u64Offset, 8),
            new("ascii_dec", asciiOffset, Ascii(Source.ToDecimalString()).Length),
            new("u32le", u32Offset, 4),
        };

        byte[] result = Patcher.PatchBytes(original, Source, Target, confirmed);

        Assert.Equal(original.Length, result.Length);
        Assert.Equal(Le64(Target.Value64), Slice(result, u64Offset, 8));
        Assert.Equal(Ascii(Target.ToDecimalString()), Slice(result, asciiOffset, 17));
        Assert.Equal(Le32(Target.AccountId), Slice(result, u32Offset, 4));

        // Other SteamIDs in the same file stay untouched.
        Assert.Equal(Le64(Other.Value64), Slice(result, otherU64Offset, 8));
        Assert.Equal(Ascii(Other.ToDecimalString()), Slice(result, otherAsciiOffset, Other.ToDecimalString().Length));
    }

    [Fact]
    public void PatchBytes_ReplacesRemainingEncodingsInPlace()
    {
        byte[] hexSource = Ascii(Convert.ToHexString(Be64(Source.Value64))); // uppercase hex

        var layout = new Layout();
        int u64BeOffset = layout.Add(Be64(Source.Value64));
        int u32BeOffset = layout.Add(Be32(Source.AccountId));
        int utf16DecOffset = layout.Add(Utf16(Source.ToDecimalString()));
        int hexOffset = layout.Add(hexSource);
        int steamId3Offset = layout.Add(Ascii(Source.ToSteamId3String()));
        int utf16SteamId3Offset = layout.Add(Utf16(Source.ToSteamId3String()));
        byte[] original = layout.ToArray();

        var confirmed = new List<IdMatch>
        {
            new("u64be", u64BeOffset, 8),
            new("u32be", u32BeOffset, 4),
            new("utf16le_dec", utf16DecOffset, Utf16(Source.ToDecimalString()).Length),
            new("hex_string", hexOffset, hexSource.Length),
            new("steamid3_ascii", steamId3Offset, Ascii(Source.ToSteamId3String()).Length),
            new("utf16le_steamid3", utf16SteamId3Offset, Utf16(Source.ToSteamId3String()).Length),
        };

        byte[] result = Patcher.PatchBytes(original, Source, Target, confirmed);

        Assert.Equal(original.Length, result.Length);
        Assert.Equal(Be64(Target.Value64), Slice(result, u64BeOffset, 8));
        Assert.Equal(Be32(Target.AccountId), Slice(result, u32BeOffset, 4));
        Assert.Equal(Utf16(Target.ToDecimalString()), Slice(result, utf16DecOffset, Utf16(Target.ToDecimalString()).Length));
        Assert.Equal(Ascii(Convert.ToHexString(Be64(Target.Value64))), Slice(result, hexOffset, hexSource.Length));
        Assert.Equal(Ascii(Target.ToSteamId3String()), Slice(result, steamId3Offset, Ascii(Target.ToSteamId3String()).Length));
        Assert.Equal(Utf16(Target.ToSteamId3String()), Slice(result, utf16SteamId3Offset, Utf16(Target.ToSteamId3String()).Length));
    }

    [Fact]
    public void PatchBytes_SourceEqualsTarget_ReturnsUnchangedCopy()
    {
        var layout = new Layout();
        int offset = layout.Add(Le64(Source.Value64));
        byte[] original = layout.ToArray();

        byte[] result = Patcher.PatchBytes(
            original, Source, Source, new List<IdMatch> { new("u64le", offset, 8) });

        Assert.Equal(original, result);
        Assert.NotSame(original, result);
    }

    [Fact]
    public void PatchBytes_OverlappingMatches_Throw()
    {
        byte[] original = new byte[32];

        var confirmed = new List<IdMatch>
        {
            new("u64le", 2, 8),
            new("u32le", 4, 4),
        };

        Assert.Throws<ArgumentException>(() => Patcher.PatchBytes(original, Source, Target, confirmed));
    }

    [Fact]
    public void PatchBytes_LengthChangingReplacement_ThrowsInsteadOfCorrupting()
    {
        // Target account ID has fewer digits, so its SteamID3 text is shorter.
        SteamId shorterTarget = SteamId.FromAccountId(1234567);
        byte[] segment = Ascii(Source.ToSteamId3String());

        var confirmed = new List<IdMatch> { new("steamid3_ascii", 0, segment.Length) };

        Assert.Throws<InvalidOperationException>(
            () => Patcher.PatchBytes(segment, Source, shorterTarget, confirmed));
    }

    [Fact]
    public void PatchBytes_UnknownEncoding_Throws()
    {
        byte[] original = new byte[16];

        var confirmed = new List<IdMatch> { new("banana", 0, 8) };

        Assert.Throws<ArgumentException>(() => Patcher.PatchBytes(original, Source, Target, confirmed));
    }

    // ---- PatchFile -------------------------------------------------------------

    [Fact]
    public void PatchFile_DryRun_WritesNothing()
    {
        (byte[] fixture, _, _) = BuildSaveFixture(Source);
        string path = WriteSave("save.sav", fixture);
        string[] filesBefore = SnapshotFiles();

        PatchReport report = Patcher.PatchFile(path, Source, Target, dryRun: true);

        Assert.True(report.DryRun);
        Assert.False(report.Verified);
        Assert.Null(report.BackupPath);
        Assert.True(report.MatchCount >= 2);
        Assert.Equal(filesBefore, SnapshotFiles());
        Assert.Equal(fixture, File.ReadAllBytes(path));
    }

    [Fact]
    public void PatchFile_CreatesBackupAndPatchedOutput_WithTargetPresentSourceGone()
    {
        (byte[] fixture, int asciiOffset, int u32Offset) = BuildSaveFixture(Source);
        string path = WriteSave("save.sav", fixture);

        PatchReport report = Patcher.PatchFile(path, Source, Target);

        Assert.False(report.DryRun);
        Assert.True(report.Verified);
        Assert.NotNull(report.BackupPath);
        Assert.True(File.Exists(report.BackupPath));
        Assert.Equal(fixture, File.ReadAllBytes(report.BackupPath!));

        Assert.EndsWith("save.patched.sav", report.OutputPath);
        Assert.True(File.Exists(report.OutputPath));

        byte[] output = File.ReadAllBytes(report.OutputPath);
        Assert.Equal(fixture.Length, output.Length);
        Assert.Equal(Ascii(Target.ToDecimalString()), Slice(output, asciiOffset, 17));
        Assert.Equal(Le32(Target.AccountId), Slice(output, u32Offset, 4));

        Assert.Empty(Scanner.Scan(output, Source));
        Assert.True(Scanner.Scan(output, Target).Count() >= report.MatchCount);

        // Without overwrite-in-place the original file is untouched.
        Assert.Equal(fixture, File.ReadAllBytes(path));
    }

    [Fact]
    public void PatchFile_OverwriteInPlace_ThenRestore_RoundTripsByteIdentical()
    {
        (byte[] fixture, _, _) = BuildSaveFixture(Source);
        string path = WriteSave("save.sav", fixture);

        PatchReport report = Patcher.PatchFile(path, Source, Target, overwriteInPlace: true);

        Assert.True(report.Verified);
        Assert.Equal(path, report.OutputPath);
        Assert.NotNull(report.BackupPath);
        Assert.NotEqual(fixture, File.ReadAllBytes(path));

        Backup.Restore(report.BackupPath!, path);

        Assert.Equal(fixture, File.ReadAllBytes(path));
    }

    [Fact]
    public void PatchFile_SourceEqualsTarget_WritesNothing()
    {
        (byte[] fixture, _, _) = BuildSaveFixture(Source);
        string path = WriteSave("save.sav", fixture);
        string[] filesBefore = SnapshotFiles();

        PatchReport report = Patcher.PatchFile(path, Source, Source);

        Assert.Null(report.BackupPath);
        Assert.Equal(filesBefore, SnapshotFiles());
        Assert.Equal(fixture, File.ReadAllBytes(path));
    }

    [Fact]
    public void PatchFile_SourceNotFound_ThrowsClearMessage()
    {
        (byte[] fixture, _, _) = BuildSaveFixture(Other);
        string path = WriteSave("save.sav", fixture);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => Patcher.PatchFile(path, Source, Target));

        Assert.Contains("not found", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(fixture, File.ReadAllBytes(path));
    }

    [Fact]
    public void PatchFile_NonAsciiAndSpacePath_Works()
    {
        (byte[] fixture, _, _) = BuildSaveFixture(Source);
        string path = WriteSave(Path.Combine("مجلد الحفظ ✓", "حفظ save.sav"), fixture);

        PatchReport report = Patcher.PatchFile(path, Source, Target);

        Assert.True(report.Verified);
        Assert.True(File.Exists(report.OutputPath));
        Assert.Empty(Scanner.Scan(File.ReadAllBytes(report.OutputPath), Source));
    }
}
