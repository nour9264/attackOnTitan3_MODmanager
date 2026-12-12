using System.Text;

namespace AOT3ModManager.Core;

public enum SettingKind { Toggle, Number, Key, Text }

/// <summary>One setting of a mod's .ini: how to show it and what it does.</summary>
public sealed record SettingSpec(string Key, SettingKind Kind, string Description, string Default,
    double Min = 0, double Max = 0, double Step = 1, string? Unit = null);

/// <summary>A mod's settings file, described for the settings window.</summary>
public sealed record ConfigSpec(string Rel, string Section, string Note, IReadOnlyList<SettingSpec> Settings);

/// <summary>
/// An .ini file edited in place: values change, everything else (comments, order, blank lines, encoding) stays as the
/// mod wrote it. Keys that are not in the file yet are added at the end of their section.
/// </summary>
public sealed class IniDocument
{
    private readonly List<string> _lines;
    private readonly bool _bom;

    private IniDocument(List<string> lines, bool bom) { _lines = lines; _bom = bom; }

    public static IniDocument Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        return new IniDocument(text.Replace("\r\n", "\n").Split('\n').ToList(), bom);
    }

    public static IniDocument Empty(string header) => new([header], false);

    /// <summary>Every key=value with the comment lines right above it (the mod's own explanation).</summary>
    public IEnumerable<(string Section, string Key, string Value, string Comment)> Entries()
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
            yield return (section, line[..eq].Trim(), line[(eq + 1)..].Trim(), string.Join(" ", comment));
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
        var bytes = new UTF8Encoding(_bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(text)).ToArray();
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
        var deployed = manifest.Entries.Where(e => e.ModId.Equals(mod.Id, RelPath.Comparison)).Select(e => e.Rel).ToHashSet(RelPath.Comparer);

        foreach (var spec in KnownMods.ConfigsFor(mod))
            found[spec.Rel] = new ModConfigFile { Rel = spec.Rel, FullPath = RelPath.ToFull(gameRoot, spec.Rel), Spec = spec };

        foreach (var (rel, src) in mod.Files)
        {
            if (!ConfigExts.Contains(Path.GetExtension(rel), StringComparer.OrdinalIgnoreCase) || found.ContainsKey(rel)) continue;
            found[rel] = new ModConfigFile { Rel = rel, FullPath = deployed.Contains(rel) ? RelPath.ToFull(gameRoot, rel) : src };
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
