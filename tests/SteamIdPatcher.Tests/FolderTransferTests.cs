using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SteamIdPatcher.Core;
using Xunit;

namespace SteamIdPatcher.Tests;

public sealed class FolderTransferTests : IDisposable
{
    // Verified RE2 layout account IDs (task context, 2026-12-21).
    private static readonly SteamId Source = SteamId.FromAccountId(111222333);
    private static readonly SteamId Target = SteamId.FromAccountId(444555666);

    // DS2 example: hex folder 011000012dc47d3d == SteamID64 76561198728117565.
    private static readonly SteamId DsSource = SteamId.FromAccountId(767851837);
    private static readonly SteamId DsTarget = SteamId.FromAccountId(111222333);

    private readonly string _root;

    public FolderTransferTests()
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

    private string WriteFile(string relativePath, byte[] contents)
    {
        string path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, contents);
        return path;
    }

    private static string Sha256Hex(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static byte[] FakeSaveBytes(byte fill, int length = 64)
    {
        byte[] bytes = new byte[length];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)(fill + i);
        return bytes;
    }

    private string[] SnapshotFiles() =>
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void TransferFile_ReLayout_ReplacesAccountFolderAndCopiesBytes_SourceUntouched()
    {
        byte[] contents = FakeSaveBytes(0x10);
        string sourcePath = WriteFile(
            Path.Combine("userdata", "111222333", "883710", "remote", "win64_save", "data001Slot.bin"),
            contents);

        TransferReport report = FolderTransfer.TransferFile(sourcePath, Source, Target);

        string expectedDestination = Path.Combine(
            _root, "userdata", "444555666", "883710", "remote", "win64_save", "data001Slot.bin");

        Assert.Equal(sourcePath, report.SourcePath);
        Assert.Equal(expectedDestination, report.DestinationPath);
        Assert.False(report.DryRun);
        Assert.Equal((long)contents.Length, report.BytesCopied);
        Assert.Null(report.BackupPath);

        Assert.True(File.Exists(expectedDestination));
        Assert.Equal(contents, File.ReadAllBytes(expectedDestination));
        Assert.Equal(Sha256Hex(sourcePath), Sha256Hex(expectedDestination));

        // Source is never modified or deleted.
        Assert.Equal(contents, File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public void TransferFolder_Ds2HexSegment_ReplacesHexFolderLowerCase()
    {
        // Guard the fixture against the verified DS2 pair.
        Assert.Equal("76561198728117565", DsSource.ToDecimalString());
        string sourceHex = DsSource.Value64.ToString("x16");
        Assert.Equal("011000012dc47d3d", sourceHex);

        byte[] contents = FakeSaveBytes(0xA0, 128);
        string sourceDir = Path.Combine(_root, sourceHex);
        string sourcePath = WriteFile(Path.Combine(sourceHex, "DS2SOFS0000.sl2"), contents);

        TransferReport report = FolderTransfer.TransferFolder(sourceDir, DsSource, DsTarget);

        string expectedTargetHex = DsTarget.Value64.ToString("x16");
        string expectedDestinationDir = Path.Combine(_root, expectedTargetHex);
        string expectedDestination = Path.Combine(expectedDestinationDir, "DS2SOFS0000.sl2");

        Assert.Equal(expectedDestinationDir, report.DestinationPath);
        Assert.Equal((long)contents.Length, report.BytesCopied);
        Assert.True(File.Exists(expectedDestination));
        Assert.Equal(contents, File.ReadAllBytes(expectedDestination));
        Assert.Equal(contents, File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public void TransferFolder_DecimalSteamId64Segment_ReplacedWithTargetDecimal()
    {
        byte[] contents = FakeSaveBytes(0x20);
        string sourceDir = Path.Combine(_root, Source.ToDecimalString());
        WriteFile(Path.Combine(Source.ToDecimalString(), "save.bin"), contents);

        TransferReport report = FolderTransfer.TransferFolder(sourceDir, Source, Target);

        string expectedDestination = Path.Combine(_root, Target.ToDecimalString(), "save.bin");
        Assert.Equal(Path.Combine(_root, Target.ToDecimalString()), report.DestinationPath);
        Assert.True(File.Exists(expectedDestination));
        Assert.Equal(contents, File.ReadAllBytes(expectedDestination));
    }

    [Fact]
    public void TransferFile_UpperCaseHexSegment_StaysUpperCase()
    {
        byte[] contents = FakeSaveBytes(0x30);
        string sourceHexUpper = DsSource.Value64.ToString("X16");
        string sourcePath = WriteFile(Path.Combine(sourceHexUpper, "save.sl2"), contents);

        TransferReport report = FolderTransfer.TransferFile(sourcePath, DsSource, DsTarget);

        string expectedDestination = Path.Combine(
            _root, DsTarget.Value64.ToString("X16"), "save.sl2");
        Assert.Equal(expectedDestination, report.DestinationPath);
        Assert.True(File.Exists(expectedDestination));
    }

    [Fact]
    public void TransferFile_DryRun_CreatesNoDestinationDirectoryOrFile()
    {
        byte[] contents = FakeSaveBytes(0x40);
        string sourcePath = WriteFile(
            Path.Combine("userdata", "111222333", "883710", "remote", "win64_save", "data001Slot.bin"),
            contents);
        string[] filesBefore = SnapshotFiles();

        TransferReport report = FolderTransfer.TransferFile(sourcePath, Source, Target, dryRun: true);

        Assert.True(report.DryRun);
        Assert.Null(report.BackupPath);
        Assert.Equal((long)contents.Length, report.BytesCopied);
        Assert.Equal(
            Path.Combine(_root, "userdata", "444555666", "883710", "remote", "win64_save", "data001Slot.bin"),
            report.DestinationPath);

        Assert.False(Directory.Exists(Path.Combine(_root, "userdata", "444555666")));
        Assert.False(File.Exists(report.DestinationPath));
        Assert.Equal(filesBefore, SnapshotFiles());
        Assert.Equal(contents, File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public void TransferFile_NoIdentitySegment_ThrowsWithPathAndSearchedForms()
    {
        byte[] contents = FakeSaveBytes(0x50);
        string sourcePath = WriteFile(
            Path.Combine("userdata", "999888777", "883710", "remote", "win64_save", "data001Slot.bin"),
            contents);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => FolderTransfer.TransferFile(sourcePath, Source, Target));

        Assert.Contains(sourcePath, ex.Message);
        Assert.Contains(Source.AccountId.ToString(), ex.Message);
        Assert.Contains(Source.ToDecimalString(), ex.Message);
        Assert.Contains(Source.Value64.ToString("x16"), ex.Message);

        Assert.False(Directory.Exists(Path.Combine(_root, "userdata", "444555666")));
        Assert.Equal(contents, File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public void TransferFile_DestinationExistsWithoutOverwrite_ThrowsAndLeavesBothFiles()
    {
        byte[] sourceContents = FakeSaveBytes(0x60);
        byte[] destContents = FakeSaveBytes(0xEE);
        string sourcePath = WriteFile(
            Path.Combine("userdata", "111222333", "883710", "remote", "win64_save", "data001Slot.bin"),
            sourceContents);
        string destinationPath = WriteFile(
            Path.Combine("userdata", "444555666", "883710", "remote", "win64_save", "data001Slot.bin"),
            destContents);

        IOException ex = Assert.Throws<IOException>(
            () => FolderTransfer.TransferFile(sourcePath, Source, Target));

        Assert.Contains(destinationPath, ex.Message);
        Assert.Contains("overwrite", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(destContents, File.ReadAllBytes(destinationPath));
        Assert.Equal(sourceContents, File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public void TransferFile_Overwrite_SucceedsAndBackupInBackupsDirHasOriginalDestBytes()
    {
        byte[] sourceContents = FakeSaveBytes(0x70);
        byte[] destContents = FakeSaveBytes(0xEE);
        string sourcePath = WriteFile(
            Path.Combine("userdata", "111222333", "883710", "remote", "win64_save", "data001Slot.bin"),
            sourceContents);
        string destinationPath = WriteFile(
            Path.Combine("userdata", "444555666", "883710", "remote", "win64_save", "data001Slot.bin"),
            destContents);

        TransferReport report = FolderTransfer.TransferFile(
            sourcePath, Source, Target, overwrite: true);

        Assert.Equal(destinationPath, report.DestinationPath);
        Assert.NotNull(report.BackupPath);
        Assert.Contains("backups", report.BackupPath!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(report.BackupPath));
        Assert.Equal(destContents, File.ReadAllBytes(report.BackupPath!));

        Assert.Equal(sourceContents, File.ReadAllBytes(destinationPath));
        Assert.Equal(sourceContents, File.ReadAllBytes(sourcePath));
        Assert.Equal((long)sourceContents.Length, report.BytesCopied);
    }

    [Fact]
    public void TransferFolder_NestedTreeAndEmptySubdir_Preserved()
    {
        byte[] rootBytes = FakeSaveBytes(0x11, 32);
        byte[] subBytes = FakeSaveBytes(0x22, 48);
        byte[] deepBytes = FakeSaveBytes(0x33, 16);

        string sourceRelativeRoot = Path.Combine("userdata", "111222333", "883710", "remote", "win64_save");
        string sourceDir = Path.Combine(_root, sourceRelativeRoot);
        WriteFile(Path.Combine(sourceRelativeRoot, "data001Slot.bin"), rootBytes);
        WriteFile(Path.Combine(sourceRelativeRoot, "sub", "data002.bin"), subBytes);
        WriteFile(Path.Combine(sourceRelativeRoot, "sub", "deep", "data003.bin"), deepBytes);
        Directory.CreateDirectory(Path.Combine(sourceDir, "empty"));

        TransferReport report = FolderTransfer.TransferFolder(sourceDir, Source, Target);

        string destRoot = Path.Combine(
            _root, "userdata", "444555666", "883710", "remote", "win64_save");
        Assert.Equal(destRoot, report.DestinationPath);
        Assert.Equal((long)(rootBytes.Length + subBytes.Length + deepBytes.Length), report.BytesCopied);
        Assert.Null(report.BackupPath);

        Assert.Equal(rootBytes, File.ReadAllBytes(Path.Combine(destRoot, "data001Slot.bin")));
        Assert.Equal(subBytes, File.ReadAllBytes(Path.Combine(destRoot, "sub", "data002.bin")));
        Assert.Equal(deepBytes, File.ReadAllBytes(Path.Combine(destRoot, "sub", "deep", "data003.bin")));
        Assert.True(Directory.Exists(Path.Combine(destRoot, "empty")));

        // Source tree untouched.
        Assert.Equal(rootBytes, File.ReadAllBytes(Path.Combine(sourceDir, "data001Slot.bin")));
        Assert.True(Directory.Exists(Path.Combine(sourceDir, "empty")));
    }

    [Fact]
    public void TransferFolder_Overwrite_BackupsCollidingFilesUnderBackupsDirNextToDestRoot()
    {
        byte[] sourceContents = FakeSaveBytes(0x44, 40);
        byte[] collidingDestContents = FakeSaveBytes(0xEE, 24);
        byte[] untouchedDestContents = FakeSaveBytes(0x55, 8);

        string sourceRelativeRoot = Path.Combine("userdata", "111222333", "883710", "remote", "win64_save");
        string sourceDir = Path.Combine(_root, sourceRelativeRoot);
        WriteFile(Path.Combine(sourceRelativeRoot, "data001Slot.bin"), sourceContents);

        string destRelativeRoot = Path.Combine("userdata", "444555666", "883710", "remote", "win64_save");
        string destRoot = Path.Combine(_root, destRelativeRoot);
        WriteFile(Path.Combine(destRelativeRoot, "data001Slot.bin"), collidingDestContents);
        // A pre-existing destination file outside the source tree stays put.
        WriteFile(Path.Combine(destRelativeRoot, "other.txt"), untouchedDestContents);

        TransferReport report = FolderTransfer.TransferFolder(
            sourceDir, Source, Target, overwrite: true);

        Assert.Equal(destRoot, report.DestinationPath);
        Assert.NotNull(report.BackupPath);
        string expectedBackupRoot = Path.Combine(
            _root, "userdata", "444555666", "883710", "remote", "backups");
        Assert.Equal(expectedBackupRoot, report.BackupPath);
        Assert.True(Directory.Exists(report.BackupPath));

        string[] backupFiles = Directory.GetFiles(report.BackupPath!, "*", SearchOption.AllDirectories);
        Assert.Contains(backupFiles, path => File.ReadAllBytes(path).SequenceEqual(collidingDestContents));

        Assert.Equal(sourceContents, File.ReadAllBytes(Path.Combine(destRoot, "data001Slot.bin")));
        Assert.Equal(untouchedDestContents, File.ReadAllBytes(Path.Combine(destRoot, "other.txt")));
        Assert.Equal(sourceContents, File.ReadAllBytes(Path.Combine(sourceDir, "data001Slot.bin")));
    }

    [Fact]
    public void TransferFolder_DestinationExistsWithoutOverwrite_ThrowsBeforeCopyingAnything()
    {
        byte[] aBytes = FakeSaveBytes(0x66, 16);
        byte[] bBytes = FakeSaveBytes(0x77, 16);
        byte[] existingDestBytes = FakeSaveBytes(0xEE, 16);

        string sourceRelativeRoot = Path.Combine("userdata", "111222333", "883710", "remote", "win64_save");
        string sourceDir = Path.Combine(_root, sourceRelativeRoot);
        WriteFile(Path.Combine(sourceRelativeRoot, "a.bin"), aBytes);
        WriteFile(Path.Combine(sourceRelativeRoot, "b.bin"), bBytes);

        string destRelativeRoot = Path.Combine("userdata", "444555666", "883710", "remote", "win64_save");
        string destRoot = Path.Combine(_root, destRelativeRoot);
        WriteFile(Path.Combine(destRelativeRoot, "b.bin"), existingDestBytes);

        IOException ex = Assert.Throws<IOException>(
            () => FolderTransfer.TransferFolder(sourceDir, Source, Target));

        Assert.Contains(Path.Combine(destRoot, "b.bin"), ex.Message);
        // Preflight: the non-colliding file was not copied either.
        Assert.False(File.Exists(Path.Combine(destRoot, "a.bin")));
        Assert.Equal(existingDestBytes, File.ReadAllBytes(Path.Combine(destRoot, "b.bin")));
    }

    [Fact]
    public void TransferFileAndFolder_SourceEqualsTarget_NoOpWritesNothing()
    {
        byte[] contents = FakeSaveBytes(0x18);
        string sourcePath = WriteFile(
            Path.Combine("userdata", "111222333", "883710", "remote", "win64_save", "data001Slot.bin"),
            contents);
        string sourceDir = Path.GetDirectoryName(sourcePath)!;
        string[] filesBefore = SnapshotFiles();

        TransferReport fileReport = FolderTransfer.TransferFile(sourcePath, Source, Source);
        TransferReport folderReport = FolderTransfer.TransferFolder(sourceDir, Source, Source, dryRun: true);

        Assert.Equal(sourcePath, fileReport.SourcePath);
        Assert.Equal(fileReport.SourcePath, fileReport.DestinationPath);
        Assert.Equal(0L, fileReport.BytesCopied);
        Assert.Null(fileReport.BackupPath);
        Assert.False(fileReport.DryRun);

        Assert.Equal(sourceDir, folderReport.DestinationPath);
        Assert.Equal(0L, folderReport.BytesCopied);
        Assert.Null(folderReport.BackupPath);
        Assert.True(folderReport.DryRun);

        Assert.Equal(filesBefore, SnapshotFiles());
        Assert.Equal(contents, File.ReadAllBytes(sourcePath));
    }
}
