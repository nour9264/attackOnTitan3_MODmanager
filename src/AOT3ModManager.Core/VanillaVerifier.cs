namespace AOT3ModManager.Core;

public sealed class VerifyResult
{
    public int Checked { get; set; }
    public int AppliedFiles { get; set; }
    public List<string> Mismatched { get; } = [];
    public List<string> Missing { get; } = [];
    /// <summary>Files mods left in their folders or beside AOT3.exe: <see cref="Leftovers"/> (code) plus logs and settings.</summary>
    public List<string> Extra { get; } = [];
    /// <summary>Code that is still in the game without the manager (dinput8.dll, an .asi, a plugin DLL): the game is not vanilla.</summary>
    public List<string> Leftovers => Extra.Where(IsCode).ToList();
    /// <summary>Logs, settings and crash dumps the mods wrote. They change nothing in the game.</summary>
    public List<string> ModData => Extra.Where(f => !IsCode(f)).ToList();
    /// <summary>Files under asset\ that are in neither the built-in list nor the player's own (DLC, other languages).</summary>
    public List<string> Unlisted { get; } = [];
    public bool IsVanilla => AppliedFiles == 0 && Mismatched.Count == 0 && Missing.Count == 0 && Leftovers.Count == 0;

    private static bool IsCode(string rel) =>
        rel.EndsWith(".dll", RelPath.Comparison) || rel.EndsWith(".asi", RelPath.Comparison) || rel.EndsWith(".exe", RelPath.Comparison);

    /// <summary>So many files differ that the game was most likely updated since the built-in list was made.</summary>
    public bool LikelyUpdated => Mismatched.Count > 50;
}

/// <summary>One original game file: where it is, its size and its MD5.</summary>
public sealed record GameFile(string Rel, long Size, string Md5);

/// <summary>Checks whether the game folder is back to its original files.</summary>
public static class VanillaVerifier
{
    private static IReadOnlyList<GameFile>? _builtIn;

    /// <summary>
    /// The original game files, built into the manager (Data\game-files.txt): the game data under asset\, the graphics
    /// libraries and the controller settings. The game exe and the Steam API files are not in it, because they differ
    /// between copies of the game; Steam's own "Verify integrity" covers those.
    /// </summary>
    public static IReadOnlyList<GameFile> BuiltInList
    {
        get
        {
            if (_builtIn != null) return _builtIn;
            using var stream = typeof(VanillaVerifier).Assembly.GetManifestResourceStream("AOT3ModManager.Core.game-files.txt")
                ?? throw new InvalidOperationException("The built-in game file list is missing from the manager.");
            using var reader = new StreamReader(stream);
            return _builtIn = ParseList(reader.ReadToEnd());
        }
    }

