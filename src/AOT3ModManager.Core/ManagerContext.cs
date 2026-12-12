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

    /// <summary>The ticked mods plus the built-in Mod Loader on top, when it is installed, turned on and there are mods to apply.</summary>
    public List<Mod> WithModLoader(IReadOnlyList<Mod> enabledTopFirst) =>
        ModLoader != null && Settings.UseModLoader && enabledTopFirst.Count > 0 && !enabledTopFirst.Any(m => m.IsModLoader)
            ? [ModLoader, .. enabledTopFirst]
            : enabledTopFirst.ToList();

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
        ModLoader = null;
        return null;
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

    public Deployer CreateDeployer(Action<string>? log = null) =>
        new(GamePath ?? throw new InvalidOperationException("Choose the game folder first."), Store, log)
        {
            UseHardLinks = Settings.UseHardLinks,
        };

    /// <summary>True if what is in the game folder differs from the ticked mods.</summary>
    public bool HasPendingChanges(IReadOnlyList<Mod> enabledTopFirst)
    {
        var desired = Deployer.Plan(enabledTopFirst);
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
