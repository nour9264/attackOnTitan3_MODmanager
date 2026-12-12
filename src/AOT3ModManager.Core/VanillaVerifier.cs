namespace AOT3ModManager.Core;

public sealed class VerifyResult
{
    public int Checked { get; set; }
    public int AppliedFiles { get; set; }
    public List<string> Mismatched { get; } = [];
    public List<string> Missing { get; } = [];
    public List<string> Extra { get; } = [];
    public bool IsVanilla => AppliedFiles == 0 && Mismatched.Count == 0 && Missing.Count == 0;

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
    /// Slow (reads the whole game): compares every original game file with its size and MD5, and lists leftovers of
    /// mods (dinput8.dll, version.dll, *.asi, plugins\, scripts\, aot3mods\) that are not part of the game.
    /// Files a copy of the game has on top of the list (other languages, DLC) are not reported.
    /// </summary>
    public static VerifyResult Full(string gameRoot, StateStore store, IReadOnlyList<GameFile> originals, IEnumerable<string> ignoreDirs,
        IProgress<(int Done, int Total, string File)>? progress = null, CancellationToken ct = default)
    {
        var r = new VerifyResult { AppliedFiles = store.LoadManifest().Entries.Count };
        var i = 0;
        foreach (var f in originals)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((++i, originals.Count, f.Rel));
            var full = RelPath.ToFull(gameRoot, f.Rel);
            r.Checked++;
            if (!File.Exists(full)) { r.Missing.Add(f.Rel); continue; }
            // a different size needs no hashing
            if (new FileInfo(full).Length != f.Size || FileOps.Md5(full, ct) != f.Md5) r.Mismatched.Add(f.Rel);
        }

        foreach (var f in GameIndex.Scan(gameRoot, ignoreDirs).Files)
            if (IsModLeftover(f)) r.Extra.Add(f);
        return r;
    }

    private static readonly string[] ModFolders = ["plugins/", "scripts/", "aot3mods/"];

    private static bool IsModLeftover(string rel) =>
        ModFolders.Any(d => rel.StartsWith(d, RelPath.Comparison)) ||
        (!rel.Contains('/') && (rel.EndsWith(".asi", RelPath.Comparison) ||
                                rel.Equals(Deployer.DInput8, RelPath.Comparison) ||
                                rel.Equals(Deployer.AsiLoader, RelPath.Comparison)));
}
