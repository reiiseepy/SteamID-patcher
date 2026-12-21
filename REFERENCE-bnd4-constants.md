# Reference: BND4 container + DS2 entry crypto — exact constants

Derived by disassembly (Python 3.13 `marshal`/`dis`, module code never executed) of
ER Save Manager 2.8.0 `.pyc` modules (`games\bnd4.pyc`, `games\ds2_dsr_steamid.pyc`,
`aes_cbc.pyc`), then verified read-only against the user's real DS2 save
`C:\Users\zsa20\AppData\Roaming\DarkSoulsII\011000012dc47d3d\DS2SOFS0000.sl2`
(8,251,680 bytes). Format facts in own words; no source copied.

**Two corrections to `REFERENCE-er-save-manager.md`:** (1) the owner SteamID field is
**hex** ASCII (16 chars, `int(…,16)` / format `016x`), not decimal; (2) the stored MD5
is computed over **IV ‖ ciphertext**, not over the plaintext. Both confirmed below
against the real file.

## Constants

| Module | Name | Value |
|---|---|---|
| bnd4 | `HEADER_SIZE` | 64 |
| bnd4 | `RECORD_SIZE` | 32 |
| bnd4 | `_ALIGN` | 16 |
| bnd4 | `build` default `record_flags` | 80 (0x50) |
| ds2_dsr | `_KEYS` | single entry: `dark_souls_2` → `599f9b699640a55236ee2d70835ec744` (hex, `bytes.fromhex`) |
| ds2_dsr | `_MD5_SIZE` | 16 |
| ds2_dsr | `_IV_SIZE` | 16 |
| ds2_dsr | `_STEAM64_BASE` | 76561197960265728 |
| ds2_dsr | `_STEAM64_MAX` | 76561202255233023 |
| ds2_dsr | `_BND4_MAGIC` | `b'BND4'` |
| ds2_dsr | `_ENTRIES_START` | 64 |
| ds2_dsr | `_ENTRY_STRIDE` | 32 |
| ds2_dsr | `_OWNER_ENTRY` | 0 |
| ds2_dsr | `_OWNER_OFFSET` | 57 (within decrypted entry plaintext) |
| ds2_dsr | `_OWNER_LEN` | 16 |
| DSR (separate module `games\DSR\save.pyc`, `AES_KEY`) | — | `20EC4B7519C2BD15E70C1EE4B204B8CB` — **not** in `ds2_dsr_steamid._KEYS` (that dict has exactly one entry; unknown game keys raise `No key for game: …`) |

## BND4 layout

Header (64 bytes, little-endian). Written by `build` via four `pack_into` calls:

| Offset | Format | Contents |
|---|---|---|
| 0 | `<4sIII` | magic `BND4`, `0`, `65536` (0x10000), entry count |
| 16 | `<Q8s` | header size (64), 8-byte version string |
| 32 | `<QQ` | record size (32), data-start offset |
| 48 | `<BB` | `1`, `32` |
| 50–63 | — | zero padding |

Reader (`read_entries`) independently re-reads count from offset 12 (`<I`), header size
from offset 16 (`<Q`) and record size from offset 32 (`<Q`) — i.e. it trusts the file
fields rather than the module constants. Records begin at `header_size`, stride
`record_size`.

Entry records (32 bytes each, `<IiQIIQ`):

| Offset in record | Type | Meaning (from `build` argument order) |
|---|---|---|
| 0 | `I` | flags (`record_flags`, default 80) |
| 4 | `i` | `-1` (always in `build`; signed) |
| 8 | `Q` | entry data size |
| 16 | `I` | entry data offset (absolute file offset) |
| 20 | `I` | entry name offset (absolute file offset) |
| 24 | `Q` | `0` |

The DS2 module's `_read_entry` reads the same fields piecemeal with hardcoded
64/32: size = low 32 bits of the `Q` at record+8 (`<I` at pos+8), data offset =
`<I` at pos+16.

Names: entry *i* is named `USER_DATA` + zero-padded 3-digit index (e.g.
`USER_DATA007`), encoded **UTF-16LE** with an appended NUL character (26 bytes per
name for indices < 1000). Names start at `64 + count*32`; entry data starts at the
next 16-byte boundary after the last name, and payloads are concatenated in index
order with no per-entry alignment padding. Absolute offsets (not header-relative)
are stored in records.

## Entry crypto (DS2 owner entry and, by the same module shape, entries generally)

Each entry payload on disk:

```
[0:16]   MD5 digest (16 bytes)
[16:32]  IV (16 bytes)
[32:]    AES-CBC ciphertext (multiple of 16; no padding added/removed by this code)
```

