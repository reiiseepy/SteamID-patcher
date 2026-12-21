using System.Globalization;

namespace SteamIdPatcher.Core;

/// <summary>
/// An individual Steam account identity, stored as its SteamID64 value.
/// </summary>
/// <remarks>
/// <para>
/// Individual SteamID64 values are formed by adding the 32-bit account ID to
/// <see cref="IndividualBase64"/> (76561197960265728). The valid individual
/// range is therefore <c>IndividualBase64 + 1</c> through
/// <c>IndividualBase64 + uint.MaxValue</c>.
/// </para>
/// <para>
/// Parsing accepts four forms (SPEC §3 / FR-1): a SteamID64 decimal string,
/// a plain account ID decimal, a SteamID3 string (<c>[U:1:N]</c>), and a
/// SteamID2 string (<c>STEAM_0:Y:Z</c> or <c>STEAM_1:Y:Z</c>). A bare number
/// below 2^32 is treated as an account ID; a 17-digit bare number at or above
/// the individual base is treated as a SteamID64.
/// </para>
/// </remarks>
public readonly record struct SteamId(ulong Value64)
{
    /// <summary>The SteamID64 base for individual accounts (account ID 0).</summary>
    public const ulong IndividualBase64 = 76561197960265728UL;

    /// <summary>
    /// The 32-bit account ID of this identity:
    /// <c>(uint)(Value64 - 76561197960265728)</c>.
    /// </summary>
    public uint AccountId => unchecked((uint)(Value64 - 76561197960265728UL));

    /// <summary>
    /// Whether this identity has a non-zero account ID. The bare SteamID64
    /// base itself (account ID 0) is not a valid individual account.
    /// </summary>
    public bool IsValidIndividual => AccountId > 0;

    /// <summary>
    /// Creates an identity from a 32-bit account ID.
    /// </summary>
    /// <param name="accountId">The account ID; must be greater than zero.</param>
    /// <returns>The corresponding individual SteamID.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="accountId"/> is zero.
    /// </exception>
    public static SteamId FromAccountId(uint accountId)
    {
        if (accountId == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(accountId),
                accountId,
                "Account ID must be greater than zero; account ID 0 is not an individual Steam account.");
        }

        return new SteamId(IndividualBase64 + accountId);
    }

    /// <summary>Returns the SteamID3 string form, e.g. <c>[U:1:52079950]</c>.</summary>
    public string ToSteamId3String() =>
        "[U:1:" + AccountId.ToString(CultureInfo.InvariantCulture) + "]";

    /// <summary>
    /// Returns the SteamID2 string form using universe 1,
    /// e.g. <c>STEAM_1:0:26039975</c>.
    /// </summary>
    public string ToSteamId2String() =>
        "STEAM_1:"
        + (AccountId % 2).ToString(CultureInfo.InvariantCulture)
        + ":"
        + (AccountId / 2).ToString(CultureInfo.InvariantCulture);

    /// <summary>Returns the SteamID64 value as a decimal string.</summary>
    public string ToDecimalString() => Value64.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Parses any of the four supported SteamID forms into a
    /// <see cref="SteamId"/>.
    /// </summary>
    /// <param name="input">
    /// A SteamID64 decimal, a plain account ID decimal, a SteamID3 string
    /// (<c>[U:1:N]</c>), or a SteamID2 string
    /// (<c>STEAM_0:Y:Z</c> / <c>STEAM_1:Y:Z</c>). Surrounding whitespace is ignored.
    /// </param>
    /// <returns>The parsed individual Steam identity.</returns>
    /// <exception cref="FormatException">
    /// The input is null, empty, or not a valid individual SteamID in any
    /// supported form. The exception message explains the specific problem.
    /// </exception>
    public static SteamId Parse(string input)
    {
        if (TryParse(input, out SteamId result, out string? error))
        {
            return result;
        }

        throw new FormatException("Invalid SteamID: " + error);
    }

    /// <summary>
    /// Tries to parse any of the four supported SteamID forms into a
    /// <see cref="SteamId"/>.
    /// </summary>
    /// <param name="input">
    /// A SteamID64 decimal (17 digits, individual range), a plain account ID
    /// decimal (1-10 digits, greater than zero, below 2^32), a SteamID3 string
    /// (<c>[U:1:N]</c>), or a SteamID2 string
    /// (<c>STEAM_0:Y:Z</c> / <c>STEAM_1:Y:Z</c>). Surrounding whitespace is ignored.
    /// </param>
    /// <param name="result">The parsed identity on success; <c>default</c> on failure.</param>
    /// <param name="error">
    /// <c>null</c> on success; otherwise a specific, human-readable description
    /// of why the input was rejected.
    /// </param>
    /// <returns><c>true</c> when parsing succeeds; otherwise <c>false</c>.</returns>
    public static bool TryParse(string? input, out SteamId result, out string? error)
    {
        result = default;
        error = null;

        if (input is null)
        {
            error = "SteamID input is null; enter a SteamID64, account ID, SteamID3 ([U:1:N]), or SteamID2 (STEAM_1:Y:Z) value.";
            return false;
        }

        string trimmed = input.Trim();
        if (trimmed.Length == 0)
        {
            error = "SteamID input is empty; enter a SteamID64, account ID, SteamID3 ([U:1:N]), or SteamID2 (STEAM_1:Y:Z) value.";
            return false;
        }

        // SteamID3 is the only bracketed form.
        if (trimmed[0] == '[' || trimmed[^1] == ']' || trimmed.Contains(']'))
        {
            return TryParseSteamId3(trimmed, out result, out error);
        }

        // SteamID2 is the only form carrying the STEAM_ prefix.
        if (trimmed.StartsWith("STEAM", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseSteamId2(trimmed, out result, out error);
        }

        // Anything left containing a colon is some other (unsupported) shape.
        if (trimmed.Contains(':'))
        {
            error = "Malformed SteamID '" + trimmed + "'; expected a SteamID64 decimal, an account ID, a SteamID3 value such as [U:1:52079950], or a SteamID2 value such as STEAM_1:0:26039975.";
            return false;
        }

        return TryParseBareNumber(trimmed, out result, out error);
    }

    private static bool TryParseBareNumber(string trimmed, out SteamId result, out string? error)
    {
        result = default;
        error = null;

        if (!TryParseUnsignedComponent(trimmed, "SteamID", out ulong value, out error))
        {
            return false;
        }

        if (value == 0)
        {
            error = "SteamID '" + trimmed + "' has account ID 0, which is not a valid individual Steam account.";
            return false;
        }

        // A bare number below 2^32 is a plain account ID. (A SteamID64 is
        // always larger than that, so the two forms never overlap.)
        if (value <= uint.MaxValue)
        {
            result = FromAccountId((uint)value);
            return true;
        }

        // Anything larger must be a 17-digit SteamID64 in the individual range.
        if (trimmed.Length != 17)
        {
            error = "SteamID '" + trimmed + "' is too large to be an account ID (maximum " + uint.MaxValue.ToString(CultureInfo.InvariantCulture) + ") and is not a 17-digit SteamID64.";
            return false;
        }

        if (value <= IndividualBase64)
        {
            if (value == IndividualBase64)
            {
                error = "SteamID64 '" + trimmed + "' is the individual-account base value itself (account ID 0), which is not a valid individual Steam account.";
            }
            else
            {
                error = "SteamID64 '" + trimmed + "' is below the individual-account base 76561197960265728 and is outside the individual-account range.";
            }

            return false;
        }

        ulong account64 = value - IndividualBase64;
        if (account64 > uint.MaxValue)
        {
            error = "SteamID64 '" + trimmed + "' is outside the individual-account range (maximum 76561202255233023); its account ID exceeds 32 bits.";
            return false;
        }

        result = FromAccountId((uint)account64);
        return true;
    }

    private static bool TryParseSteamId3(string trimmed, out SteamId result, out string? error)
    {
        result = default;
        error = null;

        if (trimmed[0] != '[' || trimmed[^1] != ']')
        {
            error = "Malformed SteamID3 '" + trimmed + "'; a SteamID3 value must be enclosed in square brackets, e.g. [U:1:52079950].";
            return false;
        }

        string inner = trimmed[1..^1];
        if (inner.Contains('[') || inner.Contains(']'))
        {
            error = "Malformed SteamID3 '" + trimmed + "'; it contains stray square brackets. Expected the form [U:1:52079950].";
            return false;
        }

        string[] parts = inner.Split(':');
        if (parts.Length != 3)
        {
            error = "Malformed SteamID3 '" + trimmed + "'; expected exactly two colons in the form [U:1:52079950].";
            return false;
        }

        if (!string.Equals(parts[0], "U", StringComparison.OrdinalIgnoreCase))
        {
            error = "Malformed SteamID3 '" + trimmed + "'; the account type must be 'U' for an individual account, e.g. [U:1:52079950].";
            return false;
        }

        if (!TryParseUnsignedComponent(parts[1], "the SteamID3 universe in '" + trimmed + "'", out ulong universe, out error))
        {
            return false;
        }

        if (universe != 1)
        {
            error = "Malformed SteamID3 '" + trimmed + "'; the universe must be 1 for an individual account, e.g. [U:1:52079950].";
            return false;
        }

        if (!TryParseAccountComponent(parts[2], "'" + trimmed + "'", out uint accountId, out error))
        {
            return false;
        }

        result = FromAccountId(accountId);
        return true;
    }

    private static bool TryParseSteamId2(string trimmed, out SteamId result, out string? error)
    {
        result = default;
        error = null;

        string[] parts = trimmed.Split(':');
        if (parts.Length != 3)
        {
            error = "Malformed SteamID2 '" + trimmed + "'; expected exactly two colons in the form STEAM_1:Y:Z, e.g. STEAM_1:0:26039975.";
            return false;
        }

        const string prefix = "STEAM_";
        if (!parts[0].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "Malformed SteamID2 '" + trimmed + "'; it must start with 'STEAM_', e.g. STEAM_1:0:26039975.";
            return false;
        }

        string universeText = parts[0][prefix.Length..];
        if (!TryParseUnsignedComponent(universeText, "the SteamID2 universe in '" + trimmed + "'", out ulong universe, out error))
        {
            return false;
        }

        if (universe > 1)
        {
            error = "Malformed SteamID2 '" + trimmed + "'; the universe must be 0 or 1, e.g. STEAM_1:0:26039975 or STEAM_0:0:26039975.";
            return false;
        }

        if (!TryParseUnsignedComponent(parts[1], "the SteamID2 parity digit (Y) in '" + trimmed + "'", out ulong parity, out error))
        {
            return false;
        }

        if (parity > 1)
        {
            error = "Malformed SteamID2 '" + trimmed + "'; the parity digit Y must be 0 or 1.";
            return false;
        }

        if (!TryParseUnsignedComponent(parts[2], "the SteamID2 account number (Z) in '" + trimmed + "'", out ulong z, out error))
        {
            return false;
        }

        // AccountId = Z * 2 + Y must fit in 32 bits.
        if (z > (uint.MaxValue - parity) / 2)
        {
            error = "SteamID2 '" + trimmed + "' overflows the 32-bit account ID range when computing Z * 2 + Y.";
            return false;
        }

        uint accountId = (uint)(z * 2 + parity);
        if (accountId == 0)
        {
            error = "SteamID2 '" + trimmed + "' has account ID 0, which is not a valid individual Steam account.";
            return false;
        }

        result = FromAccountId(accountId);
        return true;
    }

    private static bool TryParseAccountComponent(string text, string description, out uint accountId, out string? error)
    {
        accountId = 0;
        error = null;

        if (!TryParseUnsignedComponent(text, description, out ulong value, out error))
        {
            return false;
        }

        if (value > uint.MaxValue)
        {
            error = "The account ID in " + description + " exceeds the 32-bit range (maximum " + uint.MaxValue.ToString(CultureInfo.InvariantCulture) + ").";
            return false;
        }

        if (value == 0)
        {
            error = "The account ID in " + description + " is 0, which is not a valid individual Steam account.";
            return false;
        }

        accountId = (uint)value;
        return true;
    }

    /// <summary>
    /// Parses a decimal component that must consist solely of ASCII digits,
    /// with no sign and no leading zeros (except the single value "0").
    /// </summary>
    private static bool TryParseUnsignedComponent(string text, string description, out ulong value, out string? error)
    {
        value = 0;
        error = null;

        if (text.Length == 0)
        {
            error = "Malformed SteamID: " + description + " is missing (empty).";
            return false;
        }

        if (text[0] == '-')
        {
            error = "Invalid SteamID: " + description + " is negative ('" + text + "'); SteamIDs cannot be negative.";
            return false;
        }

        if (text[0] == '+')
        {
            error = "Malformed SteamID: " + description + " has a leading '+' sign ('" + text + "'); enter digits only.";
            return false;
        }

        foreach (char c in text)
        {
            if (c < '0' || c > '9')
            {
                error = "Malformed SteamID: " + description + " ('" + text + "') must contain digits only.";
                return false;
            }
        }

        if (text.Length > 1 && text[0] == '0')
        {
            error = "Malformed SteamID: " + description + " ('" + text + "') has leading zeros; enter the number without leading zeros.";
            return false;
        }

        if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            error = "Malformed SteamID: " + description + " ('" + text + "') is too large (numeric overflow).";
            return false;
        }

        return true;
    }
}
