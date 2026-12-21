using SteamIdPatcher.Core;

namespace SteamIdPatcher.Tests;

public sealed class SteamLocalTests
{
    private const string TwoAccountVdf = """
        "users"
        {
        	"76561198012345678"
        	{
        		"AccountName"		"alice_alt"
        		"PersonaName"		"Alice"
        		"RememberPassword"		"1"
        		"MostRecent"		"1"
        		"Timestamp"		"1700000000"
        	}
        	"76561198087654321"
        	{
        		"AccountName"		"bob_main"
        		"PersonaName"		"Bob"
        		"RememberPassword"		"0"
        		"MostRecent"		"0"
        		"Timestamp"		"1700000100"
        	}
        }
        """;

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

    private static SteamId ParseOrFail(string text)
    {
        Assert.True(SteamId.TryParse(text, out SteamId id, out string? error), error);
        return id;
    }

    [Fact]
    public void ParseLoginUsersVdf_TwoAccounts_ReturnsBothWithPersonaAndId()
    {
        string dir = CreateTempDir();
        try
        {
            string vdfPath = Path.Combine(dir, "loginusers.vdf");
            File.WriteAllText(vdfPath, TwoAccountVdf);

            IReadOnlyList<LocalAccount> accounts = SteamLocal.ParseLoginUsersVdf(vdfPath);

            Assert.Equal(2, accounts.Count);

            Assert.Equal("Alice", accounts[0].PersonaName);
            Assert.Equal(76561198012345678UL, accounts[0].SteamId.Value64);
            Assert.Equal(ParseOrFail("76561198012345678").AccountId, accounts[0].SteamId.AccountId);

            Assert.Equal("Bob", accounts[1].PersonaName);
            Assert.Equal(76561198087654321UL, accounts[1].SteamId.Value64);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ParseLoginUsersVdf_MissingFile_ReturnsEmpty()
    {
        string missing = Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N"), "loginusers.vdf");

        Assert.Empty(SteamLocal.ParseLoginUsersVdf(missing));
    }

    [Fact]
    public void ParseLoginUsersVdf_MalformedContent_ReturnsEmptyInsteadOfThrowing()
    {
        string dir = CreateTempDir();
        try
        {
            string vdfPath = Path.Combine(dir, "loginusers.vdf");
            File.WriteAllText(vdfPath, "\"users\" { \"76561198012345678\" { \"PersonaName\"");

            IReadOnlyList<LocalAccount> accounts = SteamLocal.ParseLoginUsersVdf(vdfPath);

            // The unterminated entry is not a complete account; the parser
            // must not throw and must not invent an account from fragments
            // that never closed. (Partial results before damage are allowed
            // in general, but here there is no complete entry.)
            Assert.Empty(accounts);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void DiscoverAccounts_ExplicitInstallPath_ReadsConfigLoginUsersVdf()
    {
        string dir = CreateTempDir();
        try
        {
            string configDir = Path.Combine(dir, "config");
            Directory.CreateDirectory(configDir);
            File.WriteAllText(Path.Combine(configDir, "loginusers.vdf"), TwoAccountVdf);

            IReadOnlyList<LocalAccount> accounts = SteamLocal.DiscoverAccounts(dir);

            Assert.Equal(2, accounts.Count);
            Assert.Equal("Alice", accounts[0].PersonaName);
            Assert.Equal("Bob", accounts[1].PersonaName);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void DiscoverAccounts_MissingInstallPath_ReturnsEmpty()
    {
        string missing = Path.Combine(Path.GetTempPath(), "no-such-steam-" + Guid.NewGuid().ToString("N"));

        Assert.Empty(SteamLocal.DiscoverAccounts(missing));
    }

    [Fact]
    public void ListUserdataAccountIds_NumericFoldersOnly_SortedAscending()
    {
        string dir = CreateTempDir();
        try
        {
            string userdata = Path.Combine(dir, "userdata");
            Directory.CreateDirectory(Path.Combine(userdata, "456"));
            Directory.CreateDirectory(Path.Combine(userdata, "123"));
            Directory.CreateDirectory(Path.Combine(userdata, "not-a-number"));
            Directory.CreateDirectory(Path.Combine(userdata, "12a3"));
            // A numeric *file* is not an account folder and must be ignored.
            File.WriteAllText(Path.Combine(userdata, "789"), string.Empty);

            IReadOnlyList<uint> ids = SteamLocal.ListUserdataAccountIds(dir);

            Assert.Equal(new uint[] { 123, 456 }, ids);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void ListUserdataAccountIds_MissingUserdata_ReturnsEmpty()
    {
        string missing = Path.Combine(Path.GetTempPath(), "no-such-steam-" + Guid.NewGuid().ToString("N"));

        Assert.Empty(SteamLocal.ListUserdataAccountIds(missing));
    }
}
