using SteamIdPatcher.Core;
using Xunit;

namespace SteamIdPatcher.Tests;

public class SteamIdTests
{
    // Known pair (SPEC §12 #1):
    //   SteamID64 76561198000000000 - base 76561197960265728 = 39734272
    //   39734272 is even, so SteamID2 parity Y = 0 and Z = 39734272 / 2 = 19867136.
    private const ulong KnownSteamId64 = 76561198000000000UL;
    private const uint KnownAccountId = 39734272U;
    private const string KnownSteamId3 = "[U:1:39734272]";
    private const string KnownSteamId2 = "STEAM_1:0:19867136";

    private static readonly SteamId Known = new(KnownSteamId64);

    // ---- Conversions from the known SteamID64 -------------------------------

    [Fact]
    public void AccountId_ForKnownSteamId64_IsBaseDifference()
    {
        Assert.Equal(KnownAccountId, Known.AccountId);
        Assert.Equal(KnownSteamId64 - 76561197960265728UL, (ulong)Known.AccountId);
    }

    [Fact]
    public void ToDecimalString_ForKnownSteamId64_IsDecimalSteamId64()
    {
        Assert.Equal("76561198000000000", Known.ToDecimalString());
    }

    [Fact]
    public void ToSteamId3String_ForKnownSteamId64_IsExpectedForm()
    {
        Assert.Equal(KnownSteamId3, Known.ToSteamId3String());
    }

    [Fact]
    public void ToSteamId2String_ForKnownSteamId64_IsExpectedForm()
    {
        Assert.Equal(KnownSteamId2, Known.ToSteamId2String());
    }

    [Fact]
    public void IsValidIndividual_ForKnownSteamId64_IsTrue()
    {
        Assert.True(Known.IsValidIndividual);
    }

    [Fact]
    public void IsValidIndividual_ForBaseValue_IsFalse()
    {
        // The bare base value has account ID 0.
        Assert.False(new SteamId(76561197960265728UL).IsValidIndividual);
    }

    // ---- FromAccountId --------------------------------------------------------

    [Fact]
    public void FromAccountId_KnownAccountId_ProducesKnownSteamId64()
    {
        SteamId id = SteamId.FromAccountId(KnownAccountId);

        Assert.Equal(Known, id);
        Assert.Equal(KnownSteamId64, id.Value64);
        Assert.Equal(KnownAccountId, id.AccountId);
    }

    [Fact]
    public void FromAccountId_RoundTripsThroughAccountId()
    {
        Assert.Equal(KnownAccountId, SteamId.FromAccountId(KnownAccountId).AccountId);
        Assert.Equal(1U, SteamId.FromAccountId(1U).AccountId);
        Assert.Equal(uint.MaxValue, SteamId.FromAccountId(uint.MaxValue).AccountId);
    }

