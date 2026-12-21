using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SteamIdPatcher.Core;

/// <summary>
/// Per-game crypto settings for one encrypted BND4 entry:
/// payload layout <c>MD5(IV ‖ ciphertext) ‖ IV ‖ AES-CBC ciphertext</c>.
/// </summary>
/// <remarks>
/// Verified against Dark Souls II saves (see REFERENCE-bnd4-constants.md):
/// the stored MD5 is computed over <c>IV ‖ ciphertext</c> (it does <b>not</b>
/// cover the plaintext, so it cannot detect a wrong key — only tampering with
/// the IV/ciphertext), and DS2 uses raw AES-CBC with <b>no padding</b>
/// (<see cref="PaddingMode.None"/>; the plaintext carries the game's own
/// trailing padding bytes). The PKCS7 default here is only a generic default
/// for synthetic/other formats; DS2 passes <see cref="PaddingMode.None"/>
/// explicitly (see <see cref="Ds2Save"/>).
/// </remarks>
/// <param name="Key16">The 16-byte AES-128 key for the game.</param>
/// <param name="Md5Size">Size in bytes of the MD5 prefix (16).</param>
/// <param name="IvSize">Size in bytes of the IV following the MD5 prefix (16).</param>
/// <param name="Padding">AES-CBC padding mode (DS2: None).</param>
public sealed record EntryCryptoConfig(
    byte[] Key16,
    int Md5Size = 16,
    int IvSize = 16,
    PaddingMode Padding = PaddingMode.PKCS7);

/// <summary>
/// Entry-level crypto and owner-SteamID patching for FromSoftware BND4 saves
/// (DS2-style flow): each entry payload is
/// <c>MD5(IV ‖ ciphertext) ‖ IV ‖ AES-CBC ciphertext</c>; the owner entry holds the
/// owner's SteamID64 as a 16-character lowercase <b>hex</b> ASCII string at a fixed offset
/// in its decrypted plaintext (verified DS2: offset 57, length 16, NUL terminator).
/// Patching = decrypt, replace the hex bytes,
/// re-encrypt with the same IV (recomputing the MD5 prefix), and splice the
/// equal-length payload back into a copy of the raw file.
/// </summary>
/// <remarks>
/// All game-specific numbers (AES key, padding, owner entry index, owner field
/// offset/length) are parameters or <see cref="EntryCryptoConfig"/> — the parent
/// wires the verified constants from the disassembly. Standard AES-CBC + MD5
/// prefix only; no other cryptography is invented here.
/// </remarks>
public static class FromSoftSave
{
    /// <summary>
    /// Decrypts one entry payload (<c>MD5 ‖ IV ‖ ciphertext</c>) and verifies
    /// that MD5(IV ‖ ciphertext) equals the stored MD5 prefix (verified DS2 scope;
    /// this detects tampering with IV/ciphertext, not a wrong key).
    /// </summary>
    /// <param name="entryPayload">The raw encrypted entry payload.</param>
    /// <param name="cfg">Key, prefix/IV sizes and padding mode.</param>
    /// <returns>The decrypted (unpadded) plaintext.</returns>
    /// <exception cref="InvalidDataException">
    /// The payload is too short or not block-aligned, decryption fails
    /// (wrong key or padding), or the MD5 check fails.
    /// </exception>
    /// <exception cref="ArgumentException">The config is invalid (key/prefix/IV sizes, padding mode).</exception>
    public static byte[] DecryptEntry(ReadOnlySpan<byte> entryPayload, EntryCryptoConfig cfg)
    {
        ValidateConfig(cfg);

        int headerSize = cfg.Md5Size + cfg.IvSize;
        if (entryPayload.Length < headerSize + 16)
        {
            throw new InvalidDataException(
                $"Encrypted entry payload is too short: {entryPayload.Length} bytes, need at least " +
                $"{headerSize} (MD5+IV) + 16 (one AES block).");
        }

        ReadOnlySpan<byte> cipher = entryPayload[headerSize..];
        if (cipher.Length % 16 != 0)
        {
            throw new InvalidDataException(
                $"Encrypted entry ciphertext is {cipher.Length} bytes, not a multiple of the 16-byte AES block size " +
                $"(payload length {entryPayload.Length}, MD5+IV prefix {headerSize}).");
        }

        ReadOnlySpan<byte> storedMd5 = entryPayload[..cfg.Md5Size];
        ReadOnlySpan<byte> iv = entryPayload.Slice(cfg.Md5Size, cfg.IvSize);

        // Verified DS2 scope: MD5 over IV ‖ ciphertext (not the plaintext).
        byte[] computedMd5 = HashIvAndCipher(iv, cipher);
        if (!CryptographicOperations.FixedTimeEquals(storedMd5, computedMd5))
        {
            throw new InvalidDataException(
                $"Entry MD5 mismatch: stored prefix {Convert.ToHexString(storedMd5).ToLowerInvariant()} does not equal " +
                $"MD5(IV ‖ ciphertext) {Convert.ToHexString(computedMd5).ToLowerInvariant()} " +
                $"(payload length {entryPayload.Length}).");
        }

        byte[] plaintext;
        try
        {
            plaintext = Crypt(cipher, iv, cfg, encrypt: false);
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException(
                $"Encrypted entry decryption failed (padding mode '{cfg.Padding}'?): {ex.Message}", ex);
        }

        return plaintext;
    }

