using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace SteamIdPatcher.Core;

/// <summary>
/// Outcome of a <see cref="FolderTransfer"/> call (FR-5/FR-7).
/// </summary>
/// <param name="SourcePath">The source file or directory path, exactly as passed by the caller.</param>
/// <param name="DestinationPath">
/// Where the source was copied to (or would be copied to, for a dry run): the
/// source path with its first source-identity segment replaced by the target
/// identity in the same form. For a source == target no-op this equals
/// <paramref name="SourcePath"/>.
/// </param>
/// <param name="DryRun">True when nothing was created or written.</param>
/// <param name="BytesCopied">
/// Total source bytes copied. For a dry run this is the number of bytes that
/// <em>would</em> be copied (nothing is actually written). For a
/// source == target no-op it is 0.
/// </param>
/// <param name="BackupPath">
/// For <see cref="FolderTransfer.TransferFile"/> with
/// <c>overwrite: true</c>:
/// the backup <em>file</em> created by <see cref="Backup.CreateBackup"/> for
/// the overwritten destination file, or null when no destination file was
/// overwritten (or on a dry run / no-op). For
/// <see cref="FolderTransfer.TransferFolder"/> with overwrite: the
/// <c>backups</c> <em>directory</em> next to the destination root (a sibling
/// of the destination root) containing one timestamped
/// <c>&lt;name&gt;.bak.&lt;yyyyMMdd-HHmmss&gt;</c> backup per overwritten
/// destination file, preserving the file's path relative to the destination
/// root, or null when no destination file was overwritten (or on a dry
/// run / no-op).
/// </param>
public sealed record TransferReport(
    string SourcePath,
    string DestinationPath,
    bool DryRun,
    long BytesCopied,
    string? BackupPath);

/// <summary>
/// Rebinds a save by copying it to the path belonging to a different Steam
/// account (FR-5 folder post-step / FR-7 dry-run and report).
/// </summary>
/// <remarks>
/// <para>
/// Some games bind saves to a Steam account <em>only by folder path</em>:
/// the identity segment is a directory name and no ID exists inside the save
/// files themselves, so in-file patching (<see cref="Patcher"/>) has nothing
/// to replace. Verified on the user's PC on 2026-12-21: Resident Evil 2
/// saves live at <c>userdata/&lt;accountId&gt;/883710/remote/win64_save/*.bin</c>
/// (20 files scanned, 0 internal ID matches). The same layout family —
/// Resident Evil titles, Devil May Cry / HD Collection releases and similar
/// Steam Cloud <c>userdata</c> layouts — likewise keys the save to the
/// account-ID folder. Other games use the SteamID64 itself as a folder name,
/// in decimal or as hex (e.g. Death Stranding: folder
/// <c>011000012dc47d3d</c> is SteamID64 76561198728117565 rendered as
/// 16-character hex).
/// </para>
/// <para>
/// "Rebinding" such a save therefore means: replace the identity segment in
/// the path with the target account's segment in the same form, and copy the
/// file (or file tree) there. That is what this class does. The destination
/// is computed by splitting the full source path into segments and replacing
/// the <em>first</em> segment that exactly equals (case-insensitively) any
/// source identity form: the account ID in decimal, the SteamID64 in
/// decimal, or the SteamID64 as 16-character hex. The replacement preserves
/// the matched form — and, for hex, the casing style (all-lower stays lower,
/// all-upper stays upper, mixed casing falls back to lower-case).
/// </para>
/// <para>
/// The source is never modified or deleted; a transfer is a copy. Each copy
/// is written via a temporary file in the destination directory followed by
/// an atomic move, so a locked/read-only destination fails without leaving a
/// partial file. After the move, every copied file is verified by comparing
/// its SHA-256 (via <see cref="SHA256"/>) with the source; a mismatch throws
/// <see cref="IOException"/> and leaves the destination file in place for
/// inspection (the source is still untouched).
/// </para>
/// <para>
/// Source == target is a no-op, mirroring <see cref="Patcher"/> semantics:
/// the returned report has <c>DestinationPath == SourcePath</c>,
/// <c>BytesCopied == 0</c>, <c>BackupPath == null</c> and <c>DryRun</c>
/// echoed, and nothing is written — checked before the path is even
/// resolved, so a same-account transfer never touches the disk.
/// </para>
/// </remarks>
public static class FolderTransfer
{
    /// <summary>
    /// Copies <paramref name="sourceFile"/> to the same path with its first
    /// source-identity segment replaced by the target identity (see class
    /// remarks), creating the destination directory as needed.
    /// </summary>
    /// <param name="sourceFile">Source save file (may be relative).</param>
    /// <param name="source">Identity to replace in the path.</param>
    /// <param name="target">Identity to substitute in the path.</param>
    /// <param name="dryRun">
    /// When true, only the destination and byte count are computed; nothing
    /// is created or written and <c>BackupPath</c> is null. A destination
    /// that already exists does not fail a dry run (mirroring
    /// <see cref="Patcher.PatchFile"/> dry-run behaviour) — check
    /// <c>File.Exists(report.DestinationPath)</c> to preview collisions.
    /// </param>
    /// <param name="overwrite">
    /// When false (default) an existing destination file is an error. When
    /// true it is backed up first via <see cref="Backup.CreateBackup"/> and
    /// then replaced; that backup file becomes <c>BackupPath</c>.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// No path segment exactly matches a source identity form.
    /// </exception>
    /// <exception cref="FileNotFoundException">The source file does not exist.</exception>
    /// <exception cref="IOException">
    /// The destination already exists and <paramref name="overwrite"/> is
    /// false; the destination is locked/read-only; or SHA-256 verification
    /// of the copied file failed.
    /// </exception>
    public static TransferReport TransferFile(
        string sourceFile,
        SteamId source,
        SteamId target,
        bool dryRun = false,
        bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(sourceFile))
            throw new ArgumentException("Source file path must not be null or empty.", nameof(sourceFile));

