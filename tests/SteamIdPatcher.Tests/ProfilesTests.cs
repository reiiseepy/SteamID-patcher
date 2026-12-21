using SteamIdPatcher.Core;

namespace SteamIdPatcher.Tests;

public sealed class ProfilesTests
{
    /// <summary>
    /// Locates the repo's bundled <c>profiles/</c> directory by walking up
    /// from the test binary directory (and, as a fallback, the current
    /// directory) until a <c>profiles</c> folder containing both bundled
    /// profiles is found.
    /// </summary>
    private static string FindBundledProfilesDirectory()
    {
        foreach (string? start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            for (DirectoryInfo? dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "profiles");
                if (File.Exists(Path.Combine(candidate, "generic.json"))
                    && File.Exists(Path.Combine(candidate, "example-game.json")))
                {
                    return candidate;
                }
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the repo 'profiles' directory (containing generic.json and example-game.json) "
            + $"by walking up from '{AppContext.BaseDirectory}'.");
    }

    private static GameProfile ValidProfile() => new()
    {
        Id = "test-game",
        Name = "Test Game",
        Flags = new ProfileFlags { OnlineProtected = false, SinglePlayerFriendly = true },
        SaveLocations = new List<string> { "%APPDATA%/TestGame/" },
        FilePatterns = new List<string> { "*.sav" },
        IdLocations = new List<IdLocation>
        {
            new() { Type = "scan", Encodings = new List<string> { "u64le" } },
        },
        PostSteps = new List<PostStep>(),
    };

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "steamid-patcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of a temp fixture directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of a temp fixture directory.
        }
    }

    [Fact]
    public void BundledProfiles_Load_AndValidateClean()
    {
        string dir = FindBundledProfilesDirectory();

        GameProfile generic = ProfileLoader.Load(Path.Combine(dir, "generic.json"));
        GameProfile example = ProfileLoader.Load(Path.Combine(dir, "example-game.json"));

        Assert.Equal("generic", generic.Id);
        Assert.Equal("Generic / other game", generic.Name);
        Assert.True(generic.Supported);
        Assert.Contains("*", generic.FilePatterns);
        Assert.Single(generic.IdLocations);
        Assert.Equal("scan", generic.IdLocations[0].Type);

        Assert.Equal("example-game", example.Id);
        Assert.Equal("Example Game", example.Name);
        Assert.Equal<int?>(123456, example.SteamAppId);
        Assert.Contains("%APPDATA%/ExampleGame/{steamid64}/", example.SaveLocations);
        Assert.Contains("*.sav", example.FilePatterns);
        Assert.Contains("*.dat", example.FilePatterns);
        Assert.Equal(2, example.PostSteps.Count);
        Assert.Equal("checksum", example.PostSteps[0].Type);
        Assert.Equal("md5", example.PostSteps[0].Algo);
        Assert.Equal(new List<int> { 4, -16 }, example.PostSteps[0].Range);
        Assert.Equal("end", example.PostSteps[0].Store);
        Assert.Equal("renameFolder", example.PostSteps[1].Type);
        Assert.Equal("{source_steamid64}", example.PostSteps[1].From);
        Assert.Equal("{target_steamid64}", example.PostSteps[1].To);

        Assert.Empty(ProfileLoader.Validate(example));
        Assert.Empty(ProfileLoader.Validate(generic));
    }

    [Fact]
    public void LoadFromDirectory_BundledProfiles_LoadsAllSortedByFileName()
    {
        string dir = FindBundledProfilesDirectory();

        IReadOnlyList<GameProfile> profiles = ProfileLoader.LoadFromDirectory(dir);

        // Sorted by file name (ordinal, case-insensitive).
        Assert.Equal(
            new[]
            {
                "dark-souls-2",
                "devil-may-cry-hd-collection",
                "dmc-devil-may-cry",
                "example-game",
                "generic",
                "house-flipper",
                "resident-evil-2",
            },
            profiles.Select(p => p.Id).ToArray());
    }

    [Fact]
    public void Validate_ValidProfile_HasNoErrors()
    {
        Assert.Empty(ProfileLoader.Validate(ValidProfile()));
    }

    [Fact]
    public void Validate_MissingId_ReportsError()
    {
        GameProfile profile = ValidProfile();
        profile.Id = string.Empty;

        IReadOnlyList<string> errors = ProfileLoader.Validate(profile);

        Assert.Contains(errors, e => e.Contains("id is required"));
    }

    [Fact]
    public void Validate_NonKebabId_ReportsError()
    {
        GameProfile profile = ValidProfile();
        profile.Id = "Not Kebab!";

        IReadOnlyList<string> errors = ProfileLoader.Validate(profile);

        Assert.Contains(errors, e => e.Contains("kebab-case"));
    }

    [Fact]
    public void Validate_MissingNameAndFlags_ReportErrors()
    {
        GameProfile profile = ValidProfile();
        profile.Name = " ";
        profile.Flags = null;

        IReadOnlyList<string> errors = ProfileLoader.Validate(profile);

        Assert.Contains(errors, e => e.Contains("name is required"));
        Assert.Contains(errors, e => e.Contains("flags is required"));
    }

    [Fact]
    public void Validate_BadChecksumAlgo_ReportsError()
    {
        GameProfile profile = ValidProfile();
        profile.PostSteps = new List<PostStep>
        {
            new() { Type = "checksum", Algo = "sha512", Range = new List<int> { 0, -4 }, Store = "end" },
        };

        IReadOnlyList<string> errors = ProfileLoader.Validate(profile);

        Assert.Contains(errors, e => e.Contains("algo") && e.Contains("sha512"));
    }

    [Fact]
    public void Validate_UnknownPostStepType_ReportsError()
    {
        GameProfile profile = ValidProfile();
        profile.PostSteps = new List<PostStep>
        {
            new() { Type = "explode" },
        };

        IReadOnlyList<string> errors = ProfileLoader.Validate(profile);

        Assert.Contains(errors, e => e.Contains("postSteps[0].type") && e.Contains("explode"));
    }

    [Fact]
    public void Validate_UnknownIdLocationType_ReportsError()
    {
        GameProfile profile = ValidProfile();
        profile.IdLocations = new List<IdLocation>
        {
            new() { Type = "teleport" },
        };

        IReadOnlyList<string> errors = ProfileLoader.Validate(profile);

        Assert.Contains(errors, e => e.Contains("idLocations[0].type") && e.Contains("teleport"));
    }

    [Fact]
    public void Validate_UnsupportedProfile_IsLenientAboutLocations()
    {
        GameProfile profile = ValidProfile();
        profile.Supported = false;
        profile.SaveLocations = new List<string>();
        profile.FilePatterns = new List<string>();

        Assert.Empty(ProfileLoader.Validate(profile));
    }

    [Fact]
    public void IsRefusedByDefault_OnlineProtected_IsTrueOthersFalse()
    {
        GameProfile online = ValidProfile();
        online.Flags = new ProfileFlags { OnlineProtected = true, SinglePlayerFriendly = false };

        Assert.True(ProfileLoader.IsRefusedByDefault(online));
        Assert.False(ProfileLoader.IsRefusedByDefault(ValidProfile()));

        GameProfile noFlags = ValidProfile();
        noFlags.Flags = null;
        Assert.False(ProfileLoader.IsRefusedByDefault(noFlags));
    }

    [Fact]
    public void Load_InvalidJson_ThrowsFormatExceptionNamingFile()
    {
        string dir = CreateTempDir();
        try
        {
            string path = Path.Combine(dir, "broken.json");
            File.WriteAllText(path, "{ this is not json ");

            FormatException ex = Assert.Throws<FormatException>(() => ProfileLoader.Load(path));

            Assert.Contains("broken.json", ex.Message);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void LoadFromDirectory_InvalidFile_ThrowsFormatExceptionNamingFile()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(
                Path.Combine(dir, "a-valid.json"),
                """{ "id": "a-valid", "name": "A Valid", "flags": { "onlineProtected": false, "singlePlayerFriendly": true }, "saveLocations": ["x/"], "filePatterns": ["*.sav"], "idLocations": [], "postSteps": [] }""");
            string brokenPath = Path.Combine(dir, "b-broken.json");
            File.WriteAllText(brokenPath, "not json at all");

            FormatException ex = Assert.Throws<FormatException>(() => ProfileLoader.LoadFromDirectory(dir));

            Assert.Contains("b-broken.json", ex.Message);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    // ---- Binding ----

    [Fact]
    public void Binding_AbsentInJson_DefaultsToFileAndValidatesClean()
    {
        // generic.json and example-game.json have no "binding" field.
        string dir = FindBundledProfilesDirectory();

        GameProfile generic = ProfileLoader.Load(Path.Combine(dir, "generic.json"));
        GameProfile example = ProfileLoader.Load(Path.Combine(dir, "example-game.json"));

        Assert.Equal("file", generic.Binding);
        Assert.Equal("file", example.Binding);
        Assert.Empty(ProfileLoader.Validate(generic));
        Assert.Empty(ProfileLoader.Validate(example));
        Assert.Empty(ProfileLoader.Validate(ValidProfile()));
    }

    [Theory]
    [InlineData("file")]
    [InlineData("FILE")]
    [InlineData("folder")]
    [InlineData("Folder")]
    [InlineData("fileAndFolder")]
    [InlineData("FILEANDFOLDER")]
    [InlineData("none")]
    [InlineData("encryptedBnd4")]
    [InlineData("ENCRYPTEDBND4")]
    public void Validate_Binding_KnownValuesCaseInsensitive_HasNoError(string binding)
    {
        GameProfile profile = ValidProfile();
        profile.Binding = binding;

        Assert.Empty(ProfileLoader.Validate(profile));
    }

    [Theory]
    [InlineData("teleport")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("file-and-folder")]
    public void Validate_Binding_UnknownValue_ReportsError(string binding)
    {
        GameProfile profile = ValidProfile();
        profile.Binding = binding;

        IReadOnlyList<string> errors = ProfileLoader.Validate(profile);

        Assert.Contains(errors, e => e.Contains("binding") && e.Contains(binding.Trim() == "" ? "binding" : binding));
    }

    // ---- Bundled real-game profiles ----

    [Theory]
    [InlineData("resident-evil-2.json", "resident-evil-2", 883710, "folder", true)]
    [InlineData("dmc-devil-may-cry.json", "dmc-devil-may-cry", 220440, "folder", true)]
    [InlineData("devil-may-cry-hd-collection.json", "devil-may-cry-hd-collection", 631510, "folder", true)]
    [InlineData("house-flipper.json", "house-flipper", 613100, "none", true)]
    [InlineData("dark-souls-2.json", "dark-souls-2", 335300, "encryptedBnd4", true)]
    public void BundledRealGameProfiles_LoadAndValidateClean(
        string fileName, string expectedId, int expectedAppId, string expectedBinding, bool expectedSupported)
    {
        string dir = FindBundledProfilesDirectory();

        GameProfile profile = ProfileLoader.Load(Path.Combine(dir, fileName));

        Assert.Equal(expectedId, profile.Id);
        Assert.Equal<int?>(expectedAppId, profile.SteamAppId);
        Assert.Equal(expectedBinding, profile.Binding);
        Assert.Equal(expectedSupported, profile.Supported);
        Assert.False(profile.Flags!.OnlineProtected);
        Assert.True(profile.Flags.SinglePlayerFriendly);
        Assert.Empty(ProfileLoader.Validate(profile));
    }

    [Fact]
    public void BundledRealGameProfiles_HaveExpectedLocationsAndPatterns()
    {
        string dir = FindBundledProfilesDirectory();

        GameProfile re2 = ProfileLoader.Load(Path.Combine(dir, "resident-evil-2.json"));
        Assert.Contains("{steam}/userdata/{accountid}/883710/remote/", re2.SaveLocations);
        Assert.Contains("*.bin", re2.FilePatterns);
        Assert.Single(re2.IdLocations);
        Assert.Equal("scan", re2.IdLocations[0].Type);
        Assert.Equal(new[] { "u64le", "ascii_dec", "u32le" }, re2.IdLocations[0].Encodings);
        Assert.Empty(re2.PostSteps);

        GameProfile dmc = ProfileLoader.Load(Path.Combine(dir, "dmc-devil-may-cry.json"));
        Assert.Contains("{steam}/userdata/{accountid}/220440/remote/", dmc.SaveLocations);
        Assert.Contains("*", dmc.FilePatterns);

        GameProfile hd = ProfileLoader.Load(Path.Combine(dir, "devil-may-cry-hd-collection.json"));
        Assert.Contains("{steam}/userdata/{accountid}/631510/remote/", hd.SaveLocations);
        Assert.Contains("%USERPROFILE%/Documents/My Games/Devil May Cry HD Collection/", hd.SaveLocations);
        Assert.Equal(new[] { "dmc1.sav", "dmc2.sav", "dmc3.sav" }, hd.FilePatterns);

        GameProfile hf = ProfileLoader.Load(Path.Combine(dir, "house-flipper.json"));
        Assert.Contains("%USERPROFILE%/AppData/LocalLow/Empyrean/House Flipper Game/Profiles/", hf.SaveLocations);
        Assert.Single(hf.IdLocations);
        Assert.Contains("ascii_dec", hf.IdLocations[0].Encodings);

        GameProfile ds2 = ProfileLoader.Load(Path.Combine(dir, "dark-souls-2.json"));
        Assert.Equal("Dark Souls II (Scholar of the First Sin)", ds2.Name);
        Assert.Contains("%APPDATA%/DarkSoulsII/{steamid64_hex}/", ds2.SaveLocations);
        Assert.Contains("DS2SOFS0000.sl2", ds2.FilePatterns);
        Assert.True(ds2.Supported); // BND4 engine verified against a real save at integration
        Assert.Contains("ascii_dec", ds2.IdLocations[0].Encodings);
    }
}

public sealed class ProfilePathsTests
{
    private static readonly SteamId Source = SteamId.FromAccountId(52079950); // 76561198012345678
    private static readonly SteamId Target = SteamId.FromAccountId(12345678); // 76561197972611406
    private const string SteamPath = "C:/Steam";

    private static string Hex(SteamId id) => id.Value64.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void Expand_SteamToken_UsesSteamInstallPath()
    {
        Assert.Equal(
            "C:/Steam/userdata/52079950/883710/remote/",
            ProfilePaths.Expand("{steam}/userdata/{accountid}/883710/remote/", Source, Target, SteamPath));
    }

    [Fact]
    public void Expand_ExplicitSourceAndTargetTokens()
    {
        string expanded = ProfilePaths.Expand(
            "{source_steamid64}/{target_steamid64}/{source_accountid}/{target_accountid}/{source_steamid64_hex}/{target_steamid64_hex}",
            Source, Target, SteamPath);

        Assert.Equal(
            $"76561198012345678/76561197972611406/52079950/12345678/{Hex(Source)}/{Hex(Target)}",
            expanded);
    }

    [Fact]
    public void Expand_BareTokensMeanSource()
    {
        string expanded = ProfilePaths.Expand(
            "%APPDATA%/DarkSoulsII/{steamid64_hex}/{steamid64}/{accountid}",
            Source, Target, SteamPath);

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string expected = $"{appData}/DarkSoulsII/{Hex(Source)}/76561198012345678/52079950";
        Assert.Equal(expected.Replace('\\', '/'), expanded.Replace('\\', '/'));
    }

    [Fact]
    public void Expand_TokensAreCaseInsensitive()
    {
        string expanded = ProfilePaths.Expand(
            "{STEAM}/{SteamId64}/{ACCOUNTID}/{Source_SteamId64_Hex}/{TARGET_ACCOUNTID}",
            Source, Target, SteamPath);

        Assert.Equal($"C:/Steam/76561198012345678/52079950/{Hex(Source)}/12345678", expanded);
    }

    [Fact]
    public void Expand_HexTokensAre16CharLowercase()
    {
        string expanded = ProfilePaths.Expand("{source_steamid64_hex} {target_steamid64_hex}", Source, Target, null);

        foreach (string part in expanded.Split(' '))
        {
            Assert.Equal(16, part.Length);
            Assert.Equal(part.ToLowerInvariant(), part);
            Assert.True(ulong.TryParse(part, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out _));
        }
    }

    [Fact]
    public void Expand_NoTokens_LeavesTemplateUnchanged()
    {
        Assert.Equal(
            "C:/some/plain/path/",
            ProfilePaths.Expand("C:/some/plain/path/", Source, Target, null));
    }

    [Fact]
    public void Expand_EnvironmentVariable_IsExpandedFirst()
    {
        const string varName = "STEAMID_PATCHER_TEST_ROOT_9F3K";
        string original = Environment.GetEnvironmentVariable(varName) ?? string.Empty;
        try
        {
            Environment.SetEnvironmentVariable(varName, "D:/CustomRoot");
            string expanded = ProfilePaths.Expand($"%{varName}%/Saves/{{accountid}}/", Source, Target, null);
            Assert.Equal("D:/CustomRoot/Saves/52079950/", expanded);
        }
        finally
        {
            Environment.SetEnvironmentVariable(varName, original.Length == 0 ? null : original);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Expand_MissingSteamPathWithSteamToken_ThrowsInvalidOperation(string? steamPath)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => ProfilePaths.Expand("{steam}/userdata/", Source, Target, steamPath));

        Assert.Contains("{steam}", ex.Message);
    }

    [Fact]
    public void Expand_MissingSteamPathWithoutSteamToken_DoesNotThrow()
    {
        Assert.Equal(
            "76561198012345678",
            ProfilePaths.Expand("{steamid64}", Source, Target, null));
    }

    [Theory]
    [InlineData("{bogus}/save/")]
    [InlineData("{steamid}/save/")]
    [InlineData("save/{}/")]
    public void Expand_UnknownToken_ThrowsInvalidOperationNamingToken(string template)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => ProfilePaths.Expand(template, Source, Target, SteamPath));

        string token = template[template.IndexOf('{')..(template.IndexOf('}') + 1)];
        Assert.Contains(token, ex.Message);
    }

    [Fact]
    public void Expand_UnclosedBrace_ThrowsInvalidOperation()
    {
        Assert.Throws<InvalidOperationException>(
            () => ProfilePaths.Expand("{steamid64/save/", Source, Target, SteamPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Expand_EmptyTemplate_ThrowsArgumentException(string template)
    {
        Assert.Throws<ArgumentException>(
            () => ProfilePaths.Expand(template, Source, Target, SteamPath));
    }

    [Fact]
    public void Expand_NullTemplate_ThrowsArgumentException()
    {
        Assert.ThrowsAny<ArgumentException>(
            () => ProfilePaths.Expand(null!, Source, Target, SteamPath));
    }

    [Fact]
    public void Expand_RepeatedTokens_AllReplaced()
    {
        Assert.Equal(
            "52079950-52079950-12345678",
            ProfilePaths.Expand("{accountid}-{accountid}-{target_accountid}", Source, Target, null));
    }
}
