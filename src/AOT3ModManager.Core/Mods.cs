using System.Text.RegularExpressions;

namespace AOT3ModManager.Core;

/// <summary>mod.json inside each mod folder.</summary>
public sealed class ModMeta
{
    public string? Name { get; set; }
    public string? Author { get; set; }
    public string? Version { get; set; }
    public string? Description { get; set; }
    public string? Source { get; set; }
    /// <summary>Mod id on nexusmods.com/attackontitan3, taken from the download's file name.</summary>
    public int? NexusId { get; set; }
    /// <summary>"game":the files/ folder mirrors the game folder. Anything else: files are mapped automatically.</summary>
    public string? Layout { get; set; }
    /// <summary>"modloader" marks the AOT3 Mod Loader (owner of dinput8.dll).</summary>
    public string? Role { get; set; }
    /// <summary>Set when the mod brings its own installer/patcher or is a tool: the file to run (inside tool/). Nothing is deployed.</summary>
    public string? Installer { get; set; }
    /// <summary>Game path -> the versions the mod ships for it (V1/V2 ...). The chosen one is in files/, the others in variants/.</summary>
    public Dictionary<string, VariantSet>? Variants { get; set; }

    /// <summary>The user changed name/author/description by hand (Edit Info): Nexus refreshes leave them alone.</summary>
    public bool UserEdited { get; set; }
    /// <summary>When the info was last fetched from Nexus (UTC).</summary>
    public DateTime? NexusCheckedUtc { get; set; }
    /// <summary>Newer version of the same file on Nexus, or null when up to date / unknown.</summary>
    public string? NexusUpdate { get; set; }
    /// <summary>Other Nexus mods this one needs (its Requirements on Nexus), filled in from Nexus.</summary>
    public List<Requirement>? Requires { get; set; }
}

public sealed class VariantSet
{
    /// <summary>Path inside the download of the version now in files/.</summary>
    public string Current { get; set; } = "";
    /// <summary>Paths inside the download of the other versions, stored under variants/.</summary>
    public List<string> Others { get; set; } = [];
}

public sealed class Mod
{
    public required string Id { get; init; }
    public required string Folder { get; init; }
    public ModMeta Meta { get; init; } = new();

    /// <summary>game-relative target -> absolute source file</summary>
    public Dictionary<string, string> Files { get; } = new(RelPath.Comparer);
    public List<string> Warnings { get; } = [];
    public List<string> Unmapped { get; } = [];

    public string DisplayName => string.IsNullOrWhiteSpace(Meta.Name) ? Id : Meta.Name!;

    public bool IsModLoader =>
        string.Equals(Meta.Role, "modloader", StringComparison.OrdinalIgnoreCase) ||
        Files.Keys.Any(k => RelPath.IsUnder(k, "aot3mods/mods/aot3-modloader")) ||
        (Files.ContainsKey("dinput8.dll") && Files.Keys.Any(k => k.Equals("plugins/aot3_hook.dll", RelPath.Comparison)));

    public bool IsInstaller => Meta.Installer != null;

    /// <summary>Set by Install when the download replaced an older version of this mod (the old version string).</summary>
    public string? UpdatedFrom { get; set; }

    /// <summary>Game paths the mod lets players edit (the "player_editable" list of a Mod Loader part's files.json).</summary>
    public HashSet<string> PlayerEditable { get; } = new(RelPath.Comparer);