    /// <summary>
    /// Encrypts <paramref name="plaintext"/> into the entry payload layout
    /// <c>MD5(IV ‖ ciphertext) ‖ IV ‖ AES-CBC ciphertext</c>.
    /// </summary>
    /// <param name="plaintext">The plaintext to encrypt.</param>
    /// <param name="cfg">Key, prefix/IV sizes and padding mode.</param>
    /// <param name="iv16">The IV to use; must be exactly <see cref="EntryCryptoConfig.IvSize"/> bytes.</param>
    /// <returns>
    /// The full entry payload. When the plaintext length is unchanged (the
    /// owner-field patch case) this has exactly the same length as the payload
    /// <see cref="DecryptEntry"/> consumed, for any padding mode.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The config is invalid, the IV has the wrong length, or
    /// <see cref="PaddingMode.None"/> is configured with a non-block-aligned plaintext.
    /// </exception>
    public static byte[] EncryptEntry(ReadOnlySpan<byte> plaintext, EntryCryptoConfig cfg, byte[] iv16)
    {
        ValidateConfig(cfg);
        ArgumentNullException.ThrowIfNull(iv16);
        if (iv16.Length != cfg.IvSize)
        {
            throw new ArgumentException(
                $"IV must be exactly {cfg.IvSize} bytes (got {iv16.Length}).", nameof(iv16));
        }

        if (cfg.Padding == PaddingMode.None && plaintext.Length % 16 != 0)
        {
            throw new ArgumentException(
                $"Plaintext length {plaintext.Length} is not a multiple of the 16-byte AES block size, " +
                "which PaddingMode.None requires.", nameof(plaintext));
        }

        byte[] cipher = Crypt(plaintext, iv16, cfg, encrypt: true);
        byte[] md5 = HashIvAndCipher(iv16, cipher);

        byte[] result = new byte[md5.Length + iv16.Length + cipher.Length];
        md5.CopyTo(result.AsSpan(0, md5.Length));
        iv16.CopyTo(result.AsSpan(md5.Length, iv16.Length));
        cipher.CopyTo(result.AsSpan(md5.Length + iv16.Length, cipher.Length));
        return result;
    }

