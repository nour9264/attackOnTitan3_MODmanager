# AOT3 Mod Manager

A mod manager for **Attack on Titan 3 (A.O.T. 3)** on PC: install mods from their downloads, tick them, Apply, and get the
original game back byte for byte with Restore Vanilla. C# / .NET 10 / WPF. Player instructions: [packaging/README.txt](packaging/README.txt).
How each mod on Nexus is handled: [docs/NEXUS_MODS.md](docs/NEXUS_MODS.md).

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
    VanillaVerifier.cs     Verify Vanilla and Full Verify
    Data/game-files.txt    size and MD5 of the original game files (Full Verify)
    NexusClient.cs         names, versions, requirements from the public Nexus API
    ModLoaderStatus.cs     reads the AOT3 Mod Loader's status file
src/AOT3ModManager/        the WPF window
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
- **Verify Vanilla** re-hashes every original the manager ever moved. **Full Verify** compares all game data files with
  the built-in list in `Data/game-files.txt` (the game exe and Steam API files are not in it: they differ between copies;
  Steam's own "Verify integrity" covers them) and lists leftovers of mods.

## dinput8.dll mods and the AOT3 Mod Loader

The game loads one `dinput8.dll`, and many mods ship one. With the AOT3 Mod Loader (Nexus mod #13, by AlystriaAI, **not
included**: players download it from its page and the manager installs it from their Downloads folder) the manager puts
the loader in as `dinput8.dll` and every other mod's `dinput8.dll` as `<mod>.asi` beside `AOT3.exe`; the loader runs
them all.
