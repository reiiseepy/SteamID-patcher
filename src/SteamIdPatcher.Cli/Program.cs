using System.Globalization;
using SteamIdPatcher.Core;

namespace SteamIdPatcher.Cli;

/// <summary>
/// Hand-rolled CLI (no Spectre/CommandLine packages; zero deps beyond Core).
/// Commands (SPEC section 10):
///   scan    --file save.sav [--id &lt;steamid&gt;]
///   patch   --file save.sav --to &lt;id&gt; [--profile &lt;id&gt;] [--from &lt;id&gt;]
///           [--dry-run] [--overwrite] [--force-online] [--output-dir &lt;path&gt;]
///   restore --file save.sav [--backup &lt;path&gt;]
///   id      --convert "[U:1:52079950]"
/// Exit codes: 0 ok, 1 usage error, 2 patch/scan failure (message on stderr).
/// </summary>
internal static class Program
{
    // CLI v1 strings live here (colocated constants) rather than scattered
    // through the logic below. GUI strings are externalized to resx; if the
    // CLI is ever localized, move these into a resource file the same way.
    private static class CliStrings
    {
        public const string Usage =
            "SteamID Save Patcher - CLI\n" +
            "\n" +
            "Usage:\n" +
            "  steamid-patch scan    --file <save> [--id <steamid>]\n" +
            "  steamid-patch patch   --file <save> --to <steamid> [--profile <id>] [--from <steamid>] [--dry-run] [--overwrite] [--force-online] [--output-dir <path>]\n" +
            "  steamid-patch restore --file <save> [--backup <backup-file>]\n" +
            "  steamid-patch install --patched <patched-file> --save <save-file> [--game <name>] [--dry-run]\n" +
            "  steamid-patch id      --convert \"[U:1:52079950]\"\n" +
            "\n" +
            "Options:\n" +
            "  --file <path>     Save file to work on\n" +
            "  --to <id>         Target SteamID (any of the 4 formats)\n" +
            "  --from <id>       Source SteamID (default: auto-detect from local Steam accounts)\n" +
            "  --id <id>         (scan) SteamID to search for (default: all local Steam accounts)\n" +
            "  --profile <id>    Game profile id from the profiles/ folder\n" +
            "  --dry-run         Report what would change; write nothing\n" +
            "  --overwrite       Overwrite the original file (a backup is still created)\n" +
            "  --force-online    Override the refusal for online/anti-cheat protected profiles\n" +
            "  --backup <path>   (restore) Backup file to restore (default: latest backup)\n" +
            "  --output-dir <path>  (patch, binding 'none' profiles) Folder the file is copied to; required for those profiles\n" +
            "  --patched <path>  (install) Patched output file to install over the save\n" +
            "  --save <path>     (install) Real save file the game loads\n" +
            "  --game <name>     (install) Game name for the backup\\<game> subfolder (default: Generic)\n" +
            "  --help            Show this help\n" +
            "\n" +
            "Rebind modes (profile 'binding'):\n" +
            "  file           Patch the SteamID inside the file (default)\n" +
            "  folder         Transfer the file to the target account's folder (SteamID bound by folder path)\n" +
            "  fileAndFolder  Patch the file; the folder part is pending in this build\n" +
            "  none           Copy the file as-is to --output-dir (no bound SteamID / shared location)\n" +
            "  encryptedBnd4  DS2/BND4: decrypt entry, replace owner SteamID (hex), re-encrypt; writes under the target SteamID-hex folder\n" +
            "\nExit codes: 0 ok, 1 usage error, 2 operation failed.\n";