    /// <summary>
    /// Extracts the IV (bytes <c>[Md5Size, Md5Size+IvSize)</c>) from an encrypted
    /// entry payload — the IV that <see cref="PatchOwnerSteamId"/> reuses.
    /// </summary>
    /// <param name="entryPayload">The raw encrypted entry payload.</param>
    /// <param name="cfg">Prefix/IV sizes.</param>
    /// <returns>A copy of the IV bytes.</returns>
    /// <exception cref="InvalidDataException">The payload is shorter than MD5+IV.</exception>
    /// <exception cref="ArgumentException">The config is invalid.</exception>
    public static byte[] GetEntryIv(ReadOnlySpan<byte> entryPayload, EntryCryptoConfig cfg)
    {
        ValidateConfig(cfg);

        if (entryPayload.Length < cfg.Md5Size + cfg.IvSize)
        {
            throw new InvalidDataException(
                $"Encrypted entry payload is too short: {entryPayload.Length} bytes, need at least " +
                $"{cfg.Md5Size + cfg.IvSize} (MD5+IV) to contain an IV.");
        }

        return entryPayload.Slice(cfg.Md5Size, cfg.IvSize).ToArray();
    }

    /// <summary>
    /// Returns a copy of <paramref name="rawFile"/> with the entry payload at
    /// <paramref name="entryDataOffset"/> replaced by
    /// <paramref name="newEntryPayload"/>. The replacement must be exactly the
    /// existing entry's size — the splice is in-place and the total file length
    /// never changes.
    /// </summary>
    /// <param name="rawFile">The complete original BND4 file bytes (not mutated).</param>
    /// <param name="entryDataOffset">Absolute offset of the entry payload to replace.</param>
    /// <param name="newEntryPayload">The replacement payload, same length as the existing entry.</param>
    /// <returns>A new byte array with the payload spliced in; all other bytes identical.</returns>
    /// <exception cref="InvalidDataException">
    /// <paramref name="rawFile"/> is not a valid BND4 file, or no entry starts at <paramref name="entryDataOffset"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="newEntryPayload"/> length differs from the existing entry size.
    /// </exception>
    public static byte[] ReplaceBytesInRawFile(byte[] rawFile, long entryDataOffset, byte[] newEntryPayload)
    {
        ArgumentNullException.ThrowIfNull(rawFile);
        ArgumentNullException.ThrowIfNull(newEntryPayload);

        Bnd4File file = Bnd4.Parse(rawFile);
        Bnd4Entry? entry = file.Entries.FirstOrDefault(e => e.DataOffset == entryDataOffset);
        if (entry is null)
        {
            throw new InvalidDataException(
                $"No BND4 entry data starts at offset {entryDataOffset} " +
                $"(entries start at: {string.Join(", ", file.Entries.Select(e => e.DataOffset))}).");
        }

        if (newEntryPayload.Length != entry.Size)
        {
            throw new InvalidOperationException(
                $"Replacement payload length {newEntryPayload.Length} does not equal the existing entry " +
                $"'{entry.Name}' size {entry.Size} at offset {entry.DataOffset}; in-place splicing requires equal length.");
        }

        byte[] result = rawFile.ToArray();
        newEntryPayload.CopyTo(result.AsSpan(checked((int)entry.DataOffset), newEntryPayload.Length));
        return result;
    }

