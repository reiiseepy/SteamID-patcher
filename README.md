# SteamID Save Patcher

Rebinds a game save from one Steam account to another, so it loads under the new account. Works for your own single-player saves — always with a backup first, and a preview (dry run) before anything changes.

## Download (portable build)

Grab `SteamIdPatcher-win-x64.zip` from the [latest release](https://github.com/reiiseepy/SteamID-patcher/releases) (or the repo’s workflow artifacts). The exes are **self-contained (win-x64)** — no .NET installation needed on the target PC. **Extract the whole zip first** and keep the `profiles\` folder next to `SteamIdPatcher.Gui.exe` / `SteamIdPatcher.Cli.exe`; don’t run it straight from inside the zip. The exe is unsigned, so Windows SmartScreen may warn on first launch — choose *More info → Run anyway* if you trust the source.

## Before you start

- **Your own saves only**, for single-player/offline play. Don't use it on games with anti-cheat or online progression — modified saves there can get accounts banned. Profiles for such games are refused by default.
- **Close Steam before launching a patched save** (or disable Steam Cloud sync for that game). Otherwise Steam Cloud may silently overwrite the patched save with the cloud copy.
- A **backup is always created** before any change. You can undo with the **Undo** button / `restore` command.

## Using the app (GUI)

1. **Game** — pick your game profile (or *Generic / other game* for any other save).
2. **Save file** — click **Browse** and choose the save, or click **Auto-detect** to find saves for the selected game.
3. **Source SteamID** — filled in automatically when possible; correct it by typing if needed. Any format works: `76561198…`, `[U:1:…]`, `STEAM_0:…`, or a bare account ID.
4. **Target SteamID** — pick one of your local Steam accounts from the dropdown in the Target card, or type an ID in any format.
5. **Dry run** — leave **Dry run** on and click **Patch** to preview exactly what would change. Nothing is written.
6. **Patch** — turn Dry run off and click **Patch**. The report shows what changed and where the backup/output are.
7. **Update** — installs the patched file over the real save in its game folder. Your previous save is first copied to `backup\<game name>\` next to the save. (For Dark Souls II and folder-transfer games the patched file is already written to the right place, so Update will tell you it’s already installed.)
8. **Undo** — restores the most recent backup if the game rejects the save.

The window can be moved by dragging anywhere on the panel that isn't a button/field, resized from its edges/corners, maximized with the ▢ button (or double-click the header), and closed with ✕.

## Using the CLI

```
steamid-patch scan    --file save.sav --id 76561198012345678
steamid-patch patch   --file save.sav --to 76561198099999999 --profile dark-souls-2 [--dry-run]
steamid-patch install --patched save.patched.sav --save save.sav --game "Dark Souls II"
steamid-patch restore --file save.sav
steamid-patch id      --convert "[U:1:52079950]"
```

Options: `--from <id>` sets the source ID manually, `--overwrite` replaces existing destination files (still backed up first), `--output-dir <path>` is required for House Flipper copies. Exit codes: `0` success, `1` usage error, `2` operation failed.

## Game profiles

| Game | How rebinding works |
|---|---|
| Generic / other game | Finds the SteamID inside the file (any encoding) and replaces it |
| Dark Souls II | Decrypts the save’s owner entry, swaps the bound SteamID, re-encrypts; writes under the target account’s folder |
| Resident Evil 2 | Transfers the save into the target account’s Steam folder |
| DmC: Devil May Cry | Transfers the save into the target account’s Steam folder |
| Devil May Cry HD Collection | Transfers `dmc1/dmc2/dmc3.sav` into the target account’s Steam folder |
| House Flipper | No SteamID is bound in the save — copies it to the folder you choose |

Profiles are plain JSON files in the `profiles\` folder next to the exe — drop a new one in and it appears in the Game dropdown, no recompiling.

## Troubleshooting

- **Patch button stays grey** — a save file must be selected and exist, both IDs must be valid, and they must be different.
- **“Source SteamID not found”** — for encrypted games (like Dark Souls II) always select the game profile; the generic scan can’t see inside encrypted saves.
- **“Destination already exists”** — tick **Overwrite original** (CLI: `--overwrite`); the existing file is backed up first.
- **Save file is locked / write fails** — close the game (and Steam), then try again.
- **Game still won’t load the save** — click **Undo** to restore the original, and check the game is logged into the target account with Steam Cloud disabled for that game.
- **“Already installed” on Update** — the patched file is already at its game location (in-place patch, Dark Souls II, or folder transfer); nothing more to do.

## Running from source

Requires the .NET 10 SDK on Windows:

```
dotnet build SteamIdPatcher.sln
dotnet test SteamIdPatcher.sln
```