        // Source == target: no-op (SPEC §11), mirroring Patcher. Writes nothing.
        if (source.Value64 == target.Value64)
            return new TransferReport(sourceFile, sourceFile, dryRun, 0, null);

        string fullSourcePath = Path.GetFullPath(sourceFile);
        string destinationPath = ComputeDestinationPath(fullSourcePath, source, target);

        if (!File.Exists(fullSourcePath))
            throw new FileNotFoundException(
                $"Source file not found: '{sourceFile}' (resolved to '{fullSourcePath}'). No files were copied.",
                sourceFile);

        long bytes = new FileInfo(fullSourcePath).Length;

        if (dryRun)
            return new TransferReport(sourceFile, destinationPath, true, bytes, null);

        if (File.Exists(destinationPath) && !overwrite)
            throw new IOException(
                $"Destination file '{destinationPath}' already exists; pass overwrite: true " +
                "to back it up and replace it. No files were copied.");

        string? backupPath = null;
        if (overwrite && File.Exists(destinationPath))
            backupPath = Backup.CreateBackup(destinationPath);

        CopyAndVerify(fullSourcePath, destinationPath, overwriteDest: overwrite);

        return new TransferReport(sourceFile, destinationPath, false, bytes, backupPath);
    }

    /// <summary>
    /// Recursively copies <paramref name="sourceDir"/> to the same path with
    /// its first source-identity segment replaced by the target identity
    /// (see class remarks), preserving relative paths and recreating empty
    /// directories. Files already at the destination that are not part of the
    /// source tree are left untouched.
    /// </summary>
    /// <param name="sourceDir">Source save directory (may be relative).</param>
    /// <param name="source">Identity to replace in the path.</param>
    /// <param name="target">Identity to substitute in the path.</param>
    /// <param name="dryRun">
    /// When true, only the destination and total byte count are computed;
    /// nothing (no directories, no backups) is created and
    /// <c>BackupPath</c> is null. Existing destination files do not fail a
    /// dry run — check the destination tree to preview collisions.
    /// </param>
    /// <param name="overwrite">
    /// When false (default) any existing destination file is an error,
    /// detected by a preflight scan before anything is copied, so a failed
    /// transfer leaves no partial tree behind. When true each colliding
    /// destination file is backed up individually (see
    /// <see cref="TransferReport.BackupPath"/>) before being replaced.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// No path segment exactly matches a source identity form.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">The source directory does not exist.</exception>
    /// <exception cref="IOException">
    /// A destination file already exists and <paramref name="overwrite"/> is
    /// false; the destination is locked/read-only; or SHA-256 verification
    /// of a copied file failed (files already copied stay in place; the
    /// source tree is never modified or deleted).
    /// </exception>
    public static TransferReport TransferFolder(
        string sourceDir,
        SteamId source,
        SteamId target,
        bool dryRun = false,
        bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(sourceDir))
            throw new ArgumentException("Source directory path must not be null or empty.", nameof(sourceDir));

        // Source == target: no-op (SPEC §11), mirroring Patcher. Writes nothing.
        if (source.Value64 == target.Value64)
            return new TransferReport(sourceDir, sourceDir, dryRun, 0, null);

        string fullSourcePath = Path.GetFullPath(sourceDir);
        string destinationRoot = ComputeDestinationPath(fullSourcePath, source, target);

        if (!Directory.Exists(fullSourcePath))
            throw new DirectoryNotFoundException(
                $"Source directory not found: '{sourceDir}' (resolved to '{fullSourcePath}'). No files were copied.");

        var files = Directory.EnumerateFiles(fullSourcePath, "*", SearchOption.AllDirectories)
            .Select(path => (SourcePath: path, RelativePath: Path.GetRelativePath(fullSourcePath, path)))
            .OrderBy(entry => entry.RelativePath, StringComparer.Ordinal)
            .ToList();

        var directories = Directory.EnumerateDirectories(fullSourcePath, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(fullSourcePath, path))
            .OrderBy(relativePath => relativePath, StringComparer.Ordinal)
            .ToList();

        long totalBytes = files.Sum(entry => new FileInfo(entry.SourcePath).Length);

        if (dryRun)
            return new TransferReport(sourceDir, destinationRoot, true, totalBytes, null);

        if (File.Exists(destinationRoot))
            throw new IOException(
                $"Destination path '{destinationRoot}' already exists as a file and cannot be used " +
                "as the destination directory. No files were copied.");

        var destinations = files
            .Select(entry => (entry.SourcePath, entry.RelativePath, DestinationPath: Path.Combine(destinationRoot, entry.RelativePath)))
            .ToList();

        // Preflight: refuse before backing up or copying anything, so a
        // collision never leaves a half-copied tree behind.
        var collisions = destinations
            .Where(entry => File.Exists(entry.DestinationPath))
            .Select(entry => entry.DestinationPath)
            .ToList();

        if (collisions.Count > 0 && !overwrite)
            throw new IOException(
                $"Destination file '{collisions[0]}' already exists; pass overwrite: true " +
                $"to back up and replace colliding files ({collisions.Count} colliding file(s) found). " +
                "No files were copied.");

        string? backupRoot = null;
        if (overwrite && collisions.Count > 0)
            backupRoot = CreateFolderBackups(destinationRoot, collisions);

        try
        {
            Directory.CreateDirectory(destinationRoot);
            foreach (string relativeDirectory in directories)
                Directory.CreateDirectory(Path.Combine(destinationRoot, relativeDirectory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"Failed to create destination directory '{destinationRoot}' (from '{sourceDir}'): {ex.Message} " +
                "The destination may be locked by the game or Steam, or be read-only. " +
                "Close it and try again; no partial tree was created for this step.",
                ex);
        }

        foreach (var entry in destinations)
            CopyAndVerify(entry.SourcePath, entry.DestinationPath, overwriteDest: overwrite);

        return new TransferReport(sourceDir, destinationRoot, false, totalBytes, backupRoot);
    }

    /// <summary>
    /// Splits <paramref name="fullSourcePath"/> into segments and returns the
    /// path with the first segment equal (case-insensitively) to a source
    /// identity form replaced by the matching target form.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No segment matches any searched form; the message shows the path and
    /// the forms that were searched for.
    /// </exception>
    private static string ComputeDestinationPath(string fullSourcePath, SteamId source, SteamId target)
    {
        string root = Path.GetPathRoot(fullSourcePath) ?? string.Empty;
        string remainder = fullSourcePath[root.Length..];
        string[] segments = remainder.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        string accountIdDecimal = source.AccountId.ToString(CultureInfo.InvariantCulture);
        string steamId64Decimal = source.ToDecimalString();
        string steamId64HexLower = source.Value64.ToString("x16", CultureInfo.InvariantCulture);

        bool replaced = false;
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            string? replacement = null;

            if (string.Equals(segment, accountIdDecimal, StringComparison.OrdinalIgnoreCase))
            {
                replacement = target.AccountId.ToString(CultureInfo.InvariantCulture);
            }
            else if (string.Equals(segment, steamId64Decimal, StringComparison.OrdinalIgnoreCase))
            {
                replacement = target.ToDecimalString();
            }
            else if (string.Equals(segment, steamId64HexLower, StringComparison.OrdinalIgnoreCase))
            {
                string targetHexLower = target.Value64.ToString("x16", CultureInfo.InvariantCulture);
                replacement = ReplaceHexPreservingCase(segment, targetHexLower);
            }

            if (replacement is not null)
            {
                segments[i] = replacement;
                replaced = true;
                break;
            }
        }

        if (!replaced)
        {
            throw new InvalidOperationException(
                $"No segment of the path '{fullSourcePath}' exactly matches a source identity form " +
                $"(account ID '{accountIdDecimal}', SteamID64 '{steamId64Decimal}', or 16-character hex " +
                $"'{steamId64HexLower}'), so the folder-bound destination cannot be computed. " +
                "No files were copied. Use a path containing the complete source account-ID, " +
                "SteamID64, or hex segment (for example a userdata/<accountId>/... layout or a " +
                "<SteamID64-hex>/... folder).");
        }

        string joined = Path.Combine(segments);
        string combined = root.Length == 0 ? joined : Path.Combine(root, joined);
        return Path.GetFullPath(combined);
    }

    /// <summary>
    /// Renders target hex in the casing style of the original segment:
    /// all-upper stays upper, all-lower (and genuinely mixed casing) becomes
    /// lower-case.
    /// </summary>
    private static string ReplaceHexPreservingCase(string originalSegment, string targetHexLower)
    {
        bool hasUpper = false;
        bool hasLower = false;
        foreach (char c in originalSegment)
        {
            if (char.IsUpper(c))
                hasUpper = true;
            else if (char.IsLower(c))
                hasLower = true;
        }

        return hasUpper && !hasLower
            ? targetHexLower.ToUpperInvariant()
            : targetHexLower;
    }

    /// <summary>
    /// Backs up each colliding destination file (via
    /// <see cref="Backup.CreateBackup"/>) into a single <c>backups</c>
    /// directory next to (a sibling of) the destination root, preserving
    /// each file's path relative to the destination root so equal file names
    /// in different subfolders do not collide. Returns that directory.
    /// </summary>
    private static string CreateFolderBackups(string destinationRoot, IReadOnlyList<string> collidingDestinationFiles)
    {
        string parentDirectory = Path.GetDirectoryName(destinationRoot) ?? destinationRoot;
        string backupRoot = Path.Combine(parentDirectory, "backups");
        Directory.CreateDirectory(backupRoot);

        foreach (string destinationFile in collidingDestinationFiles)
        {
            string createdBackup = Backup.CreateBackup(destinationFile);

            string relativePath = Path.GetRelativePath(destinationRoot, destinationFile);
            string relativeDirectory = Path.GetDirectoryName(relativePath) ?? string.Empty;
            string targetDirectory = relativeDirectory.Length == 0
                ? backupRoot
                : Path.Combine(backupRoot, relativeDirectory);
            Directory.CreateDirectory(targetDirectory);

            string backupName = Path.GetFileName(createdBackup);
            string consolidatedPath = Path.Combine(targetDirectory, backupName);
            for (int suffix = 2; File.Exists(consolidatedPath); suffix++)
            {
                consolidatedPath = Path.Combine(
                    targetDirectory,
                    $"{backupName}-{suffix.ToString(CultureInfo.InvariantCulture)}");
            }

            try
            {
                File.Move(createdBackup, consolidatedPath, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"Failed to move the backup of '{destinationFile}' from '{createdBackup}' " +
                    $"to '{consolidatedPath}': {ex.Message} No destination files were overwritten yet; " +
                    "the backup created next to the destination file is still there.",
                    ex);
            }

            // Backup.CreateBackup left a per-file backups/ dir next to the
            // destination file; remove it again if the move emptied it.
            string perFileBackupsDirectory = Path.Combine(
                Path.GetDirectoryName(destinationFile) ?? ".",
                "backups");
            try
            {
                if (Directory.Exists(perFileBackupsDirectory) &&
                    !Directory.EnumerateFileSystemEntries(perFileBackupsDirectory).Any())
                {
                    Directory.Delete(perFileBackupsDirectory, recursive: false);
                }
            }
            catch
            {
                // Cosmetic only; the consolidated backup above is complete.
            }
        }

        return backupRoot;
    }

    /// <summary>
    /// Copies via a temporary file in the destination directory and an
    /// atomic move (no partial destination on failure), then verifies the
    /// destination's SHA-256 against the source.
    /// </summary>
    private static void CopyAndVerify(string sourceFullPath, string destinationFullPath, bool overwriteDest)
    {
        string destinationDirectory = Path.GetDirectoryName(destinationFullPath) ?? ".";
        string tempPath = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileName(destinationFullPath)}.tmp-{Guid.NewGuid():N}");

        bool moved = false;
        try
        {
            Directory.CreateDirectory(destinationDirectory);
            File.Copy(sourceFullPath, tempPath, overwrite: false);
            File.Move(tempPath, destinationFullPath, overwrite: overwriteDest);
            moved = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"Failed to copy '{sourceFullPath}' to '{destinationFullPath}': {ex.Message} " +
                "The destination may be locked by the game or Steam, or be read-only. " +
                "Close it (and the game/Steam if needed) and try again; " +
                "no partial file was left at the destination.",
                ex);
        }
        finally
        {
            if (!moved)
                TryDelete(tempPath);
        }

        VerifyCopiedFile(sourceFullPath, destinationFullPath);
    }

    /// <summary>
    /// Compares the SHA-256 of the copied destination with the source. On
    /// mismatch (or if a file cannot be re-read) throws <see cref="IOException"/>,
    /// leaving the destination in place; the source is never modified.
    /// </summary>
    private static void VerifyCopiedFile(string sourceFullPath, string destinationFullPath)
    {
        string sourceHash;
        string destinationHash;
        try
        {
            sourceHash = ComputeSha256Hex(sourceFullPath);
            destinationHash = ComputeSha256Hex(destinationFullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"Verification failed: a file could not be re-read to compare SHA-256 hashes " +
                $"(source '{sourceFullPath}', destination '{destinationFullPath}'): {ex.Message} " +
                "The destination file was left in place; the source file was not modified or deleted.",
                ex);
        }

        if (!string.Equals(sourceHash, destinationHash, StringComparison.Ordinal))
        {
            throw new IOException(
                $"Verification failed: SHA-256 of the copied file '{destinationFullPath}' " +
                $"({destinationHash}) does not match the source '{sourceFullPath}' ({sourceHash}). " +
                "The destination file was left in place for inspection; " +
                "the source file was not modified or deleted.");
        }
    }

    private static string ComputeSha256Hex(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using SHA256 sha256 = SHA256.Create();
        byte[] hash = sha256.ComputeHash(stream);
        return Convert.ToHexString(hash);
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
