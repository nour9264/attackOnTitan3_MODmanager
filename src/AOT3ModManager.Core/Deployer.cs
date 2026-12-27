namespace AOT3ModManager.Core;

public sealed class Conflict
{
    public string Rel { get; init; } = "";
    public string Winner { get; init; } = "";
    public string WinnerId { get; init; } = "";
    public List<string> Losers { get; init; } = [];
    public List<string> LoserIds { get; init; } = [];
}

/// <summary>How the files go in while the AOT3 Mod Loader is among the mods (both off = the way before Mod Loader 1.0.25).</summary>
public sealed record LoaderOptions(bool FileMods = false, bool LiberioMode = false, bool OutfitsOnIndexMods = false)
{
    public static readonly LoaderOptions Classic = new();
}

/// <summary>A file in the game that keeps Project Liberio from starting, with the mod that put it there.</summary>
public sealed record LiberioBlocker(string Rel, string ModName, string Reason);

public sealed class BlockedFile
{
    public string Rel { get; init; } = "";
    public string ModId { get; init; } = "";
    public string Reason { get; init; } = "";
}

public sealed class ApplyReport
{
    public int Deployed { get; set; }
    public int Removed { get; set; }
    public int Unchanged { get; set; }
    public bool RecoveredFromCrash { get; set; }
    public List<Conflict> Conflicts { get; } = [];
    public List<BlockedFile> Blocked { get; } = [];
    public List<string> Notes { get; } = [];
    public List<string> Errors { get; } = [];
    public bool Success => Errors.Count == 0;
}

/// <summary>
/// Puts mod files into the game folder and takes them out again, so that unticking every mod gives
/// back the exact original game. The rules:
///  * An original file is never written to or deleted. It is MOVED into the backup folder, and moved
///    back on removal. (Same drive = instant, even for 1.6 GB files.)
///  * Every file the manager places is recorded in manifest.json with its size and time stamp.
///  * Before each single step, journal.json says what is about to happen. If the program dies in the
///    middle, the next start finishes or undoes that one step (see <see cref="Recover"/>).
///  * A placed file that was changed by someone else (game update, manual copy) is not touched unless
///    the user forces it; it is reported instead.
/// </summary>
public sealed class Deployer
{
    public const string DInput8 = "dinput8.dll";
    public const string AsiLoader = "version.dll";

    /// <summary>
    /// Where another mod's dinput8.dll goes while the AOT3 Mod Loader owns dinput8.dll: "&lt;mod&gt;.asi" beside AOT3.exe.
    /// The loader reads *.asi in the game folder and decides a file's kind from its exports, not its name, so it runs the
    /// file as a foreign dinput8 proxy at the time it expects. Unlike plugins\, the DLL keeps the game folder as its home,
    /// which mods that look for their data beside their DLL (Titan Shift's TitanShift\ folder) need. One name per mod,
    /// so several dinput8 mods work at once. (Mod Loader README, "Another mod also ships a dinput8.dll".)
    /// </summary>
    public static string ProxyAsiName(Mod mod) => SafeName(mod.Id) + ".asi";

    /// <summary>
    /// In Liberio mode another mod's dinput8.dll goes to "plugins\&lt;mod&gt;.dll": Liberio does not look at DLLs in plugins, and a
    /// file directly in plugins runs early, the way it ran beside AOT3.exe (Mod Loader README, "Add other mods").
    /// </summary>
    public static string ProxyPluginName(Mod mod) => "plugins/" + SafeName(mod.Id) + ".dll";

    /// <summary>The folder of a mod under aot3mods\files (also its name in filemods.txt, where '#' and ':' mean something).</summary>
    public static string FileModName(Mod mod) => SafeName(mod.Id, "#:");

