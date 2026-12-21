using SteamIdPatcher.Core;
using Xunit;

namespace SteamIdPatcher.Tests;

public sealed class SaveInstallerTests : IDisposable
{
    private readonly string _root;

    public SaveInstallerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"steamid-patcher-install-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Temp cleanup is best-effort.
        }
    }

    private string WriteFile(string dir, string name, string contents)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, contents);
        return path;
    }

    [Fact]
    public void Install_SwapsPatchedOverSaveAndBacksUpOldIntoBackupGameFolder()
    {
        string save = WriteFile(_root, "save.sav", "OLD-SAVE");
        string patched = WriteFile(_root, "save.patched.sav", "PATCHED-SAVE");

        InstallReport report = SaveInstaller.Install(patched, save, "Dark Souls II");

        Assert.Equal("PATCHED-SAVE", File.ReadAllText(save));
        string expectedBackup = Path.Combine(_root, "backup", "Dark Souls II", "save.sav");
        Assert.Equal(expectedBackup, report.BackupPath);
        Assert.Equal("OLD-SAVE", File.ReadAllText(expectedBackup));
        Assert.False(File.Exists(patched), "patched temp file should be consumed by the swap");
        Assert.Equal(save, report.InstalledPath);
        Assert.Equal("PATCHED-SAVE".Length, report.BytesInstalled);
    }

    [Fact]
    public void Install_DryRun_WritesNothingAndKeepsBothFiles()
    {
        string save = WriteFile(_root, "save.sav", "OLD-SAVE");
        string patched = WriteFile(_root, "save.patched.sav", "PATCHED-SAVE");

        InstallReport report = SaveInstaller.Install(patched, save, "Resident Evil 2", dryRun: true);

        Assert.Equal("OLD-SAVE", File.ReadAllText(save));
        Assert.True(File.Exists(patched));
        Assert.False(Directory.Exists(Path.Combine(_root, "backup")));
        Assert.Equal(Path.Combine(_root, "backup", "Resident Evil 2", "save.sav"), report.BackupPath);
    }

    [Fact]
    public void Install_ExistingBackup_IsKeptAndNewBackupGetsTimestampSuffix()
    {
        string save = WriteFile(_root, "save.sav", "OLD-2");
        string patched = WriteFile(_root, "save.patched.sav", "PATCHED-2");
        string firstBackup = WriteFile(Path.Combine(_root, "backup", "Game"), "save.sav", "OLD-1");

        InstallReport report = SaveInstaller.Install(patched, save, "Game");

        Assert.Equal("OLD-1", File.ReadAllText(firstBackup));
        Assert.NotNull(report.BackupPath);
        Assert.NotEqual(firstBackup, report.BackupPath);
        Assert.Equal("OLD-2", File.ReadAllText(report.BackupPath!));
        Assert.Equal("PATCHED-2", File.ReadAllText(save));
    }

    [Fact]
    public void Install_NoExistingSave_InstallsWithoutBackup()
    {
        string save = Path.Combine(_root, "slot1.bin"); // does not exist yet
        string patched = WriteFile(_root, "slot1.patched.bin", "PATCHED");

        InstallReport report = SaveInstaller.Install(patched, save, "Resident Evil 2");

        Assert.Equal("PATCHED", File.ReadAllText(save));
        Assert.Null(report.BackupPath);
    }

    [Fact]
    public void Install_MissingPatched_ThrowsFileNotFound()
    {
        string save = WriteFile(_root, "save.sav", "OLD");
        Assert.Throws<FileNotFoundException>(() =>
            SaveInstaller.Install(Path.Combine(_root, "nope.patched.sav"), save, "Game"));
        Assert.Equal("OLD", File.ReadAllText(save));
    }

    [Fact]
    public void Install_SamePath_ThrowsInvalidOperation()
    {
        string save = WriteFile(_root, "save.sav", "OLD");
        Assert.Throws<InvalidOperationException>(() => SaveInstaller.Install(save, save, "Game"));
    }

    [Theory]
    [InlineData("Dark Souls II", "Dark Souls II")]
    [InlineData("Game: Subtitle?", "Game Subtitle")]
    [InlineData("a/b\\c", "abc")]
    [InlineData("", "Generic")]
    [InlineData("   ", "Generic")]
    [InlineData(null, "Generic")]
    public void SanitizeGameName_StripsInvalidChars(string? input, string expected)
    {
        Assert.Equal(expected, SaveInstaller.SanitizeGameName(input));
    }
}
