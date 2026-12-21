using System.Security.Cryptography;

namespace SteamIdPatcher.Core;

/// <summary>Outcome of <see cref="SaveInstaller.Install"/> (the GUI "Update" action).</summary>
/// <param name="PatchedPath">The patched file that was installed.</param>
/// <param name="InstalledPath">The real save-file path it was installed over.</param>
/// <param name="BackupPath">Where the previous save was copied before overwriting, or null when there was no existing save (or a dry run).</param>
/// <param name="BytesInstalled">Size of the installed patched file.</param>
public sealed record InstallReport(string PatchedPath, string InstalledPath, string? BackupPath, long BytesInstalled);

/// <summary>
/// "Update" installer: swaps a patched save file into its real game save
/// location. Before overwriting, the current save is copied to
/// <c>&lt;save directory&gt;\backup\&lt;game name&gt;\</c> (created on demand;
/// a second backup of the same filename gets a <c>.bak.&lt;timestamp&gt;</c>
/// suffix so earlier backups are never lost). The patched file is then
/// written over the save via temp-file + atomic move, verified by SHA-256,
/// and the temporary patched file is removed (this is a swap, not a copy:
/// afterwards the save file itself is the patched one).
/// </summary>
public static class SaveInstaller
{
    /// <summary>
    /// Installs <paramref name="patchedPath"/> over <paramref name="savePath"/>.
    /// </summary>
    /// <param name="patchedPath">The patched output file (e.g. <c>save.patched.sav</c>).</param>
    /// <param name="savePath">The real save file the game loads.</param>
    /// <param name="gameName">Profile/game display name; becomes the <c>backup\&lt;game&gt;\</c> subfolder (invalid path characters stripped, empty → "Generic").</param>
    /// <param name="dryRun">Report the planned backup/install paths; write and delete nothing.</param>
    /// <exception cref="FileNotFoundException">The patched file does not exist.</exception>
    /// <exception cref="InvalidOperationException">Patched and save paths are the same file (already installed).</exception>
    /// <exception cref="IOException">The save is locked/read-only, or post-install verification fails.</exception>
    public static InstallReport Install(string patchedPath, string savePath, string gameName, bool dryRun = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(patchedPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(savePath);

        string fullPatched = Path.GetFullPath(patchedPath);
        string fullSave = Path.GetFullPath(savePath);

        if (!File.Exists(fullPatched))
            throw new FileNotFoundException($"Patched file not found: '{patchedPath}'. Patch a save first, then click Update.", patchedPath);

        if (string.Equals(fullPatched, fullSave, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"'{patchedPath}' is already the save file itself — there is nothing to install. " +
                "Update is for installing a separate patched output (e.g. save.patched.sav) over the original save.");
        }

        string safeGame = SanitizeGameName(gameName);
        string saveDir = Path.GetDirectoryName(fullSave) ?? ".";
        string backupDir = Path.Combine(saveDir, "backup", safeGame);
        string saveFileName = Path.GetFileName(fullSave);
        bool saveExists = File.Exists(fullSave);

        string plannedBackup = Path.Combine(backupDir, saveFileName);
        if (saveExists && File.Exists(plannedBackup))
            plannedBackup = Path.Combine(backupDir, StampBackupName(saveFileName));

        long bytes = new FileInfo(fullPatched).Length;
        if (dryRun)
            return new InstallReport(patchedPath, savePath, saveExists ? plannedBackup : null, bytes);

        string? backupPath = null;
        try
        {
            if (saveExists)
            {
                Directory.CreateDirectory(backupDir);
                CopyAtomically(fullSave, plannedBackup);
                backupPath = plannedBackup;
            }

            CopyAtomically(fullPatched, fullSave);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"Failed to install '{patchedPath}' over '{savePath}': {ex.Message} " +
                "The save may be locked by the game or Steam, or be read-only. Close them and try again; " +
                (backupPath is not null
                    ? $"the previous save was backed up to '{backupPath}'."
                    : "no partial write was made."),
                ex);
        }

        // Verify the installed file is byte-identical to the patched file.
        if (!CryptographicOperations.FixedTimeEquals(HashFile(fullPatched), HashFile(fullSave)))
        {
            throw new IOException(
                $"Verification failed after installing '{patchedPath}' over '{savePath}': hashes differ. " +
                (backupPath is not null ? $"The previous save is backed up at '{backupPath}'." : string.Empty));
        }

        // Swap semantics: the patched (temporary) file is consumed by the install.
        try
        {
            File.Delete(fullPatched);
        }
        catch (IOException)
        {
            // Best-effort cleanup; the installed save is what matters.
        }
        catch (UnauthorizedAccessException)
        {
        }

        return new InstallReport(patchedPath, savePath, backupPath, bytes);
    }

    /// <summary>Strips invalid filename characters (incl. separators) from a game display name.</summary>
    public static string SanitizeGameName(string? gameName)
    {
        if (string.IsNullOrWhiteSpace(gameName))
            return "Generic";
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new(gameName.Where(c => !invalid.Contains(c) && c != Path.DirectorySeparatorChar && c != Path.AltDirectorySeparatorChar).ToArray());
        cleaned = string.Join(" ", cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
        return cleaned.Length == 0 ? "Generic" : cleaned;
    }

    private static string StampBackupName(string fileName)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string name = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        return $"{name}.bak.{stamp}{ext}";
    }

    private static byte[] HashFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    /// <summary>Copies via a temp file in the destination directory + atomic move (no overwrite of a temp).</summary>
    private static void CopyAtomically(string sourcePath, string destPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(destPath)) ?? ".";
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(destPath)}.tmp-{Guid.NewGuid():N}");
        bool moved = false;
        try
        {
            File.Copy(sourcePath, tempPath, overwrite: false);
            File.Move(tempPath, destPath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup; the copy error above is what matters.
                }
            }
        }
    }
}