        public const string UnknownCommand = "Unknown command";
        public const string MissingValue = "Missing value for";
        public const string UnknownOption = "Unknown option";
        public const string FileRequired = "Error: --file <path> is required.";
        public const string FileNotFound = "Error: file not found:";
        public const string ToRequired = "Error: --to <steamid> is required.";
        public const string ConvertRequired = "Error: --convert \"<steamid>\" is required.";
        public const string InvalidSteamId = "Error: invalid SteamID:";
        public const string NoSourceId = "Error: could not auto-detect the source SteamID in this file. Pass --from <steamid> to specify it.";
        public const string MultipleSourceIds = "Error: multiple known SteamIDs were found in this file; pass --from <steamid> to choose the source:";
        public const string NoScanTarget = "Error: no --id was given and no local Steam accounts were found. Pass --id <steamid> to scan for a specific ID.";
        public const string NoMatches = "No matches found.";
        public const string SameIdNoOp = "Source and target SteamID are the same - nothing to do.";
        public const string ProfileNotFound = "Error: profile not found:";
        public const string ProfileUnsupported = "Error: profile is marked supported:false and will not be attempted:";
        public const string OnlineProtectedRefused =
            "Error: profile is flagged online/anti-cheat protected and is refused by default. " +
            "Using modified saves in such games can get accounts banned. " +
            "Pass --force-online to override at your own risk.";
        public const string OnlineProtectedForced =
            "Warning: overriding online/anti-cheat protection for this profile with --force-online. " +
            "Using modified saves in such games can get accounts banned.";
        public const string NoBackupFound = "Error: no backup found for:";
        public const string BackupNotFound = "Error: backup file not found:";
        public const string Restored = "Restored:";
        public const string ProfilesDirHint = "Looked in: profiles/ next to the executable, then ./profiles.";
        public const string VerifiedFalse = "Error: patch report says the output was NOT verified.";
        public const string Bnd4DetectedSource = "Detected source SteamID (DS2 owner entry):";
        public const string Bnd4SourceMismatch = "Error: --from does not match the SteamID bound in this DS2 save:";
        public const string Bnd4DetectFailed = "Error: could not read the bound SteamID from this DS2 save (not a valid DS2 BND4 file, or entry decryption/MD5 failed):";
        public const string Bnd4InPlaceNeedsOverwrite =
            "Error: the destination is the source file itself (no target SteamID folder segment in its path); pass --overwrite to patch it in place (a backup is still created).";
        public const string OutputDirRequired =
            "Error: --output-dir <path> is required for profiles with binding 'none' (no bound SteamID / shared location). " +
            "Pass --output-dir <path> to choose the folder the file is copied to as-is.";
        public const string DestinationExists = "Error: destination already exists (pass --overwrite to replace it):";
        public const string FolderPartPending =
            "Note: profile binding is fileAndFolder; the file part was patched above, the folder part is pending (not applied in this build).";
    }

