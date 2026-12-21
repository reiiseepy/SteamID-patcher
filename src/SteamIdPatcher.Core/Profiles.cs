using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SteamIdPatcher.Core;

/// <summary>
/// A single game profile, mirroring the JSON format in SPEC section 7 exactly
/// (camelCase property names: id, name, steamAppId, binding, flags,
/// saveLocations, filePatterns, idLocations, postSteps, supported, notes).
/// </summary>
/// <remarks>
/// SPEC section 9 (Boundaries and Ethics): a profile whose
/// <see cref="ProfileFlags.OnlineProtected"/> flag is set targets a game with
/// anti-cheat or an online-only/server-authoritative component. Such profiles
/// are refused by default (see <see cref="ProfileLoader.IsRefusedByDefault"/>);
/// overriding that refusal requires an explicit acknowledgement whose ban-risk
/// warning (modified saves can get accounts banned) is the responsibility of
/// the UI layer. This tool never bypasses DRM, ownership checks, or anti-cheat,
/// and only ever edits identity fields, never gameplay data.
/// </remarks>
public sealed class GameProfile
{
    /// <summary>Stable kebab-case identifier, e.g. <c>example-game</c>.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>Human-readable game name shown to the user.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional Steam App ID; <c>null</c> when the profile does not specify one.</summary>
    [JsonPropertyName("steamAppId")]
    public int? SteamAppId { get; set; }

    /// <summary>
    /// How the save is bound to a Steam account. Defaults to <c>"file"</c>
    /// when the JSON field is absent (the bundled <c>generic</c> and
    /// <c>example-game</c> profiles have no <c>binding</c> field and must
    /// still load and validate). Allowed values (case-insensitive):
    /// <c>file</c> = replace the ID in the file bytes; <c>folder</c> =
    /// rebind by replacing the identity path segment (see FolderTransfer);
    /// <c>fileAndFolder</c> = both (future); <c>none</c> = no bound ID
    /// (copy / shared location); <c>encryptedBnd4</c> = FromSoftware
    /// BND4/AES container (engine in progress).
    /// </summary>
    [JsonPropertyName("binding")]
    public string Binding { get; set; } = "file";

    /// <summary>Safety flags. Required by validation (see <see cref="ProfileLoader.Validate"/>).</summary>
    [JsonPropertyName("flags")]
    public ProfileFlags? Flags { get; set; }

    /// <summary>
    /// Known save locations, which may contain tokens such as <c>{steamid64}</c>.
    /// Empty for the bundled <c>generic</c> profile, where the user browses manually.
    /// </summary>
    [JsonPropertyName("saveLocations")]
    public List<string> SaveLocations { get; set; } = new();

    /// <summary>Glob patterns for candidate save files, e.g. <c>*.sav</c>.</summary>
    [JsonPropertyName("filePatterns")]
    public List<string> FilePatterns { get; set; } = new();

    /// <summary>Where the embedded SteamID lives. Empty means "fall back to a whole-file scan".</summary>
    [JsonPropertyName("idLocations")]
    public List<IdLocation> IdLocations { get; set; } = new();

    /// <summary>Steps to run after patching (checksums, renames, recompression).</summary>
    [JsonPropertyName("postSteps")]
    public List<PostStep> PostSteps { get; set; } = new();

    /// <summary>
    /// Whether the format is understood and can be attempted. Profiles for
    /// unsupported formats (e.g. encrypted with unknown keys) must set this to
    /// <c>false</c> with a <see cref="Notes"/> explanation (SPEC section 7) and
    /// are then validated leniently. Defaults to <c>true</c> when omitted.
    /// </summary>
    [JsonPropertyName("supported")]
    public bool Supported { get; set; } = true;

    /// <summary>Free text shown to the user.</summary>
    [JsonPropertyName("notes")]
    public string? Notes { get; set; }
}

/// <summary>
/// Safety flags for a <see cref="GameProfile"/> (SPEC section 7).
/// </summary>
/// <remarks>
/// SPEC section 9: <see cref="OnlineProtected"/> profiles are refused by
/// default; any override requires an explicit acknowledgement presented by
/// the UI together with the ban-risk warning.
/// </remarks>
public sealed class ProfileFlags
{
    /// <summary>
    /// True when the game has anti-cheat or an online-only component.
    /// Modified saves in such games can get accounts banned.
    /// </summary>
    [JsonPropertyName("onlineProtected")]
    public bool OnlineProtected { get; set; }

    /// <summary>True when the game is single-player/offline friendly for save patching.</summary>
    [JsonPropertyName("singlePlayerFriendly")]
    public bool SinglePlayerFriendly { get; set; }
}