    [Fact]
    public void FromAccountId_Zero_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SteamId.FromAccountId(0U));
    }

    // ---- Parsing: all four forms give the same value -------------------------

    [Theory]
    [InlineData("76561198000000000")]   // SteamID64 decimal
    [InlineData("39734272")]            // Plain account ID
    [InlineData("[U:1:39734272]")]      // SteamID3
    [InlineData("STEAM_1:0:19867136")]  // SteamID2, universe 1
    [InlineData("STEAM_0:0:19867136")]  // SteamID2, universe 0 (legacy)
    public void Parse_AllFourForms_GiveKnownSteamId(string input)
    {
        Assert.Equal(Known, SteamId.Parse(input));
    }

    [Theory]
    [InlineData("76561198000000000")]
    [InlineData("39734272")]
    [InlineData("[U:1:39734272]")]
    [InlineData("STEAM_1:0:19867136")]
    [InlineData("STEAM_0:0:19867136")]
    public void TryParse_AllFourForms_GiveKnownSteamId(string input)
    {
        bool ok = SteamId.TryParse(input, out SteamId result, out string? error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(Known, result);
    }

    [Theory]
    [InlineData("  76561198000000000  ")]
    [InlineData("\t39734272")]
    [InlineData(" [U:1:39734272] ")]
    [InlineData("  STEAM_1:0:19867136  ")]
    public void TryParse_IgnoresSurroundingWhitespace(string input)
    {
        bool ok = SteamId.TryParse(input, out SteamId result, out string? error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(Known, result);
    }

    // ---- Round-trips ----------------------------------------------------------

    [Fact]
    public void SteamId3_RoundTrips()
    {
        Assert.Equal(Known, SteamId.Parse(Known.ToSteamId3String()));
    }

    [Fact]
    public void SteamId2_RoundTrips()
    {
        Assert.Equal(Known, SteamId.Parse(Known.ToSteamId2String()));
    }

    [Fact]
    public void Decimal_RoundTrips()
    {
        Assert.Equal(Known, SteamId.Parse(Known.ToDecimalString()));
    }

    [Fact]
    public void SteamId2_WithOddAccountId_RoundTripsWithParityOne()
    {
        // Account ID 1 -> STEAM_1:1:0.
        SteamId id = SteamId.FromAccountId(1U);

        Assert.Equal("STEAM_1:1:0", id.ToSteamId2String());
        Assert.Equal(id, SteamId.Parse("STEAM_1:1:0"));
        Assert.Equal(id, SteamId.Parse("STEAM_0:1:0"));
        Assert.Equal(76561197960265729UL, id.Value64);
    }

    [Fact]
    public void MaxAccountId_ConvertsToMaxIndividualSteamId64()
    {
        SteamId id = SteamId.FromAccountId(uint.MaxValue);

        Assert.Equal(76561202255233023UL, id.Value64);
        Assert.Equal("76561202255233023", id.ToDecimalString());
        Assert.Equal("[U:1:4294967295]", id.ToSteamId3String());
        Assert.Equal(id, SteamId.Parse("76561202255233023"));
        Assert.Equal(id, SteamId.Parse("4294967295"));
        Assert.Equal(id, SteamId.Parse("[U:1:4294967295]"));
        Assert.Equal(id, SteamId.Parse(id.ToSteamId2String()));
    }

    // ---- Invalid inputs --------------------------------------------------------

    [Fact]
    public void TryParse_Null_ReturnsFalseWithError()
    {
        bool ok = SteamId.TryParse(null, out _, out string? error);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("")]                                   // empty
    [InlineData("   ")]                                // whitespace only
    [InlineData("abc")]                                // non-numeric garbage
    [InlineData("0")]                                  // zero account ID
    [InlineData("-1")]                                 // negative
    [InlineData("76561197960265728")]                  // base itself: account ID 0
    [InlineData("76561197960265727")]                  // SteamID64 below the individual base
    [InlineData("76561202255233024")]                  // above max individual (base + uint.MaxValue + 1)
    [InlineData("12345678901")]                        // 11 digits: too large for account ID, not a SteamID64
    [InlineData("99999999999999999999")]               // numeric overflow beyond ulong
    [InlineData("[U:1:]")]                             // SteamID3: empty account ID
    [InlineData("[U:1:0]")]                            // SteamID3: zero account ID
    [InlineData("[U:1:4294967296]")]                   // SteamID3: account ID overflow (> uint.MaxValue)
    [InlineData("[U:2:39734272]")]                     // SteamID3: wrong universe
    [InlineData("[M:1:39734272]")]                     // SteamID3: wrong account type
    [InlineData("[U:1:39734272")]                      // SteamID3: missing closing bracket
    [InlineData("U:1:39734272]")]                      // SteamID3: missing opening bracket
    [InlineData("U:1:39734272")]                       // colon form without brackets / STEAM_ prefix
    [InlineData("STEAM_2:0:1")]                        // SteamID2: unsupported universe
    [InlineData("STEAM_1:2:19867136")]                 // SteamID2: parity digit must be 0 or 1
    [InlineData("STEAM_1:0:0")]                        // SteamID2: zero account ID
    [InlineData("STEAM_1:0:2147483648")]               // SteamID2: Z*2+Y overflows 32 bits
    [InlineData("STEAM_1:0")]                          // SteamID2: missing Z component
    [InlineData("STEAM_1:0:19867136:5")]               // SteamID2: too many components
    [InlineData("12.5")]                               // not an integer
    [InlineData("+39734272")]                          // explicit sign is not accepted
    [InlineData("039734272")]                          // leading zero
    public void TryParse_InvalidInputs_ReturnFalseWithError(string input)
    {
        bool ok = SteamId.TryParse(input, out SteamId result, out string? error);

        Assert.False(ok, $"Expected '{input}' to be rejected.");
        Assert.Equal(default, result);
        Assert.False(string.IsNullOrWhiteSpace(error), $"Expected a specific error message for '{input}'.");
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("76561197960265727")]   // below the individual base
    [InlineData("[U:1:]")]              // malformed SteamID3
    [InlineData("STEAM_2:0:1")]         // unsupported SteamID2 universe
    [InlineData("99999999999999999999")] // overflow
    public void Parse_InvalidInputs_ThrowFormatException(string input)
    {
        FormatException ex = Assert.Throws<FormatException>(() => SteamId.Parse(input));

        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("-1", "negative")]
    [InlineData("0", "account ID 0")]
    public void TryParse_ErrorMessages_AreSpecific(string input, string expectedFragment)
    {
        bool ok = SteamId.TryParse(input, out _, out string? error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.Contains(expectedFragment, error!, StringComparison.OrdinalIgnoreCase);
    }
}
