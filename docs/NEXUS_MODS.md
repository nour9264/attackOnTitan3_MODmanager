# AOT3 mods on Nexus and how the manager handles them

Surveyed 2026-12-12 from every mod page and its "Preview file contents" (25 mods).
Root = the folder with `AOT3.exe`.

| id | Mod | What it ships | Where it goes | Manager |
|---|---|---|---|---|
| 1 | DEMO Playable Levi | `.bat` + `.ps1` + C# patcher | demo only: rebuilds `fdata_trial` rdb/rdx | installer (not managed) |
| 2 | DEMO CAC Preset Tool | save-editor `.exe` | saves in `%LOCALAPPDATA%` | installer/tool |
| 3 | Ultrawide Gameplay Patch | `.cmd` + `.ps1` | patches `AOT3.exe` | installer |
| 4 | No-Intro | `version.dll` + `scripts/*.asi,.ini` | root + `scripts\` | files; `version.dll` skipped when Mod Loader is on |
| 5 | THAIMOD | `asset\...` (root.rdb/rdx, itIT fdata, lang, new fdata, `z_thai.arc`) + `dinput8.dll` | full game paths | files (originals backed up); dinput8 -> `plugins\` with Mod Loader |
| 6 | PT-BR (NotByMe8) | `Instalar.cmd` + `.ps1` + patch data | patches `data1.arc`/`data4.arc` | installer |
| 7 | PT-BR (RNR) | installer `.exe` or `.bat` + HDiffPatch | patches fdata/lang/arc/webm | installer |
| 9 | Infinite ODM Gas | `.cmd` + `.ps1` | patches `AOT3.exe` | installer |
| 10 | More hair colors | editor `.exe` | save + an archive | installer/tool |
| 13 | **Mod Loader** | `dinput8.dll`, `plugins\aot3_*.dll`, `aot3mods\...` (~3,800 files, Python runtime) | root | files; detected as the loader (`aot3mods/mods/aot3-modloader` or `plugins/aot3_hook.dll`) |
| 14 | Menu Creation | `aot3mods\mods\...` | root | files (needs 13) |
| 15 | AI Companions (+ optional packs) | `plugins\aot3_ai.dll`, `aot3mods\...` | root | files (needs 13, 14); shared files between packs handled as conflicts that resolve when one is unticked |
| 16 | Anime Names | `data4.arc`, `z_AnimeNames.arc` at archive root | `asset\archive\` | files (new `.arc` -> `asset/archive`) |
| 17 | Stutter Reduction | `dinput8.dll` | root | files |
| 21, 22, 34 | Opening replacements | `PM99_99.webm` (in `Mod/` or at root) | `asset\mr\` | files; conflict with each other |
| 23 | 32:9 (ReShade) | `Install.cmd` + `.ps1` + `mod\dxgi.dll ...` | installer decides | installer |
| 24 | Titan Shift | `dinput8.dll` + `TitanShift\` (or `plugins\TitanShift.asi` variant for Mod Loader) | root | files |
| 25 | Shoukei to Shikabane no Michi | `0xd44aa40a.file`, `PM99_99 _V1.webm`, `PM99_99 _V2.webm` at root | `asset\fdata\release\data\0a\`, `asset\mr\PM99_99.webm` | files; V1/V2 are variants (Choose Variant...) |
| 26 | Combat Uniform Early Unlock | `dinput8.dll` + `source\*.c` | root | files; warns before removal (back to Scout uniform) |
| 31, 32, 33 | OST video replacements | one `PM05_0x.webm` in `mod/` | `asset\mr\` | files |
| 35 | Skill Capacity +500 | `.bps` patch | `asset\archive\data0.arc` | installer |

## Rules that came out of this
- **dinput8.dll**: 5 mods ship one at root. Only one can be there. With the Mod Loader ticked, every other mod's (normal) `dinput8.dll` is placed as `<mod id>.asi` beside `AOT3.exe`. The loader reads `*.asi` in the game folder and decides a file's kind from its exports (`DirectInput8Create` -> foreign proxy, run early in its DllMain), and beside the exe the DLL keeps the game folder as its home (its README's fix for "self-homing" mods). So several dinput8 mods work together and nobody needs the "for Mod Loader" downloads. Verified against the real Mod Loader 1.0.5 + Titan Shift + Stutter Reduction + Combat Uniform files (placement and clean removal; not yet in game).
- **Requirements** come from Nexus (`modRequirements`), with a built-in fallback (14 -> 13, 15 -> 13 + 14).
- **Mod Loader status**: `aot3_modloader.status.json` (`plugins[]`: `file` relative to the game folder, `kind`, `state` loaded/failed/skipped/off, Windows `error`) is matched to mods through the manifest.
- **Python caches** (`__pycache__\*.pyc`) are removed with their mod; **player_editable** files (from a part's `files.json`) are copied, not hard-linked, and the player's edits are kept while the mod stays on.
- **`aot3mods\`** is a root folder like `plugins\`/`scripts\` (Menu Creation ships only `aot3mods\...`).
- **version.dll** (an ASI loader) next to the Mod Loader loads every `.asi` twice, so it is skipped.
- **Installer/patcher mods** (`.cmd`, `.bat`, `.ps1`, `.exe`, `.bps`, `.hdiff` outside `plugins\`, `scripts\`, `aot3mods\`, `source\`) are kept in `mods\<id>\tool\` and never deployed.
- **New files** with one home: `.arc` -> `asset/archive`, `.webm` -> `asset/mr`, `.fdata` -> `asset/fdata/release`, `0x??????XX.file` -> `asset/fdata/release/data/XX/`.
- **Variant tags** (`_V1`, ` (V2)`, `-v2`) are stripped to find the game file; the other versions are kept in `variants\`.
- Mods write their own files at runtime (Mod Loader logs/ini next to `AOT3.exe`, `TitanShift\TitanShift.ini`): left alone and reported when the mod is removed.