    private const int ExitOk = 0;
    private const int ExitUsage = 1;
    private const int ExitFailure = 2;

    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(CliStrings.Usage);
            return ExitUsage;
        }

        if (args[0] is "--help" or "-h" or "help")
        {
            Console.WriteLine(CliStrings.Usage);
            return ExitOk;
        }

        try
        {
            return args[0] switch
            {
                "scan" => RunScan(args.AsSpan(1)),
                "patch" => RunPatch(args.AsSpan(1)),
                "restore" => RunRestore(args.AsSpan(1)),
                "install" or "update" => RunInstall(args.AsSpan(1)),
                "id" => RunId(args.AsSpan(1)),
                _ => UsageError($"{CliStrings.UnknownCommand}: {args[0]}"),
            };
        }
        catch (HelpRequestedException)
        {
            return ExitOk; // Usage already printed by the parser.
        }
        catch (OperationFailedException)
        {
            return ExitFailure; // Message already printed at the throw site.
        }
        catch (UsageException ex)
        {
            return UsageError(ex.Message);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return ExitFailure;
        }
    }

    // ------------------------------------------------------------------ scan

    private static int RunScan(ReadOnlySpan<string> args)
    {
        Options options = Parse(args);
        string file = RequireFile(options);

        var targets = new List<SteamId>();
        string? idText = null;
        if (options.TryGetValue("id", out string? idValue))
            idText = idValue;
        else if (options.TryGetValue("from", out string? fromValue))
            idText = fromValue;

        if (idText is not null)
        {
            targets.Add(ParseSteamId(idText));
        }
        else
        {
            targets.AddRange(DiscoverLocalIds());
        }

        if (targets.Count == 0)
        {
            Console.Error.WriteLine(CliStrings.NoScanTarget);
            return ExitFailure;
        }

        byte[] bytes = File.ReadAllBytes(file);
        int total = 0;
        foreach (SteamId target in targets)
        {
            int count = 0;
            foreach (var match in Scanner.Scan(bytes, target))
            {
                if (count == 0)
                    Console.WriteLine(target.Value64.ToString(CultureInfo.InvariantCulture));
                Console.WriteLine($"  {match.Encoding} @ {match.Offset} len {match.Length}");
                count++;
            }
            total += count;
        }

        if (total == 0)
        {
            Console.Error.WriteLine(CliStrings.NoMatches);
            return ExitFailure;
        }

        Console.WriteLine($"Total matches: {total}");
        return ExitOk;
    }

    // ----------------------------------------------------------------- patch

    private static int RunPatch(ReadOnlySpan<string> args)
    {
        Options options = Parse(args);
        string file = RequireFile(options);

        if (!options.TryGetValue("to", out string? toText))
        {
            Console.Error.WriteLine(CliStrings.ToRequired);
            return ExitUsage;
        }
        SteamId target = ParseSteamId(toText!);

        // Optional profile: validate it and enforce the onlineProtected refusal.
        // When --profile is omitted we use the generic scan-and-replace path
        // (Patcher directly). The profile's Binding decides how the save is
        // rebound (see CliStrings.Usage): file/fileAndFolder patch in place,
        // folder transfers to the target account folder, none copies as-is
        // to --output-dir, encryptedBnd4 goes through the DS2 BND4 engine.
        GameProfile? profile = null;
        if (options.TryGetValue("profile", out string? profileId))
            profile = CheckProfile(profileId!, options.HasFlag("force-online"));

        string binding = GetBinding(profile);
        bool dryRun = options.HasFlag("dry-run");
        bool overwrite = options.HasFlag("overwrite");

        if (binding.Equals("encryptedBnd4", StringComparison.OrdinalIgnoreCase))
        {
            return RunDs2Patch(file, target, dryRun, overwrite, options);
        }

        if (binding.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            if (!options.TryGetValue("output-dir", out string? outputDir) || string.IsNullOrWhiteSpace(outputDir))
            {
                Console.Error.WriteLine(CliStrings.OutputDirRequired);
                return ExitUsage;
            }

            // Source is only used for the same-ID no-op check here: a 'none'
            // profile binds no SteamID in the file or the folder path, so a
            // missing/undetectable source must not block the copy.
            SteamId? knownSource = null;
            if (options.TryGetValue("from", out string? noneFromText))
                knownSource = ParseSteamId(noneFromText!);
            else if (TryDetectSourceFromPath(file, out SteamId pathSource))
                knownSource = pathSource;

            if (knownSource is { } sameCheck && sameCheck.Value64 == target.Value64)
            {
                Console.WriteLine(CliStrings.SameIdNoOp);
                return ExitOk;
            }

            return CopyFileAsIs(file, outputDir!, dryRun, overwrite);
        }

        SteamId source;
        if (options.TryGetValue("from", out string? fromText))
        {
            source = ParseSteamId(fromText!);
        }
        else if (binding.Equals("folder", StringComparison.OrdinalIgnoreCase)
                 && TryDetectSourceFromPath(file, out source))
        {
            // Source derived from the account folder segment in the path;
            // fall through to the existing scan-based detection otherwise.
        }
        else
        {
            int status = TryDetectSource(file, out source);
            if (status != ExitOk)
                return status;
        }

        if (source.Value64 == target.Value64)
        {
            Console.WriteLine(CliStrings.SameIdNoOp);
            return ExitOk;
        }

        if (binding.Equals("folder", StringComparison.OrdinalIgnoreCase))
        {
            TransferReport transfer;
            try
            {
                transfer = FolderTransfer.TransferFile(file, source, target, dryRun, overwrite);
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return ExitFailure;
            }

            PrintTransferReport(transfer);
            return ExitOk;
        }

        // createBackup is always true: backups are never optional (SPEC section 6).
        // Positional booleans: (dryRun, overwriteInPlace, createBackup).
        var report = Patcher.PatchFile(file, source, target, dryRun, overwrite, true);

        Console.WriteLine(report.FilePath);
        Console.WriteLine(
            $"Matches: {report.MatchCount}  DryRun: {report.DryRun}  Verified: {report.Verified}");
        foreach (var match in report.Matches)
            Console.WriteLine($"  {match.Encoding} @ {match.Offset} len {match.Length}");
        if (!string.IsNullOrEmpty(report.BackupPath))
            Console.WriteLine($"Backup: {report.BackupPath}");
        if (!string.IsNullOrEmpty(report.OutputPath))
            Console.WriteLine($"Output: {report.OutputPath}");
        if (binding.Equals("fileAndFolder", StringComparison.OrdinalIgnoreCase))
            Console.WriteLine(CliStrings.FolderPartPending);

        if (!dryRun && !report.Verified)
        {
            Console.Error.WriteLine(CliStrings.VerifiedFalse);
            return ExitFailure;
        }
        if (report.MatchCount == 0)
        {
            Console.Error.WriteLine(CliStrings.NoMatches);
            return ExitFailure;
        }
        return ExitOk;
    }

    // --------------------------------------------------------------- install

    /// <summary>
    /// GUI "Update" equivalent: backs the current save up to
    /// <c>&lt;save dir&gt;\backup\&lt;game&gt;\</c>, swaps the patched file over
    /// the real save, verifies by hash, and removes the patched temp file.
    /// </summary>
    private static int RunInstall(ReadOnlySpan<string> args)
    {
        Options options = Parse(args);
        if (!options.TryGetValue("patched", out string? patched) || string.IsNullOrWhiteSpace(patched))
        {
            Console.Error.WriteLine("Error: --patched <path> is required.");
            return ExitUsage;
        }
        if (!options.TryGetValue("save", out string? save) || string.IsNullOrWhiteSpace(save))
        {
            Console.Error.WriteLine("Error: --save <path> is required.");
            return ExitUsage;
        }

        string gameName = options.TryGetValue("game", out string? game) && !string.IsNullOrWhiteSpace(game)
            ? game!
            : "Generic";
        bool dryRun = options.HasFlag("dry-run");

        try
        {
            InstallReport report = SaveInstaller.Install(patched!, save!, gameName, dryRun);
            Console.WriteLine($"Installed: {report.InstalledPath}");
            Console.WriteLine($"Bytes: {report.BytesInstalled.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            Console.WriteLine($"DryRun: {dryRun}");
            if (!string.IsNullOrEmpty(report.BackupPath))
                Console.WriteLine($"Backup: {report.BackupPath}");
            return ExitOk;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return ExitFailure;
        }
    }

    // --------------------------------------------------------------- restore

    private static int RunRestore(ReadOnlySpan<string> args)
    {
        Options options = Parse(args);
        string file = RequireFile(options);

        string? backup = options.TryGetValue("backup", out string? backupPath)
            ? backupPath
            : Backup.GetLatestBackup(file);

        if (string.IsNullOrEmpty(backup))
        {
            Console.Error.WriteLine($"{CliStrings.NoBackupFound} {file}");
            return ExitFailure;
        }
        if (!File.Exists(backup))
        {
            Console.Error.WriteLine($"{CliStrings.BackupNotFound} {backup}");
            return ExitFailure;
        }

        // Core signature: Restore(backupPath, originalPath).
        Backup.Restore(backup, file);
        Console.WriteLine($"{CliStrings.Restored} {backup}");
        return ExitOk;
    }

    // -------------------------------------------------------------------- id

    private static int RunId(ReadOnlySpan<string> args)
    {
        Options options = Parse(args);
        string? text = options.TryGetValue("convert", out string? convert) ? convert : null;

        // Also accept: id "[U:1:52079950]" (bare positional value).
        text ??= options.Positional.FirstOrDefault();

        if (string.IsNullOrWhiteSpace(text))
        {
            Console.Error.WriteLine(CliStrings.ConvertRequired);
            return ExitUsage;
        }

        SteamId id = ParseSteamId(text);
        Console.WriteLine($"SteamID64:  {id.Value64.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"AccountID:  {id.AccountId.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"SteamID3:   {id.ToSteamId3String()}");
        Console.WriteLine($"SteamID2:   {id.ToSteamId2String()}");
        Console.WriteLine($"Decimal:    {id.ToDecimalString()}");
        return ExitOk;
    }

    // --------------------------------------------------------------- helpers

    private sealed class UsageException(string message) : Exception(message);

    private static int UsageError(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine(CliStrings.Usage);
        return ExitUsage;
    }

    private static string RequireFile(Options options)
    {
        if (!options.TryGetValue("file", out string? file) || string.IsNullOrWhiteSpace(file))
            throw new UsageException(CliStrings.FileRequired);
        if (!File.Exists(file))
        {
            Console.Error.WriteLine($"{CliStrings.FileNotFound} {file}");
            throw new OperationFailedException();
        }
        return file;
    }

    private sealed class OperationFailedException : Exception;

    private static SteamId ParseSteamId(string text)
    {
        if (!SteamId.TryParse(text, out SteamId id, out string? parseError))
        {
            Console.Error.WriteLine($"{CliStrings.InvalidSteamId} {text} ({parseError})");
            throw new OperationFailedException();
        }
        return id;
    }

    private static List<SteamId> DiscoverLocalIds()
    {
        var ids = new List<SteamId>();
        try
        {
            foreach (LocalAccount account in SteamLocal.DiscoverAccounts())
                ids.Add(account.SteamId);
        }
        catch
        {
            // Steam not installed, registry/VDF unreadable: manual entry only.
        }
        return ids;
    }

    /// <returns>ExitOk with <paramref name="source"/> set, or an exit code to return.</returns>
    private static int TryDetectSource(string file, out SteamId source)
    {
        source = default;
        // NOTE: Scanner takes a ReadOnlySpan<byte>, so the file is read fully
        // into memory here. Fine for typical saves (<50 MB); streaming/memory-
        // mapping for very large files is a Core concern behind the same API.
        byte[] bytes = File.ReadAllBytes(file);

        var found = new List<SteamId>();
        foreach (SteamId candidate in DiscoverLocalIds())
        {
            if (found.Any(f => f.Value64 == candidate.Value64))
                continue;
            foreach (var _ in Scanner.Scan(bytes, candidate))
            {
                found.Add(candidate);
                break;
            }
        }

        if (found.Count == 1)
        {
            source = found[0];
            return ExitOk;
        }
        if (found.Count == 0)
        {
            Console.Error.WriteLine(CliStrings.NoSourceId);
            return ExitFailure;
        }

        Console.Error.WriteLine(CliStrings.MultipleSourceIds);
        foreach (SteamId id in found)
            Console.Error.WriteLine($"  {id.Value64.ToString(CultureInfo.InvariantCulture)}");
        return ExitFailure;
    }

    /// <summary>Profile rebind mode, defaulting to "file" when absent/blank.</summary>
    private static string GetBinding(GameProfile? profile) =>
        string.IsNullOrWhiteSpace(profile?.Binding) ? "file" : profile.Binding.Trim();

    /// <summary>
    /// Derives the source SteamID from an account-id folder segment in
    /// <paramref name="filePath"/> (e.g. userdata/&lt;accountid&gt;/&lt;appid&gt;/remote/...,
    /// or a SteamID64 decimal/hex segment). Segments matching a known local
    /// account win; otherwise an 8-17 digit decimal segment (account-ID and
    /// SteamID64 forms; 8+ digits excludes typical 6-7 digit AppIDs) or a
    /// 16-char hex SteamID64 segment is accepted.
    /// </summary>
    private static bool TryDetectSourceFromPath(string filePath, out SteamId source)
    {
        source = default;
        string[] segments = filePath.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        SteamId? TryParseSegment(string segment)
        {
            if (SteamId.TryParse(segment, out SteamId parsed, out _))
                return parsed;
            // SteamID64 hex segment (e.g. DS2-style folder names).
            if (segment.Length == 16
                && ulong.TryParse(segment, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hexValue)
                && hexValue > SteamId.IndividualBase64)
            {
                var fromHex = new SteamId(hexValue);
                if (fromHex.IsValidIndividual)
                    return fromHex;
            }
            return null;
        }

        var localIds = DiscoverLocalIds();

        foreach (string segment in segments)
        {
            if (TryParseSegment(segment) is { } candidate
                && localIds.Any(id => id.Value64 == candidate.Value64))
            {
                source = candidate;
                return true;
            }
        }

        foreach (string segment in segments)
        {
            bool allDigits = segment.Length > 0 && segment.All(c => c >= '0' && c <= '9');
            bool decimalForm = (allDigits && segment.Length >= 8 && segment.Length <= 10)
                               || (allDigits && segment.Length == 17);
            bool hexForm = segment.Length == 16 && segment.All(Uri.IsHexDigit);
            if ((decimalForm || hexForm) && TryParseSegment(segment) is { } candidate)
            {
                source = candidate;
                return true;
            }
        }

        return false;
    }

    private static void PrintTransferReport(TransferReport report)
    {
        Console.WriteLine(report.SourcePath);
        Console.WriteLine($"Source: {report.SourcePath}");
        Console.WriteLine($"Destination: {report.DestinationPath}");
        Console.WriteLine("Mode: transfer");
        Console.WriteLine($"Bytes: {report.BytesCopied.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"DryRun: {report.DryRun}");
        if (!string.IsNullOrEmpty(report.BackupPath))
            Console.WriteLine($"Backup: {report.BackupPath}");
    }

    /// <summary>
    /// Binding "encryptedBnd4" (Dark Souls II): detects the bound SteamID from
    /// the decrypted owner entry, patches it in the BND4 entry (hex field,
    /// re-encrypt, MD5 over IV‖ciphertext), and writes the result under the
    /// target SteamID64-hex folder (same filename) — the DS2 save location
    /// naming. The destination path is computed with a FolderTransfer dry run
    /// (segment replacement only, nothing copied). If the file's path has no
    /// identity segment, the destination falls back to the file itself and
    /// patching in place requires --overwrite. An existing destination file
    /// is backed up (via <see cref="Backup"/>) before being replaced; the
    /// written file is re-read and its owner ID re-detected for verification.
    /// A profile flagged supported:false never reaches here (CheckProfile).
    /// </summary>
    private static int RunDs2Patch(string file, SteamId target, bool dryRun, bool overwrite, Options options)
    {
        byte[] raw;
        try
        {
            raw = File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{CliStrings.FileNotFound} {file}");
            return ExitFailure;
        }

        SteamId detected;
        try
        {
            detected = Ds2Save.DetectSteamId(raw);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine($"{CliStrings.Bnd4DetectFailed} {ex.Message}");
            return ExitFailure;
        }

        Console.WriteLine($"{CliStrings.Bnd4DetectedSource} {detected.ToDecimalString()} {detected.ToSteamId3String()}");

        if (options.TryGetValue("from", out string? fromText))
        {
            SteamId from = ParseSteamId(fromText!);
            if (from.Value64 != detected.Value64)
            {
                Console.Error.WriteLine($"{CliStrings.Bnd4SourceMismatch} detected {detected.ToDecimalString()}, --from {from.ToDecimalString()}. No changes were made.");
                return ExitFailure;
            }
        }

        if (detected.Value64 == target.Value64)
        {
            Console.WriteLine(CliStrings.SameIdNoOp);
            return ExitOk;
        }

        string destinationPath;
        try
        {
            // Dry-run transfer computes the target-folder destination without writing.
            destinationPath = FolderTransfer.TransferFile(file, detected, target, dryRun: true).DestinationPath;
        }
        catch (InvalidOperationException)
        {
            // No identity segment in the path (e.g. a loose copy): patch in place.
            destinationPath = Path.GetFullPath(file);
        }

        Console.WriteLine(file);
        Console.WriteLine($"Source: {file}");
        Console.WriteLine($"Destination: {destinationPath}");
        Console.WriteLine("Mode: ds2-bnd4");
        Console.WriteLine($"DryRun: {dryRun}");

        if (dryRun)
        {
            Console.WriteLine("Dry run: nothing written.");
            return ExitOk;
        }

        bool inPlace = string.Equals(
            Path.GetFullPath(destinationPath), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase);
        bool destExists = File.Exists(destinationPath);
        if (inPlace && !overwrite)
        {
            Console.Error.WriteLine(CliStrings.Bnd4InPlaceNeedsOverwrite);
            return ExitFailure;
        }
        if (destExists && !overwrite)
        {
            Console.Error.WriteLine($"{CliStrings.DestinationExists} {destinationPath}");
            return ExitFailure;
        }

        byte[] patched;
        try
        {
            patched = Ds2Save.PatchSteamId(raw, target);
            if (Ds2Save.DetectSteamId(patched).Value64 != target.Value64)
            {
                Console.Error.WriteLine("Error: verification failed after DS2 patching (owner ID does not re-detect as target). No output was written.");
                return ExitFailure;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine($"Error: DS2 patch failed: {ex.Message}");
            return ExitFailure;
        }

        string? backupPath = null;
        try
        {
            if (destExists)
                backupPath = Backup.CreateBackup(destinationPath);
            WriteBytesAtomically(destinationPath, patched);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: failed to write patched DS2 save to '{destinationPath}': {ex.Message}");
            return ExitFailure;
        }

        // Verify the written file independently: re-read and re-detect.
        try
        {
            SteamId verified = Ds2Save.DetectSteamId(File.ReadAllBytes(destinationPath));
            if (verified.Value64 != target.Value64)
            {
                Console.Error.WriteLine(
                    $"Error: verification failed after writing '{destinationPath}': owner ID re-detects as {verified.ToDecimalString()}, expected {target.ToDecimalString()}." +
                    (backupPath is not null ? $" The backup of the previous file is at '{backupPath}'." : string.Empty));
                return ExitFailure;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: verification failed after writing '{destinationPath}': {ex.Message}");
            return ExitFailure;
        }

        if (!string.IsNullOrEmpty(backupPath))
            Console.WriteLine($"Backup: {backupPath}");
        Console.WriteLine($"Output: {destinationPath}");
        Console.WriteLine("Verified: True");
        return ExitOk;
    }

    /// <summary>Writes bytes via a temp file in the destination directory + atomic move.</summary>
    private static void WriteBytesAtomically(string destinationPath, byte[] bytes)
    {
        string fullPath = Path.GetFullPath(destinationPath);
        string directory = Path.GetDirectoryName(fullPath) ?? ".";
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.tmp-{Guid.NewGuid():N}");
        bool moved = false;
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, fullPath, overwrite: true);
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
                    // Best-effort temp cleanup; the write error above is what matters.
                }
            }
        }
    }

    /// <summary>
    /// Binding "none" copy: the file verbatim to --output-dir under its own
    /// name, via a temp file + atomic move (same pattern as Patcher). An
    /// existing destination is backed up first when --overwrite is given.
    /// </summary>
    private static int CopyFileAsIs(string file, string outputDir, bool dryRun, bool overwrite)
    {
        string destination = Path.Combine(outputDir, Path.GetFileName(file));
        long bytes = new FileInfo(file).Length;

        if (File.Exists(destination) && !overwrite)
        {
            Console.Error.WriteLine($"{CliStrings.DestinationExists} {destination}");
            return ExitFailure;
        }

        string? backupPath = null;
        if (!dryRun)
        {
            Directory.CreateDirectory(outputDir);
            if (File.Exists(destination))
                backupPath = Backup.CreateBackup(destination);

            string tempPath = Path.Combine(
                outputDir,
                $".{Path.GetFileName(destination)}.tmp-{Guid.NewGuid():N}");
            bool moved = false;
            try
            {
                File.Copy(file, tempPath, overwrite: false);
                File.Move(tempPath, destination, overwrite: true);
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

        Console.WriteLine(file);
        Console.WriteLine($"Source: {file}");
        Console.WriteLine($"Destination: {destination}");
        Console.WriteLine("Mode: transfer");
        Console.WriteLine($"Bytes: {bytes.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"DryRun: {dryRun}");
        if (!string.IsNullOrEmpty(backupPath))
            Console.WriteLine($"Backup: {backupPath}");
        return ExitOk;
    }

    private static GameProfile? CheckProfile(string profileId, bool forceOnline)
    {
        GameProfile? profile = null;
        foreach (string dir in ProfileDirectories())
        {
            if (!Directory.Exists(dir))
                continue;
            foreach (string path in Directory.GetFiles(dir, "*.json"))
            {
                GameProfile candidate;
                try
                {
                    candidate = ProfileLoader.Load(path);
                }
                catch
                {
                    continue; // Skip malformed profile files during lookup.
                }
                if (string.Equals(candidate.Id, profileId, StringComparison.OrdinalIgnoreCase))
                {
                    profile = candidate;
                    break;
                }
            }
            if (profile is not null)
                break;
        }

        if (profile is null)
        {
            Console.Error.WriteLine($"{CliStrings.ProfileNotFound} {profileId}");
            Console.Error.WriteLine(CliStrings.ProfilesDirHint);
            throw new OperationFailedException();
        }

        // Validate returns a list of errors (empty = valid); it does not throw.
        IReadOnlyList<string> validationErrors = ProfileLoader.Validate(profile);
        if (validationErrors.Count > 0)
        {
            foreach (string error in validationErrors)
                Console.Error.WriteLine($"Error: invalid profile '{profile.Id}': {error}");
            throw new OperationFailedException();
        }

        if (!profile.Supported)
        {
            Console.Error.WriteLine($"{CliStrings.ProfileUnsupported} {profile.Id}");
            throw new OperationFailedException();
        }

        if (ProfileLoader.IsRefusedByDefault(profile))
        {
            if (!forceOnline)
            {
                Console.Error.WriteLine(CliStrings.OnlineProtectedRefused);
                throw new OperationFailedException();
            }
            Console.Error.WriteLine(CliStrings.OnlineProtectedForced);
        }

        return profile;
    }

    private static IEnumerable<string> ProfileDirectories()
    {
        // 1) profiles/ next to the exe (copied at build / portable install),
        // 2) walk up from the exe directory (dev tree: bin/... -> repo root),
        // 3) ./profiles relative to the working directory.
        yield return Path.Combine(AppContext.BaseDirectory, "profiles");
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            yield return Path.Combine(dir.FullName, "profiles");
            dir = dir.Parent;
        }
        yield return Path.Combine(Directory.GetCurrentDirectory(), "profiles");
    }

    // ---------------------------------------------------------- arg parsing

    private sealed class Options
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Positional { get; } = new();

        public bool TryGetValue(string name, out string? value) => _values.TryGetValue(name, out value);

        public bool HasFlag(string name) => _flags.Contains(name);

        public void SetValue(string name, string? value) => _values[name] = value;

        public void SetFlag(string name) => _flags.Add(name);
    }

    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "to", "from", "id", "profile", "convert", "backup", "output-dir", "patched", "save", "game",
    };

    private static readonly HashSet<string> FlagOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "dry-run", "overwrite", "force-online", "help",
    };

    private static Options Parse(ReadOnlySpan<string> args)
    {
        var options = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith('-'))
            {
                options.Positional.Add(arg);
                continue;
            }

            string name = arg.TrimStart('-');
            string? inlineValue = null;
            int eq = name.IndexOf('=');
            if (eq >= 0)
            {
                inlineValue = name[(eq + 1)..];
                name = name[..eq];
            }

            if (FlagOptions.Contains(name))
            {
                if (name.Equals("help", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine(CliStrings.Usage);
                    throw new HelpRequestedException();
                }
                options.SetFlag(name);
            }
            else if (ValueOptions.Contains(name))
            {
                string? value = inlineValue;
                if (value is null)
                {
                    if (i + 1 >= args.Length || args[i + 1].StartsWith('-'))
                        throw new UsageException($"{CliStrings.MissingValue} --{name}");
                    value = args[++i];
                }
                options.SetValue(name, value);
            }
            else
            {
                throw new UsageException($"{CliStrings.UnknownOption}: --{name}");
            }
        }
        return options;
    }

    private sealed class HelpRequestedException : Exception;
}
