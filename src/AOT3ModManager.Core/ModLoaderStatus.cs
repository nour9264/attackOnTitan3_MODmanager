using System.Text.Json;

namespace AOT3ModManager.Core;

/// <summary>One line of the plugin list in aot3_modloader.status.json.</summary>
public sealed record PluginStatus(string File, string Kind, string State, int Error, string Note)
{
    public bool Failed => State.Equals("failed", StringComparison.OrdinalIgnoreCase);
    public bool Loaded => State.Equals("loaded", StringComparison.OrdinalIgnoreCase);

    /// <summary>"failed (error 126: a DLL it needs is missing)", "loaded", "skipped: not a 64 bit DLL".</summary>
    public string Describe()
    {
        var text = State;
        if (Failed && Error != 0) text += $" (error {Error}: {ModLoaderStatus.ExplainError(Error)})";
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
    public List<PluginStatus> Plugins { get; init; } = [];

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
            };
            if (root.TryGetProperty("plugins", out var plugins) && plugins.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in plugins.EnumerateArray())
                {
                    if (Str(p, "file") is not { Length: > 0 } file) continue;
                    var error = p.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0;
                    status.Plugins.Add(new PluginStatus(file.Replace('\\', '/'), Str(p, "kind") ?? "", Str(p, "state") ?? "", error, Str(p, "note") ?? ""));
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

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
