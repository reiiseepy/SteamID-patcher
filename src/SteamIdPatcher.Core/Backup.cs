using System;
using System.Globalization;
using System.IO;

namespace SteamIdPatcher.Core;

/// <summary>
/// Timestamped backups of save files (FR-6). Backups live in a
/// <c>backups/</c> directory next to the original file and are never
/// deleted by this class.
/// </summary>
public static class Backup
{
    private const string TimestampFormat = "yyyyMMdd-HHmmss";

    /// <summary>
    /// Copies <paramref name="filePath"/> to
    /// <c>&lt;dir&gt;/backups/&lt;filename&gt;.bak.&lt;yyyyMMdd-HHmmss&gt;</c>,
    /// appending <c>-2</c>, <c>-3</c>, ... when that name is already taken.
    /// The copy is made via a temporary file in the backups directory and
    /// then moved into place, so a failed copy never leaves a partial backup.
    /// </summary>
    /// <returns>The full path of the backup file that was created.</returns>
    /// <exception cref="IOException">
    /// Thrown (wrapping the underlying I/O error) with the source path in the
    /// message when the backup cannot be created.
    /// </exception>
    public static string CreateBackup(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path must not be null or empty.", nameof(filePath));

        try
        {
            string fullPath = Path.GetFullPath(filePath);
            string directory = Path.GetDirectoryName(fullPath) ?? ".";
            string backupsDirectory = Path.Combine(directory, "backups");
            Directory.CreateDirectory(backupsDirectory);

            string fileName = Path.GetFileName(fullPath);
            string timestamp = DateTime.Now.ToString(TimestampFormat, CultureInfo.InvariantCulture);

            for (int suffix = 1; ; suffix++)
            {
                string candidateName = suffix == 1
                    ? $"{fileName}.bak.{timestamp}"
                    : $"{fileName}.bak.{timestamp}-{suffix.ToString(CultureInfo.InvariantCulture)}";
                string candidatePath = Path.Combine(backupsDirectory, candidateName);

                if (File.Exists(candidatePath))
                    continue;

                string tempPath = Path.Combine(
                    backupsDirectory,
                    $".{candidateName}.tmp-{Guid.NewGuid():N}");

                bool moved = false;
                try
                {
                    File.Copy(fullPath, tempPath, overwrite: false);
                    File.Move(tempPath, candidatePath, overwrite: false);
                    moved = true;
                }
                catch (IOException) when (!moved && File.Exists(candidatePath))
                {
                    // Lost a race for this name; the finally block removes the
                    // temp file and the loop then tries the next suffix.
                }
                finally
                {
                    if (!moved)
                        TryDelete(tempPath);
                }

                if (moved)
                    return candidatePath;
            }
        }
        catch (IOException ex)
        {
            throw new IOException($"Failed to create a backup of '{filePath}': {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException($"Failed to create a backup of '{filePath}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Returns the newest backup of <paramref name="filePath"/> in its
    /// <c>backups/</c> directory, ordered by the timestamp (then the
    /// collision suffix) embedded in the backup file name, or
    /// <see langword="null"/> when no matching backup exists.
    /// </summary>
    public static string? GetLatestBackup(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path must not be null or empty.", nameof(filePath));

        try
        {
            string fullPath = Path.GetFullPath(filePath);
            string directory = Path.GetDirectoryName(fullPath) ?? ".";
            string backupsDirectory = Path.Combine(directory, "backups");

            if (!Directory.Exists(backupsDirectory))
                return null;

            string prefix = $"{Path.GetFileName(fullPath)}.bak.";

            string? bestPath = null;
            string? bestTimestamp = null;
            int bestSuffix = 0;

            foreach (string candidatePath in Directory.EnumerateFiles(backupsDirectory))
            {
                string name = Path.GetFileName(candidatePath);
                if (!name.StartsWith(prefix, StringComparison.Ordinal))
                    continue;

                string remainder = name[prefix.Length..];
                if (remainder.Length < 15)
                    continue;

                string timestamp = remainder[..15];
                if (!DateTime.TryParseExact(
                        timestamp, TimestampFormat, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out _))
                    continue;

                int suffix = 1;
                string suffixPart = remainder[15..];
                if (suffixPart.Length > 0)
                {
                    if (suffixPart[0] != '-' ||
                        !int.TryParse(suffixPart.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out suffix) ||
                        suffix < 2)
                        continue;
                }

                int comparison = bestTimestamp is null
                    ? 1
                    : string.CompareOrdinal(timestamp, bestTimestamp);
                if (comparison > 0 || (comparison == 0 && suffix > bestSuffix))
                {
                    bestPath = candidatePath;
                    bestTimestamp = timestamp;
                    bestSuffix = suffix;
                }
            }

            return bestPath;
        }
        catch (IOException ex)
        {
            throw new IOException($"Failed to look for backups of '{filePath}': {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException($"Failed to look for backups of '{filePath}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Restores <paramref name="backupPath"/> onto
    /// <paramref name="originalPath"/> via a temporary file in the target
    /// directory and an atomic move, so the destination is never left
    /// partially written. The backup file itself is kept.
    /// </summary>
    /// <exception cref="IOException">
    /// Thrown when the backup file does not exist, or (wrapping the
    /// underlying error) when the restore fails; the message mentions both paths.
    /// </exception>
    public static void Restore(string backupPath, string originalPath)
    {
        if (string.IsNullOrWhiteSpace(backupPath))
            throw new ArgumentException("Backup path must not be null or empty.", nameof(backupPath));
        if (string.IsNullOrWhiteSpace(originalPath))
            throw new ArgumentException("Original path must not be null or empty.", nameof(originalPath));

        if (!File.Exists(backupPath))
            throw new IOException($"Backup file not found: '{backupPath}'. Cannot restore '{originalPath}' from it.");

        try
        {
            string fullOriginalPath = Path.GetFullPath(originalPath);
            string directory = Path.GetDirectoryName(fullOriginalPath) ?? ".";
            Directory.CreateDirectory(directory);

            string tempPath = Path.Combine(
                directory,
                $".{Path.GetFileName(fullOriginalPath)}.tmp-{Guid.NewGuid():N}");

            bool moved = false;
            try
            {
                File.Copy(backupPath, tempPath, overwrite: false);
                File.Move(tempPath, fullOriginalPath, overwrite: true);
                moved = true;
            }
            finally
            {
                if (!moved)
                    TryDelete(tempPath);
            }
        }
        catch (IOException ex)
        {
            throw new IOException($"Failed to restore '{backupPath}' to '{originalPath}': {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException($"Failed to restore '{backupPath}' to '{originalPath}': {ex.Message}", ex);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of our own temp file; the original error
            // (if any) is what the caller needs to see.
        }
    }
}
