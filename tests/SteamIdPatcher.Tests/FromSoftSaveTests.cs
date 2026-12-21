using System.Text;
using SteamIdPatcher.Core;
using Xunit;

namespace SteamIdPatcher.Tests;

/// <summary>
/// Tests for entry crypto (AES-CBC + MD5 prefix) and the DS2-style owner
/// SteamID patch flow, using synthetic fixtures: fake BND4 files (see
/// <see cref="FakeBnd4Builder"/>) whose entries are encrypted with this
/// implementation's own <see cref="FromSoftSave.EncryptEntry"/> under a
/// throwaway key.
/// </summary>
/// <remarks>
/// Synthetic fixtures: these tests validate round-trips with a throwaway key.
/// Real DS2 constants are verified in <see cref="Ds2Save"/> (entry 0, offset 57,
/// hex-16 owner field, raw CBC/no padding, MD5 over IV‖ciphertext) and against
/// a real save file at integration time, not in these fixtures.
/// </remarks>
public class FromSoftSaveTests
{
    private const int OwnerOffset = 8;
    private const int OwnerLength = 16;

    private static readonly SteamId Source = new(76561198000000000UL);
    private static readonly SteamId Target = new(76561198111111111UL);

    // Verified DS2 owner encoding: 16-char lowercase hex ASCII (not decimal).
    private static readonly string SourceHex = Source.Value64.ToString("x16");
    private static readonly string TargetHex = Target.Value64.ToString("x16");

    private static readonly EntryCryptoConfig Cfg =
        new(Encoding.ASCII.GetBytes("0123456789ABCDEF"));

    private static readonly byte[] Iv = Enumerable.Repeat((byte)0xA5, 16).ToArray();
    private static readonly byte[] OtherIv = Enumerable.Repeat((byte)0x3C, 16).ToArray();

    // Two-entry fake file: entry 0 is an unrelated payload, entry 1 is the
    // owner entry holding SourceHex at OwnerOffset.
    private static (byte[] Raw, Bnd4File Parsed, byte[] OwnerPlaintext) OwnerFixture()
    {
        byte[] otherPlaintext = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
        byte[] ownerPlaintext = Enumerable.Repeat((byte)0xEE, 64).ToArray();
        Encoding.ASCII.GetBytes(SourceHex).CopyTo(ownerPlaintext.AsSpan(OwnerOffset, OwnerLength));

        byte[] raw = FakeBnd4Builder.Build(
            ("USER_DATA000", FromSoftSave.EncryptEntry(otherPlaintext, Cfg, OtherIv)),
            ("USER_DATA001", FromSoftSave.EncryptEntry(ownerPlaintext, Cfg, Iv)));

        return (raw, Bnd4.Parse(raw), ownerPlaintext);
    }

    // ---- Encrypt / decrypt round-trips ----------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(64)]
    [InlineData(100)]
    public void DecryptEntry_EncryptEntry_RoundTrips(int plaintextLength)
    {
        byte[] plaintext = Enumerable.Range(0, plaintextLength).Select(i => (byte)(i * 7 + 1)).ToArray();

        byte[] payload = FromSoftSave.EncryptEntry(plaintext, Cfg, Iv);
        byte[] decrypted = FromSoftSave.DecryptEntry(payload, Cfg);

        Assert.Equal(plaintext, decrypted);
    }

    [Fact]
    public void EncryptEntry_DecryptThenReEncryptWithSameIv_IsIdenticalPayload()
    {
        byte[] plaintext = Enumerable.Range(0, 50).Select(i => (byte)(255 - i)).ToArray();

        byte[] payload = FromSoftSave.EncryptEntry(plaintext, Cfg, Iv);
        byte[] roundTripped = FromSoftSave.EncryptEntry(
            FromSoftSave.DecryptEntry(payload, Cfg), Cfg, FromSoftSave.GetEntryIv(payload, Cfg));

        Assert.Equal(payload.Length, roundTripped.Length);
        Assert.Equal(payload, roundTripped);
    }

