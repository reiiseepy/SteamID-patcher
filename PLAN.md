# SteamID Save Patcher — Implementation Plan

> Source of truth: `SPECsteamidpatcher.md` (v1, Windows-first, offline, single-player only)
> UI direction: Tactile UI Design System — dark obsidian, tactile depth, capsule/squircle geometry, localized glow, mirror-parity light (see `tactile-ui-learning-log.md`)
> Status: **Phases 0–11 (priority set) implemented via 2×5 parallel sub-agents + parent integration. Build ✅, 234/234 tests pass ✅.**
> Real-file E2E on copies ✅: DS2 BND4 patch of the user's actual `.sl2` (owner rebind verified by independent Python decryption) and RE2 folder transfer between real accounts (SHA-256 equal).
> Bundled profiles: generic, example-game, resident-evil-2, dmc-devil-may-cry, devil-may-cry-hd-collection, house-flipper, dark-souls-2.
> Remaining: profile in-file post-steps (checksums/renames) for generic profiles, in-game load test of a DS2-patched save under the target account, Phase 12 packaging.

---

## 1. Goal (from SPEC §1, §10)

Player picks a save → app detects source SteamID → player picks/enters target Steam account → **Dry Run** shows exactly what will change → **Patch** (backup first, atomic write) → re-verifies output, auto-rollbacks on failure → report with Undo/Open folder.

CLI mirrors the same flow for scripting/testing. No network, no login, no telemetry, no editing gameplay data, no DRM/anti-cheat bypass.

---

## 2. Architecture (core ≠ UI, SPEC §8)

```
core/                 # pure, fully unit-testable, no UI imports
  steamid.py          # FR-1 parse/validate/convert all 4 formats
  scanner.py          # FR-4 find source ID across 6 encodings, return offsets
  patcher.py          # FR-5 replace at confirmed offsets + post-steps + FR-8 verify
  checksums.py        # CRC32 / MD5 / SHA-1 / SHA-256
  backup.py           # FR-6 timestamped backup + restore (never auto-delete)
  profiles.py         # FR-9 load/validate JSON profiles, flag onlineProtected
  steam_local.py      # FR-2 loginusers.vdf + userdata/ discovery (manual fallback)
cli/                  # FR-7 scan / patch / restore / id --convert
gui/                  # §10 single-screen flow, Tactile UI (see §5)
profiles/             # bundled *.json + generic scan-and-replace
tests/                # unit + fixture + e2e, per-module (SPEC §14: tests with each module)
```

Stack locked: **C# .NET + WPF** (§8) — filenames above map 1:1 to C# (`steamid.py` → `SteamId.cs`), same module boundaries. `cli/` and `gui/` both reference `core/`; GUI + CLI scaffolded together in Phase 0.

---

## 3. Phased Task Breakdown (SPEC §13 tasks 1–14, re-sequenced with gates)

Each task = code + tests in same step, run tests before moving on. No task starts until previous verifies.

### Phase 0 — Decisions & scaffolding (gate)
- [ ] Answer §8 questions (stack, first games, GUI timing, Arabic, profile sharing, theme)
- [ ] Repo skeleton per chosen stack, `.gitignore`, test runner, README stub with SPEC §9 warnings
- [ ] `strings` resource file created empty (en) — localization-ready from day 1 (SPEC §6), RTL-safe layout rules noted

**Verify:** builds/runs hello-world, test harness green.

