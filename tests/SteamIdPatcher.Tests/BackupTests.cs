using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SteamIdPatcher.Core;
using Xunit;

namespace SteamIdPatcher.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly string _root;

    public BackupTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"steamid-backup-tests-{Guid.NewGuid():N}");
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

    private string WriteFile(string name, byte[] contents)
    {
        string path = Path.Combine(_root, name);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, contents);
        return path;
    }

    [Fact]
    public void CreateBackup_CopiesToTimestampedFileInBackupsFolder()
    {
        byte[] contents = Encoding.UTF8.GetBytes("hello-save");
        string path = WriteFile("save.sav", contents);

        string backupPath = Backup.CreateBackup(path);

        Assert.True(File.Exists(backupPath));
        Assert.Equal("backups", Path.GetFileName(Path.GetDirectoryName(backupPath)));
        Assert.Matches(@"^save\.sav\.bak\.\d{8}-\d{6}(-\d+)?$", Path.GetFileName(backupPath));
        Assert.Equal(contents, File.ReadAllBytes(backupPath));
        Assert.Equal(contents, File.ReadAllBytes(path));
    }

    [Fact]
    public void CreateBackup_Collision_AppendsIncreasingSuffix()
    {
        string path = WriteFile("save.sav", new byte[] { 1, 2, 3 });

        // Rapid successive backups land in the same second, so the later
        // ones must get "-2", "-3", ... suffixes instead of overwriting.
        var backups = new List<string>();
        for (int i = 0; i < 25; i++)
            backups.Add(Backup.CreateBackup(path));

        Assert.Equal(backups.Count, backups.Distinct().Count());
        Assert.All(backups, backup => Assert.True(File.Exists(backup)));
        Assert.Contains(backups, backup => backup.EndsWith("-2", StringComparison.Ordinal));
        Assert.Equal(25, Directory.GetFiles(Path.Combine(_root, "backups")).Length);
    }

    [Fact]
    public void GetLatestBackup_ReturnsNewestByTimestamp_AndNullWhenNone()
    {
        string path = WriteFile("save.sav", new byte[] { 9 });

        Assert.Null(Backup.GetLatestBackup(path));

        // Unrelated and malformed files in backups/ must be ignored.
        string backupsDir = Path.Combine(_root, "backups");
        Directory.CreateDirectory(backupsDir);
        File.WriteAllText(Path.Combine(backupsDir, "unrelated.txt"), "x");
        File.WriteAllText(Path.Combine(backupsDir, "save.sav.bak.not-a-date"), "x");
        Assert.Null(Backup.GetLatestBackup(path));

        string first = Backup.CreateBackup(path);
        string second = Backup.CreateBackup(path);

        Assert.NotEqual(first, second);
        Assert.Equal(second, Backup.GetLatestBackup(path));
    }

    [Fact]
    public void GetLatestBackup_IgnoresBackupsOfOtherFiles()
    {
        string path = WriteFile("save.sav", new byte[] { 1 });
        string otherPath = WriteFile("other.sav", new byte[] { 2 });

        Backup.CreateBackup(otherPath);

        Assert.Null(Backup.GetLatestBackup(path));
        Assert.NotNull(Backup.GetLatestBackup(otherPath));
    }

    [Fact]
    public void Restore_RoundTrip_IsByteIdentical_AndKeepsBackup()
    {
        byte[] original = new byte[256];
        for (int i = 0; i < original.Length; i++)
            original[i] = (byte)i;

        string path = WriteFile("save.sav", original);
        string backupPath = Backup.CreateBackup(path);

        File.WriteAllBytes(path, Encoding.UTF8.GetBytes("corrupted after backup"));

        Backup.Restore(backupPath, path);

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.True(File.Exists(backupPath), "Restore must never delete the backup.");
    }

    [Fact]
    public void Restore_MissingBackup_ThrowsIOExceptionMentioningPath()
    {
        string missingBackup = Path.Combine(_root, "backups", "save.sav.bak.20200101-000000");
        string target = Path.Combine(_root, "save.sav");

        IOException ex = Assert.Throws<IOException>(() => Backup.Restore(missingBackup, target));

        Assert.Contains(missingBackup, ex.Message);
    }

    [Fact]
    public void CreateBackup_MissingSource_ThrowsIOExceptionMentioningPath()
    {
        string missing = Path.Combine(_root, "does-not-exist.sav");

        IOException ex = Assert.Throws<IOException>(() => Backup.CreateBackup(missing));

        Assert.Contains(missing, ex.Message);
    }
}
