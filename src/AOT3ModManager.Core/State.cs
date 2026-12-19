namespace AOT3ModManager.Core;

public static class EntryKind
{
    /// <summary>The game had this file; the original sits in the backup folder.</summary>
    public const string Replaced = "replaced";
    /// <summary>The game did not have this file (dinput8.dll, plugins/...); removing it restores vanilla.</summary>
    public const string Added = "added";
}

/// <summary>One file the manager has put into the game folder.</summary>
public sealed class ManifestEntry
{
    public string Rel { get; set; } = "";
    public string Kind { get; set; } = EntryKind.Added;
    public string ModId { get; set; } = "";
    public string Source { get; set; } = "";
    public long SourceSize { get; set; }
    public long SourceMtime { get; set; }
    public long DeployedSize { get; set; }
    public long DeployedMtime { get; set; }
    /// <summary>The mod lets players edit this file (player_editable in its files.json): copied, not linked, and changes are expected.</summary>
    public bool Editable { get; set; }
}

public sealed class Manifest
{
    public int Version { get; set; } = 1;
    public string? GameRoot { get; set; }
    public List<ManifestEntry> Entries { get; set; } = [];
    /// <summary>Folders the manager created inside the game folder, removed again once empty.</summary>
    public List<string> CreatedDirs { get; set; } = [];

    public ManifestEntry? Find(string rel) => Entries.FirstOrDefault(e => e.Rel.Equals(rel, RelPath.Comparison));
}

/// <summary>
/// One line of journal.log. Every file operation appends a "begin" line before it touches anything and a
/// "done" line (carrying the manifest change) after it. manifest.json is only rewritten every few hundred
/// steps; until then the done lines are the record. If the log exists at start-up, the last run died:
/// the done lines are replayed into the manifest and a trailing begin without its done is undone/finished.
/// </summary>
public sealed class Journal
{
    public string Op { get; set; } = "";   // "deploy" | "undeploy"
    public string Rel { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool HadOriginal { get; set; }
    public List<string> NewDirs { get; set; } = [];
    /// <summary>False on the line written before the step, true on the line written after it.</summary>
    public bool Done { get; set; }
    /// <summary>On a finished deploy: the manifest entry it added.</summary>
    public ManifestEntry? Entry { get; set; }
}

/// <summary>MD5 and size of every original file at the moment the manager first backed it up. Used by Verify.</summary>
public sealed class Baseline
{
    public Dictionary<string, BaselineFile> Files { get; set; } = new(RelPath.Comparer);
}

public sealed class BaselineFile
{
    public string Md5 { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>
/// Everything the manager remembers lives in one folder (default: MOD MANAGER\_state):
///   manifest.json  - what is deployed right now
///   journal.json   - the operation in progress (normally absent)
///   baseline.json  - fingerprints of the original files
///   backup\...     - the original files, same relative paths as in the game
/// Keep this folder on the same drive as the game: backups are then instant moves, not copies.
/// </summary>
public sealed class StateStore
{
    public string Dir { get; }
    public string BackupDir => Path.Combine(Dir, "backup");
    private string ManifestPath => Path.Combine(Dir, "manifest.json");
    private string JournalPath => Path.Combine(Dir, "journal.log");
    private string BaselinePath => Path.Combine(Dir, "baseline.json");

    public StateStore(string dir)
    {
        Dir = Path.GetFullPath(dir);
        Directory.CreateDirectory(Dir);
    }

    public Manifest LoadManifest() => FileOps.ReadJson<Manifest>(ManifestPath) ?? new Manifest();
    public void SaveManifest(Manifest m) => FileOps.WriteJsonAtomic(ManifestPath, m);

    public Baseline LoadBaseline()
    {
        var b = FileOps.ReadJson<Baseline>(BaselinePath) ?? new Baseline();
        b.Files = new Dictionary<string, BaselineFile>(b.Files, RelPath.Comparer);
        return b;
    }
    public void SaveBaseline(Baseline b) => FileOps.WriteJsonAtomic(BaselinePath, b);

    /// <summary>known-files.json: files the player said are part of their game (DLC added by hand), checked like the built-in list.</summary>
    private string KnownFilesPath => Path.Combine(Dir, "known-files.json");
    public List<GameFile> LoadKnownFiles() => FileOps.ReadJson<List<GameFile>>(KnownFilesPath) ?? [];
    public void SaveKnownFiles(List<GameFile> files) => FileOps.WriteJsonAtomic(KnownFilesPath, files);

    public HashCache HashCache() => new(Path.Combine(Dir, "hash-cache.json"));

    /// <summary>The journal lines in order, or null when there is no journal. A torn last line (crash mid-write) is ignored.</summary>
    public List<Journal>? LoadJournal()
    {
        if (!File.Exists(JournalPath)) return null;
        var lines = new List<Journal>();
        foreach (var line in File.ReadLines(JournalPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (System.Text.Json.JsonSerializer.Deserialize<Journal>(line, FileOps.Json) is { } j) lines.Add(j);
            }
            catch (System.Text.Json.JsonException)
            {
                break; // only the last line can be torn
            }
        }
        return lines.Count == 0 ? null : lines;
    }

    /// <summary>Appends one line and flushes it to disk before returning.</summary>
    public void AppendJournal(Journal j)
    {
        var line = System.Text.Json.JsonSerializer.Serialize(j, FileOps.JsonLine) + "\n";
        using var fs = new FileStream(JournalPath, FileMode.Append, FileAccess.Write, FileShare.None);
        var bytes = System.Text.Encoding.UTF8.GetBytes(line);
        fs.Write(bytes);
        fs.Flush(true);
    }

    public void ClearJournal() => FileOps.DeleteFile(JournalPath);

    public string BackupPath(string rel) => RelPath.ToFull(BackupDir, rel);
}
