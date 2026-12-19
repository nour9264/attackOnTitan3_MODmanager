using System.Text;

namespace AOT3ModManager.Core;

public enum SettingKind { Toggle, Number, Key, Text }

/// <summary>One setting of a mod's .ini: how to show it and what it does.</summary>
public sealed record SettingSpec(string Key, SettingKind Kind, string Description, string Default,
    double Min = 0, double Max = 0, double Step = 1, string? Unit = null);

/// <summary>A mod's settings file, described for the settings window.</summary>
public sealed record ConfigSpec(string Rel, string Section, string Note, IReadOnlyList<SettingSpec> Settings);

/// <summary>One entry of a dropdown: what is shown and what is written into the .ini.</summary>
public sealed record IniChoice(string Label, string Value)
{
    public override string ToString() => Label;
}

/// <summary>
/// A dropdown that a mod describes in its own .ini, in comment lines right above the key:
/// <code>
/// ; choices: Eren | Mikasa | Armin                          shown and written as they are
/// ; choices: On = 1 | Off = 0                               "label = value": the label is shown, the value written
/// ; choices when Character = Eren: Long hair = 1 | Short hair = 2
/// </code>
/// A "when" line gives the entries for one value of another key of the same section (a second dropdown that follows
/// the first); the plain "choices:" line is used for every other value.
/// </summary>
public sealed class IniChoices
{
    private static readonly System.Text.RegularExpressions.Regex Line = new(
        @"^choices(?:\s+when\s+(?<key>[^=:]+?)\s*=\s*(?<value>[^:]+?))?\s*:\s*(?<items>.+)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private readonly Dictionary<string, IReadOnlyList<IniChoice>> _byValue = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<IniChoice> Items { get; private set; } = [];
    /// <summary>The key whose value picks the entries (from the "when" lines), or null.</summary>
    public string? DependsOn { get; private set; }

    /// <summary>The entries to show while <see cref="DependsOn"/> has the given value.</summary>
    public IReadOnlyList<IniChoice> For(string? parentValue) =>
        parentValue != null && _byValue.TryGetValue(parentValue.Trim(), out var list) ? list : Items;

    /// <summary>True when the comment line (without its ';') is a choices line.</summary>
    public static bool IsChoicesLine(string comment) => Line.IsMatch(comment.Trim());

    /// <summary>The dropdown described by these comment lines, or null when none of them is a choices line.</summary>
    public static IniChoices? Parse(IEnumerable<string> commentLines)
    {
        IniChoices? result = null;
        foreach (var raw in commentLines)
        {
            var m = Line.Match(raw.Trim());
            if (!m.Success) continue;
            var items = m.Groups["items"].Value.Split('|').Select(ParseItem).OfType<IniChoice>().ToList();
            if (items.Count == 0) continue;
            result ??= new IniChoices();
            if (m.Groups["key"].Success)
            {
                result.DependsOn ??= m.Groups["key"].Value.Trim();
                result._byValue[m.Groups["value"].Value.Trim()] = items;
            }
            else
            {
                result.Items = items;
            }
        }
        return result;
    }

    private static IniChoice? ParseItem(string item)
    {
        item = item.Trim();
        if (item.Length == 0) return null;
        var eq = item.LastIndexOf('=');
        if (eq <= 0 || eq == item.Length - 1) return new IniChoice(item, item);
        return new IniChoice(item[..eq].Trim(), item[(eq + 1)..].Trim());
    }
}

/// <summary>
/// An .ini file edited in place: values change, everything else (comments, order, blank lines, encoding) stays as the
/// mod wrote it. Keys that are not in the file yet are added at the end of their section.
/// </summary>
public sealed class IniDocument
{
    private readonly List<string> _lines;
    private readonly bool _bom;
    /// <summary>Written by Windows' own .ini functions in Unicode (Auto Just-Dodge): read and kept as UTF-16 with its BOM.</summary>
    private readonly bool _utf16;

    private IniDocument(List<string> lines, bool bom, bool utf16 = false) { _lines = lines; _bom = bom; _utf16 = utf16; }

