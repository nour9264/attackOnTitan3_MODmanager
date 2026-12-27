using System.Diagnostics;
using System.IO.Compression;

namespace AOT3ModManager.Core;

public sealed class Settings
{
    public string? GamePath { get; set; }
    /// <summary>Hard links make installs instant and use no extra space. Turn off to always copy.</summary>
    public bool UseHardLinks { get; set; } = true;
    /// <summary>"system" (follow Windows), "light" or "dark".</summary>
    public string Theme { get; set; } = "system";
    /// <summary>What the manager does after Apply &amp; Launch starts the game: "keep", "minimize" or "close".</summary>
    public string AfterLaunch { get; set; } = "keep";
    /// <summary>The first-start card about the Mod Loader was answered (installed or "Not now"): it is not shown again.</summary>
    public bool ModLoaderPrompted { get; set; }
    /// <summary>Put the built-in Mod Loader into the game together with the mods (when it is installed).</summary>
    public bool UseModLoader { get; set; } = true;
    /// <summary>
    /// Load the Mod Loader's "AOT3 Hook" plugin even when no ticked mod needs it. It hooks the keyboard the same way
    /// Titan Shift does and the two crash the game together (stack overflow), so by default it runs only for the mods
    /// that need it (AI Companions, Menu Creation).
    /// </summary>
    public bool AlwaysLoadAot3Hook { get; set; }
    /// <summary>
    /// With the Mod Loader: mods' asset\ files go to aot3mods\files\&lt;mod&gt; and the loader serves them while the game runs
    /// (Mod Loader 1.0.25 "File mods"). The game's own files are then never moved, and two mods that change different entries
    /// of one archive both work.
    /// </summary>
    public bool ServeFileMods { get; set; } = true;
    /// <summary>The Mod Loader runs as XAudio2_9.dll and .asi files go to plugins\asi, so that Project Liberio starts.</summary>
    public bool LiberioMode { get; set; }
    /// <summary>
    /// Experimental, only in settings.json: a mod with its own root.rdb goes into the game folder so that Outfit Framework builds
    /// its outfits on top of it. Off: the one time it ran, the game closed while loading, cause unknown (2026-12-27).
    /// </summary>
    public bool OutfitsOnIndexMods { get; set; }
}

public interface IArchiveExtractor
{
    bool CanOpen(string path);
    /// <summary>Extract every file. Must refuse entries that would land outside <paramref name="destDir"/>.</summary>
    void Extract(string archivePath, string destDir, Action<string>? log = null);
}

/// <summary>.zip support built into .NET. (.rar and .7z come from the app's SharpCompress extractor.)</summary>
public sealed class ZipExtractor : IArchiveExtractor
{
    public bool CanOpen(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    public void Extract(string archivePath, string destDir, Action<string>? log = null)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue; // folder entry
            var dest = RelPath.ToFull(destDir, entry.FullName); // throws on "../"
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }
}

/// <summary>
/// Everything the window needs, without any WPF. Folder layout (the exe can sit anywhere, but the
/// default and recommended place is a folder inside the game folder):
///   &lt;manager&gt;\AOT3ModManager.exe
///   &lt;manager&gt;\settings.json
///   &lt;manager&gt;\mods.json        order + ticked mods
///   &lt;manager&gt;\presets.json     named copies of mods.json the player can switch between
///   &lt;manager&gt;\mods\&lt;mod&gt;\...
///   &lt;manager&gt;\_system\Mod Loader\...  the built-in Mod Loader (not a mod in the list)
///   &lt;manager&gt;\_state\...       manifest, journal, baseline, backup
/// </summary>
public sealed class ManagerContext
{
    public string ManagerDir { get; }
    public string ModsDir => Path.Combine(ManagerDir, "mods");
    /// <summary>Parts of the manager itself that go into the game: the AOT3 Mod Loader.</summary>
    public string SystemDir => Path.Combine(ManagerDir, "_system");
    public string StateDir => Path.Combine(ManagerDir, "_state");
    public string TempDir => Path.Combine(StateDir, "tmp");
    public string SettingsPath => Path.Combine(ManagerDir, "settings.json");
    public string ListPath => Path.Combine(ManagerDir, "mods.json");
    public string PresetsPath => Path.Combine(ManagerDir, "presets.json");

