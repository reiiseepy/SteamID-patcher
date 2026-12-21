# SteamID Save Patcher

A small, offline Windows desktop tool that takes a game save made under one Steam account and patches it so it loads under a different Steam account. It finds the embedded SteamID (in any of the forms a save may store it), replaces it with the target account's SteamID, and fixes anything that depends on it (checksums, folders named after the account ID). A backup is always made first, and a verification failure rolls everything back.

This is meant for regular players moving or sharing **their own single-player saves** — it removes the hex-editor-and-pray step that people currently do by hand.

No network, no login, no telemetry, no installer: the GUI and CLI are portable executables that talk only to local files.

## Warnings — read before use

- **Single-player / offline saves of your own only.** This tool exists so players can move their own saves between their own (or a friend's) accounts for single-player or offline play.
- **Ban risk on protected games.** The tool must not be used to bypass game ownership checks, DRM, or anti-cheat. Profiles for games with anti-cheat (EasyAntiCheat, BattlEye, etc.) or server-authoritative progression are flagged `onlineProtected` and **refused by default** — using modified saves in those games can get accounts banned. The CLI only proceeds with an explicit `--force-online` override, which prints a warning.
- **No DRM bypass.** This tool does not include features to bypass game ownership checks, DRM, or anti-cheat, and it does not edit gameplay data (items, stats, progress) — only identity (SteamID) fields.
- **Steam Cloud can undo your patch.** Steam Cloud may overwrite the patched save with the cloud copy. Before launching a patched save, **close Steam, or disable cloud sync for that game**, otherwise Steam Cloud can silently revert your patched file.

## Quick start (GUI)

1. (Recommended) Close Steam or disable Steam Cloud for the game — see warning above.
2. Pick a game profile (or "Generic / other game"), then **Browse** to your save file. The source SteamID is auto-detected and shown (editable if wrong).
3. Pick the target account from the dropdown of local Steam accounts, or type a SteamID in any format (`76561198…`, `[U:1:…]`, `STEAM_0:…`, or a bare account ID).
4. Leave **Dry run** on and click **Patch** to preview exactly what would change — nothing is written.
5. Turn Dry run off and click **Patch**. A timestamped backup is always created first (the checkbox is locked on), and overwrite-in-place is opt-in.
6. If the game still refuses the save, click **Undo** to restore the backup.

## CLI examples

```
steamid-patch scan    --file save.sav
steamid-patch patch   --file save.sav --to 76561198099999999 --profile example-game [--dry-run] [--overwrite]
steamid-patch restore --file save.sav
steamid-patch id      --convert "[U:1:52079950]"
```

Useful extras:

```
steamid-patch patch --file save.sav --to [U:1:52079950] --from 76561198012345678   (skip auto-detect)
steamid-patch patch --file save.sav --to 76561198099999999 --force-online           (override an onlineProtected refusal)
```

Folder-transfer profiles (save bound by its folder path, not by bytes inside the file):

```
steamid-patch patch --file "...\userdata\111\883710\remote\win64_save\data001Slot.bin" --profile resident-evil-2 --to <target> [--dry-run]
steamid-patch patch --file "...\Profiles\<profile>.json" --profile house-flipper --to <target> --output-dir "...\Profiles"
```

Exit codes: `0` success, `1` usage error, `2` patch/scan failure (clear message on stderr) — safe to script against.

## Game profiles

Profiles are plain JSON files in a `profiles/` folder (next to the executable, or `./profiles` when running from a dev tree). Drop a new `*.json` file in and it appears in the GUI — no recompiling, no network, no repository. Bundled profiles: `generic` (scan-and-replace) and `example-game`, plus real-game profiles `resident-evil-2`, `dmc-devil-may-cry`, `devil-may-cry-hd-collection` and `house-flipper`, and `dark-souls-2` (encrypted BND4 — see Rebind modes below). Adding real per-game profiles is data-only work.

## Rebind modes

Some games store the SteamID *inside* the save file; others only bind a save to an account by the folder it lives in (`userdata/<accountid>/<appid>/remote/…`). Each profile declares which applies via its `binding` field (default `file`):

| Binding | How rebinding works |
|---|---|
| `file` | The SteamID inside the file is scanned and replaced (`Patcher.PatchFile`). |
| `folder` | The file is transferred unchanged to the same path under the target account's folder (`FolderTransfer.TransferFile`). Source may be auto-detected from the account folder segment in the path. |
| `fileAndFolder` | File patched as `file` above; the folder part is **pending** in this build (noted in the report). |
| `none` | No bound SteamID (shared location, e.g. House Flipper profiles). CLI copies the file as-is to `--output-dir <path>` (required); GUI reports the shared-location explanation when no account segment matches. |
| `encryptedBnd4` | Dark Souls II: the save is an encrypted BND4 container whose owner entry (decrypted) holds the SteamID64 as 16-char hex. The CLI/GUI decrypt entry 0, replace the hex owner field, re-encrypt with the same IV (MD5 over IV‖ciphertext recomputed), and write the file under the target SteamID64-hex folder; the written file is re-read and its owner ID re-detected for verification. |

## Building

Requires the .NET 10 SDK on Windows.

```
dotnet build SteamIdPatcher.sln
dotnet test  SteamIdPatcher.sln
```

Projects:

| Project | What |
|---|---|
| `src/SteamIdPatcher.Core` | Pure logic: SteamID parsing, scanner, patcher, checksums, backups, profiles, local Steam discovery |
| `src/SteamIdPatcher.Gui` | WPF GUI (dark obsidian Tactile theme) |
| `src/SteamIdPatcher.Cli` | Command-line front end (same Core, no extra dependencies) |
| `tests/SteamIdPatcher.Tests` | xUnit tests against Core |

## Localization & layout

All GUI strings are externalized to `src/SteamIdPatcher.Gui/Strings/Strings.resx` (English in v1) and accessed through the hand-written `Strings.Designer.cs`; there is no hardcoded UI text in the XAML or code-behind. Adding a language later means adding a `Strings.<culture>.resx` file — zero code change. Layout avoids hard-coded left/right positioning and relies on WPF `FlowDirection`, so an RTL (e.g. Arabic) resource can reuse the same layout.

## Privacy

Fully offline: no network calls, no telemetry, no Steam login, no credential handling. Local Steam account discovery only reads files on your own machine (`loginusers.vdf`, `userdata/`) and falls back to manual entry if Steam is absent.

## Build notes

- **Core target framework:** `SteamIdPatcher.Core` targets `net10.0-windows` (retargeted at integration) because `SteamLocal.cs` uses `Microsoft.Win32` registry APIs. Solution builds clean and all tests pass on .NET SDK 10.0.405.
- **Core contracts (verified against the implemented Core signatures):** CLI/GUI call `Patcher.PatchFile(filePath, source, target, dryRun, overwriteInPlace, createBackup)` positionally; `Backup.GetLatestBackup(file) -> string?` and `Backup.Restore(backupPath, originalPath)` (note the order); `ProfileLoader.Load(path)`, `Validate(profile) -> IReadOnlyList<string>` (errors, does not throw), `IsRefusedByDefault(profile) -> bool`; `SteamId.TryParse(text, out id, out error)` (3 args) with `Value64`/`AccountId` and `ToSteamId3String()`/`ToSteamId2String()`/`ToDecimalString()`; `Scanner.Scan(ReadOnlySpan<byte>, SteamId)` returning matches with `Encoding`/`Offset`/`Length`; `SteamLocal.DiscoverAccounts()` returning `LocalAccount(PersonaName, SteamId)`. `--profile` in the CLI validates/refusal-checks the profile, then routes on its `binding`: `folder` transfers via `FolderTransfer.TransferFile`, `none` copies as-is to `--output-dir`, `encryptedBnd4` (Dark Souls II) decrypts entry 0, replaces the hex owner field, re-encrypts and writes under the target SteamID-hex folder, and `file`/`fileAndFolder` patch via the generic scan path (for `fileAndFolder` the folder part is pending, as noted in the report). A separate `install` command (GUI: Update) swaps a patched output over the real save after backing the old save up to `backup\<game name>\`. Profile post-steps such as in-file checksums/renames are still not applied by the generic CLI path yet.
- **Package versions** in `tests/SteamIdPatcher.Tests.csproj` are standard xUnit versions; adjust after the first restore if the feed/SDK requires it.