    public static IniDocument Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return new IniDocument(Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2).Replace("\r\n", "\n").Split('\n').ToList(), true, utf16: true);
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        return new IniDocument(text.Replace("\r\n", "\n").Split('\n').ToList(), bom);
    }

    public static IniDocument Empty(string header) => new([header], false);

    /// <summary>
    /// Every key=value with the comment lines right above it: the mod's own explanation, and the dropdown it describes
    /// there (see <see cref="IniChoices"/>), which is not part of the explanation.
    /// </summary>
    public IEnumerable<(string Section, string Key, string Value, string Comment, IniChoices? Choices)> Entries()
    {
        var section = "";
        var comment = new List<string>();
        foreach (var raw in _lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) { comment.Clear(); continue; }
            if (line.StartsWith(';') || line.StartsWith('#')) { comment.Add(line.TrimStart(';', '#', ' ')); continue; }
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1].Trim(); comment.Clear(); continue; }
            var eq = line.IndexOf('=');
            if (eq <= 0) { comment.Clear(); continue; }
            yield return (section, line[..eq].Trim(), line[(eq + 1)..].Trim(),
                string.Join(" ", comment.Where(c => !IniChoices.IsChoicesLine(c))), IniChoices.Parse(comment));
            comment.Clear();
        }
    }

    public string? Get(string section, string key) =>
        Entries().FirstOrDefault(e => e.Section.Equals(section, StringComparison.OrdinalIgnoreCase) &&
                                      e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    public void Set(string section, string key, string value)
    {
        var current = "";
        var sectionEnd = -1;
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i].Trim();
            if (line.StartsWith('[') && line.EndsWith(']')) { current = line[1..^1].Trim(); continue; }
            if (!current.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Length > 0) sectionEnd = i;
            var eq = line.IndexOf('=');
            if (eq > 0 && !line.StartsWith(';') && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                var indent = _lines[i][..(_lines[i].Length - _lines[i].TrimStart().Length)];
                _lines[i] = $"{indent}{line[..eq].Trim()}={value}";
                return;
            }
        }
        if (sectionEnd < 0)
        {
            if (_lines.Count > 0 && _lines[^1].Trim().Length > 0) _lines.Add("");
            _lines.Add($"[{section}]");
            _lines.Add($"{key}={value}");
        }
        else
        {
            _lines.Insert(sectionEnd + 1, $"{key}={value}");
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = string.Join("\r\n", _lines);
        var bytes = _utf16
            ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray()
            : new UTF8Encoding(_bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(text)).ToArray();
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>One settings file of a mod, found on disk (or known but not made yet).</summary>
public sealed class ModConfigFile
{
    public required string Rel { get; init; }
    /// <summary>Where it is edited: in the game when the mod is applied, otherwise in the mod's own folder.</summary>
    public required string FullPath { get; init; }
    public ConfigSpec? Spec { get; init; }
    public bool Exists => File.Exists(FullPath);
}

public static class ModConfig
{
    private static readonly string[] ConfigExts = [".ini", ".cfg"];

    /// <summary>
    /// The settings files of a mod: the ones described in <see cref="KnownMods"/>, the .ini files the mod ships, and
    /// .ini files the mod made itself in its own folders in the game (Titan Shift writes TitanShift\TitanShift.ini at
    /// its first start). Folders shared by many mods (the game folder itself, asset, plugins) are not searched.
    /// </summary>
    public static List<ModConfigFile> Find(Mod mod, string gameRoot, Manifest manifest)
    {
        var found = new Dictionary<string, ModConfigFile>(RelPath.Comparer);
        var mine = manifest.Entries.Where(e => e.ModId.Equals(mod.Id, RelPath.Comparison)).ToList();
        // Where a file of the mod is in the game now: not always its own path (Liberio mode puts an .asi's .ini into plugins\asi).
        string? InGame(string rel) =>
            mod.Files.TryGetValue(rel, out var src) && mine.FirstOrDefault(e => string.Equals(Path.GetFullPath(e.Source), Path.GetFullPath(src), RelPath.Comparison)) is { } e
                ? e.Rel : null;

        foreach (var spec in KnownMods.ConfigsFor(mod))
        {
            var rel = InGame(spec.Rel) ?? spec.Rel;
            found[spec.Rel] = new ModConfigFile { Rel = rel, FullPath = RelPath.ToFull(gameRoot, rel), Spec = spec };
        }

        foreach (var (rel, src) in mod.Files)
        {
            if (!ConfigExts.Contains(Path.GetExtension(rel), StringComparer.OrdinalIgnoreCase) || found.ContainsKey(rel)) continue;
            var inGame = InGame(rel);
            found[rel] = new ModConfigFile { Rel = inGame ?? rel, FullPath = inGame != null ? RelPath.ToFull(gameRoot, inGame) : src };
        }

        var ownDirs = mod.Files.Keys.Select(RelPath.Parent).OfType<string>()
            .Where(d => !d.StartsWith("asset", RelPath.Comparison) && !d.Equals("plugins", RelPath.Comparison) &&
                        !d.StartsWith("aot3mods", RelPath.Comparison))
            .Distinct(RelPath.Comparer);
        foreach (var dir in ownDirs)
        {
            var full = RelPath.ToFull(gameRoot, dir);
            if (!Directory.Exists(full)) continue;
            foreach (var f in Directory.EnumerateFiles(full).Where(f => ConfigExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)))
            {
                var rel = RelPath.FromFull(gameRoot, f);
                if (!found.ContainsKey(rel)) found[rel] = new ModConfigFile { Rel = rel, FullPath = f };
            }
        }
        return found.Values.OrderBy(c => c.Rel, RelPath.Comparer).ToList();
    }
}