    /// <summary>
    /// Reads the owner SteamID64 from a BND4 file: parses the file, decrypts
    /// entry <paramref name="ownerEntryIndex"/>, ASCII-decodes the slice at
    /// <paramref name="ownerOffset"/> of length <paramref name="ownerLength"/>
    /// in the plaintext, and parses it as a 16-char lowercase hex SteamID64
    /// (verified DS2 encoding; the field is NUL-terminated in the plaintext).
    /// </summary>
    /// <param name="rawFile">The complete original BND4 file bytes.</param>
    /// <param name="cfg">Entry crypto config (key, padding).</param>
    /// <param name="ownerEntryIndex">Index of the entry holding the owner field.</param>
    /// <param name="ownerOffset">Byte offset of the ASCII SteamID64 field inside the decrypted owner plaintext.</param>
    /// <param name="ownerLength">Length in bytes of the ASCII field (16 for DS2 hex SteamID64).</param>
    /// <returns>The detected owner SteamID.</returns>
    /// <exception cref="InvalidDataException">
    /// The file/entry is invalid, decryption or its MD5 check fails, the field lies
    /// outside the plaintext, or the field is not a valid individual SteamID
    /// (base 76561197960265728).
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="ownerEntryIndex"/> is outside the entry table, or
    /// <paramref name="ownerOffset"/>/<paramref name="ownerLength"/> are invalid.
    /// </exception>
    public static SteamId DetectOwnerSteamId(byte[] rawFile, EntryCryptoConfig cfg, int ownerEntryIndex, int ownerOffset, int ownerLength)
    {
        ArgumentNullException.ThrowIfNull(rawFile);
        ValidateOwnerField(ownerOffset, ownerLength);

        Bnd4File file = Bnd4.Parse(rawFile);
        Bnd4Entry entry = Bnd4.GetEntry(file, ownerEntryIndex);
        byte[] entryRaw = Bnd4.GetEntryRaw(file, ownerEntryIndex);
        byte[] plaintext = DecryptEntry(entryRaw, cfg);

        string text = ReadOwnerField(plaintext, entry, ownerOffset, ownerLength);
        if (!ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong ownerValue) ||
            !SteamId.TryParse(ownerValue.ToString(CultureInfo.InvariantCulture), out SteamId owner, out _))
        {
            throw new InvalidDataException(
                $"Owner entry '{entry.Name}' SteamID field at offset {ownerOffset} (length {ownerLength}) " +
                $"contains '{text}', which is not a valid hex-encoded individual SteamID64.");
        }