/// <summary>
/// One location where the embedded SteamID may be found (SPEC section 7).
/// Supported <see cref="Type"/> values: <c>scan</c>, <c>offset</c>,
/// <c>jsonPath</c>, <c>xpath</c>, <c>regex</c>.
/// </summary>
public sealed class IdLocation
{
    /// <summary>Location kind: scan | offset | jsonPath | xpath | regex.</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// Encodings to look for at this location (mainly for <c>scan</c>),
    /// e.g. <c>u64le</c>, <c>ascii_dec</c>, <c>utf16le_dec</c>, <c>hex_string</c>.
    /// </summary>
    [JsonPropertyName("encodings")]
    public List<string> Encodings { get; set; } = new();

    /// <summary>Fixed byte offset; only meaningful for <c>type = "offset"</c>.</summary>
    [JsonPropertyName("offset")]
    public int? Offset { get; set; }

    /// <summary>
    /// Path expression; only meaningful for <c>jsonPath</c>, <c>xpath</c> and
    /// <c>regex</c> location types.
    /// </summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }
}

/// <summary>
/// One step to run after the SteamID replacement (SPEC section 7).
/// Supported <see cref="Type"/> values: <c>checksum</c>, <c>renameFile</c>,
/// <c>renameFolder</c>, <c>recompress</c>.
/// </summary>
public sealed class PostStep
{
    /// <summary>Step kind: checksum | renameFile | renameFolder | recompress.</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>Checksum algorithm for <c>type = "checksum"</c>: crc32 | md5 | sha1 | sha256.</summary>
    [JsonPropertyName("algo")]
    public string? Algo { get; set; }

    /// <summary>
    /// Byte range the checksum covers, as two ints (start, end) for
    /// <c>type = "checksum"</c>; negative values count back from EOF,
    /// e.g. <c>[4, -16]</c>.
    /// </summary>
    [JsonPropertyName("range")]
    public List<int>? Range { get; set; }

    /// <summary>Where the checksum is stored for <c>type = "checksum"</c>, e.g. <c>"end"</c>.</summary>
    [JsonPropertyName("store")]
    public string? Store { get; set; }

    /// <summary>
    /// Source name template for rename steps, e.g. <c>{source_steamid64}</c>.
    /// </summary>
    [JsonPropertyName("from")]
    public string? From { get; set; }

    /// <summary>
    /// Target name template for rename steps, e.g. <c>{target_steamid64}</c>.
    /// </summary>
    [JsonPropertyName("to")]
    public string? To { get; set; }
}