- Cipher: AES-128-CBC via PyCryptodome `AES.new(key, MODE_CBC, iv)`; the `aes_cbc`
  helper is a bare encrypt/decrypt pass-through — **no PKCS7 pad/unpad anywhere**
  (no pad/unpad names or constants in either module). Plaintext length therefore
  equals ciphertext length and must already be a multiple of 16; the patch flow
  preserves length exactly.
- Stored MD5 = `MD5(IV ‖ ciphertext)` (digest of the 16 IV bytes followed by the
  ciphertext), recomputed on re-encryption. It is **not** checked on the decrypt
  path in this module (callers discard it). Verified against the real file below.
- Decrypt returns `(stored_md5, iv, bytearray(plaintext))`. The plaintext handed
  around intact includes whatever tail padding the game itself applied (the real
  owner plaintext ends in eight `0x08` bytes — consistent with game-side PKCS7 to
  a 16-byte block — untouched by the patch).

## Owner SteamID field

- Owner = entry index **0** (`USER_DATA000`).
- Inside its decrypted plaintext: bytes **[57:73] = 16 ASCII hex chars**, lowercase,
  zero-padded to width 16 (format spec `016x`), followed by a NUL byte at offset 73.
  Reader takes the 17-byte slice `[57:74]`, requires length 17 and a trailing `0x00`,
  then parses `[57:73]` as `int(text, 16)`; value must satisfy
  `76561197960265728 ≤ v ≤ 76561202255233023`, else "not found".
- Patch: splice the new 16-char hex ASCII into `[57:73]`, re-encrypt with the
  **same IV**, recompute MD5 over `IV ‖ new ciphertext`, rewrite MD5‖IV‖ciphertext
  into the same file region (same size), atomic write. Same-ID and out-of-range
  new IDs are refused before writing.

## Verified against the real DS2 save (read-only)

File `DS2SOFS0000.sl2`, 8,251,680 bytes:

- Header: `(BND4, 0, 65536, 23)`, `<Q8s` = `(64, b'14e503cb')`, `<QQ` = `(32, 1408)`,
  `<BB` = `(1, 32)`, bytes 50–63 zero — every field matches the `build` layout.
- 23 entries `USER_DATA000`…`USER_DATA022`, all flags=80, field2=-1, tail=0;
  names at 800 + 26·i (800…1397), data from 1408, concatenated. Entry 0:
  size 6832 at offset 1408.
- Entry 0 payload: stored MD5 `19769713a3b554f674d3fb2db1b069b9`, IV
  `cd90e1f3d275215b65653d64ec6d1ba0`, ciphertext 6800 bytes (multiple of 16 ✓).
  Decrypted with the DS2 key above: plaintext 6800 bytes.
  - `MD5(IV‖ciphertext)` = stored MD5 ✓
  - `MD5(plaintext)` ✗, `MD5(ciphertext)` ✗ (confirms the IV‖ciphertext formula)
- Owner field `[57:74]` = `b'011000012dc47d3d\x00'` → `int(…, 16)` =
  **76561198728117565**, exactly the SteamID64 of the save's folder
  (`011000012dc47d3d`), within validity bounds ✓. `_OWNER_OFFSET=57`, `_OWNER_LEN=16` confirmed.

## Remaining unknowns

- Meaning of header fields `65536`, the `<BB` pair `(1, 32)` at 48, and the record
  fields flags=80 (build default), `-1`, trailing Q — observed constant in
  `build` and in the real file, but semantics beyond "write these values" unknown.
- Version string semantics (`14e503cb` in the real file; 8 opaque bytes to `build`).
- How DSR saves take the SteamID-patch path: DSR's AES key lives in
  `games\DSR\save.pyc` (`AES_KEY`), but `ds2_dsr_steamid._KEYS` contains only
  `dark_souls_2`, so this module cannot service a DSR `game_key` as written —
  whether DSR routing uses a different module/`game_key` string was not determined.
- Whether the game-side plaintext padding is PKCS7 in general (only the tail
  pattern of entry 0 was observed; the patch flow never interprets it).
- Per-entry alignment in game-produced files beyond entry 0 (real file matches
  `build`'s "concatenate, no per-entry padding" for all 23 entries here).

Disassembly procedure: Python 3.13.17 (`winget install --id Python.Python.3.13`;
note the bare `Microsoft.Python.3.13` id does not exist), 16-byte `.pyc` header
skipped, `marshal.loads` + recursive code-object walk printing qualnames,
`co_consts`, `co_names`/`co_varnames` and full `dis` output (saved to temp
`dis_bnd4.txt` / `dis_ds2.txt` / `dis_aes.txt`). Real save opened read-only
only; nothing was written back.