    /// <summary>"md5 size path" per line, '#' starts a comment.</summary>
    public static List<GameFile> ParseList(string text)
    {
        var list = new List<GameFile>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split(' ', 3);
            if (parts.Length == 3 && parts[0].Length == 32 && long.TryParse(parts[1], out var size))
                list.Add(new GameFile(RelPath.Normalize(parts[2]), size, parts[0].ToLowerInvariant()));
        }
        return list;
    }

    /// <summary>Fast: re-hashes only the files the manager ever replaced, and checks nothing is still applied.</summary>
    public static VerifyResult Quick(string gameRoot, StateStore store, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var r = new VerifyResult { AppliedFiles = store.LoadManifest().Entries.Count };
        foreach (var (rel, b) in store.LoadBaseline().Files)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(rel);
            var full = RelPath.ToFull(gameRoot, rel);
            r.Checked++;
            if (!File.Exists(full)) { r.Missing.Add(rel); continue; }
            if (new FileInfo(full).Length != b.Size || FileOps.Md5(full, ct) != b.Md5) r.Mismatched.Add(rel);
        }
        return r;
    }

    /// <summary>
    /// Reads the whole game (once; <paramref name="cache"/> remembers the fingerprint of every file by size and time stamp,
    /// so later checks only read what changed): compares every original game file with its size and MD5, also the
    /// originals the manager ever backed up, and lists what mods left behind (dinput8.dll, XAudio2_9.dll, version.dll,
    /// *.asi, plugins\, scripts\, aot3mods\). <paramref name="known"/> are files the player said belong to their game
    /// (DLC added by hand); other files under asset\ that no list knows are reported as <see cref="VerifyResult.Unlisted"/>.
    /// </summary>
    public static VerifyResult Full(string gameRoot, StateStore store, IReadOnlyList<GameFile> originals, IEnumerable<string> ignoreDirs,
        IProgress<(int Done, int Total, string File)>? progress = null, CancellationToken ct = default,
        IReadOnlyList<GameFile>? known = null, HashCache? cache = null)
    {
        var r = new VerifyResult { AppliedFiles = store.LoadManifest().Entries.Count };
        var all = originals.Concat(known ?? []).GroupBy(f => f.Rel, RelPath.Comparer).Select(g => g.First()).ToList();
        var listed = all.Select(f => f.Rel).ToHashSet(RelPath.Comparer);
        // Originals the manager backed up that the list does not have (a newer game build): checked against their backup fingerprint.
        all.AddRange(store.LoadBaseline().Files.Where(b => !listed.Contains(b.Key)).Select(b => new GameFile(b.Key, b.Value.Size, b.Value.Md5)));
        var i = 0;
        foreach (var f in all)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((++i, all.Count, f.Rel));
            var full = RelPath.ToFull(gameRoot, f.Rel);
            r.Checked++;
            if (!File.Exists(full)) { r.Missing.Add(f.Rel); continue; }
            // a different size needs no hashing
            if (new FileInfo(full).Length != f.Size || (cache?.Md5(full, f.Rel, ct) ?? FileOps.Md5(full, ct)) != f.Md5) r.Mismatched.Add(f.Rel);
        }
        cache?.Save();

        foreach (var f in GameIndex.Scan(gameRoot, ignoreDirs).Files)
        {
            if (IsModLeftover(f)) r.Extra.Add(f);
            else if (RelPath.IsUnder(f, "asset") && !listed.Contains(f)) r.Unlisted.Add(f);
        }
        return r;
    }

    /// <summary>Fingerprints for files the player says are part of their game (DLC they added by hand).</summary>
    public static List<GameFile> Fingerprint(string gameRoot, IEnumerable<string> rels, CancellationToken ct = default) =>
        rels.Select(rel => (rel, full: RelPath.ToFull(gameRoot, rel))).Where(x => File.Exists(x.full))
            .Select(x => new GameFile(x.rel, new FileInfo(x.full).Length, FileOps.Md5(x.full, ct))).ToList();

    private static readonly string[] ModFolders = ["plugins/", "scripts/", "aot3mods/"];

    private static bool IsModLeftover(string rel) =>
        ModFolders.Any(d => rel.StartsWith(d, RelPath.Comparison)) ||
        (!rel.Contains('/') && (rel.EndsWith(".asi", RelPath.Comparison) ||
                                rel.Equals(Deployer.DInput8, RelPath.Comparison) ||
                                rel.Equals(Deployer.LiberioEntry, RelPath.Comparison) ||
                                rel.Equals(Deployer.AsiLoader, RelPath.Comparison)));
}

/// <summary>
/// _state\hash-cache.json: the MD5 of every game file the verify read, with the size and time stamp it had then. A file
/// with the same size and time stamp is not read again, so only the first full check takes long.
/// </summary>
public sealed class HashCache
{
    public sealed record Entry(long Size, long Mtime, string Md5);

    private readonly string _path;
    private readonly Dictionary<string, Entry> _entries;
    private bool _changed;

    public HashCache(string path)
    {
        _path = path;
        Dictionary<string, Entry>? saved = null;
        try { saved = FileOps.ReadJson<Dictionary<string, Entry>>(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
        _entries = new Dictionary<string, Entry>(saved ?? new Dictionary<string, Entry>(), RelPath.Comparer);
    }

    public string Md5(string full, string rel, CancellationToken ct = default)
    {
        var (size, mtime) = FileOps.Stamp(full);
        if (_entries.TryGetValue(rel, out var e) && e.Size == size && e.Mtime == mtime) return e.Md5;
        var md5 = FileOps.Md5(full, ct);
        _entries[rel] = new Entry(size, mtime, md5);
        _changed = true;
        return md5;
    }

    public void Save()
    {
        if (_changed) FileOps.WriteJsonAtomic(_path, _entries);
        _changed = false;
    }
}
