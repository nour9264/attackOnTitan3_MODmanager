AOT3 Mod Manager
================

A mod manager for Attack on Titan 3 (A.O.T. 3) on PC. Tick mods on/off, press Apply,
and untick everything (or press Restore Vanilla) to get the original game back, byte for byte.

INSTALL
-------
1. Extract this zip into your game folder (the folder that has AOT3.exe).
   You should end up with:   <game folder>\MOD MANAGER\AOT3ModManager.exe
2. Run AOT3ModManager.exe. It finds the game by itself. Nothing else to install.

USE
---
- Install Mod... (or drag & drop) the .zip / .rar / .7z you downloaded from Nexus.
  The manager works out where every file goes.
- Tick the mods you want. The mod at the TOP of the list wins when two mods change the same file
  (use Move Up / Move Down).
- Apply (or Apply & Launch). Close the game first.
- Restore Vanilla takes every mod out and puts all original files back.
- Verify Game compares every game data file with the original sizes and fingerprints built into the
  manager and lists mod code left in the game. The first check reads the whole game (10-30 minutes),
  later ones only re-read files that changed. Logs and settings mods wrote are listed but harmless.
  DLC or language files you added yourself are asked about once and then checked like the rest.
  Steam users also get a "Verify with Steam" button.
- Apply & Launch Liberio shows when Project Liberio is installed: Liberio Mode on, Apply, start Liberio.

HOW IT KEEPS THE GAME SAFE
--------------------------
- Original files are never overwritten or deleted: they are moved into MOD MANAGER\_state\backup
  and moved back when you remove the mod.
- Every step is written to a journal first. If the PC crashes or the manager is closed in the
  middle of Apply, the next start finishes or undoes that step.
- A game file changed by something else (game update, manual copy) is never touched without asking.
- Keep the MOD MANAGER folder inside the game folder (same drive): backups are then instant.

NEXUS INFO
----------
For mods downloaded from Nexus, the manager asks Nexus Mods' public API (api.nexusmods.com) for the
mod's real name, author, summary and newest file version, and shows "Update on Nexus" when there is a
newer version of the file you have. Only the mod numbers are sent; no account or API key is used.
Without internet the mods keep the names from their file names. Edit Info... lets you rename any mod.

Check Updates asks Nexus for newer versions of all your mods. To update one: press Update (it opens the
mod's Files page), download the new file, and drop it on the manager. It replaces the old version and
keeps its place in the list and its tick. Press Apply to put the new version in the game.

Settings > After launching the game: stay open, minimize, or close the manager after Apply & Launch.

MOD LOADER
----------
Without the AOT3 Mod Loader (Nexus mod #13) only one dinput8.dll mod can be on at a time (the top one).
The manager builds the Mod Loader in: on first start it offers to install it (download it from its
Nexus page; the manager finds the zip in your Downloads folder). It then lives in MOD MANAGER\_system,
is not in the mods list, and goes into the game with every Apply that has mods. The lamp under the
title shows its state (grey not installed, amber turned off / press Apply, green active).
Use the NORMAL download of a dinput8.dll mod: the manager places its dinput8.dll as
"<mod name>.asi" next to AOT3.exe and the Mod Loader runs it, so Titan Shift, Stutter Reduction,
Combat Uniform and others work together. A second ASI loader (version.dll) is skipped so .asi mods
do not load twice. The Mod Loader tab: turn it off, update it, or remove it.
- File mods (Mod Loader 1.0.25): movies, texts and other asset files of your mods go to
  aot3mods\files\<mod> and the Mod Loader serves them while the game runs, so the game's own files
  are never moved. The manager writes aot3mods\files\filemods.txt in its own order (top wins).
  Turn it off on the Mod Loader tab to replace the game's files the old way.
- Liberio Mode: Project Liberio refuses to start next to a dinput8.dll or an .asi file. With Liberio
  Mode on, Apply puts the Mod Loader in as XAudio2_9.dll, other mods' dinput8.dll into plugins and
  .asi files into plugins\asi. Mods whose .asi must sit next to AOT3.exe are named as blockers.
- An ASI loader that a mod brings along (version.dll, winmm.dll ...) is left out next to the Mod Loader,
  which loads .asi files itself.
- RivaTuner (MSI Afterburner's display) switches Liberio's overlay off: the character menu opens without its
  characters. The manager says so before it starts Liberio; close RivaTuner, or exclude AOT3.exe in it.
- When the antivirus stops the game or Liberio, a message says which file and what to do.
- Outfit Framework: its own lines in filemods.txt are kept. A mod with its own root.rdb cannot be on at the
  same time; the manager says which one.
- The Mod Loader tab shows every plugin the loader found at the last game start (running, off,
  failed, crashed), the file mods it served, crash dumps, and a few of its own settings.
- Mods that need other mods (Menu Creation and AI Companions need the Mod Loader) are flagged when
  their requirement is not ticked or not installed.
- After a game start, each mod shows whether the Mod Loader loaded its plugin, or why it failed
  (read from aot3_modloader.status.json).
- Python caches (__pycache__) the Mod Loader's parts write are removed together with their mod.

NOT MANAGED
-----------
Mods that come with their own installer or patcher (.cmd / .ps1 / .exe / .bps, e.g. Infinite ODM Gas,
Ultrawide patches, PT-BR translations, Skill Capacity) change the game by themselves. The manager
keeps them in the list so you can find them (Open Mod Folder > tool), but you run and undo them with
their own installer.

FOLDERS
-------
MOD MANAGER\mods\        your installed mods (one folder each)
MOD MANAGER\mods.json    order of the list and which mods are ticked
MOD MANAGER\_state\      backups of original files, manifest, journal, log.txt
