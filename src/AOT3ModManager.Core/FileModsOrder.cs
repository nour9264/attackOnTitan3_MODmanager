namespace AOT3ModManager.Core;

/// <summary>
/// aot3mods\files\filemods.txt is not the manager's alone: a mod that builds its own file mod while the game runs (Outfit
/// Framework) adds and switches its own lines, and so does the Mod Loader's window. The manager writes the lines of the mods
/// it put in, and takes every other line along as it is.
/// </summary>
public static class FileModsOrder
{
    public const string Rel = Deployer.FileModsDir + "/filemods.txt";

    /// <summary>On a line the manager switches off because the mod that built the folder is not ticked. "was 1" is what to go back to.</summary>
    private const string OffMark = "# kept off by AOT3 Mod Manager";

    public static string On(string name) => $"{name} : 1";
    public static string Off(string name) => $"{name} : 0 {OffMark}";

    /// <summary>The mod a line is about, read the way the Mod Loader does ("Name : 1", "Name", "-Name", # starts a comment). Null for none.</summary>
    private static string? NameOf(string line)
    {
        var text = line.Split('#')[0].Trim('\uFEFF', ' ', '\t', '\r');
        if (text.StartsWith('-')) text = text[1..].Trim();
        var colon = text.LastIndexOf(':');
        if (colon >= 0 && text[(colon + 1)..].Trim() is "0" or "1") text = text[..colon].Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// The new file: <paramref name="generated"/> (the manager's own lines), then the lines of <paramref name="live"/> (the file
    /// in the game now) that are not about a mod the manager puts in or takes out (<paramref name="managed"/>).
    /// </summary>
    public static string Merge(string generated, string? live, IReadOnlySet<string> managed)
    {
        var mine = generated.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        var names = mine.Select(NameOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var others = new List<string>();
        foreach (var raw in (live ?? "").Split('\n'))
        {
            var line = raw.Trim('\uFEFF', '\r', ' ', '\t');
            if (NameOf(line) is not { } name || managed.Contains(name)) continue;
            var mark = line.IndexOf(OffMark, StringComparison.Ordinal);
            if (mark >= 0)
            {
                // The manager's own "off": what the mod had there before, or nothing when it was not listed.
                var was = line[(mark + OffMark.Length)..].Trim(',', ' ');
                if (was.Length == 0) continue;
                line = $"{name} : {was[^1]}";
            }
            before[name] = line.Split('#')[0].Trim() is var l && (l.StartsWith('-') || l.EndsWith(": 0") || l.EndsWith(":0")) ? "0" : "1";
            if (!names.Contains(name)) others.Add(line);
        }
        var text = mine.Select(l => l.EndsWith(OffMark) && before.TryGetValue(NameOf(l)!, out var was) ? $"{l}, was {was}" : l);
        return string.Concat(text.Concat(others).Select(l => l + "\r\n"));
    }
}
