namespace AOT3ModManager.Core;

public sealed class MapResult
{
    /// <summary>game-relative target -> path inside the mod</summary>
    public Dictionary<string, string> Map { get; } = new(RelPath.Comparer);
    public List<string> Docs { get; } = [];
    public List<string> Unmapped { get; } = [];
    public List<string> Warnings { get; } = [];
    /// <summary>game-relative target -> the other files that could go there (V1/V2 ...). The chosen one is in <see cref="Map"/>.</summary>
    public Dictionary<string, List<string>> Variants { get; } = new(RelPath.Comparer);
    /// <summary>The mod brings its own installer/patcher (or is a stand-alone tool). Nothing is deployed; the user runs it.</summary>
    public string? Installer { get; set; }
}

/// <summary>
/// Works out where each file of a downloaded mod goes in the game folder. Mods on Nexus come in every
/// shape: some keep the full game path (asset/mr/x.webm), some put one file in a wrapper folder
/// ("mod/PM05_00.webm"), some are a lone dinput8.dll. Rules, in order:
///  0. A "source"/"src" folder (mods that ship their C code) -> docs, never installed.
///  1. Path already matches a game file -> use it.
///  2. Path contains an "asset" folder -> keep everything from "asset" on.
///  3. Top folder is plugins/ or scripts/ -> goes next to AOT3.exe as is.
///  4. File name exists exactly once in the game -> that location (hashed names like 0xd44aa40a.file are unique).
///  5. Loader files (.dll/.asi/.ini) at the top, and folders beside them -> next to AOT3.exe.
///  6. Readmes and pictures -> kept as docs, not installed.
///  7. Anything else -> "unmapped": nothing is guessed, the user is told.
/// </summary>
public static class ModMapper
{
    // aot3mods\ is the Mod Loader family's folder (Menu Creation, AI Companions ship only aot3mods\mods\...)
    private static readonly HashSet<string> RootFolders = new(RelPath.Comparer) { "plugins", "scripts", "aot3mods" };
    private static readonly HashSet<string> LoaderExts = new(RelPath.Comparer) { ".dll", ".asi", ".ini", ".exe", ".json", ".cfg", ".toml" };
    private static readonly HashSet<string> DocExts = new(RelPath.Comparer)
        { ".txt", ".md", ".url", ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".html", ".htm", ".rtf", ".docx", ".bmp",
          // source code that some mods ship for transparency; never needed by the game
          ".c", ".h", ".cpp", ".hpp", ".cc", ".def", ".cs", ".csproj", ".sln", ".vcxproj", ".filters", ".rs", ".go", ".asm", ".bat", ".sh", ".ps1" };
    private static readonly HashSet<string> SourceFolders = new(RelPath.Comparer) { "source", "src", "sources", "sourcecode", "source code" };

    private static readonly HashSet<string> ScriptExts = new(RelPath.Comparer) { ".cmd", ".bat", ".ps1" };
    /// <summary>Folders whose programs are run by the game or the Mod Loader, never by the user (Mod Loader's Python, AI engines).</summary>
    private static readonly HashSet<string> ManagedProgramFolders = new(RelPath.Comparer) { "plugins", "scripts", "aot3mods" };

    /// <summary>Where a NEW file of this kind lives (it does not exist in the game yet, so rule 4 cannot place it).</summary>
    private static string? Home(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        switch (ext)
        {
            case ".arc": return "asset/archive/" + name;          // z_thai.arc, z_AnimeNames.arc
            case ".webm": return "asset/mr/" + name;
            case ".fdata": return "asset/fdata/release/" + name;  // 0xffe00001.fdata
            case ".file":                                         // 0x604bda88.file -> data/88/
                var m = System.Text.RegularExpressions.Regex.Match(name, @"^0x[0-9a-fA-F]{6}([0-9a-fA-F]{2})\.file$");
                return m.Success ? $"asset/fdata/release/data/{m.Groups[1].Value.ToLowerInvariant()}/{name}" : null;
            default: return null;
        }
    }

    /// <summary>"PM99_99 _V1.webm" / "PM99_99 (V2).webm" / "PM99_99-v2.webm" -> "PM99_99.webm". Null if the name has no variant tag.</summary>
    private static string? WithoutVariantTag(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var bare = System.Text.RegularExpressions.Regex.Replace(stem, @"[\s_\-]*[\(\[]?[vV]\d+[\)\]]?$", "");
        return bare.Length == 0 || bare == stem ? null : bare + Path.GetExtension(name);
    }

