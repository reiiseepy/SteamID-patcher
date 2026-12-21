using System.Security.Cryptography;

namespace SteamIdPatcher.Core;

/// <summary>
/// Dark Souls II (Scholar of the First Sin) BND4 save rebinding.
/// Constants verified 2026-12-21 by disassembling the user's ER Save Manager
/// 2.8.0 copy and read-only verification against their real
/// <c>DS2SOFS0000.sl2</c> — see REFERENCE-bnd4-constants.md.
/// </summary>
/// <remarks>
/// Entry 0 (<c>USER_DATA000</c>) plaintext holds the owner SteamID64 at offset
/// 57 as 16 lowercase hex ASCII chars plus a NUL at 73. Entries are raw
/// AES-CBC (no padding; plaintext carries the game's own trailing padding),
/// payload <c>MD5(IV‖ciphertext) ‖ IV ‖ ciphertext</c>.
/// </remarks>
public static class Ds2Save
{
    /// <summary>DS2 AES-128 entry key (hex <c>599f9b699640a55236ee2d70835ec744</c>).</summary>
    public static readonly byte[] Key16 = Convert.FromHexString("599f9b699640a55236ee2d70835ec744");

    /// <summary>Entry crypto config for DS2: AES-CBC, no padding.</summary>
    public static EntryCryptoConfig Config { get; } = new(Key16, Padding: PaddingMode.None);

    /// <summary>BND4 entry index holding the owner SteamID.</summary>
    public const int OwnerEntryIndex = 0;

    /// <summary>Byte offset of the hex SteamID field inside the decrypted owner entry.</summary>
    public const int OwnerOffset = 57;

    /// <summary>Length of the hex SteamID field (16 chars; NUL terminator follows in plaintext, untouched).</summary>
    public const int OwnerLength = 16;

    /// <summary>Detects the SteamID currently bound in a DS2 save's owner entry.</summary>
    public static SteamId DetectSteamId(byte[] rawFile) =>
        FromSoftSave.DetectOwnerSteamId(rawFile, Config, OwnerEntryIndex, OwnerOffset, OwnerLength);

    /// <summary>
    /// Returns a copy of <paramref name="rawFile"/> with the owner SteamID
    /// replaced by <paramref name="target"/> (same length, same IV, entry MD5
    /// recomputed over IV‖ciphertext). Input is not mutated.
    /// </summary>
    public static byte[] PatchSteamId(byte[] rawFile, SteamId target) =>
        FromSoftSave.PatchOwnerSteamId(rawFile, Config, OwnerEntryIndex, OwnerOffset, OwnerLength, target);
}