    private static string SafeName(string id, string alsoBad = "")
    {
        var bad = Path.GetInvalidFileNameChars().Concat(alsoBad).ToHashSet();
        var name = new string(id.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return name.Length == 0 ? "mod" : name;
    }

    /// <summary>
    /// Liberio mode: an .asi in scripts\ or plugins\, and the files of the same mod beside it with the same name (its .ini),
    /// go to plugins\asi.
    /// </summary>
    private static bool MovesToAsiFolder(Mod mod, string rel)
    {
        if (RelPath.Parent(rel) is not { } dir || !(dir.Equals("scripts", RelPath.Comparison) || dir.Equals("plugins", RelPath.Comparison))) return false;
        if (rel.EndsWith(".asi", RelPath.Comparison)) return true;
        var stem = Path.GetFileNameWithoutExtension(RelPath.FileName(rel));
        return mod.Files.ContainsKey($"{dir}/{stem}.asi");
    }

    public const string FileModsDir = "aot3mods/files";
    /// <summary>The game's own file index: which file is where in which .fdata.</summary>
    public const string GameIndexFile = "asset/fdata/release/root.rdb";
    /// <summary>Second name of the Mod Loader that the game loads and Project Liberio does not look at (Liberio mode).</summary>
    public const string LiberioEntry = "XAudio2_9.dll";

    /// <summary>
    /// The file names Project Liberio looks for beside AOT3.exe (Mod Loader's liberio_mode.py, PROXY_NAMES, 1.2.7 to 2.0.1). With
    /// one of them there it refuses to start (up to 1.2.9) or starts the game without any mod (since 1.2.10).
    /// </summary>
    public static readonly string[] LiberioProxyNames =
    [
        "dinput8.dll", "dinput.dll", "d3d9.dll", "d3d10.dll", "d3d11.dll", "d3d12.dll", "dxgi.dll", "ddraw.dll", "dsound.dll",
        "winmm.dll", "version.dll", "wininet.dll", "winhttp.dll", "xinput1_3.dll", "xinput1_4.dll", "xinput9_1_0.dll",
        "msacm32.dll", "msvfw32.dll", "binkw64.dll", "vorbisfile.dll",
    ];

    /// <summary>
    /// What Project Liberio would refuse in a planned game folder: a proxy DLL name beside AOT3.exe, or an .asi file beside
    /// it, in scripts or in plugins (it does not look into plugins\asi or plugins\dinput8).
    /// </summary>
    public static List<LiberioBlocker> LiberioBlockers(Dictionary<string, (Mod Mod, string Source)> planned)
    {
        var found = new List<LiberioBlocker>();
        foreach (var (rel, (mod, _)) in planned.OrderBy(p => p.Key, RelPath.Comparer))
        {
            var dir = RelPath.Parent(rel) ?? "";
            var name = RelPath.FileName(rel);
            if (dir.Length == 0 && LiberioProxyNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                found.Add(new(rel, mod.DisplayName, $"{name} next to AOT3.exe"));
            else if (name.EndsWith(".asi", RelPath.Comparison) && (dir.Length == 0 || dir.Equals("scripts", RelPath.Comparison) || dir.Equals("plugins", RelPath.Comparison)))
                found.Add(new(rel, mod.DisplayName, dir.Length == 0
                    ? "an .asi that must sit next to AOT3.exe (its mod looks for its files there)"
                    : $"an .asi in {dir}"));
        }
        return found;
    }

    private readonly string _root;
    private readonly StateStore _store;
    private readonly Action<string> _log;

    public bool UseHardLinks { get; set; } = true;
    public LoaderOptions Options { get; set; } = LoaderOptions.Classic;

    /// <summary>Test hook: called after each step with the step name. Throw from it to simulate a crash.</summary>
    public Action<string>? Fault { get; set; }

    /// <summary>Tests turn this off to simulate a hard crash (no in-process clean-up at all).</summary>
    internal bool RecoverOnError { get; set; } = true;

    public Deployer(string gameRoot, StateStore store, Action<string>? log = null)
    {
        _root = Path.GetFullPath(gameRoot);
        _store = store;
        _log = log ?? (_ => { });
    }

    public Manifest CurrentManifest() => _store.LoadManifest();

    /// <summary>
    /// Which file comes from which mod. Mods are given top first; the top one wins a conflict. With the AOT3 Mod Loader among
    /// them, <paramref name="options"/> decides where game files and other mods' code go (see <see cref="LoaderOptions"/>).
    /// </summary>
    public static Dictionary<string, (Mod Mod, string Source)> Plan(IReadOnlyList<Mod> enabledTopFirst, List<Conflict>? conflicts = null,
        List<string>? notes = null, LoaderOptions? options = null)
    {
        options ??= LoaderOptions.Classic;
        var desired = new Dictionary<string, (Mod, string)>(RelPath.Comparer);
        // Keyed by the game file a mod changes, which is not the place it is put when the Mod Loader serves it.
        var providers = new Dictionary<string, List<Mod>>(RelPath.Comparer);
        var winners = new Dictionary<string, Mod>(RelPath.Comparer);
        var loader = enabledTopFirst.FirstOrDefault(m => m.IsModLoader);
        var intoGame = options.FileMods && options.OutfitsOnIndexMods && loader != null ? KnownMods.IndexModsUnderOutfitFramework(enabledTopFirst) : [];
        foreach (var m in intoGame)
            notes?.Add($"'{m.DisplayName}' goes into the game folder itself (the originals are backed up), so that Outfit Framework builds its outfits on top of it. Start the game twice after this change.");

        for (var i = enabledTopFirst.Count - 1; i >= 0; i--)
        {
            var mod = enabledTopFirst[i];
            var other = loader != null && mod != loader;
            foreach (var (rel, src) in mod.Files)
            {
                var target = rel;
                string? changes = null;
                // The Mod Loader loads scripts\*.asi itself; a second ASI loader (version.dll, winmm.dll) would load every .asi twice.
                if (other && AsiLoaders.Is(rel, src))
                {
                    notes?.Add($"'{mod.DisplayName}': {rel} (an ASI loader) is skipped because '{loader!.DisplayName}' already loads .asi files.");
                    continue;
                }
                // Liberio mode: the Mod Loader runs as the game's XAudio2_9.dll, a name Project Liberio does not look at.
                if (mod == loader && options.LiberioMode && rel.Equals(DInput8, RelPath.Comparison))
                {
                    target = LiberioEntry;
                }
                // The AOT3 Mod Loader owns dinput8.dll and runs another mod's dinput8.dll for it (see ProxyAsiName).
                else if (other && rel.Equals(DInput8, RelPath.Comparison))
                {
                    target = options.LiberioMode ? ProxyPluginName(mod) : ProxyAsiName(mod);
                    notes?.Add($"'{mod.DisplayName}': its dinput8.dll is placed as '{target}' so that '{loader!.DisplayName}' runs it next to the other mods.");
                }
                // Liberio mode: .asi files of scripts and plugins go to plugins\asi, which Mod Loader loads and Liberio does not look into.
                // Their settings go with them (No-Intro reads AOT3-No-Intro.ini beside its .asi).
                else if (other && options.LiberioMode && MovesToAsiFolder(mod, rel))
                {
                    target = "plugins/asi/" + RelPath.FileName(rel);
                }
                // File mods: the Mod Loader serves asset\ files from aot3mods\files\<mod> while the game runs; the game's own stay as they are.
                else if (other && options.FileMods && RelPath.IsUnder(rel, "asset") && !intoGame.Contains(mod))
                {
                    target = $"{FileModsDir}/{FileModName(mod)}/{rel}";
                    // Two copies of one archive are merged entry by entry by the Mod Loader, so only whole files conflict.
                    if (!rel.EndsWith(".arc", RelPath.Comparison)) changes = rel;
                }
                changes ??= target;
                desired[target] = (mod, src);
                if (!providers.TryGetValue(changes, out var list)) providers[changes] = list = [];
                if (!list.Contains(mod)) list.Add(mod);
                winners[changes] = mod;
            }
        }

        // Two downloads of one Nexus mod that both bring code (the normal dinput8.dll and the "for Mod Loader" .asi) would
        // run it twice. Packs of one mod (AI Companions' voices, models) are fine together, so only code files count.
        static bool HasCode(Mod m) => m.Files.Keys.Any(f => f.EndsWith(".dll", RelPath.Comparison) || f.EndsWith(".asi", RelPath.Comparison));
        foreach (var same in enabledTopFirst.Where(m => m.Meta.NexusId != null && HasCode(m)).GroupBy(m => m.Meta.NexusId).Where(g => g.Count() > 1))
            notes?.Add($"{string.Join(" and ", same.Select(m => $"'{m.DisplayName}'"))} are files of the same Nexus mod. Usually only one of them should be ticked.");

        if (conflicts != null)
        {
            foreach (var (rel, mods) in providers.Where(p => p.Value.Count > 1))
            {
                var winner = winners[rel];
                conflicts.Add(new Conflict
                {
                    Rel = rel,
                    Winner = winner.DisplayName,
                    WinnerId = winner.Id,
                    Losers = mods.Where(m => m != winner).Select(m => m.DisplayName).ToList(),
                    LoserIds = mods.Where(m => m != winner).Select(m => m.Id).ToList(),
                });
            }
        }
        return desired;
    }

    /// <summary>Makes the game folder match the given mods. An empty list restores the vanilla game.</summary>
    public ApplyReport Apply(IReadOnlyList<Mod> enabledTopFirst, bool force = false)
    {
        var report = new ApplyReport();
        _stepsSinceSave = 0;
        try
        {
            report.RecoveredFromCrash = Recover();
            if (report.RecoveredFromCrash)
                report.Notes.Add("The previous run stopped in the middle of a step. That step was undone before applying.");

            var desired = Plan(enabledTopFirst, report.Conflicts, report.Notes, Options);
            var manifest = _store.LoadManifest();
            if (manifest.Entries.Count > 0 && manifest.GameRoot != null &&
                !string.Equals(Path.GetFullPath(manifest.GameRoot), _root, RelPath.Comparison))
            {
                report.Errors.Add($"Mods are still applied to another game folder: {manifest.GameRoot}. Point the manager back there and Restore Vanilla first.");
                return report;
            }
            manifest.GameRoot = _root;
            var baseline = _store.LoadBaseline();

            // A file the player edited that now goes to another place (Liberio mode moves an .asi's .ini) takes the edit along.
            var carried = new Dictionary<(string ModId, string Source), byte[]>();

            // filemods.txt also holds lines of mods that build their own file mod: they go along into every new version of it.
            var liveOrder = File.Exists(Full(FileModsOrder.Rel)) ? File.ReadAllText(Full(FileModsOrder.Rel)) : null;
            var managedFileMods = manifest.Entries.Select(e => e.Rel).Where(r => RelPath.IsUnder(r, FileModsDir))
                .Select(r => r[(FileModsDir.Length + 1)..]).Where(r => r.Contains('/')).Select(r => r.Split('/')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);

            DropBuiltOutfits(manifest, desired, report);

            // Phase 1: take out what is no longer wanted (or wanted from a different source).
            foreach (var e in manifest.Entries.ToList())
            {
                var wanted = desired.TryGetValue(e.Rel, out var want);
                if (!wanted && e.Editable && IsIntact(e) &&
                    desired.Any(d => d.Value.Mod.Id.Equals(e.ModId, RelPath.Comparison) &&
                                     string.Equals(Path.GetFullPath(d.Value.Source), Path.GetFullPath(e.Source), RelPath.Comparison)))
                {
                    carried[(e.ModId.ToLowerInvariant(), Path.GetFullPath(e.Source).ToLowerInvariant())] = File.ReadAllBytes(Full(e.Rel));
                }
                var keep = wanted && SameSource(e, want.Mod, want.Source);
                var intact = IsIntact(e);
                if (keep && intact) { report.Unchanged++; continue; }

                // A player-editable file the player changed stays as it is while its mod stays on, also across mod updates.
                if (wanted && intact && want.Mod.Id.Equals(e.ModId, RelPath.Comparison) && EditedByPlayer(e) && !IsFileModsOrder(e.Rel))
                {
                    var (size, mtime) = FileOps.Stamp(want.Source);
                    (e.Source, e.SourceSize, e.SourceMtime) = (want.Source, size, mtime);
                    report.Unchanged++;
                    report.Notes.Add($"Kept your edited '{e.Rel}'.");
                    continue;
                }
                if (!intact && !force)
                {
                    report.Blocked.Add(new BlockedFile
                    {
                        Rel = e.Rel,
                        ModId = e.ModId,
                        Reason = File.Exists(Full(e.Rel))
                            ? "changed outside the manager (game update or manual copy?)"
                            : "was deleted outside the manager",
                    });
                    continue;
                }
                Undeploy(manifest, e);
                report.Removed++;
            }

            // Phase 2: put in what is missing.
            foreach (var (rel, (mod, src)) in desired)
            {
                if (manifest.Find(rel) != null) continue; // unchanged, or blocked above
                if (!File.Exists(src))
                {
                    report.Blocked.Add(new BlockedFile { Rel = rel, ModId = mod.Id, Reason = $"source file is missing: {src}" });
                    continue;
                }
                var edit = carried.GetValueOrDefault((mod.Id.ToLowerInvariant(), Path.GetFullPath(src).ToLowerInvariant()));
                Deploy(manifest, baseline, rel, mod, src,
                    IsFileModsOrder(rel) ? System.Text.Encoding.UTF8.GetBytes(FileModsOrder.Merge(File.ReadAllText(src), liveOrder, managedFileMods)) : edit);
                if (edit != null) report.Notes.Add($"Your edited settings went along to '{rel}'.");
                report.Deployed++;
            }

            Checkpoint(manifest, force: true);
            CleanupDirs(manifest, report);
        }
        catch (Exception ex) when (RecoverOnError)
        {
            report.Errors.Add(ex.Message);
            _log("ERROR: " + ex.Message);
            try
            {
                if (Recover()) report.Notes.Add("The step that failed was undone. The game folder is consistent; nothing after it was applied.");
            }
            catch (Exception ex2)
            {
                report.Errors.Add("Undoing the failed step also failed: " + ex2.Message + " — journal.json was kept; the manager will retry at next start.");
            }
        }
        return report;
    }

    public ApplyReport RestoreVanilla(bool force = false) => Apply([], force);

    /// <summary>
    /// Finishes or undoes the one step that was running when the program last died. Returns true if
    /// there was something to recover.
    /// </summary>
    public bool Recover()
    {
        var lines = _store.LoadJournal();
        if (lines == null) return false;

        // Steps that finished since the last manifest save: put them into the manifest.
        var m = _store.LoadManifest();
        Journal? pending = null;
        foreach (var line in lines)
        {
            if (!line.Done) { pending = line; continue; }
            pending = null;
            var existing = m.Find(line.Rel);
            if (line.Op == "deploy")
            {
                if (existing == null && line.Entry != null) m.Entries.Add(line.Entry);
                foreach (var d in line.NewDirs)
                    if (!m.CreatedDirs.Contains(d, RelPath.Comparer)) m.CreatedDirs.Add(d);
            }
            else if (existing != null)
            {
                m.Entries.Remove(existing);
            }
        }

        if (pending != null) RecoverStep(m, pending);
        _store.SaveManifest(m);
        _store.ClearJournal();
        return true;
    }

    /// <summary>The one step that began but never wrote its "done" line: undo a deploy, finish an undeploy.</summary>
    private void RecoverStep(Manifest m, Journal j)
    {
        _log($"Recovering interrupted '{j.Op}' of {j.Rel}");
        var target = Full(j.Rel);
        var backup = _store.BackupPath(j.Rel);
        var entry = m.Find(j.Rel);

        if (j.Op == "deploy")
        {
            if (entry == null) // the step did not finish: undo it
            {
                if (j.HadOriginal)
                {
                    // If the original was already moved away, whatever is at the target now is ours.
                    if (File.Exists(backup))
                    {
                        FileOps.DeleteFile(target);
                        FileOps.MoveFile(backup, target);
                    }
                    // else: the original never left. Nothing to do.
                }
                else
                {
                    FileOps.DeleteFile(target);
                }
                RemoveDirsIfEmpty(j.NewDirs);
            }
        }
        else if (j.Op == "undeploy")
        {
            if (entry != null) // the step did not finish: complete it
            {
                if (entry.Kind == EntryKind.Replaced)
                {
                    if (File.Exists(backup))
                    {
                        FileOps.DeleteFile(target);
                        FileOps.MoveFile(backup, target);
                    }
                    // else: the original is already back in place.
                }
                else
                {
                    FileOps.DeleteFile(target);
                }
                m.Entries.Remove(entry);
            }
        }
    }

    /// <summary>Writes the manifest and drops the journal once enough steps piled up (or when forced).</summary>
    private void Checkpoint(Manifest m, bool force = false)
    {
        if (!force && ++_stepsSinceSave < CheckpointEvery) return;
        _store.SaveManifest(m);
        _store.ClearJournal();
        _stepsSinceSave = 0;
    }

    private const int CheckpointEvery = 200;
    private int _stepsSinceSave;

    /// <summary><paramref name="playerEdit"/>: the player's own version of this file from its old place, written instead of the mod's.</summary>
    private void Deploy(Manifest m, Baseline baseline, string rel, Mod mod, string src, byte[]? playerEdit = null)
    {
        var target = Full(rel);
        if (Directory.Exists(target)) throw new IOException($"'{rel}' is a folder in the game, a mod cannot replace it with a file.");

        var hadOriginal = File.Exists(target);
        var backup = _store.BackupPath(rel);
        if (hadOriginal && File.Exists(backup))
            throw new IOException($"A backup of '{rel}' already exists but the manifest does not list it. Stopping so nothing gets lost. Check: {backup}");

        // Fingerprint the original before it moves (once). Done before the journal: it changes no file.
        if (hadOriginal && !baseline.Files.ContainsKey(rel) && !IsFileModsOrder(rel))
        {
            _log($"Fingerprinting original {rel}");
            var (size, _) = FileOps.Stamp(target);
            baseline.Files[rel] = new BaselineFile { Md5 = FileOps.Md5(target), Size = size };
            _store.SaveBaseline(baseline);
        }

        var newDirs = MissingDirs(rel);
        var step = new Journal
        {
            Op = "deploy",
            Rel = rel,
            Kind = hadOriginal ? EntryKind.Replaced : EntryKind.Added,
            HadOriginal = hadOriginal,
            NewDirs = newDirs,
        };
        _store.AppendJournal(step);
        Fault?.Invoke("deploy:journal");

        if (hadOriginal)
        {
            FileOps.MoveFile(target, backup);
            Fault?.Invoke("deploy:backup");
        }

        var srcStamp = FileOps.Stamp(src);
        // A file the mod lets players edit is copied: a hard link would carry their edits back into the mods folder.
        var editable = mod.PlayerEditable.Contains(rel) || playerEdit != null;
        var linked = false;
        if (playerEdit != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, playerEdit);
        }
        else
        {
            linked = FileOps.PlaceFile(src, target, UseHardLinks && !editable);
        }
        Fault?.Invoke("deploy:place");
        var dst = FileOps.Stamp(target);

        var entry = new ManifestEntry
        {
            Rel = rel,
            Kind = hadOriginal ? EntryKind.Replaced : EntryKind.Added,
            ModId = mod.Id,
            Source = src,
            SourceSize = srcStamp.size,
            SourceMtime = srcStamp.mtime,
            DeployedSize = dst.size,
            DeployedMtime = dst.mtime,
            Editable = editable,
        };
        m.Entries.Add(entry);
        foreach (var d in newDirs)
            if (!m.CreatedDirs.Contains(d, RelPath.Comparer)) m.CreatedDirs.Add(d);
        step.Done = true;
        step.Entry = entry;
        _store.AppendJournal(step);
        Fault?.Invoke("deploy:manifest");
        Checkpoint(m);

        _log($"+ {rel}  [{mod.DisplayName}]{(hadOriginal ? " (original backed up)" : " (new file)")}{(linked ? " (hard link)" : "")}");
    }

    private void Undeploy(Manifest m, ManifestEntry e)
    {
        var target = Full(e.Rel);
        var backup = _store.BackupPath(e.Rel);

        // Check before touching anything: never delete a mod file if the original cannot come back.
        if (e.Kind == EntryKind.Replaced && !File.Exists(backup))
            throw new IOException($"The backup of '{e.Rel}' is missing ({backup}). Not removing the mod file, otherwise the game would lose this file. Use Steam 'Verify integrity' or reinstall to get the original.");

        var step = new Journal { Op = "undeploy", Rel = e.Rel, Kind = e.Kind };
        _store.AppendJournal(step);
        Fault?.Invoke("undeploy:journal");

        FileOps.DeleteFile(target);
        Fault?.Invoke("undeploy:delete");

        if (e.Kind == EntryKind.Replaced)
        {
            FileOps.MoveFile(backup, target);
            Fault?.Invoke("undeploy:restore");
        }

        m.Entries.Remove(e);
        step.Done = true;
        _store.AppendJournal(step);
        Fault?.Invoke("undeploy:manifest");
        Checkpoint(m);

        _log($"- {e.Rel}{(e.Kind == EntryKind.Replaced ? " (original restored)" : " (removed)")}");
    }

    private bool IsIntact(ManifestEntry e)
    {
        var path = Full(e.Rel);
        if (!File.Exists(path)) return false;
        if (e.Editable || IsFileModsOrder(e.Rel)) return true; // players (and mods, for filemods.txt) are meant to change it
        var (size, mtime) = FileOps.Stamp(path);
        return size == e.DeployedSize && mtime == e.DeployedMtime;
    }

    /// <summary>
    /// The outfits Outfit Framework built carry a copy of the game's index as it was then. When the index in the game folder changes
    /// (a mod with its own root.rdb goes in or out), the next game start would still use the old copy, which points at files that
    /// are gone. The builder makes the folder again by itself at that start.
    /// </summary>
    private void DropBuiltOutfits(Manifest manifest, Dictionary<string, (Mod Mod, string Source)> desired, ApplyReport report)
    {
        var now = manifest.Find(GameIndexFile);
        var changes = desired.TryGetValue(GameIndexFile, out var want) ? now == null || !SameSource(now, want.Mod, want.Source) : now != null;
        var files = Full(FileModsDir);
        if (!changes || !Directory.Exists(files)) return;
        foreach (var name in KnownMods.OutfitFrameworkBuilds)
        {
            var dir = Path.Combine(files, name);
            if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            Directory.Delete(dir, true);
            report.Notes.Add($"The game's file index changes: '{name}' (outfits built from the old one) was removed. Outfit Framework builds it again at the next game start; start the game twice.");
        }
    }

    private static bool IsFileModsOrder(string rel) => rel.Equals(FileModsOrder.Rel, RelPath.Comparison);

    private bool EditedByPlayer(ManifestEntry e)
    {
        var path = Full(e.Rel);
        if (!e.Editable || !File.Exists(path)) return false;
        var (size, mtime) = FileOps.Stamp(path);
        return size != e.DeployedSize || mtime != e.DeployedMtime;
    }

    private static bool SameSource(ManifestEntry e, Mod mod, string src)
    {
        if (!e.ModId.Equals(mod.Id, RelPath.Comparison)) return false;
        if (!string.Equals(Path.GetFullPath(e.Source), Path.GetFullPath(src), RelPath.Comparison)) return false;
        if (!File.Exists(src)) return false;
        var (size, mtime) = FileOps.Stamp(src);
        return size == e.SourceSize && mtime == e.SourceMtime;
    }

    private List<string> MissingDirs(string rel)
    {
        var dirs = new List<string>();
        for (var p = RelPath.Parent(rel); p != null; p = RelPath.Parent(p))
            if (!Directory.Exists(Full(p))) dirs.Add(p);
        dirs.Reverse(); // top-most first
        return dirs;
    }

    /// <summary>
    /// Python writes __pycache__\*.pyc next to the scripts of Mod Loader parts while the game runs. They are caches,
    /// rebuilt on demand, so they go with the mod instead of keeping its folders alive. A __pycache__ holding anything
    /// else is left alone.
    /// </summary>
    private static void PurgePythonCaches(string dir)
    {
        foreach (var cache in Directory.EnumerateDirectories(dir, "__pycache__", SearchOption.AllDirectories).ToList())
        {
            var entries = Directory.EnumerateFileSystemEntries(cache).ToList();
            if (entries.All(e => File.Exists(e) && e.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var f in entries) FileOps.DeleteFile(f);
                Directory.Delete(cache);
            }
        }
    }

    private void RemoveDirsIfEmpty(IEnumerable<string> dirs)
    {
        foreach (var d in dirs.OrderByDescending(d => d.Count(c => c == '/')))
        {
            var full = Full(d);
            if (Directory.Exists(full) && !Directory.EnumerateFileSystemEntries(full).Any())
                Directory.Delete(full);
        }
    }

    private void CleanupDirs(Manifest m, ApplyReport report)
    {
        if (m.CreatedDirs.Count == 0) return;
        foreach (var d in m.CreatedDirs.OrderByDescending(d => d.Count(c => c == '/')).ToList())
        {
            if (m.Entries.Any(e => RelPath.IsUnder(e.Rel, d))) continue;
            var full = Full(d);
            if (!Directory.Exists(full)) { m.CreatedDirs.Remove(d); continue; }
            PurgePythonCaches(full);
            if (!Directory.EnumerateFileSystemEntries(full).Any())
            {
                Directory.Delete(full);
                m.CreatedDirs.Remove(d);
            }
            else
            {
                report.Notes.Add($"Folder '{d}' was created for a mod and still has files the manager did not put there (logs or settings the mod wrote). Left in place; delete it yourself for a 100% clean folder.");
            }
        }
        _store.SaveManifest(m);
    }

    private string Full(string rel) => RelPath.ToFull(_root, rel);
}