    /// <summary>
    /// Mods that patch the game themselves (Infinite ODM Gas, Ultrawide, PT-BR translations, BPS patches) or are
    /// stand-alone tools (save editors). Copying their files into the game would do nothing, or worse.
    /// </summary>
    private static string? FindInstaller(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            var parts = f.Split('/');
            if (parts.Length > 1 && ManagedProgramFolders.Contains(parts[0])) continue;
            if (parts.Any(p => SourceFolders.Contains(p))) continue;
            var ext = Path.GetExtension(f);
            if (ScriptExts.Contains(ext) || ext.Equals(".exe", RelPath.Comparison) || ext.Equals(".bps", RelPath.Comparison) || ext.Equals(".hdiff", RelPath.Comparison))
                return f;
        }
        return null;
    }

    public static MapResult Map(IEnumerable<string> modFiles, GameIndex game)
    {
        var files = modFiles.Select(RelPath.Normalize).ToList();
        var stripped = StripWrappers(files, game);
        var result = new MapResult();

        result.Installer = FindInstaller(stripped.Values);
        if (result.Installer != null)
        {
            result.Docs.AddRange(stripped.Keys);
            result.Warnings.Add(ModRepository.InstallerWarning(result.Installer));
            return result;
        }

        // Does this mod sit next to AOT3.exe? (has a top-level loader dll/asi)
        var rootStyle = stripped.Values.Any(s => !s.Contains('/') &&
            (s.EndsWith(".dll", RelPath.Comparison) || s.EndsWith(".asi", RelPath.Comparison)));

        foreach (var (original, s) in stripped)
        {
            var target = Resolve(s, game, rootStyle, out var isDoc);
            if (isDoc) { result.Docs.Add(original); continue; }
            if (target == null) { result.Unmapped.Add(original); continue; }

            if (result.Map.TryGetValue(target, out var existing))
            {
                // Variants (V1/V2): keep the first by name, remember the rest so the user can switch.
                var (keep, other) = string.Compare(original, existing, StringComparison.OrdinalIgnoreCase) < 0 ? (original, existing) : (existing, original);
                result.Map[target] = keep;
                if (!result.Variants.TryGetValue(target, out var others)) result.Variants[target] = others = [];
                others.Add(other);
                continue;
            }
            result.Map[target] = original;
        }

        foreach (var (target, others) in result.Variants)
            result.Warnings.Add(ModRepository.VariantWarning(target, result.Map[target], others.Count + 1));

        if (result.Unmapped.Count > 0)
            result.Warnings.Add($"{result.Unmapped.Count} file(s) could not be placed automatically and were NOT installed. See the 'unmapped' folder of this mod.");
        return result;
    }

    private static string? Resolve(string s, GameIndex game, bool rootStyle, out bool isDoc)
    {
        isDoc = false;
        var parts = s.Split('/');
        var name = parts[^1];
        var ext = Path.GetExtension(name);

        // 1. exact game path
        if (game.Files.Contains(s)) return s;

        // 0. a source-code folder shipped with the mod: keep as docs, never install
        if (parts.Length > 1 && SourceFolders.Contains(parts[0])) { isDoc = true; return null; }

        // 2. contains an asset folder
        var assetAt = Array.FindIndex(parts, p => p.Equals("asset", RelPath.Comparison));
        if (assetAt >= 0 && assetAt < parts.Length - 1)
            return string.Join('/', parts[assetAt..]);

        // 3. plugins/ or scripts/
        if (parts.Length > 1 && RootFolders.Contains(parts[0])) return s;

        // 4. unique file name in the game (also with a variant tag removed: "PM99_99 _V1.webm")
        var hits = game.FindByName(name);
        if (hits.Count == 1) return hits[0];
        if (parts.Length == 1 || !rootStyle)
        {
            if (WithoutVariantTag(name) is { } bare && game.FindByName(bare) is { Count: 1 } bareHits) return bareHits[0];

            // 4b. a new file of a kind that has one home in the game (.arc, .webm, .fdata, 0x....file)
            if (Home(name) is { } home) return home;
        }

        // 5. sits next to the exe
        if (parts.Length == 1 && LoaderExts.Contains(ext)) return s;
        if (parts.Length > 1 && rootStyle && !DocExts.Contains(ext)) return s;

        // 6. docs
        if (DocExts.Contains(ext)) { isDoc = true; return null; }

        return null;
    }

    /// <summary>
    /// Removes wrapper folders that every file shares ("ModName/ModName v1/..."), unless the shared
    /// folder is a real game folder like "asset".
    /// </summary>
    private static Dictionary<string, string> StripWrappers(List<string> files, GameIndex game)
    {
        var map = files.ToDictionary(f => f, f => f, RelPath.Comparer);
        while (true)
        {
            var firsts = map.Values.Select(v => v.Contains('/') ? v[..v.IndexOf('/')] : null).ToList();
            if (firsts.Count == 0 || firsts.Any(f => f == null)) break;
            var first = firsts[0]!;
            if (!firsts.All(f => f!.Equals(first, RelPath.Comparison))) break;
            if (first.Equals("asset", RelPath.Comparison) || RootFolders.Contains(first) || game.Dirs.Contains(first)) break;
            foreach (var k in map.Keys.ToList()) map[k] = map[k][(first.Length + 1)..];
        }
        return map;
    }
}
