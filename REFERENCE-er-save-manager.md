# Reference: ER Save Manager 2.8.0 — how its SteamID patching core works

> **Correction (2026-12-21):** two details below were superseded by bytecode
> disassembly — see `REFERENCE-bnd4-constants.md` (the verified source).
> The DS2 owner field is **16-char lowercase hex ASCII** at plaintext offset
> 57 (not decimal), and the entry MD5 is over **IV‖ciphertext** (not plaintext).
> This file is kept as the initial string-extraction record.

Inspected statically (string/constant extraction from `.pyc` files, app never executed) at the
user's request, from:
`C:\Users\zsa20\Downloads\er-save-manager_2.8.0_Windows\er-save-manager_2.8.0\`
(PyInstaller-frozen Python 3.13 app; logic in `lib\er_save_manager\*.pyc`).

This documents the **DS2 / Dark Souls Remastered** path the user used for their DS2 save.
Our stack is C#/.NET (PLAN §8), so this is a format reference for a future DS2 profile
(Phase 11, post-v1 per locked decision "generic only") — **not** copied code.

## Container: BND4 (FromSoftware)

- `games\bnd4.pyc` — BND4 reader/builder:
  - Header struct `<4sIII` (magic `BND4`, …), `HEADER_SIZE` / `RECORD_SIZE` / `_ALIGN` constants.
  - Entry records parsed with `<IiQIIQ` / `<Q…` formats; entry **names are UTF-16LE**, 8-byte version string.
  - `read_entries` returns entry data views; `build` serializes header + records + names + data, aligned.
- `games\game_profiles.pyc` maps games to save filenames:
  `dark_souls_2 → DS2SOFS0000.sl2*` (SotFS), `DS30000.sl2`, `ER0000.sl2`, `S0000.sl2` (Sekiro),
  `AC60000.sl2`, `NR0000.sl2`, `DRAKS0005.sl2` (DSR).

## DS2/DSR SteamID patching (`games\ds2_dsr_steamid.pyc`)

Per-game dispatch first: `save_identify.identify_game` → `dark_souls_2` selects this module.
Other games have siblings following the same shape: `ds3_steamid`, `sekiro_steamid`,
`ac6_steamid`, `nightreign_steamid`, plus `generic_steamid` (raw scan inside a BND4/SL2 file:
find every plausible Steam64 value with `_STEAM64_BASE/_MAX/_HIGH` bounds via `struct.unpack_from`,
error if multiple distinct IDs and no explicit old ID given).

DS2-specific flow (function names/constants recovered from the `.pyc`):

1. **Validate magic** — file must start with `BND4` ("Not a valid BND4/SL2 file").
2. **Entries table** — `_ENTRIES_START`, `_ENTRY_STRIDE`; `_read_entry(index)` unpacks
   `(index, size, offsets)` per entry via `struct.unpack_from`.
3. **Decrypt entry payload** (`_decrypt` / `aes_cbc.decrypt`, AES-CBC via PyCryptodome `Crypto.Cipher`):
   each entry payload is `MD5 (16 bytes, _MD5_SIZE) ‖ IV (16 bytes, _IV_SIZE) ‖ AES-CBC ciphertext`,
   decrypted with a **per-game AES-128 key** from the module's `_KEYS` dict (`game_key`:
   `dark_souls_2` vs DSR). Key material lives in that dict in the user's copy — deliberately
   not reproduced here; extract/disassemble at DS2-profile implementation time.
4. **Locate owner SteamID** — `_read_owner` reads a fixed field of the decrypted owner entry:
   `_OWNER_OFFSET` / `_OWNER_LEN`, decoded **`ascii`**, validated against
   `_STEAM64_BASE … _STEAM64_MAX`. So DS2 stores the SteamID64 as a decimal ASCII string
   inside the encrypted owner entry — patching = replace those ASCII bytes (fixed length,
   same-size invariant as our SPEC FR-5).
5. **Patch** (`patch_steamid`): decrypt owner entry → splice new ASCII SteamID →
   re-encrypt (`_encrypt`, same IV layout, `hashlib` MD5 recomputed over the new plaintext
   and stored in the MD5 prefix) → reassemble file → **`atomic_write`** (temp + replace),
   consistent with SPEC §11 atomic-write rule. Reports `Old SteamID / New SteamID`;
   same-ID is a no-op error ("New SteamID is the same as the current one").

Generic path (`generic_steamid.pyc`) confirms the cross-game pattern our SPEC assumes:
source ID must be unambiguous (multiple distinct Steam64s → refuse until user specifies),
validity range-checked (`_is_valid_steam64`), output written atomically, `PatchResult`
dataclass carries `success / replacements / old / new / offsets / error`.

## What this means for our implementation (future DS2 profile)

- A DS2 profile is **not** a plain scan-and-replace: raw scanning the `.sl2` finds nothing
  (payload is AES-encrypted). It needs, in Core terms:
  1. a `bnd4` container reader (header/entry table above),
  2. an `aes-cbc` post-step type (per-game key + MD5-prefix/IV entry layout),
  3. an `offset`-style ID location *inside the decrypted owner entry*
     (`_OWNER_OFFSET`, ASCII decimal, fixed width),
  4. checksum post-step = MD5 over plaintext (already supported by SPEC §7 design),
  5. atomic write + verify by re-decrypting and re-reading the owner field.
- Exact numeric constants (`_ENTRIES_START`, `_ENTRY_STRIDE`, `_OWNER_OFFSET/_LEN`,
  `HEADER_SIZE`, entry struct fields, per-game keys) are integer constants in the `.pyc`
  bytecode — they need proper disassembly (Python 3.13 `dis`/`marshal`) rather than
  string extraction. **TODO when Phase 11 (DS2 profile) is scheduled.**
- Licence note: ER Save Manager is a third-party tool; this file records format *facts*
  for interoperability with the user's own saves (SPEC §9 scope), not copied implementation.
