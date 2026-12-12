namespace AOT3ModManager.Core;

/// <summary>
/// Game-relative paths are always stored with '/' separators and compared case-insensitively
/// (Windows file system semantics). This class is the only place that turns them into real paths,
/// and it refuses anything that could escape the root folder ("..", absolute paths, drive letters).
/// </summary>
public static class RelPath
{
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    public static readonly StringComparison Comparison = StringComparison.OrdinalIgnoreCase;

    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("Empty path.");

        var p = path.Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        p = p.Trim('/');

        if (p.Length == 0 || p.Contains(':') || Path.IsPathRooted(p))
            throw new InvalidDataException($"Unsafe path: {path}");

        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part == "." || part == "..")
                throw new InvalidDataException($"Unsafe path: {path}");
        }
        return string.Join('/', parts);
    }

    public static string ToFull(string root, string rel)
    {
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, Normalize(rel).Replace('/', Path.DirectorySeparatorChar)));
        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, Comparison))
            throw new InvalidDataException($"Path escapes root: {rel}");
        return full;
    }

    public static string FromFull(string root, string full)
    {
        var rel = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(full));
        return Normalize(rel);
    }

    public static string FileName(string rel)
    {
        var i = rel.LastIndexOf('/');
        return i < 0 ? rel : rel[(i + 1)..];
    }

    public static string? Parent(string rel)
    {
        var i = rel.LastIndexOf('/');
        return i < 0 ? null : rel[..i];
    }

    public static bool IsUnder(string rel, string dirRel) =>
        rel.StartsWith(dirRel.TrimEnd('/') + "/", Comparison);
}