    /// <summary>Reads player_editable from every aot3mods\mods\&lt;part&gt;\files.json the mod ships.</summary>
    internal void ReadPlayerEditable()
    {
        // A settings file a mod ships is the player's to change (the gear button edits it).
        foreach (var rel in Files.Keys.Where(f => f.EndsWith(".ini", RelPath.Comparison) || f.EndsWith(".cfg", RelPath.Comparison)))
            PlayerEditable.Add(rel);

        foreach (var (rel, src) in Files)
        {
            var m = Regex.Match(rel, @"^(aot3mods/mods/[^/]+)/files\.json$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(src));
                if (!doc.RootElement.TryGetProperty("player_editable", out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                foreach (var item in list.EnumerateArray())
                {
                    if (item.GetString() is not { Length: > 0 } name) continue;
                    var path = RelPath.Normalize(m.Groups[1].Value + "/" + name);
                    if (Files.ContainsKey(path)) PlayerEditable.Add(path);
                }
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
            {
                Warnings.Add($"Could not read {rel}: {e.Message}");
            }
        }
    }
}

public sealed class Requirement
{
    public int NexusId { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>mods.json next to the exe: the order of the list (top = highest priority) and which are ticked.</summary>
public sealed class ModList
{
    public List<string> Order { get; set; } = [];
    public List<string> Enabled { get; set; } = [];
}

public sealed class ModRepository
{
    public const string ModJson = "mod.json";
    public const string FilesDir = "files";
    public const string DocsDir = "docs";
    public const string UnmappedDir = "unmapped";
    public const string VariantsDir = "variants";
    public const string ToolDir = "tool";

    public string ModsDir { get; }
    public string ListPath { get; }

    public ModRepository(string modsDir, string listPath)
    {
        ModsDir = modsDir;
        ListPath = listPath;
        Directory.CreateDirectory(modsDir);
    }

    public ModList LoadList() => FileOps.ReadJson<ModList>(ListPath) ?? new ModList();
    public void SaveList(ModList list) => FileOps.WriteJsonAtomic(ListPath, list);

    /// <summary>Reads every mod folder. Returns them in list order (new folders go to the bottom, unticked).</summary>
    public List<Mod> LoadAll(GameIndex game)
    {
        // An update that died between its two folder moves: put the old version back.
        foreach (var leftover in Directory.EnumerateDirectories(ModsDir, ReplacingPrefix + "*"))
        {
            var modDir = Path.Combine(ModsDir, Path.GetFileName(leftover)[ReplacingPrefix.Length..]);
            if (!Directory.Exists(modDir)) Directory.Move(leftover, modDir);
            else Directory.Delete(leftover, true);
        }

        var list = LoadList();
        var mods = new List<Mod>();
        foreach (var dir in Directory.EnumerateDirectories(ModsDir))
        {
            var id = Path.GetFileName(dir);
            if (id.StartsWith('.') || id.StartsWith('_')) continue;
            mods.Add(LoadMod(dir, game));
        }

        var rank = list.Order.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i, RelPath.Comparer);
        mods = mods.OrderBy(m => rank.TryGetValue(m.Id, out var r) ? r : int.MaxValue).ThenBy(m => m.Id, RelPath.Comparer).ToList();

        list.Order = mods.Select(m => m.Id).ToList();
        list.Enabled = list.Enabled.Where(e => mods.Any(m => m.Id.Equals(e, RelPath.Comparison))).ToList();
        SaveList(list);
        return mods;
    }

    public static Mod LoadMod(string dir, GameIndex game)
    {
        var meta = FileOps.ReadJson<ModMeta>(Path.Combine(dir, ModJson)) ?? new ModMeta();
        var mod = new Mod { Id = Path.GetFileName(dir), Folder = dir, Meta = meta };
        var filesDir = Path.Combine(dir, FilesDir);

        if (meta.Installer != null)
        {
            mod.Warnings.Add(InstallerWarning(meta.Installer));
            return mod;
        }

        if (string.Equals(meta.Layout, "game", StringComparison.OrdinalIgnoreCase) && Directory.Exists(filesDir))
        {
            foreach (var f in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories))
            {
                try { mod.Files[RelPath.FromFull(filesDir, f)] = f; }
                catch (InvalidDataException e) { mod.Warnings.Add(e.Message); }
            }
        }
        else
        {
            // A folder the user dropped in by hand: map it on the fly, without moving anything.
            var rels = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => RelPath.FromFull(dir, f))
                .Where(r => !r.Equals(ModJson, RelPath.Comparison))
                .ToList();
            var result = ModMapper.Map(rels, game);
            foreach (var (target, source) in result.Map) mod.Files[target] = RelPath.ToFull(dir, source);
            mod.Unmapped.AddRange(result.Unmapped);
            mod.Warnings.AddRange(result.Warnings);
            if (result.Installer != null)
            {
                meta.Installer = result.Installer;
                return mod;
            }
        }

        var unmappedDir = Path.Combine(dir, UnmappedDir);
        if (Directory.Exists(unmappedDir) && Directory.EnumerateFiles(unmappedDir, "*", SearchOption.AllDirectories).Any())
            mod.Warnings.Add("Has files in 'unmapped' that are not installed. Move them into 'files' at the right game path if needed.");
        foreach (var (target, set) in meta.Variants ?? [])
            mod.Warnings.Add(VariantWarning(target, set.Current, set.Others.Count + 1));
        mod.ReadPlayerEditable();
        if (mod.Files.Count == 0)
            mod.Warnings.Add("This mod has no files to install.");
        return mod;
    }

    public static string VariantWarning(string target, string current, int count) =>
        $"'{target}' has {count} versions in this mod. Using '{RelPath.FileName(current)}' (Choose Variant... to switch).";

    public static string InstallerWarning(string installer) =>
        $"This mod changes the game with its own installer or tool ('{RelPath.FileName(installer)}'). The manager cannot install or undo it: " +
        "press 'Open Mod Folder', read the readme in 'tool' and run it yourself. Remove it with the mod's own restore option.";

    /// <summary>
    /// Puts another version of a file in place (V1 -> V2). Works while the mod is applied too: the next Apply
    /// sees the new source and swaps the file in the game.
    /// </summary>
    public static void ChooseVariant(Mod mod, string target, string choice)
    {
        var set = mod.Meta.Variants?.GetValueOrDefault(target) ?? throw new InvalidOperationException($"'{target}' has no variants.");
        if (!set.Others.Contains(choice)) throw new InvalidOperationException($"'{choice}' is not a variant of '{target}'.");

        var inFiles = RelPath.ToFull(Path.Combine(mod.Folder, FilesDir), target);
        var parked = RelPath.ToFull(Path.Combine(mod.Folder, VariantsDir), set.Current);
        var chosen = RelPath.ToFull(Path.Combine(mod.Folder, VariantsDir), choice);
        FileOps.MoveFile(inFiles, parked);
        FileOps.MoveFile(chosen, inFiles);
        // Two versions can have the same size and time stamp; a fresh time stamp makes Apply see the change.
        File.SetLastWriteTimeUtc(inFiles, DateTime.UtcNow);

        set.Others.Remove(choice);
        set.Others.Add(set.Current);
        set.Current = choice;
        FileOps.WriteJsonAtomic(Path.Combine(mod.Folder, ModJson), mod.Meta);
    }

    /// <summary>
    /// Turns an extracted download into a clean mod folder: mods/&lt;id&gt;/files/&lt;game path&gt;,
    /// docs/ for readmes, unmapped/ for anything that could not be placed. Files are moved out of
    /// <paramref name="extractedDir"/>.
    /// </summary>
    public Mod Install(string extractedDir, string displayName, string? source, GameIndex game)
    {
        var rels = Directory.EnumerateFiles(extractedDir, "*", SearchOption.AllDirectories)
            .Select(f => RelPath.FromFull(extractedDir, f)).ToList();
        if (rels.Count == 0) throw new InvalidDataException("The archive is empty.");

        ModMeta? shipped = null;
        var shippedJson = rels.FirstOrDefault(r => RelPath.FileName(r).Equals(ModJson, RelPath.Comparison));
        if (shippedJson != null)
        {
            try { shipped = FileOps.ReadJson<ModMeta>(RelPath.ToFull(extractedDir, shippedJson)); } catch { /* not ours */ }
        }

        var result = ModMapper.Map(rels.Where(r => r != shippedJson), game);
        // A newer download of a file that is already installed (same Nexus mod, same file title) replaces it
        // in place: same folder, same place in the list, same tick.
        var previous = source == null ? null : FindInstalledDownload(source);
        var id = previous != null ? Path.GetFileName(previous.Value.Dir) : UniqueId(SafeId(displayName));
        var modDir = Path.Combine(ModsDir, id);
        var staging = Path.Combine(ModsDir, "_installing_" + id);
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);

        foreach (var (target, src) in result.Map)
            FileOps.MoveFile(RelPath.ToFull(extractedDir, src), RelPath.ToFull(Path.Combine(staging, FilesDir), target));
        foreach (var other in result.Variants.Values.SelectMany(v => v))
            FileOps.MoveFile(RelPath.ToFull(extractedDir, other), RelPath.ToFull(Path.Combine(staging, VariantsDir), other));
        var docsDir = result.Installer != null ? ToolDir : DocsDir;
        foreach (var doc in result.Docs)
            FileOps.MoveFile(RelPath.ToFull(extractedDir, doc), RelPath.ToFull(Path.Combine(staging, docsDir), doc));
        foreach (var um in result.Unmapped)
            FileOps.MoveFile(RelPath.ToFull(extractedDir, um), RelPath.ToFull(Path.Combine(staging, UnmappedDir), um));

        var fromName = source == null ? default : ParseDownloadName(source);
        var old = previous?.Meta;
        var meta = new ModMeta
        {
            Name = old is { UserEdited: true } ? old.Name : shipped?.Name ?? old?.Name ?? displayName,
            Author = old is { UserEdited: true } ? old.Author : shipped?.Author ?? old?.Author,
            Version = shipped?.Version ?? fromName.Version,
            NexusId = shipped?.NexusId ?? fromName.NexusId,
            Description = old is { UserEdited: true } ? old.Description : shipped?.Description ?? old?.Description,
            UserEdited = old?.UserEdited ?? false,
            Role = shipped?.Role,
            Source = source,
            Layout = "game",
            Installer = result.Installer,
            Variants = result.Variants.Count == 0 ? null : result.Variants.ToDictionary(
                v => v.Key, v => new VariantSet { Current = result.Map[v.Key], Others = v.Value }, RelPath.Comparer),
        };
        FileOps.WriteJsonAtomic(Path.Combine(staging, ModJson), meta);

        if (previous != null)
        {
            // Old version aside, new one in, old one gone. If the program dies in between, LoadAll puts the old one back.
            // Game files hard-linked from the old version stay intact; the next Apply sees new sources and swaps them.
            var aside = Path.Combine(ModsDir, ReplacingPrefix + id);
            if (Directory.Exists(aside)) Directory.Delete(aside, true);
            Directory.Move(modDir, aside);
            Directory.Move(staging, modDir);
            DeleteFolder(aside);
        }
        else
        {
            Directory.Move(staging, modDir);
            var list = LoadList();
            list.Order.Insert(0, id);
            SaveList(list);
        }

        var mod = LoadMod(modDir, game);
        mod.UpdatedFrom = previous != null ? previous.Value.Meta.Version ?? "?" : null;
        foreach (var w in result.Warnings.Where(w => !mod.Warnings.Contains(w)).Reverse())
            mod.Warnings.Insert(0, w);
        return mod;
    }

    private const string ReplacingPrefix = "_replacing_";

    /// <summary>The installed mod that came from an earlier download of the same Nexus file, if any.</summary>
    private (string Dir, ModMeta Meta)? FindInstalledDownload(string source)
    {
        var (title, nexusId, _) = SplitDownloadName(source);
        if (nexusId == null) return null;
        foreach (var dir in Directory.EnumerateDirectories(ModsDir))
        {
            if (Path.GetFileName(dir).StartsWith('_')) continue;
            var meta = FileOps.ReadJson<ModMeta>(Path.Combine(dir, ModJson));
            if (meta?.NexusId != nexusId || meta.Source == null) continue;
            if (SplitDownloadName(meta.Source).Title.Equals(title, StringComparison.OrdinalIgnoreCase)) return (dir, meta);
        }
        return null;
    }

    internal static void DeleteFolder(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }

    public void Delete(Mod mod)
    {
        Directory.Delete(mod.Folder, true);
        var list = LoadList();
        list.Order.RemoveAll(x => x.Equals(mod.Id, RelPath.Comparison));
        list.Enabled.RemoveAll(x => x.Equals(mod.Id, RelPath.Comparison));
        SaveList(list);
    }

    private string UniqueId(string id)
    {
        var candidate = id;
        for (var n = 2; Directory.Exists(Path.Combine(ModsDir, candidate)); n++) candidate = $"{id} ({n})";
        return candidate;
    }

    /// <summary>Cleans a Nexus download name: "Stutter Reduction V 1 17 1.0 2026-12-10T18-33Z GXtS25MLr" -> "Stutter Reduction V 1".</summary>
    public static string CleanDownloadName(string fileName) => ParseDownloadName(fileName).Name;

    /// <summary>
    /// Splits a Nexus download name into the file's title, the Nexus mod id and the version.
    /// New style: "&lt;title&gt; &lt;mod id&gt; &lt;version&gt; &lt;yyyy-MM-ddTHH-mmZ&gt; &lt;random&gt;".
    /// Classic style: "&lt;title&gt;-&lt;mod id&gt;-&lt;version parts&gt;-&lt;unix time&gt;".
    /// Some uploaders title the file just "Mod"; then the id is kept in the name ("Mod 31") so mods stay tellable apart.
    /// </summary>
    public static (string Name, int? NexusId, string? Version) ParseDownloadName(string fileName)
    {
        var (title, id, version) = SplitDownloadName(fileName);
        var name = title.Replace('_', ' ').Trim();
        if (name.Length == 0) name = "Mod";
        if (id != null && (name.Length <= 3 || name.Equals("mod", StringComparison.OrdinalIgnoreCase)))
            name = $"{name} {id}";
        return (name, id, version);
    }

    /// <summary>The raw parts of a Nexus download name. Title is the file's title on Nexus (e.g. "Mod", "Titan Shift (for Mod Loader - .asi)").</summary>
    public static (string Title, int? NexusId, string? Version) SplitDownloadName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var m = Regex.Match(name, @"^(?<title>.+?)\s+(?<id>\d+)\s+(?<ver>[\w.]+)\s+\d{4}-\d{2}-\d{2}T\d{2}-\d{2}Z\s+\w+$");
        if (!m.Success)
            m = Regex.Match(name, @"^(?<title>.+?)-(?<id>\d+)-(?<ver>[\w.]+(?:-[\w.]+)*)-\d{9,11}$");
        if (!m.Success) return (name, null, null);
        return (m.Groups["title"].Value, int.Parse(m.Groups["id"].Value), m.Groups["ver"].Value.Replace('-', '.'));
    }

    public static void SaveMeta(Mod mod) => FileOps.WriteJsonAtomic(Path.Combine(mod.Folder, ModJson), mod.Meta);

    public static string SafeId(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var s = new string(name.Select(c => bad.Contains(c) ? ' ' : c).ToArray());
        s = Regex.Replace(s, @"\s+", " ").Trim().TrimStart('.', '_').TrimEnd('.');
        if (s.Length > 80) s = s[..80].Trim();
        return s.Length == 0 ? "Mod" : s;
    }
}
