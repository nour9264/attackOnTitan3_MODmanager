namespace AOT3ModManager.Core;

/// <summary>
/// Things the authors say on their Nexus pages that the manager cannot see in the files
/// (nexusmods.com/attackontitan3/mods/&lt;id&gt;, checked December 2026).
/// </summary>
public static class KnownMods
{
    private static readonly Dictionary<int, string> Notes = new()
    {
        [5] = "THAIMOD uses the Italian language slot and replaces root.rdb/root.rdx. Do not combine it with other translations.",
        [13] = "Mod Loader: while it is ticked, other mods' dinput8.dll are placed as '<mod>.asi' and it runs them all. Settings and logs it writes next to AOT3.exe are yours and are left alone.",
        [16] = "Anime Names replaces data4.arc. It does not combine with the PT-BR translations (they patch data4.arc too).",
        [17] = "Without the Mod Loader, only one dinput8.dll mod can be on at a time. With it ticked, they work together.",
        [24] = "Without the Mod Loader, only one dinput8.dll mod can be on at a time. With it ticked, they work together.",
        [26] = "Before removing: switch back to the Scout uniform and save, otherwise the outfit menu can break.",
    };

    /// <summary>Mods that need the player to do something in game before they are taken out.</summary>
    private static readonly Dictionary<int, string> BeforeRemoving = new()
    {
        [26] = Notes[26],
        [35] = "Unequip skills above the normal cap before removing Skill Capacity.",
    };

    public const int ModLoaderId = 13;

    public static string NexusFilesUrl(int nexusId) => $"https://www.nexusmods.com/{NexusClient.GameDomain}/mods/{nexusId}?tab=files";

    /// <summary>
    /// The newest Mod Loader download (Nexus mod 13: "Mod Loader 13 1.0.5 2026-12-12T02-24Z xxxx.zip") in the folder or
    /// one level below it (people keep mods in a sub folder of Downloads). Null if there is none. The manager never ships
    /// the Mod Loader itself: its license wants players to get it from its Nexus page.
    /// </summary>
    public static string? FindModLoaderDownload(string downloadsDir)
    {
        if (!Directory.Exists(downloadsDir)) return null;
        var archives = new[] { ".zip", ".rar", ".7z" };
        IEnumerable<string> Candidates(string dir) =>
            Directory.EnumerateFiles(dir).Where(f => archives.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        try
        {
            return Candidates(downloadsDir)
                .Concat(Directory.EnumerateDirectories(downloadsDir).SelectMany(d =>
                {
                    try { return Candidates(d).ToList(); } catch (UnauthorizedAccessException) { return []; }
                }))
                .Where(f => ModRepository.SplitDownloadName(Path.GetFileName(f)) is { NexusId: ModLoaderId } n &&
                            n.Title.StartsWith("Mod Loader", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Requirements on Nexus, for when Nexus could not be asked yet.</summary>
    private static readonly Dictionary<int, Requirement[]> Requires = new()
    {
        [14] = [new() { NexusId = ModLoaderId, Name = "Mod Loader" }],
        [15] = [new() { NexusId = ModLoaderId, Name = "Mod Loader" }, new() { NexusId = 14, Name = "Menu Creation" }],
    };

    public static IReadOnlyList<Requirement> RequiresFor(Mod mod) =>
        mod.Meta.NexusId is { } id && Requires.TryGetValue(id, out var r) ? r : [];

    public static string? NoteFor(Mod mod) => mod.Meta.NexusId is { } id ? Notes.GetValueOrDefault(id) : null;

    public static string? BeforeRemovingFor(Mod mod) => mod.Meta.NexusId is { } id ? BeforeRemoving.GetValueOrDefault(id) : null;
}
