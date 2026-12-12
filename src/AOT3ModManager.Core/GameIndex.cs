namespace AOT3ModManager.Core;

/// <summary>Snapshot of which files the game folder has, used to work out where a mod's files belong.</summary>
public sealed class GameIndex
{
    public const string GameExe = "AOT3.exe";

    public string Root { get; }
    public HashSet<string> Files { get; } = new(RelPath.Comparer);
    public HashSet<string> Dirs { get; } = new(RelPath.Comparer);
    private readonly Dictionary<string, List<string>> _byName = new(RelPath.Comparer);

    private GameIndex(string root) => Root = root;

    public static bool LooksLikeGameFolder(string? dir) =>
        !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, GameExe)) && Directory.Exists(Path.Combine(dir, "asset"));

    /// <param name="excludeDirs">Absolute folders to skip (the manager's own folder).</param>
    /// <param name="excludeFiles">Game-relative files to skip (files the manager itself added).</param>
    public static GameIndex Scan(string root, IEnumerable<string>? excludeDirs = null, IEnumerable<string>? excludeFiles = null)
    {
        var idx = new GameIndex(Path.GetFullPath(root));
        var skipDirs = (excludeDirs ?? []).Select(d => Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar)).ToList();
        var skipFiles = new HashSet<string>(excludeFiles ?? [], RelPath.Comparer);

        var stack = new Stack<string>();
        stack.Push(idx.Root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var full = Path.GetFullPath(sub).TrimEnd(Path.DirectorySeparatorChar);
                if (skipDirs.Any(s => string.Equals(s, full, RelPath.Comparison))) continue;
                idx.Dirs.Add(RelPath.FromFull(idx.Root, full));
                stack.Push(full);
            }
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var rel = RelPath.FromFull(idx.Root, file);
                if (skipFiles.Contains(rel)) continue;
                idx.Files.Add(rel);
                var name = RelPath.FileName(rel);
                if (!idx._byName.TryGetValue(name, out var list)) idx._byName[name] = list = [];
                list.Add(rel);
            }
        }
        return idx;
    }

    /// <summary>Builds an index from a list of paths (used by tests).</summary>
    public static GameIndex FromList(string root, IEnumerable<string> rels)
    {
        var idx = new GameIndex(root);
        foreach (var r in rels)
        {
            var rel = RelPath.Normalize(r);
            idx.Files.Add(rel);
            var name = RelPath.FileName(rel);
            if (!idx._byName.TryGetValue(name, out var list)) idx._byName[name] = list = [];
            list.Add(rel);
            for (var p = RelPath.Parent(rel); p != null; p = RelPath.Parent(p)) idx.Dirs.Add(p);
        }
        return idx;
    }

    public IReadOnlyList<string> FindByName(string fileName) =>
        _byName.TryGetValue(fileName, out var list) ? list : [];
}
