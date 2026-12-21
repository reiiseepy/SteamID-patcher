using System.Text;
using SteamIdPatcher.Core;
using Xunit;

namespace SteamIdPatcher.Tests;

/// <summary>
/// DS2-specific tests with the verified constants (entry 0, offset 57, hex-16
/// owner field, raw CBC/no padding, MD5 over IV‖ciphertext). Fixtures are
/// synthetic BND4 files built with the real DS2 key via
/// <see cref="FromSoftSave.EncryptEntry"/>; real-file verification happens at
/// integration time against the user's actual .sl2 (read-only detect).
/// </summary>
public class Ds2SaveTests
{
    private static readonly SteamId Source = new(76561198728117565UL); // user's verified DS2 owner
    private static readonly SteamId Target = SteamId.FromAccountId(52079950);

    private static byte[] FakeDs2File(SteamId owner)
    {
        // Owner plaintext must be block-aligned (raw CBC, no padding): 128 bytes.
        byte[] plaintext = Enumerable.Repeat((byte)0xEE, 128).ToArray();
        // Game-side trailing padding style: last 8 bytes 0x08 (as in real file).
        for (int i = 120; i < 128; i++) plaintext[i] = 0x08;
        Encoding.ASCII.GetBytes(owner.Value64.ToString("x16")).CopyTo(plaintext.AsSpan(Ds2Save.OwnerOffset, Ds2Save.OwnerLength));
        plaintext[Ds2Save.OwnerOffset + Ds2Save.OwnerLength] = 0; // NUL terminator

        byte[] iv = Enumerable.Repeat((byte)0x3C, 16).ToArray();
        return FakeBnd4Builder.Build(
            ("USER_DATA000", FromSoftSave.EncryptEntry(plaintext, Ds2Save.Config, iv)));
    }

    [Fact]
    public void DetectSteamId_FakeFile_ReturnsOwner()
    {
        byte[] raw = FakeDs2File(Source);
        Assert.Equal(Source, Ds2Save.DetectSteamId(raw));
    }

    [Fact]
    public void PatchSteamId_RoundTripsAndPreservesEverythingElse()
    {
        byte[] raw = FakeDs2File(Source);
        byte[] patched = Ds2Save.PatchSteamId(raw, Target);

        Assert.Equal(raw.Length, patched.Length);
        Assert.Equal(Target, Ds2Save.DetectSteamId(patched));
        Assert.Equal(Source, Ds2Save.DetectSteamId(raw)); // input unmutated

        // Decrypted patched plaintext differs only inside the owner field,
        // and its NUL terminator + trailing padding are preserved.
        Bnd4File parsed = Bnd4.Parse(patched);
        byte[] patchedPlain = FromSoftSave.DecryptEntry(Bnd4.GetEntryRaw(parsed, 0), Ds2Save.Config);
        byte[] origPlain = FromSoftSave.DecryptEntry(Bnd4.GetEntryRaw(Bnd4.Parse(raw), 0), Ds2Save.Config);
        Assert.Equal(
            Target.Value64.ToString("x16"),
            Encoding.ASCII.GetString(patchedPlain, Ds2Save.OwnerOffset, Ds2Save.OwnerLength));
        Assert.Equal((byte)0, patchedPlain[Ds2Save.OwnerOffset + Ds2Save.OwnerLength]);
        for (int i = 0; i < patchedPlain.Length; i++)
        {
            if (i is >= Ds2Save.OwnerOffset and < Ds2Save.OwnerOffset + Ds2Save.OwnerLength) continue;
            Assert.Equal(origPlain[i], patchedPlain[i]);
        }
    }

    [Fact]
    public void PatchSteamId_EntryMd5IsOverIvAndCiphertext()
    {
        // Independently recompute MD5(IV‖ciphertext) from the patched payload
        // and compare with the stored prefix — the verified DS2 formula.
        byte[] patched = Ds2Save.PatchSteamId(FakeDs2File(Source), Target);
        byte[] payload = Bnd4.GetEntryRaw(Bnd4.Parse(patched), 0);
        byte[] stored = payload[..16];
        using var md5 = System.Security.Cryptography.MD5.Create();
        byte[] computed = md5.ComputeHash(payload[16..]);
        Assert.Equal(stored, computed);
    }
}
