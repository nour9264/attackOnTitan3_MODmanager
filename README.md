# AOT3 Mod Manager

A mod manager for **Attack on Titan 3 (A.O.T. 3)** on PC: install mods from their downloads, tick them, Apply, and get the
original game back byte for byte with Restore Vanilla. C# / .NET 10 / WPF. Player instructions: [packaging/README.txt](packaging/README.txt).
How each mod on Nexus is handled: [docs/NEXUS_MODS.md](docs/NEXUS_MODS.md).

**Download:** the zip under [Releases](../../releases). Extract it into the game folder (the one with AOT3.exe) and run
`MOD MANAGER\AOT3ModManager.exe`. Nothing else to install.

## Features

- **Install** a mod from its .zip / .rar / .7z (drag it onto the window). The manager works out where every file goes,
  also for downloads with an extra folder or "V1"/"V2" variants (Choose Variant...).
- **Tick, order, Apply.** The mod at the top wins when two mods change the same file; conflicts are shown per mod.
- **Restore Vanilla** takes every mod out and moves the original files back. **Verify Game** checks it.
- **Mod settings** (gear button next to a mod): its .ini settings with a control and an explanation each (on/off,
  sliders with ranges, F1-F12 keys), Defaults and Apply. Written into the mod's own file, comments and order kept.
  Described for Titan Shift and No-Intro; any other mod's .ini shows with the comments its author wrote.
  A mod can ask for dropdowns in its own .ini, in a comment line right above the key:
  `; choices: Eren | Mikasa | Armin`, `; choices: On = 1 | Off = 0` (label = value written), and a second dropdown
  that follows another key: `; choices when Character = Eren: Long hair = 1 | Short hair = 2`.
- **dinput8.dll mods together** through the AOT3 Mod Loader (see below). A lamp under the title shows its state.
- **Nexus**: real names, authors and descriptions, Check Updates (per downloaded file, not per page version), update
  in place (keeps the mod's place and tick), warnings for missing requirements (AI Companions needs Mod Loader and
  Menu Creation). Only mod numbers are sent to the public API, no account or key.
- Mods that bring their own installer or patcher are listed but never copied into the game.
- Light / Dark / System theme; stay open, minimize or close after Apply & Launch.

## Build

Needs only the **.NET 10 SDK (x64)**: https://dotnet.microsoft.com/download (no Visual Studio).

```
build.cmd
```

1. Runs the tests (`tests/AOT3ModManager.Tests`). If one fails, nothing is built.
2. Publishes `publish\AOT3ModManager.exe`: self-contained (the .NET runtime is inside, players install nothing), not
   compressed, with the five WPF native DLLs next to it.
3. Packs `dist\AOT3ModManager.zip`, the release: a `MOD MANAGER` folder with the exe, those DLLs and `packaging\README.txt`.
   Players extract it into the game folder.

`build.cmd "<folder>"` also copies the exe and DLLs to that folder.

## Layout

```
src/AOT3ModManager.Core/   all logic, no UI (net10.0)
    ModMapper.cs           where each file of a download goes in the game
    Mods.cs                mod folders, install, update in place, variants
    Deployer.cs            apply / remove with backups, journal and crash recovery
    State.cs               manifest, journal, baseline
    VanillaVerifier.cs     Verify Game (with a fingerprint cache and the player's own DLC files)
    Data/game-files.txt    size and MD5 of the original game files (Verify Game)
    Hotkeys.cs             every key of the mods, from hotkeys.json, .ini files and mod pages (Keys tab)
    Liberio.cs             finds Project Liberio through its own settings (Liberio Mode, Apply & Launch Liberio)
    Presets.cs             named setups of the mods list
    AsiLoaders.cs          the ASI loaders mods bring along, under any name (left out next to the Mod Loader)
    FileModsOrder.cs       filemods.txt: the manager's lines, with the lines of other mods kept
    CrashReports.cs        Liberio's crash records and the Mod Loader's minidumps
    LaunchProblem.cs       antivirus blocks in plain words;  Rtss.cs  RivaTuner next to Liberio
    ModConfig.cs           mods' .ini settings files: finding them, editing them in place
    KnownMods.cs           what mod pages say (notes, requirements, described settings)
    NexusClient.cs         names, versions, requirements from the public Nexus API
    ModLoaderStatus.cs     reads the AOT3 Mod Loader's status file
src/AOT3ModManager/        the WPF window (MainWindow, ModSettingsWindow, Themes/)
tests/AOT3ModManager.Tests console test runner (no NuGet test framework)
packaging/                 files that go into the release zip next to the exe
```

At run time, beside the exe:

```
MOD MANAGER\
    settings.json, mods.json
    mods\<mod>\            mod.json, files\<game path>, docs\, variants\, tool\, unmapped\
    _system\Mod Loader\    the AOT3 Mod Loader, once the player installs it (not in the mods list)
    _state\                manifest.json, journal.log, baseline.json, backup\, log.txt
```

## How the game stays safe

- No original file is ever overwritten or deleted: it is **moved** into `_state\backup` (instant on the same drive) and
  moved back when the mod is removed.
- Every step is appended to `journal.log` before it happens. After a crash, the next start finishes or undoes the step.
  The tests crash the deployer at every point and check the game comes back byte for byte.
- A file changed outside the manager (game update, manual copy) is never touched without the player's say-so.
- **Verify Game** compares all game data files with the built-in list in `Data/game-files.txt` and every original the
  manager ever moved (the game exe and Steam API files are not in the list: they differ between copies; Steam's own
  "Verify integrity" covers them), and lists leftovers of mods. `_state\hash-cache.json` keeps the fingerprints, so only
  the first check reads the whole game; DLC files the player added are remembered in `_state\known-files.json`.

## dinput8.dll mods and the AOT3 Mod Loader

The game loads one `dinput8.dll`, and many mods ship one. With the AOT3 Mod Loader (Nexus mod #13, by AlystriaAI, **not
included**: players download it from its page and the manager installs it from their Downloads folder) the manager puts
the loader in as `dinput8.dll` and every other mod's `dinput8.dll` as `<mod>.asi` beside `AOT3.exe`; the loader runs
them all. The loader is kept inside the manager (`_system\`), not in the mods list, and goes into the game with every
Apply that has mods. Tested in game: Mod Loader 1.0.5 + Titan Shift 1.1.2 + Combat Uniform + Stutter Reduction + No-Intro,
all loaded, 0 failed.

## Virus scan

Release 0.8.0 (`AOT3ModManager.zip`, SHA-256 `92b4803b83c433b80fb3ded59b95f7c502f382712d22425024c4d0aa4eb3c9c4`):
[VirusTotal, 0 of 54](https://www.virustotal.com/gui/file/92b4803b83c433b80fb3ded59b95f7c502f382712d22425024c4d0aa4eb3c9c4).