        return owner;
    }

    /// <summary>
    /// Returns a patched copy of <paramref name="rawFile"/> (same total length):
    /// decrypts the owner entry, replaces the hex-ASCII SteamID64 field at
    /// <paramref name="ownerOffset"/>/<paramref name="ownerLength"/> with
    /// <paramref name="target"/>'s 16-char lowercase hex form, re-encrypts with the entry's
    /// original IV (recomputing the MD5 prefix over IV‖ciphertext), and splices the payload back.
    /// </summary>
    /// <param name="rawFile">The complete original BND4 file bytes (not mutated).</param>
    /// <param name="cfg">Entry crypto config (key, padding).</param>
    /// <param name="ownerEntryIndex">Index of the entry holding the owner field.</param>
    /// <param name="ownerOffset">Byte offset of the ASCII SteamID64 field inside the decrypted owner plaintext.</param>
    /// <param name="ownerLength">Length in bytes of the ASCII field (16 for DS2 hex SteamID64).</param>
    /// <param name="target">The SteamID to write; its 16-char hex form must fit <paramref name="ownerLength"/> exactly.</param>
    /// <returns>The patched file bytes, same length as <paramref name="rawFile"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// The target's hex length differs from <paramref name="ownerLength"/>, or
    /// the re-encrypted payload would change the entry size.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The file/entry is invalid, decryption or its MD5 check fails, or the field lies outside the plaintext.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="ownerEntryIndex"/> is outside the entry table, or
    /// <paramref name="ownerOffset"/>/<paramref name="ownerLength"/> are invalid.
    /// </exception>
    public static byte[] PatchOwnerSteamId(byte[] rawFile, EntryCryptoConfig cfg, int ownerEntryIndex, int ownerOffset, int ownerLength, SteamId target)
    {
        ArgumentNullException.ThrowIfNull(rawFile);
        ValidateOwnerField(ownerOffset, ownerLength);

        string targetHex = target.Value64.ToString("x16", CultureInfo.InvariantCulture);
        if (targetHex.Length != ownerLength)
        {
            throw new InvalidOperationException(
                $"Target SteamID64 hex '{targetHex}' is {targetHex.Length} characters but the owner field " +
                $"is {ownerLength} characters; the fixed-width owner field cannot hold it.");
        }

        Bnd4File file = Bnd4.Parse(rawFile);
        Bnd4Entry entry = Bnd4.GetEntry(file, ownerEntryIndex);
        byte[] entryRaw = Bnd4.GetEntryRaw(file, ownerEntryIndex);
        byte[] iv = GetEntryIv(entryRaw, cfg);
        byte[] plaintext = DecryptEntry(entryRaw, cfg);

        if (ownerOffset > plaintext.Length - ownerLength)
        {
            throw new InvalidDataException(
                $"Owner SteamID field at offset {ownerOffset} (length {ownerLength}) lies outside the decrypted " +
                $"owner entry '{entry.Name}' plaintext (length {plaintext.Length}).");
        }

        Encoding.ASCII.GetBytes(targetHex).CopyTo(plaintext.AsSpan(ownerOffset, ownerLength));

        byte[] newEntryPayload = EncryptEntry(plaintext, cfg, iv);
        if (newEntryPayload.Length != entry.Size)
        {
            throw new InvalidOperationException(
                $"Re-encrypted owner entry '{entry.Name}' is {newEntryPayload.Length} bytes, expected the original " +
                $"entry size {entry.Size}; refusing to change the entry size.");
        }

        return ReplaceBytesInRawFile(rawFile, entry.DataOffset, newEntryPayload);
    }

    private static string ReadOwnerField(byte[] plaintext, Bnd4Entry entry, int ownerOffset, int ownerLength)
    {
        if (ownerOffset > plaintext.Length - ownerLength)
        {
            throw new InvalidDataException(
                $"Owner SteamID field at offset {ownerOffset} (length {ownerLength}) lies outside the decrypted " +
                $"owner entry '{entry.Name}' plaintext (length {plaintext.Length}).");
        }

        string text = Encoding.ASCII.GetString(plaintext, ownerOffset, ownerLength);

        // Tolerate a NUL-padded or space-padded field; a bare 16-char hex field is unaffected.
        return text.Trim('\0').Trim();
    }

    private static void ValidateOwnerField(int ownerOffset, int ownerLength)
    {
        if (ownerOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ownerOffset), ownerOffset, "Owner field offset must be >= 0.");
        }

        if (ownerLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ownerLength), ownerLength, "Owner field length must be positive.");
        }
    }

    /// <summary>MD5 over <c>IV ‖ ciphertext</c> — the verified DS2 entry-prefix scope.</summary>
    private static byte[] HashIvAndCipher(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> cipher)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        hash.AppendData(iv);
        hash.AppendData(cipher);
        return hash.GetHashAndReset();
    }

    private static byte[] Crypt(ReadOnlySpan<byte> data, ReadOnlySpan<byte> iv, EntryCryptoConfig cfg, bool encrypt)
    {
        using Aes aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = cfg.Padding;
        aes.Key = cfg.Key16.ToArray();
        aes.IV = iv.ToArray();

        using MemoryStream buffer = new();
        using (ICryptoTransform transform = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor())
        using (CryptoStream stream = new(buffer, transform, CryptoStreamMode.Write))
        {
            stream.Write(data);
            stream.FlushFinalBlock();
        }

        return buffer.ToArray();
    }

    private static void ValidateConfig(EntryCryptoConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        ArgumentNullException.ThrowIfNull(cfg.Key16);
        if (cfg.Key16.Length != 16)
        {
            throw new ArgumentException(
                $"Entry crypto key must be exactly 16 bytes (AES-128); got {cfg.Key16.Length} bytes. " +
                "PENDING-CONSTANT: widen if the disassembly reports a different key size.", nameof(cfg));
        }

        if (cfg.Md5Size != 16)
        {
            throw new ArgumentException($"MD5 prefix size must be 16 bytes; got {cfg.Md5Size}.", nameof(cfg));
        }

        if (cfg.IvSize != 16)
        {
            throw new ArgumentException($"IV size must be 16 bytes (the AES block size); got {cfg.IvSize}.", nameof(cfg));
        }

        if (!Enum.IsDefined(cfg.Padding))
        {
            throw new ArgumentException($"Unknown padding mode {(int)cfg.Padding}.", nameof(cfg));
        }
    }
}
