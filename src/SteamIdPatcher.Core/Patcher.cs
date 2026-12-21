using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SteamIdPatcher.Core;

/// <summary>Outcome of a <see cref="Patcher.PatchFile"/> call (FR-7).</summary>
/// <param name="FilePath">The save file that was examined.</param>
/// <param name="MatchCount">Number of confirmed source-ID matches found.</param>
/// <param name="Matches">The matches that were (or would be) replaced.</param>
/// <param name="BackupPath">Path of the backup created before writing, or null when no backup was made.</param>
/// <param name="OutputPath">Where the patched bytes were written (or would be written, for a dry run).</param>
/// <param name="DryRun">True when nothing was written.</param>
/// <param name="Verified">True when the written output was re-read and verified (FR-8).</param>
public sealed record PatchReport(
    string FilePath,
    int MatchCount,
    IReadOnlyList<IdMatch> Matches,
    string? BackupPath,
    string OutputPath,
    bool DryRun,
    bool Verified);

/// <summary>
/// Replaces a SteamID inside save-file bytes / files (FR-5), with
/// dry-run support (FR-7) and post-write verification with rollback (FR-8).
/// Profile post-steps (checksums, renames, recompression) are deliberately
/// not handled here; this class only swaps the ID itself.
/// </summary>
public static class Patcher
{
    /// <summary>
    /// Returns a copy of <paramref name="original"/> with the source ID
    /// replaced by the target ID at each confirmed match, re-encoded in the
    /// same encoding as that match. Pure function: no I/O.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// Thrown when confirmed matches overlap, fall outside the data, or use
    /// an unknown encoding.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a replacement would change the byte length of a match,
    /// which would corrupt the surrounding file structure.
    /// </exception>
    public static byte[] PatchBytes(
        byte[] original,
        SteamId source,
        SteamId target,
        IReadOnlyList<IdMatch> confirmed)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(confirmed);

        var sorted = confirmed.OrderBy(m => m.Offset).ToList();

        IdMatch? previous = null;
        foreach (IdMatch match in sorted)
        {
            if (match.Length <= 0 ||
                match.Offset < 0 ||
                match.Offset > original.Length ||
                match.Length > original.Length - match.Offset)
            {
                throw new ArgumentException(
                    $"Match for encoding '{match.Encoding}' at offset {match.Offset} with length {match.Length} " +
                    $"lies outside the data ({original.Length} bytes).",
                    nameof(confirmed));
            }

            if (previous is not null && match.Offset < previous.Offset + previous.Length)
            {
                throw new ArgumentException(
                    $"Overlapping confirmed matches: '{previous.Encoding}' at offset {previous.Offset} " +
                    $"(length {previous.Length}) overlaps '{match.Encoding}' at offset {match.Offset}.",
                    nameof(confirmed));
            }

            previous = match;
        }

        byte[] result = (byte[])original.Clone();

        if (source.Value64 == target.Value64)
            return result;

        foreach (IdMatch match in confirmed)
        {
            byte[] replacement = BuildReplacement(
                match,
                original.AsSpan((int)match.Offset, match.Length),
                source,
                target);

            if (replacement.Length != match.Length)
            {
                throw new InvalidOperationException(
                    $"Refusing to patch '{match.Encoding}' match at offset {match.Offset}: the replacement " +
                    $"is {replacement.Length} bytes but the original match is {match.Length} bytes. " +
                    "Changing the size would corrupt the surrounding file structure.");
            }

            replacement.CopyTo(result.AsSpan((int)match.Offset, match.Length));
        }