    public Settings Settings { get; private set; }

    /// <summary>The manager's own folders never count as game files.</summary>
    public string[] ExcludedFromGame => [ManagerDir, ModsDir, StateDir];
    public StateStore Store { get; }
    public ModRepository Repo { get; }
    private ModRepository SystemRepo { get; }

    /// <summary>
    /// The AOT3 Mod Loader, kept inside the manager instead of in the mods list: it goes into the game with every Apply
    /// that has mods (see <see cref="WithModLoader"/>), so mods that each bring a dinput8.dll run together and nobody
    /// unticks it by mistake. Loaded by <see cref="LoadMods"/>. Players download it from its Nexus page (its license).
    /// </summary>
    public Mod? ModLoader { get; private set; }

    public ManagerContext(string managerDir)
    {
        // AppContext.BaseDirectory ends with '\'; without trimming it, the "parent" of the manager folder would be itself
        // and a fresh install would not find the game next to it.
        ManagerDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(managerDir));
        Directory.CreateDirectory(ModsDir);
        Store = new StateStore(StateDir);
        Repo = new ModRepository(ModsDir, ListPath);
        SystemRepo = new ModRepository(SystemDir, Path.Combine(SystemDir, "system.json"));
        Settings = FileOps.ReadJson<Settings>(SettingsPath) ?? new Settings();
        if (!GameIndex.LooksLikeGameFolder(Settings.GamePath)) AutoDetectGame();
    }

    public string? GamePath => GameIndex.LooksLikeGameFolder(Settings.GamePath) ? Settings.GamePath : null;

    public bool AutoDetectGame()
    {
        foreach (var candidate in new[] { Path.GetDirectoryName(ManagerDir), ManagerDir })
        {
            if (GameIndex.LooksLikeGameFolder(candidate))
            {
                Settings.GamePath = candidate;
                SaveSettings();
                return true;
            }
        }
        return false;
    }

    /// <summary>Returns an error message, or null when the folder was accepted.</summary>
    public string? SetGamePath(string path)
    {
        if (!GameIndex.LooksLikeGameFolder(path))
            return $"That folder has no {GameIndex.GameExe} and asset folder. Pick the folder that has {GameIndex.GameExe} in it.";
        var applied = Store.LoadManifest();
        if (applied.Entries.Count > 0 && applied.GameRoot != null &&
            !string.Equals(Path.GetFullPath(applied.GameRoot), Path.GetFullPath(path), RelPath.Comparison))
            return $"Mods are still applied to {applied.GameRoot}. Press Restore Vanilla there before switching folders.";
        Settings.GamePath = Path.GetFullPath(path);
        SaveSettings();
        return null;
    }

    public void SaveSettings() => FileOps.WriteJsonAtomic(SettingsPath, Settings);

    /// <summary>Warnings about the setup (different drive = slow backups).</summary>
    public IEnumerable<string> SetupWarnings()
    {
        if (GamePath == null) yield break;
        if (string.Equals(Path.GetFullPath(GamePath).TrimEnd('\\', '/'), ManagerDir.TrimEnd('\\', '/'), RelPath.Comparison))
            yield return "The manager exe is directly in the game folder. It works, but it is cleaner in its own folder inside the game folder (e.g. 'MOD MANAGER').";
        if (!string.Equals(Path.GetPathRoot(GamePath), Path.GetPathRoot(StateDir), RelPath.Comparison))
            yield return "The manager is on a different drive than the game. Backups will be copied instead of moved (slower, uses disk space). Best place: a folder inside the game folder.";
    }

    public GameIndex ScanGame()
    {
        var game = GamePath ?? throw new InvalidOperationException("Choose the game folder first.");
        var added = Store.LoadManifest().Entries.Where(e => e.Kind == EntryKind.Added).Select(e => e.Rel);
        return GameIndex.Scan(game, ExcludedFromGame, added);
    }

    public List<Mod> LoadMods()
    {
        var game = ScanGame();
        var mods = Repo.LoadAll(game);
        if (mods.Any(m => m.IsModLoader))
        {
            foreach (var loader in mods.Where(m => m.IsModLoader)) AdoptModLoader(loader);
            mods = Repo.LoadAll(game);
        }
        ModLoader = SystemRepo.LoadAll(game).FirstOrDefault(m => m.IsModLoader);
        return mods;
    }

    /// <summary>
    /// A Mod Loader that landed in mods\ (dropped on the window, or installed by an older version) moves to _system\,
    /// replacing an older one there. If it is in the game right now, the next Apply re-links it from its new place.
    /// </summary>
    private void AdoptModLoader(Mod loader)
    {
        var target = Path.Combine(SystemDir, loader.Id);
        foreach (var old in Directory.EnumerateDirectories(SystemDir))
            ModRepository.DeleteFolder(old);
        Directory.Move(loader.Folder, target);
        var list = Repo.LoadList();
        list.Order.RemoveAll(x => x.Equals(loader.Id, RelPath.Comparison));
        list.Enabled.RemoveAll(x => x.Equals(loader.Id, RelPath.Comparison));
        Repo.SaveList(list);
    }

    /// <summary>
    /// The ticked mods plus the built-in Mod Loader on top, when it is installed, turned on and there are mods to apply.
    /// When no ticked mod needs the loader's AOT3 Hook, a load_order.txt that switches it off comes along (see
    /// <see cref="Settings.AlwaysLoadAot3Hook"/>).
    /// </summary>
    public List<Mod> WithModLoader(IReadOnlyList<Mod> enabledTopFirst)
    {
        if (ModLoader == null || !Settings.UseModLoader || enabledTopFirst.Count == 0 || enabledTopFirst.Any(m => m.IsModLoader))
            return enabledTopFirst.ToList();
        List<Mod> mods = Aot3HookOn(enabledTopFirst) ? [ModLoader, .. enabledTopFirst] : [ModLoader, HookOffMod(), .. enabledTopFirst];
        if (FileModsOrderMod(enabledTopFirst) is { } order) mods.Insert(1, order);
        return mods;
    }

    /// <summary>How the files go in while the Mod Loader is applied (Settings: file mods, Liberio mode).</summary>
    public LoaderOptions LoaderOptions => new(Settings.ServeFileMods, Settings.LiberioMode, Settings.OutfitsOnIndexMods);

    /// <summary>
    /// The file mods of the ticked mods under aot3mods\files, in the order filemods.txt wants them: lowest priority first,
    /// since there a mod lower in the list wins, and in the manager's list the top one does.
    /// </summary>
    public List<string> FileModOrder(IReadOnlyList<Mod> enabledTopFirst)
    {
        var names = new List<string>();
        var intoGame = Settings.OutfitsOnIndexMods ? KnownMods.IndexModsUnderOutfitFramework(enabledTopFirst) : [];
        foreach (var mod in enabledTopFirst.Reverse().Where(m => !m.IsModLoader))
        {
            if (Settings.ServeFileMods && !intoGame.Contains(mod) && mod.Files.Keys.Any(f => RelPath.IsUnder(f, "asset"))) names.Add(Deployer.FileModName(mod));
            // Mods made for the loader ship aot3mods\files\<their name>\asset\... themselves.
            names.AddRange(mod.Files.Keys.Where(f => RelPath.IsUnder(f, Deployer.FileModsDir))
                .Select(f => f[(Deployer.FileModsDir.Length + 1)..]).Where(r => r.Contains('/')).Select(r => r.Split('/')[0]));
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// aot3mods\files\filemods.txt in the manager's order, deployed like a mod file so Restore Vanilla removes it. Written once
    /// per order into _system\_generated (a new name for each order, so a hard-linked copy in the game is never written through).
    /// Lines other mods put into the game's copy are kept when it goes in (<see cref="FileModsOrder"/>). The file mod Outfit
    /// Framework builds in the game stays there when the mod is unticked, and would be served without its plugin: switched off.
    /// </summary>
    private Mod? FileModsOrderMod(IReadOnlyList<Mod> enabledTopFirst)
    {
        var names = FileModOrder(enabledTopFirst);
        var framework = enabledTopFirst.Any(KnownMods.IsOutfitFramework);
        var built = GamePath is { } g && Directory.Exists(RelPath.ToFull(g, Deployer.FileModsDir)) && !framework
            ? Directory.EnumerateDirectories(RelPath.ToFull(g, Deployer.FileModsDir), KnownMods.OutfitFrameworkFolders).Select(d => Path.GetFileName(d))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        if (names.Count == 0 && built.Count == 0 && !framework) return null;
        var text = "# Written by AOT3 Mod Manager from its mods list. A mod lower here wins (the top of the manager's list).\r\n" +
                   "# Change the order in the manager: it writes this file again when the list changes.\r\n" +
                   string.Concat(names.Select(FileModsOrder.On).Concat(built.Select(FileModsOrder.Off)).Select(l => l + "\r\n"));
        var dir = Path.Combine(SystemDir, "_generated");
        var file = Path.Combine(dir, $"filemods-{FileOps.Md5Text(text)[..8]}.txt");
        if (!File.Exists(file) || File.ReadAllText(file) != text)
        {
            Directory.CreateDirectory(dir);
            FileOps.DeleteFile(file);
            File.WriteAllText(file, text);
        }
        // Older orders nothing in the game uses any more.
        var inGame = Store.LoadManifest().Entries.Select(e => e.Source).ToHashSet(RelPath.Comparer);
        foreach (var old in Directory.EnumerateFiles(dir, "filemods-*.txt").Where(f => f != file && !inGame.Contains(f)))
            FileOps.DeleteFile(old);
        var mod = new Mod { Id = "Mod Loader file mods order", Folder = dir, Meta = new ModMeta { Name = "Mod Loader file mods order" } };
        mod.Files[FileModsOrder.Rel] = file;
        return mod;
    }

    public bool Aot3HookOn(IReadOnlyList<Mod> enabled) => Settings.AlwaysLoadAot3Hook || enabled.Any(KnownMods.NeedsAot3Hook);

    /// <summary>
    /// plugins\load_order.txt with "-aot3_hook.dll": the Mod Loader's documented way to switch one of its plugins off.
    /// The file is written once into _system\_generated (same bytes and time stamp afterwards, so Apply leaves it alone)
    /// and deployed like a mod file: Restore Vanilla removes it.
    /// </summary>
    private Mod HookOffMod()
    {
        var dir = Path.Combine(SystemDir, "_generated");
        var file = Path.Combine(dir, "load_order.txt");
        const string text = "# Written by AOT3 Mod Manager.\r\n" +
                            "# AOT3 Hook is off: it hooks the keyboard like Titan Shift does and the two crash the game together.\r\n" +
                            "# Mods that need it (AI Companions, Menu Creation) turn it back on, or tick it in the manager's Settings.\r\n" +
                            "-aot3_hook.dll\r\n";
        if (!File.Exists(file) || File.ReadAllText(file) != text)
        {
            Directory.CreateDirectory(dir);
            FileOps.DeleteFile(file); // never write through a hard link into the game's copy
            File.WriteAllText(file, text);
        }
        var mod = new Mod { Id = "Mod Loader options", Folder = dir, Meta = new ModMeta { Name = "Mod Loader options" } };
        mod.Files["plugins/load_order.txt"] = file;
        return mod;
    }

    /// <summary>Installs a Mod Loader download as the built-in Mod Loader. Returns null (and keeps it as a normal mod) if it is not one.</summary>
    public Mod? InstallModLoader(string path, IEnumerable<IArchiveExtractor> extractors, Action<string>? log = null)
    {
        var mod = Install(path, extractors, log);
        LoadMods();
        return mod.IsModLoader ? ModLoader : null;
    }

    /// <summary>
    /// After the settings window changed a file the manager put into the game: it is the player's file now (kept, never
    /// reported as "changed outside the manager"). A hard-linked copy shares its time stamp with the mod's own file, so
    /// the source stamp follows too and the next Apply does not redeploy it.
    /// </summary>
    public void AcceptPlayerEdit(string rel)
    {
        var m = Store.LoadManifest();
        if (m.Find(rel) is not { } e || GamePath == null) return;
        var (size, mtime) = FileOps.Stamp(RelPath.ToFull(GamePath, rel));
        e.Editable = true;
        e.DeployedSize = size;
        e.DeployedMtime = mtime;
        if (File.Exists(e.Source)) (e.SourceSize, e.SourceMtime) = FileOps.Stamp(e.Source);
        Store.SaveManifest(m);
    }

    /// <summary>Deletes the built-in Mod Loader. Refused while its files are in the game (turn it off and Apply first).</summary>
    public string? RemoveModLoader()
    {
        if (ModLoader == null) return null;
        if (Store.LoadManifest().Entries.Any(e => e.ModId.Equals(ModLoader.Id, RelPath.Comparison)))
            return "The Mod Loader is in the game right now. Turn 'Use the Mod Loader' off and press Apply (or Restore Vanilla) first.";
        ModRepository.DeleteFolder(ModLoader.Folder);
        var generated = Path.Combine(SystemDir, "_generated");
        if (Directory.Exists(generated)) ModRepository.DeleteFolder(generated);
        ModLoader = null;
        return null;
    }

    /// <summary>
    /// ModLoader-settings.ini beside AOT3.exe: the Mod Loader's own settings (its window's Settings tab writes the same file).
    /// It is the player's file, so the manager only changes the keys the player switches and keeps every other line.
    /// </summary>
    public const string LoaderSettingsFile = "ModLoader-settings.ini";

    public string? LoaderSetting(string section, string key)
    {
        var path = GamePath is { } g ? Path.Combine(g, LoaderSettingsFile) : null;
        try { return path != null && File.Exists(path) ? IniDocument.Load(path).Get(section, key) : null; }
        catch (IOException) { return null; }
    }

    public void SetLoaderSetting(string section, string key, string value)
    {
        var path = Path.Combine(GamePath ?? throw new InvalidOperationException("Choose the game folder first."), LoaderSettingsFile);
        var doc = File.Exists(path) ? IniDocument.Load(path) : IniDocument.Empty("; AOT3 Mod Loader settings. A missing key keeps its default.");
        doc.Set(section, key, value);
        doc.Save(path);
    }

    /// <summary>Crash dumps the Mod Loader wrote (aot3mods\crashdumps), newest first.</summary>
    public List<FileInfo> CrashDumps()
    {
        var dir = GamePath is { } g ? Path.Combine(g, "aot3mods", "crashdumps") : null;
        if (dir == null || !Directory.Exists(dir)) return [];
        try { return new DirectoryInfo(dir).EnumerateFiles("*.dmp").OrderByDescending(f => f.LastWriteTimeUtc).ToList(); }
        catch (IOException) { return []; }
    }

    public HashSet<string> EnabledIds() => new(Repo.LoadList().Enabled, RelPath.Comparer);

    public void SaveList(IEnumerable<(string Id, bool Enabled)> rows)
    {
        var list = rows.ToList();
        Repo.SaveList(new ModList
        {
            Order = list.Select(r => r.Id).ToList(),
            Enabled = list.Where(r => r.Enabled).Select(r => r.Id).ToList(),
        });
    }

    public PresetList LoadPresets() => FileOps.ReadJson<PresetList>(PresetsPath) ?? new PresetList();

    /// <summary>Saves the current mods list (order + ticks) as a preset, replacing one of the same name.</summary>
    public void SavePreset(string name)
    {
        var presets = LoadPresets();
        presets.Save(name, Repo.LoadList());
        FileOps.WriteJsonAtomic(PresetsPath, presets);
    }

    public void DeletePreset(string name)
    {
        var presets = LoadPresets();
        if (presets.Delete(name)) FileOps.WriteJsonAtomic(PresetsPath, presets);
    }

    /// <summary>
    /// Makes a preset the current mods list (nothing goes into the game until Apply). Returns the preset's mods that are not
    /// installed any more, or null when there is no preset of that name.
    /// </summary>
    public List<string>? LoadPreset(string name)
    {
        if (LoadPresets().Find(name) is not { } preset) return null;
        var (list, missing) = PresetList.Apply(preset, Repo.LoadList().Order);
        Repo.SaveList(list);
        return missing;
    }

    public Deployer CreateDeployer(Action<string>? log = null) =>
        new(GamePath ?? throw new InvalidOperationException("Choose the game folder first."), Store, log)
        {
            UseHardLinks = Settings.UseHardLinks,
            Options = LoaderOptions,
        };

    /// <summary>True if what is in the game folder differs from the ticked mods.</summary>
    public bool HasPendingChanges(IReadOnlyList<Mod> enabledTopFirst)
    {
        var desired = Deployer.Plan(enabledTopFirst, options: LoaderOptions);
        var entries = Store.LoadManifest().Entries;
        if (entries.Count != desired.Count) return true;
        foreach (var e in entries)
        {
            if (!desired.TryGetValue(e.Rel, out var d)) return true;
            if (!d.Mod.Id.Equals(e.ModId, RelPath.Comparison)) return true;
            if (!string.Equals(Path.GetFullPath(d.Source), Path.GetFullPath(e.Source), RelPath.Comparison)) return true;
        }
        return false;
    }

    /// <summary>Installs a downloaded .zip/.rar/.7z or a plain folder into mods\.</summary>
    public Mod Install(string path, IEnumerable<IArchiveExtractor> extractors, Action<string>? log = null)
    {
        var work = Path.Combine(TempDir, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        try
        {
            string name;
            if (Directory.Exists(path))
            {
                name = ModRepository.CleanDownloadName(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) + ".dir");
                CopyFolder(path, work);
            }
            else
            {
                var extractor = extractors.FirstOrDefault(x => x.CanOpen(path))
                    ?? throw new NotSupportedException($"Cannot open '{Path.GetFileName(path)}'. Supported: .zip, .rar, .7z, or a folder.");
                name = ModRepository.CleanDownloadName(Path.GetFileName(path));
                log?.Invoke($"Extracting {Path.GetFileName(path)} ...");
                extractor.Extract(path, work, log);
            }
            return Repo.Install(work, name, Path.GetFileName(path), ScanGame());
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* temp clean-up only */ }
        }
    }

    /// <summary>Deletes a mod folder. Refuses while its files are in the game: apply without it first.</summary>
    public string? DeleteMod(Mod mod)
    {
        if (Store.LoadManifest().Entries.Any(e => e.ModId.Equals(mod.Id, RelPath.Comparison)))
            return $"'{mod.DisplayName}' is still applied to the game. Untick it and press Apply first, then delete it.";
        Repo.Delete(mod);
        return null;
    }

    public bool IsGameRunning()
    {
        try { return Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameIndex.GameExe)).Length > 0; }
        catch { return false; }
    }

    public void LaunchGame()
    {
        var game = GamePath ?? throw new InvalidOperationException("Choose the game folder first.");
        Process.Start(new ProcessStartInfo(Path.Combine(game, GameIndex.GameExe))
        {
            WorkingDirectory = game,
            UseShellExecute = true,
        });
    }

    private static void CopyFolder(string src, string dst)
    {
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var target = RelPath.ToFull(dst, RelPath.FromFull(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(f, target);
        }
    }
}