/// <summary>
/// Loads and validates game profiles (SPEC section 7, FR-9/FR-10).
/// </summary>
public static class ProfileLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HashSet<string> IdLocationTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "scan", "offset", "jsonPath", "xpath", "regex",
    };

    private static readonly HashSet<string> PostStepTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "checksum", "renameFile", "renameFolder", "recompress",
    };

    private static readonly HashSet<string> ChecksumAlgos = new(StringComparer.OrdinalIgnoreCase)
    {
        "crc32", "md5", "sha1", "sha256",
    };

    private static readonly HashSet<string> BindingValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "folder", "fileAndFolder", "none", "encryptedBnd4",
    };

    // Kebab-case-ish: lowercase alnum segments separated by single hyphens,
    // e.g. "generic", "example-game". Must be non-empty.
    private static readonly Regex KebabCaseId = new("^[a-z0-9]+(?:-[a-z0-9]+)*$");

    /// <summary>
    /// Loads a single profile from <paramref name="jsonPath"/>.
    /// </summary>
    /// <exception cref="FormatException">
    /// The file contains invalid JSON (or JSON that does not describe a
    /// profile). The exception message names the file and the reason.
    /// </exception>
    /// <exception cref="IOException">
    /// The file could not be read (e.g. it does not exist).
    /// </exception>
    public static GameProfile Load(string jsonPath)
    {
        string json = File.ReadAllText(jsonPath);
        try
        {
            GameProfile? profile = JsonSerializer.Deserialize<GameProfile>(json, JsonOptions);
            if (profile is null)
            {
                throw new FormatException($"Invalid profile in '{jsonPath}': file is empty or JSON null.");
            }

            return profile;
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid profile JSON in '{jsonPath}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Loads every <c>*.json</c> profile in <paramref name="dir"/>, sorted by
    /// file name (ordinal, case-insensitive).
    /// </summary>
    /// <remarks>
    /// Deterministic failure behaviour: nothing is skipped silently. If any
    /// file is invalid, a <see cref="FormatException"/> naming that file is
    /// thrown (see <see cref="Load"/>).
    /// </remarks>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    /// <exception cref="FormatException">A profile file in the directory is invalid.</exception>
    public static IReadOnlyList<GameProfile> LoadFromDirectory(string dir)
    {
        if (dir is null)
        {
            throw new ArgumentNullException(nameof(dir));
        }

        if (!Directory.Exists(dir))
        {
            throw new DirectoryNotFoundException($"Profiles directory not found: '{dir}'.");
        }

        string[] files = Directory.GetFiles(dir, "*.json")
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var profiles = new List<GameProfile>(files.Length);
        foreach (string file in files)
        {
            profiles.Add(Load(file));
        }

        return profiles;
    }

    /// <summary>
    /// Validates a profile and returns a list of human-readable errors;
    /// an empty list means the profile is valid. Never throws for a
    /// structurally odd profile (a <c>null</c> profile yields a single error).
    /// </summary>
    /// <remarks>
    /// Checks: <c>id</c>/<c>name</c> required, <c>id</c> kebab-case-ish and
    /// non-empty, <c>binding</c> (when present in effect) one of
    /// {file, folder, fileAndFolder, none, encryptedBnd4} case-insensitively
    /// (absent in JSON defaults to <c>file</c>), <c>flags</c> present,
    /// <c>saveLocations</c>/<c>filePatterns</c>
    /// non-empty for a supported profile, every <c>idLocations[].type</c> in
    /// {scan, offset, jsonPath, xpath, regex}, every <c>postSteps[].type</c> in
    /// {checksum, renameFile, renameFolder, recompress}, and any checksum
    /// post-step's <c>algo</c> in {crc32, md5, sha1, sha256}.
    /// Profiles with <c>"supported": false</c> are valid and are validated
    /// leniently: the save-location/file-pattern requirements are skipped
    /// (such formats are reported as unsupported rather than attempted,
    /// SPEC section 7), while the structural checks above still apply to
    /// whatever fields are present. One deliberate exception: the bundled
    /// <c>generic</c> profile has no save locations by design (the user
    /// browses to the save manually), so it is exempt from the
    /// <c>saveLocations</c> requirement only.
    /// </remarks>
    public static IReadOnlyList<string> Validate(GameProfile p)
    {
        var errors = new List<string>();
        if (p is null)
        {
            errors.Add("profile is null");
            return errors;
        }

        if (string.IsNullOrWhiteSpace(p.Id))
        {
            errors.Add("id is required");
        }
        else if (!KebabCaseId.IsMatch(p.Id))
        {
            errors.Add($"id '{p.Id}' must be kebab-case (lowercase letters/digits separated by single hyphens)");
        }

        if (string.IsNullOrWhiteSpace(p.Name))
        {
            errors.Add("name is required");
        }

        if (string.IsNullOrWhiteSpace(p.Binding) || !BindingValues.Contains(p.Binding))
        {
            errors.Add($"binding '{p.Binding}' is not supported (expected file, folder, fileAndFolder, none or encryptedBnd4)");
        }

        if (p.Flags is null)
        {
            errors.Add("flags is required");
        }

        if (p.Supported)
        {
            bool isGeneric = string.Equals(p.Id, "generic", StringComparison.OrdinalIgnoreCase);
            if (!isGeneric && (p.SaveLocations is null || p.SaveLocations.Count == 0))
            {
                errors.Add("saveLocations must be non-empty for a supported profile");
            }

            if (p.FilePatterns is null || p.FilePatterns.Count == 0)
            {
                errors.Add("filePatterns must be non-empty for a supported profile");
            }
        }

        if (p.IdLocations is not null)
        {
            for (int i = 0; i < p.IdLocations.Count; i++)
            {
                IdLocation? loc = p.IdLocations[i];
                if (loc is null || string.IsNullOrWhiteSpace(loc.Type) || !IdLocationTypes.Contains(loc.Type ?? string.Empty))
                {
                    errors.Add($"idLocations[{i}].type '{loc?.Type}' is not supported (expected scan, offset, jsonPath, xpath or regex)");
                }
            }
        }

        if (p.PostSteps is not null)
        {
            for (int i = 0; i < p.PostSteps.Count; i++)
            {
                PostStep? step = p.PostSteps[i];
                if (step is null || string.IsNullOrWhiteSpace(step.Type) || !PostStepTypes.Contains(step.Type ?? string.Empty))
                {
                    errors.Add($"postSteps[{i}].type '{step?.Type}' is not supported (expected checksum, renameFile, renameFolder or recompress)");
                    continue;
                }

                if (string.Equals(step.Type, "checksum", StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(step.Algo) || !ChecksumAlgos.Contains(step.Algo ?? string.Empty)))
                {
                    errors.Add($"postSteps[{i}].algo '{step.Algo}' is not supported (expected crc32, md5, sha1 or sha256)");
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// True when the profile must be refused by default (SPEC section 9 /
    /// FR-10): <c>flags.onlineProtected == true</c>. Showing the ban-risk
    /// warning and handling any explicit override is the UI's responsibility.
    /// </summary>
    public static bool IsRefusedByDefault(GameProfile p) => p.Flags?.OnlineProtected == true;
}
