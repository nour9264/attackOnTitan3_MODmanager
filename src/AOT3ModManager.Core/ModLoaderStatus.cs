using System.Text.Json;

namespace AOT3ModManager.Core;

/// <summary>One line of the plugin list in aot3_modloader.status.json.</summary>
public sealed record PluginStatus(string File, string Kind, string State, int Error, string Note)
{
    /// <summary>Another mod's dinput8.dll: "early" (before the game runs) or "late"; empty for other kinds.</summary>
    public string Mode { get; init; } = "";
    /// <summary>What a patch-only proxy did (Stutter Reduction): patched, refused, failed, crashed, bad-image, needs-early.</summary>
    public string Effect { get; init; } = "";
    /// <summary>Its code crashed inside the loader's call and was left out for the rest of that game session.</summary>
    public bool Crashed { get; init; }

    public bool Failed => Crashed || State.Equals("failed", StringComparison.OrdinalIgnoreCase);
    public bool Loaded => !Crashed && State.Equals("loaded", StringComparison.OrdinalIgnoreCase);
    public bool Off => State.Equals("off", StringComparison.OrdinalIgnoreCase);

    /// <summary>"failed (error 126: a DLL it needs is missing)", "loaded", "skipped: not a 64 bit DLL".</summary>
    public string Describe()
    {
        var text = Crashed ? "crashed" : State;
        if (Failed && Error != 0) text += $" (error {Error}: {ModLoaderStatus.ExplainError(Error)})";
        if (Mode.Length > 0) text += $", runs {Mode}";
        if (Effect.Length > 0) text += $", patch {Effect}";
        if (Note.Length > 0) text += ": " + Note;
        return text;
    }
}

/// <summary>
/// What the AOT3 Mod Loader wrote about its last game start: every plugin/.asi it found, its kind and whether it loaded,
/// with the Windows error when it did not (aot3_modloader.status.json beside AOT3.exe, written by its WriteStatus()).
/// </summary>
public sealed class ModLoaderStatus
{
    public const string FileName = "aot3_modloader.status.json";

    public string? Written { get; init; }
    public string Phase { get; init; } = "";
    /// <summary>The file the game loaded the loader as: dinput8.dll, or XAudio2_9.dll in Liberio mode (Mod Loader 1.0.25).</summary>
    public string Entry { get; init; } = Deployer.DInput8;
    /// <summary>"defaults", or where its settings came from.</summary>
    public string Settings { get; init; } = "";
    public bool CrashDumps { get; init; }
    public List<PluginStatus> Plugins { get; init; } = [];

    public bool LiberioEntry => Entry.Equals(Deployer.LiberioEntry, StringComparison.OrdinalIgnoreCase);

    public static ModLoaderStatus? Read(string gameRoot)
    {
        var path = Path.Combine(gameRoot, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var status = new ModLoaderStatus
            {
                Written = Str(root, "written"),
                Phase = Str(root, "phase") ?? "",
                Entry = Str(root, "entry") ?? Deployer.DInput8,
                Settings = Str(root, "settings") ?? "",
                CrashDumps = Bool(root, "crash_dumps"),
            };
            if (root.TryGetProperty("plugins", out var plugins) && plugins.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in plugins.EnumerateArray())
                {
                    if (Str(p, "file") is not { Length: > 0 } file) continue;
                    var error = p.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0;
                    status.Plugins.Add(new PluginStatus(file.Replace('\\', '/'), Str(p, "kind") ?? "", Str(p, "state") ?? "", error, Str(p, "note") ?? "")
                    {
                        Mode = Str(p, "mode") ?? "",
                        Effect = Str(p, "effect") ?? "",
                        Crashed = Bool(p, "crashed"),
                    });
                }
            }
            return status;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null; // being rewritten by the game right now, or not ours to read
        }
    }

    /// <summary>The plugins that came from each mod, matched through the files the manager put into the game.</summary>
    public Dictionary<string, List<PluginStatus>> ByMod(Manifest manifest)
    {
        var owner = manifest.Entries.ToDictionary(e => e.Rel, e => e.ModId, RelPath.Comparer);
        var result = new Dictionary<string, List<PluginStatus>>(RelPath.Comparer);
        foreach (var p in Plugins)
        {
            if (!owner.TryGetValue(p.File, out var modId)) continue;
            if (!result.TryGetValue(modId, out var list)) result[modId] = list = [];
            list.Add(p);
        }
        return result;
    }

    public static string ExplainError(int error) => error switch
    {
        2 or 3 => "file not found",
        5 => "access denied (antivirus?)",
        126 => "a DLL it needs is missing",
        127 => "a function it needs is missing (wrong game or library version?)",
        193 => "not a valid 64-bit DLL",
        1114 => "its start-up code failed",
        _ => "Windows error",
    };

    internal static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
}

/// <summary>One file mod as the Mod Loader saw it at the last game start.</summary>
public sealed record FileModState(string Name, bool On, int Files, string State, string Note);

/// <summary>Two or more file mods that change the same file ("file") or the same archive entries ("entries").</summary>
public sealed record FileModConflict(string Kind, string What, int Count, List<string> Mods, string Winner);

/// <summary>
/// What the Mod Loader wrote about the file mods it served at the last game start (aot3_filemods.status.json beside AOT3.exe,
/// Mod Loader 1.0.25 filemods_win.h WriteFileModsStatus()).
/// </summary>
public sealed class FileModsStatus
{
    public const string FileName = "aot3_filemods.status.json";

    public string? Written { get; init; }
    public bool Enabled { get; init; }
    public bool Active { get; init; }
    public List<string> Notes { get; init; } = [];
    public List<FileModState> Mods { get; init; } = [];
    public int Overrides { get; init; }
    /// <summary>Overrides the game really opened (each is marked the first time it reads it).</summary>
    public int Served { get; init; }
    public List<FileModConflict> Conflicts { get; init; } = [];

    public static FileModsStatus? Read(string gameRoot)
    {
        var path = Path.Combine(gameRoot, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            IEnumerable<JsonElement> Items(string name) =>
                root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToList() : [];
            var overrides = Items("overrides").ToList();
            return new FileModsStatus
            {
                Written = ModLoaderStatus.Str(root, "written"),
                Enabled = ModLoaderStatus.Bool(root, "enabled"),
                Active = ModLoaderStatus.Bool(root, "active"),
                Notes = Items("notes").Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()!).ToList(),
                Mods = Items("mods").Select(m => new FileModState(ModLoaderStatus.Str(m, "name") ?? "", ModLoaderStatus.Bool(m, "on"),
                    ModLoaderStatus.Int(m, "files"), ModLoaderStatus.Str(m, "state") ?? "", ModLoaderStatus.Str(m, "note") ?? "")).ToList(),
                Overrides = overrides.Count,
                Served = overrides.Count(o => ModLoaderStatus.Bool(o, "served")),
                Conflicts = Items("conflicts").Select(c => new FileModConflict(ModLoaderStatus.Str(c, "kind") ?? "", ModLoaderStatus.Str(c, "what") ?? "",
                    ModLoaderStatus.Int(c, "count"),
                    c.TryGetProperty("mods", out var ms) && ms.ValueKind == JsonValueKind.Array ? ms.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [],
                    ModLoaderStatus.Str(c, "winner") ?? "")).ToList(),
            };
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