### Phase 1 — Core: identity (SPEC Task 1, FR-1)
- SteamID module: SteamID64 ↔ AccountID (32-bit, base `76561197960265728`) ↔ SteamID3 `[U:1:N]` ↔ SteamID2 `STEAM_X:Y:Z`
- Validation: length, individual-account range, non-numeric → clear errors
- **Verify:** unit tests, known pairs round-trip (SPEC §12 #1), invalid inputs rejected

### Phase 2 — Core: scanner (Task 2, FR-4)
- Search all 6 encodings (§3): ASCII decimal, u64le, u64be, u32le/be account ID, hex string, UTF-16LE
- Return `{encoding, offsets[]}`; report false positives (SPEC §11) — never guess silently
- Profile-defined locations (`offset`/`jsonPath`/`xpath`/`regex`) take priority over scan where present
- Stream/memory-map for large files (§11)
- **Verify:** synthetic fixtures per encoding

### Phase 3 — Core: backup/restore (Task 3, FR-6)
- `<name>.bak.<yyyymmdd-hhmmss>` next to `backups/`, locked-on in UI, never auto-deleted
- **Verify:** restore = byte-identical (hash equality)

### Phase 4 — Core: patcher, no post-steps (Task 4, FR-5)
- Replace only confirmed source ID, same encoding per location; leave other SteamIDs untouched (§11)
- Fixed-width = size unchanged; variable-width text = rebuild length prefixes per profile
- Write to temp file → atomic move; handle locked/read-only/non-ASCII paths with clear errors, no partial writes
- Folder-of-files: patch each, roll back all on any failure
- **Verify:** fixtures, size unchanged for fixed-width

### Phase 5 — Core: checksums + post-steps (Tasks 5, 7)
- Checksum post-step: algo + range (e.g. `[4,-16]`) + store location, per profile
- `renameFile` / `renameFolder` with `{source_steamid64}` / `{target_steamid64}` templates (e.g. `userdata/<id>/`)
- `recompress` only where profile defines it; encrypted/unknown = `"supported": false` + note, no attempt
- **Verify:** known test vectors; rename fixtures

### Phase 6 — Core: profiles (Task 6, FR-9/FR-10)
- Loader/validator for SPEC §7 JSON; unknown fields/types rejected with messages
- `onlineProtected` flag → warn + refuse by default (SPEC §9, §12)
- Ship: `generic` scan-and-replace profile + example-game profile
- **Verify:** valid/invalid profile fixtures

### Phase 7 — Core: verification & rollback (Task 8, FR-8)
- Re-open output: source gone, target present expected count, checksums validate, JSON/XML parses
- Failure → auto-restore original + report
- **Verify:** induced failure restores original; dry-run hash-identical (§12)

### Phase 8 — CLI (Task 9)
```
steamid-patch scan    --file save.sav
steamid-patch patch   --file save.sav --to 76561198099999999 --profile example-game [--dry-run] [--overwrite]
steamid-patch restore --file save.sav
steamid-patch id      --convert "[U:1:52079950]"
```
Exit codes + machine-readable errors for scripting.
- **Verify:** e2e CLI incl. dry-run changes nothing on disk

### Phase 9 — Local Steam + save discovery (Tasks 10, 11; FR-2, FR-3)
- Registry → Steam path → `config/loginusers.vdf` (persona + SteamID64) + `userdata/` folder names
- Per-profile save locations: `%APPDATA%`, `Documents`, Steam `userdata`, game folder; token expansion `{steamid64}` etc.
- Graceful fallback to manual entry everywhere
- **Verify:** VDF fixtures, temp-dir fixtures, paths with spaces/non-ASCII

### Phase 10 — GUI (Task 12) — see §5
- Single-screen §10 flow on the tested core (no logic duplicated from CLI)
- **Verify:** manual walkthrough + screenshot check vs Tactile tokens

### Phase 11 — Bundled real-game profiles (Task 13) — DEFERRED post-v1 (§8-Q3: generic only)


- Research per game: ID location/encoding, checksum, compression/encryption — documented in profile `notes`
- **Verify:** patched save actually loads in-game (SPEC §12 last item) — cannot be faked by fixtures

### Phase 12 — Packaging & docs (Task 14)
- Single portable exe, no installer; README with §9 ethics/ban warnings, Steam Cloud warning (close Steam / disable cloud for the game before launching — FR-10)
- **Verify:** clean-machine run, offline (no network calls — §6)

---

## 4. Safety invariants (non-negotiable, SPEC §6/§14)
1. Backup before **every** write; overwrite-original is explicit opt-in; backup toggle locked on.
2. Dry-run writes nothing. Verification failure = automatic rollback.
3. `onlineProtected` profiles refused by default; override requires explicit acknowledgement showing ban-risk warning.
4. Source = target → no-op message. Source not found → say so, allow manual entry, never guess.
5. Unsupported/encrypted → report "unsupported", make no changes.

---

## 5. GUI Plan — Tactile UI applied (SPEC §10 flow)

Single window, top-to-bottom flow, **dark obsidian only** (locked §8-Q6) — Tactile tokens translated to WPF styles/resources:

| Step | Tactile pattern |
|---|---|
| Header | Obsidian canvas `#0A0E15`, rim highlight `inset 0 1px 0 rgba(255,255,255,0.08)`, app title + Steam Cloud warning chip |
| 1 Game | Capsule dropdown (pill, `border-dark`), profiles from Phase 6; `onlineProtected` → coral warning banner + Patch disabled until override |
| 2 Save | Browse button (pill) + auto-detected candidates list; recessed well (`surface-light-2`/`#151518`) |
| 3 Source ID | Read-only pill chip auto-filled by scanner with encoding/count; editable |
| 4 Target ID | Dropdown of local accounts (persona + SteamID64) or manual entry, any of 4 formats; format hint + inline validation |
| 5 Options | 3D segmented-style toggles: Backup 🔒 locked on, Overwrite original, Dry run |
| 6 Patch | Primary CTA violet-indigo gradient with localized glow (`#6366F1→#8B5CF6`, `0 0 20px` bloom — confined to button); disabled until valid |
| Report | Card panel (16–20px squircle): matches changed per encoding/offset, checksum recomputed, renames, backup path, output path; **Undo** + **Open folder** pill buttons |

Tokens (§4 of skill): `--bg-obsidian #0A0E15`, `--surface-dark-1/2/3 #151518/#1D1F21/#242526`, `--border-dark rgba(255,255,255,0.08)`, radii pill/16px/20px, `--shadow-popover-dark`, `--shadow-pill-3d`. Accent coral `#FF4D6D` only for warnings/destructive, emerald `#10B981` only for verified-success.

Accessibility (skill §7): ≥4.5:1 body text, `:focus-visible` rings in accent color, `aria-label`/tooltips on icon-only controls, `Esc` closes popovers/dialogs and restores focus, keyboard-only completion of whole flow.

> Note: Tactile tokens are CSS-native. In Python/Qt or C#/WPF they translate to stylesheets/XAML with the same values (hex, radii, shadow equivalents); exact multi-layer shadows + backdrop blur are approximated — to confirm acceptable in Phase 10 check.

---

## 6. Testing Strategy (SPEC §12 mapped)
- **Unit:** SteamID pairs/invalid, checksums vs test vectors, profile validator
- **Fixtures (synthetic files generated in tests):** each encoding found & patched, dry-run hash-identical, backup/restore hash-equal, induced verify-failure rollback, non-ASCII/space paths, folder rollback
- **E2E CLI:** scan→patch→restore on temp dirs
- **Manual:** GUI walkthrough; real-game load test per bundled profile (Phase 11 gate)
- Performance check: <50 MB save patched <2 s (§6)

---

## 7. Risks & mitigations
| Risk | Mitigation |
|---|---|
| False-positive byte matches in binary scan | Show count/offsets, require confirm, prefer profile offsets (§11) |
| Steam Cloud overwrites patched save | FR-10 warning in GUI + README; recommend closing Steam (Phase 10/12) |
| Unknown checksum/compression per game | Profile marks unsupported; generic profile only replaces ID, says so honestly |
| PyInstaller AV false positives (if Python) | Signed/noted in README; fallback = C# stack (decision §8-Q1) |
| Feature creep into DRM/gameplay editing | SPEC §14 NEVER list enforced per-task; scope check at each phase gate |

---

## 8. Decisions — LOCKED (SPEC §15 + §14 ASK FIRST) ✅

| # | Question | Decision | Consequence for plan |
|---|---|---|---|
| 1 | Tech stack | **C# .NET + WPF** | `core/` = .NET class library, `cli/` + `gui/` = two executables sharing core; xUnit tests; `System.Text.Json` for profiles; single self-contained Windows exe (SPEC §6). Python filenames in §2 map 1:1 to C# (`steamid.py` → `SteamId.cs`, etc.) |
| 2 | v1 order | **GUI + CLI together** | Shell (WPF window + CLI parser) scaffolded in Phase 0; each core phase wires into both front-ends immediately instead of CLI-first-then-GUI. Core still built/tested module-by-module first within each phase |
| 3 | First bundled games | **Generic only for v1** | Ship `generic` scan-and-replace profile + `example-game`; no per-game research or sample saves needed. Real-game profiles = post-v1 (Phase 11 deferred) |
| 4 | Arabic UI | **Externalized only** | English UI in v1; **all** strings in one resource file from day 1, RTL-safe layout (no hardcoded left/right positioning); Arabic = drop-in resource later, zero code change. Non-ASCII paths still supported (§11) |
| 5 | Profile sharing | **Local JSON only** | Bundled profiles in `profiles/`; users drop new JSON in without recompiling. No network, no repo, no import/export UI in v1 |
| 6 | GUI theme | **Dark obsidian only** | Single Tactile dark theme: canvas `#0A0E15`, surfaces `#151518/#1D1F21/#242526`, rim highlights, localized violet glow on primary CTA. No light theme / toggle in v1 |

*Implementation (Phase 0) starts on user's go-ahead. Any change to the above = ASK FIRST per SPEC §14.*