    [Fact]
    public void DecryptEntry_TamperedMd5Prefix_ThrowsInvalidData()
    {
        byte[] payload = FromSoftSave.EncryptEntry(new byte[] { 1, 2, 3, 4 }, Cfg, Iv);
        payload[0] ^= 0xFF;

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => FromSoftSave.DecryptEntry(payload, Cfg));
        Assert.Contains("MD5 mismatch", ex.Message);
    }

    [Fact]
    public void DecryptEntry_TruncatedPayload_ThrowsInvalidData()
    {
        Assert.Throws<InvalidDataException>(() => FromSoftSave.DecryptEntry(new byte[10], Cfg));
    }

    [Fact]
    public void EncryptEntry_WrongIvLength_ThrowsArgument()
    {
        Assert.Throws<ArgumentException>(() => FromSoftSave.EncryptEntry(new byte[] { 1 }, Cfg, new byte[8]));
    }

    [Fact]
    public void EncryptEntry_WrongKeyLength_ThrowsArgument()
    {
        var badCfg = new EntryCryptoConfig(new byte[8]);

        Assert.Throws<ArgumentException>(() => FromSoftSave.EncryptEntry(new byte[] { 1 }, badCfg, Iv));
    }

    // ---- Owner detect / patch ---------------------------------------------------

    [Fact]
    public void DetectOwnerSteamId_FakeFile_ReturnsSource()
    {
        (byte[] raw, _, _) = OwnerFixture();

        SteamId detected = FromSoftSave.DetectOwnerSteamId(raw, Cfg, ownerEntryIndex: 1, OwnerOffset, OwnerLength);

        Assert.Equal(Source, detected);
    }

    [Fact]
    public void PatchOwnerSteamId_FakeFile_SameLengthDetectReturnsTargetOtherEntryUntouched()
    {
        (byte[] raw, Bnd4File parsed, byte[] ownerPlaintext) = OwnerFixture();
        Bnd4Entry ownerEntry = parsed.Entries[1];
        byte[] otherEntryBefore = Bnd4.GetEntryRaw(parsed, 0);

        byte[] patched = FromSoftSave.PatchOwnerSteamId(raw, Cfg, ownerEntryIndex: 1, OwnerOffset, OwnerLength, Target);

        Assert.Equal(raw.Length, patched.Length);
        Assert.Equal(Target, FromSoftSave.DetectOwnerSteamId(patched, Cfg, ownerEntryIndex: 1, OwnerOffset, OwnerLength));

        Bnd4File patchedParsed = Bnd4.Parse(patched);
        Assert.Equal(otherEntryBefore, Bnd4.GetEntryRaw(patchedParsed, 0));

        // Everything outside the owner entry payload is byte-identical.
        Assert.Equal(raw.AsSpan(0, (int)ownerEntry.DataOffset).ToArray(),
            patched.AsSpan(0, (int)ownerEntry.DataOffset).ToArray());
        int ownerEnd = (int)(ownerEntry.DataOffset + ownerEntry.Size);
        Assert.Equal(raw.AsSpan(ownerEnd).ToArray(), patched.AsSpan(ownerEnd).ToArray());

        // The decrypted owner plaintext differs only inside the owner field.
        byte[] patchedPlaintext = FromSoftSave.DecryptEntry(Bnd4.GetEntryRaw(patchedParsed, 1), Cfg);
        Assert.Equal(ownerPlaintext.Length, patchedPlaintext.Length);
        Assert.Equal(TargetHex, Encoding.ASCII.GetString(patchedPlaintext, OwnerOffset, OwnerLength));
        Assert.Equal(ownerPlaintext.AsSpan(0, OwnerOffset).ToArray(), patchedPlaintext.AsSpan(0, OwnerOffset).ToArray());
        Assert.Equal(ownerPlaintext.AsSpan(OwnerOffset + OwnerLength).ToArray(),
            patchedPlaintext.AsSpan(OwnerOffset + OwnerLength).ToArray());

        // The input file bytes were not mutated.
        Assert.Equal(Source, FromSoftSave.DetectOwnerSteamId(raw, Cfg, ownerEntryIndex: 1, OwnerOffset, OwnerLength));
    }

    [Fact]
    public void DetectOwnerSteamId_NonSteamIdField_ThrowsInvalidData()
    {
        byte[] plaintext = Enumerable.Repeat((byte)0xEE, 32).ToArray();
        Encoding.ASCII.GetBytes("ABCDEFGHIJKLMNOPQ").CopyTo(plaintext.AsSpan(4, 17));
        byte[] raw = FakeBnd4Builder.Build(("USER_DATA000", FromSoftSave.EncryptEntry(plaintext, Cfg, Iv)));

        Assert.Throws<InvalidDataException>(() =>
            FromSoftSave.DetectOwnerSteamId(raw, Cfg, ownerEntryIndex: 0, ownerOffset: 4, ownerLength: 17));
    }

    [Fact]
    public void PatchOwnerSteamId_WrongLengthTargetHex_ThrowsInvalidOperation()
    {
        (byte[] raw, _, _) = OwnerFixture();

        // ownerLength 17 (or 15) cannot hold the 16-char target hex form.
        Assert.Throws<InvalidOperationException>(() =>
            FromSoftSave.PatchOwnerSteamId(raw, Cfg, ownerEntryIndex: 1, OwnerOffset, ownerLength: 17, Target));
        Assert.Throws<InvalidOperationException>(() =>
            FromSoftSave.PatchOwnerSteamId(raw, Cfg, ownerEntryIndex: 1, OwnerOffset, ownerLength: 15, Target));
    }

    // ---- ReplaceBytesInRawFile ---------------------------------------------------

    [Fact]
    public void ReplaceBytesInRawFile_EqualLength_SplicesPayload()
    {
        (byte[] raw, Bnd4File parsed, _) = OwnerFixture();
        Bnd4Entry entry = parsed.Entries[0];
        byte[] replacement = Enumerable.Repeat((byte)0x42, (int)entry.Size).ToArray();

        byte[] result = FromSoftSave.ReplaceBytesInRawFile(raw, entry.DataOffset, replacement);

        Assert.Equal(raw.Length, result.Length);
        Assert.Equal(replacement, Bnd4.GetEntryRaw(Bnd4.Parse(result), 0));
        Assert.Equal(Bnd4.GetEntryRaw(parsed, 1), Bnd4.GetEntryRaw(Bnd4.Parse(result), 1));
    }

    [Fact]
    public void ReplaceBytesInRawFile_LengthMismatch_ThrowsInvalidOperation()
    {
        (byte[] raw, Bnd4File parsed, _) = OwnerFixture();
        Bnd4Entry entry = parsed.Entries[0];

        Assert.Throws<InvalidOperationException>(() =>
            FromSoftSave.ReplaceBytesInRawFile(raw, entry.DataOffset, new byte[(int)entry.Size + 1]));
        Assert.Throws<InvalidOperationException>(() =>
            FromSoftSave.ReplaceBytesInRawFile(raw, entry.DataOffset, new byte[(int)entry.Size - 1]));
    }

    [Fact]
    public void ReplaceBytesInRawFile_NoEntryAtOffset_ThrowsInvalidData()
    {
        (byte[] raw, _, _) = OwnerFixture();

        Assert.Throws<InvalidDataException>(() =>
            FromSoftSave.ReplaceBytesInRawFile(raw, entryDataOffset: 12345, new byte[16]));
    }
}