        return result;
    }

    /// <summary>
    /// Scans <paramref name="filePath"/> for <paramref name="source"/>,
    /// patches every match to <paramref name="target"/>, backs up the
    /// original first (unless <paramref name="createBackup"/> is false),
    /// writes the result atomically, and verifies the output (FR-8).
    /// With <paramref name="dryRun"/> nothing is written at all.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the source ID is not found, or when verification of the
    /// written output fails (after rolling back in-place writes that have a backup).
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown with the affected path in the message when the file cannot be
    /// read or written (e.g. locked or read-only); no partial writes are left.
    /// </exception>
    public static PatchReport PatchFile(
        string filePath,
        SteamId source,
        SteamId target,
        bool dryRun = false,
        bool overwriteInPlace = false,
        bool createBackup = true)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path must not be null or empty.", nameof(filePath));

        string fullPath = Path.GetFullPath(filePath);
        byte[] originalBytes = ReadAllBytesWrapped(fullPath, filePath);

        // The scanner reports encodings independently, so a u64le hit also
        // contains a u32le hit (the account ID is its low 4 bytes). Keep only
        // the widest match at any location: replacing it rewrites the inner
        // bytes too, and PatchBytes stays strict about true overlaps.
        IReadOnlyList<IdMatch> matches = PreferWidest(Scanner.Scan(originalBytes, source).ToList());

        if (matches.Count == 0)
        {
            throw new InvalidOperationException(
                $"source SteamID not found in '{filePath}' ({source.ToDecimalString()}). " +
                "No changes were made. Check the source ID, or enter it manually.");
        }

        // Source == target is a no-op (SPEC §11): report the matches found,
        // write nothing, create no backup.
        if (source.Value64 == target.Value64)
        {
            return new PatchReport(
                FilePath: filePath,
                MatchCount: matches.Count,
                Matches: matches,
                BackupPath: null,
                OutputPath: filePath,
                DryRun: dryRun,
                Verified: false);
        }

        string outputPath = overwriteInPlace ? filePath : GetPatchedOutputPath(filePath);

        if (dryRun)
        {
            return new PatchReport(
                FilePath: filePath,
                MatchCount: matches.Count,
                Matches: matches,
                BackupPath: null,
                OutputPath: outputPath,
                DryRun: true,
                Verified: false);
        }

        // Compute the patched bytes before touching the disk, so a failure
        // here (e.g. overlapping scanner hits) leaves no backup or output behind.
        byte[] patchedBytes = PatchBytes(originalBytes, source, target, matches);

        string? backupPath = null;
        if (createBackup)
            backupPath = Backup.CreateBackup(fullPath);

        WriteAllBytesAtomically(outputPath, patchedBytes, filePath);

        string? verificationError = VerifyOutput(outputPath, source, target, matches);
        if (verificationError is not null)
        {
            if (overwriteInPlace && backupPath is not null && File.Exists(backupPath))
            {
                string restoreNote;
                try
                {
                    Backup.Restore(backupPath, fullPath);
                    restoreNote = $"The original file was restored from the backup at '{backupPath}'.";
                }
                catch (Exception restoreEx)
                {
                    restoreNote =
                        $"Automatic rollback also failed ({restoreEx.Message}); " +
                        $"the backup of the original is still at '{backupPath}'.";
                }

                throw new InvalidOperationException(
                    $"Verification failed after patching '{filePath}': {verificationError} {restoreNote}");
            }

            if (!overwriteInPlace)
            {
                // The original is untouched; do not leave a bad ".patched"
                // file behind that looks like a successful result.
                try
                {
                    if (File.Exists(outputPath))
                        File.Delete(outputPath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup; the verification error below is the real story.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            string backupNote = backupPath is not null
                ? $"The backup of the original is at '{backupPath}'."
                : "No backup was created, so no automatic rollback was possible.";
            throw new InvalidOperationException(
                $"Verification failed after patching '{filePath}': {verificationError} {backupNote}");
        }

        return new PatchReport(
            FilePath: filePath,
            MatchCount: matches.Count,
            Matches: matches,
            BackupPath: backupPath,
            OutputPath: outputPath,
            DryRun: false,
            Verified: true);
    }

    /// <summary>
    /// Re-reads the written output and checks that the source ID is gone in
    /// every encoding that originally matched and that the target ID is
    /// present at least as many times as there were matches.
    /// Returns null when verification passes, otherwise a human-readable reason.
    /// </summary>
    private static string? VerifyOutput(
        string outputPath,
        SteamId source,
        SteamId target,
        IReadOnlyList<IdMatch> matches)
    {
        byte[] outputBytes;
        try
        {
            outputBytes = File.ReadAllBytes(outputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"the output could not be re-read for verification ({ex.Message}).";
        }

        var matchedEncodings = new HashSet<string>(matches.Select(m => m.Encoding));
        var remainingSource = Scanner.Scan(outputBytes, source)
            .Where(hit => matchedEncodings.Contains(hit.Encoding))
            .ToList();
        if (remainingSource.Count > 0)
        {
            string encodings = string.Join(", ", remainingSource.Select(hit => hit.Encoding).Distinct());
            return $"source SteamID {source.ToDecimalString()} is still present " +
                   $"({remainingSource.Count} occurrence(s) in {encodings}).";
        }

        int targetCount = Scanner.Scan(outputBytes, target).Count();
        if (targetCount < matches.Count)
        {
            return $"target SteamID {target.ToDecimalString()} is present {targetCount} time(s), " +
                   $"expected at least {matches.Count}.";
        }

        return null;
    }

    private static byte[] BuildReplacement(
        IdMatch match,
        ReadOnlySpan<byte> originalSlice,
        SteamId source,
        SteamId target)
    {
        static byte[] WriteUInt64(ulong value, bool littleEndian)
        {
            byte[] bytes = new byte[8];
            if (littleEndian)
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
            else
                BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
            return bytes;
        }

        static byte[] WriteUInt32(uint value, bool littleEndian)
        {
            byte[] bytes = new byte[4];
            if (littleEndian)
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            else
                BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }

        return match.Encoding switch
        {
            "u64le" => WriteUInt64(target.Value64, littleEndian: true),
            "u64be" => WriteUInt64(target.Value64, littleEndian: false),
            "u32le" => WriteUInt32(target.AccountId, littleEndian: true),
            "u32be" => WriteUInt32(target.AccountId, littleEndian: false),
            "ascii_dec" => Encoding.ASCII.GetBytes(target.ToDecimalString()),
            "utf16le_dec" => Encoding.Unicode.GetBytes(target.ToDecimalString()),
            "steamid3_ascii" => Encoding.ASCII.GetBytes(target.ToSteamId3String()),
            "utf16le_steamid3" => Encoding.Unicode.GetBytes(target.ToSteamId3String()),
            "hex_string" => BuildHexReplacement(match, originalSlice, source, target),
            _ => throw new ArgumentException(
                $"Unknown encoding '{match.Encoding}' at offset {match.Offset}. " +
                "Supported encodings: u64le, u64be, u32le, u32be, ascii_dec, utf16le_dec, " +
                "hex_string, steamid3_ascii, utf16le_steamid3.",
                nameof(match)),
        };
    }

    /// <summary>
    /// Builds the target hex string for a <c>hex_string</c> match. The exact
    /// representation (hex of the big-/little-endian ID64 bytes, of the
    /// account-ID bytes, or of the decimal/SteamID3 text) is detected by
    /// matching the original slice against the source ID's representations;
    /// the original letter casing is preserved.
    /// </summary>
    private static byte[] BuildHexReplacement(
        IdMatch match,
        ReadOnlySpan<byte> originalSlice,
        SteamId source,
        SteamId target)
    {
        string originalText = Encoding.ASCII.GetString(originalSlice);
        string originalLower = originalText.ToLowerInvariant();

        foreach ((string sourceHex, string targetHex) in HexCandidates(source, target))
        {
            if (string.Equals(originalLower, sourceHex, StringComparison.Ordinal))
                return Encoding.ASCII.GetBytes(ApplyOriginalCase(originalText, targetHex));
        }

        // Fallbacks for representations not enumerated above, chosen by length.
        string? fallback = match.Length switch
        {
            16 => Convert.ToHexString(BigEndian64(target.Value64)),
            8 => Convert.ToHexString(BigEndian32(target.AccountId)),
            _ => null,
        };
        if (fallback is not null && originalText.All(Uri.IsHexDigit))
            return Encoding.ASCII.GetBytes(ApplyOriginalCase(originalText, fallback.ToLowerInvariant()));

        throw new InvalidOperationException(
            $"Cannot patch 'hex_string' match at offset {match.Offset}: " +
            $"'{originalText}' is not a recognised hex representation of the source SteamID.");

        static string ApplyOriginalCase(string original, string replacementLower)
        {
            // Whole-string case mode wins when the original is consistently
            // upper- or lower-case (e.g. an all-uppercase hex string stays
            // all-uppercase even where the source had a digit); genuinely
            // mixed casing falls back to per-character preservation.
            bool hasUpper = original.Any(char.IsUpper);
            bool hasLower = original.Any(char.IsLower);
            if (hasUpper && !hasLower)
                return replacementLower.ToUpperInvariant();
            if (hasLower && !hasUpper)
                return replacementLower;

            char[] chars = replacementLower.ToCharArray();
            for (int i = 0; i < chars.Length && i < original.Length; i++)
            {
                if (char.IsUpper(original[i]))
                    chars[i] = char.ToUpperInvariant(chars[i]);
            }
            return new string(chars);
        }

        static IEnumerable<(string SourceHex, string TargetHex)> HexCandidates(SteamId src, SteamId dst)
        {
            yield return (Hex(BigEndian64(src.Value64)), Hex(BigEndian64(dst.Value64)));
            yield return (Hex(LittleEndian64(src.Value64)), Hex(LittleEndian64(dst.Value64)));
            yield return (Hex(BigEndian32(src.AccountId)), Hex(BigEndian32(dst.AccountId)));
            yield return (Hex(LittleEndian32(src.AccountId)), Hex(LittleEndian32(dst.AccountId)));
            yield return (Hex(Encoding.ASCII.GetBytes(src.ToDecimalString())),
                          Hex(Encoding.ASCII.GetBytes(dst.ToDecimalString())));
            yield return (Hex(Encoding.Unicode.GetBytes(src.ToDecimalString())),
                          Hex(Encoding.Unicode.GetBytes(dst.ToDecimalString())));
            yield return (Hex(Encoding.ASCII.GetBytes(src.ToSteamId3String())),
                          Hex(Encoding.ASCII.GetBytes(dst.ToSteamId3String())));
            yield return (Hex(Encoding.Unicode.GetBytes(src.ToSteamId3String())),
                          Hex(Encoding.Unicode.GetBytes(dst.ToSteamId3String())));

            static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
        }

        static byte[] BigEndian64(ulong value)
        {
            byte[] bytes = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
            return bytes;
        }

        static byte[] LittleEndian64(ulong value)
        {
            byte[] bytes = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
            return bytes;
        }

        static byte[] BigEndian32(uint value)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }

        static byte[] LittleEndian32(uint value)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            return bytes;
        }
    }

    /// <summary>
    /// Drops every match fully contained in a wider (or equal, earlier-kept)
    /// match, then returns the survivors ordered by offset. Crossing overlaps
    /// are left in place so <see cref="PatchBytes"/> rejects them.
    /// </summary>
    private static List<IdMatch> PreferWidest(List<IdMatch> matches)
    {
        var kept = new List<IdMatch>();
        foreach (IdMatch candidate in matches.OrderByDescending(m => m.Length).ThenBy(m => m.Offset))
        {
            bool contained = kept.Any(k =>
                candidate.Offset >= k.Offset &&
                candidate.Offset + candidate.Length <= k.Offset + k.Length);
            if (!contained)
                kept.Add(candidate);
        }

        return kept.OrderBy(m => m.Offset).ToList();
    }

    /// <summary><c>save.sav</c> → <c>save.patched.sav</c> in the same directory.</summary>
    private static string GetPatchedOutputPath(string filePath)
    {
        string directory = Path.GetDirectoryName(filePath) ?? string.Empty;
        string fileName = Path.GetFileName(filePath);
        string patchedName = Path.GetFileNameWithoutExtension(fileName) + ".patched" + Path.GetExtension(fileName);
        return directory.Length == 0 ? patchedName : Path.Combine(directory, patchedName);
    }

    private static byte[] ReadAllBytesWrapped(string fullPath, string displayPath)
    {
        try
        {
            return File.ReadAllBytes(fullPath);
        }
        catch (IOException ex)
        {
            throw new IOException($"Failed to read save file '{displayPath}': {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException($"Failed to read save file '{displayPath}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Writes via a temp file in the destination directory followed by an
    /// atomic move, so a locked/read-only destination fails cleanly with no
    /// partial output.
    /// </summary>
    private static void WriteAllBytesAtomically(string outputPath, byte[] bytes, string sourceDisplayPath)
    {
        string fullOutputPath = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(fullOutputPath) ?? ".";
        string tempPath = Path.Combine(
            directory,
            $".{Path.GetFileName(fullOutputPath)}.tmp-{Guid.NewGuid():N}");

        bool moved = false;
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, fullOutputPath, overwrite: true);
            moved = true;
        }
        catch (IOException ex)
        {
            throw new IOException(
                $"Failed to write patched file '{outputPath}' (from '{sourceDisplayPath}'): {ex.Message} " +
                "The file may be locked by the game or Steam, or be read-only. " +
                "Close it and try again; no partial write was made.",
                ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(
                $"Failed to write patched file '{outputPath}' (from '{sourceDisplayPath}'): {ex.Message} " +
                "The file may be locked by the game or Steam, or be read-only. " +
                "Close it and try again; no partial write was made.",
                ex);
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
                    // Best-effort temp cleanup; the error above is what matters.
                }
            }
        }
    }
}
