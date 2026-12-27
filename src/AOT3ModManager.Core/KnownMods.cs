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
        [13] = "Mod Loader: other mods' dinput8.dll are placed as '<mod>.asi' (in Liberio mode plugins\\<mod>.dll) and it runs them all, and it serves game file mods from aot3mods\\files. Ctrl+F10 in the game opens its window. Settings and logs it writes next to AOT3.exe are yours and are left alone.",
        [16] = "Anime Names replaces data4.arc. It does not combine with the PT-BR translations (they patch data4.arc too).",
        [17] = "Only version 1.0 works next to the Mod Loader (1.0.22 or newer runs its patch for it, only for the game build it was made for). Without the Mod Loader, only one dinput8.dll mod can be on at a time.",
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

    /// <summary>Mods that use the Mod Loader's AOT3 Hook (key injection, play in the background): AI Companions, Menu Creation.</summary>
    public static bool NeedsAot3Hook(Mod mod) => mod.Meta.NexusId is 14 or 15;

    /// <summary>Titan Shift hooks the DirectInput keyboard; with AOT3 Hook on as well the game crashes (stack overflow).</summary>
    public static bool ClashesWithAot3Hook(Mod mod) =>
        mod.Meta.NexusId == 24 || mod.Files.Keys.Any(f => RelPath.IsUnder(f, "TitanShift"));

    /// <summary>
    /// The performance mods that change the same part of the game (streaming, thread pool, frame pacing). The Mod Loader warns
    /// when two of them are there: together they can stutter or crash. (Mod Loader docs, "Other mods", December 2026.)
    /// </summary>
    public static bool IsPerformanceMod(Mod mod) =>
        mod.Meta.NexusId == 17 ||
        mod.Files.Keys.Any(f => RelPath.FileName(f) is var n &&
            (n.Equals("StreamingBudget.dll", RelPath.Comparison) || n.Equals("aot3_linux_port.dll", RelPath.Comparison) ||
             n.Equals("AOT3VRAMFix.exe", RelPath.Comparison)));

    /// <summary>
    /// Outfit Framework: builds the outfit packs into its own file mod (aot3mods\files\Outfit Framework A or B) while the game
    /// runs, with its own root.rdb / root.rdx, the game's file index.
    /// </summary>
    public static bool IsOutfitFramework(Mod mod) => mod.Files.ContainsKey("plugins/outfit_framework.dll");
    public const string OutfitFrameworkFolders = "Outfit Framework*";
    /// <summary>The two folders its builder writes, taking turns. Nothing in them is the player's.</summary>
    public static readonly string[] OutfitFrameworkBuilds = ["Outfit Framework A", "Outfit Framework B"];

    /// <summary>
    /// Ticked mods that bring their own root.rdb while Outfit Framework has outfits to build. There is one index: the framework
    /// hands the game its own, made from the root.rdb in the game folder. As a file mod such a mod would be hidden by it; in the
    /// game folder itself the framework builds the outfits on top of it, and both work.
    /// </summary>
    public static List<Mod> IndexModsUnderOutfitFramework(IReadOnlyList<Mod> enabled) =>
        enabled.Any(IsOutfitFramework) && enabled.Any(m => m.Files.Keys.Any(f => RelPath.IsUnder(f, "aot3mods/outfits")))
            ? enabled.Where(m => !IsOutfitFramework(m) && m.Files.ContainsKey(Deployer.GameIndexFile)).ToList()
            : [];

    public static IReadOnlyList<Requirement> RequiresFor(Mod mod) =>
        mod.Meta.NexusId is { } id && Requires.TryGetValue(id, out var r) ? r : [];

    /// <summary>
    /// Settings files described for the settings window (from the mods' own readme and the comments in their .ini).
    /// Matched by the mod's Nexus id or by the mod having files in the same folder.
    /// </summary>
    private static readonly (int NexusId, ConfigSpec Spec)[] Configs =
    [
        (24, new ConfigSpec("TitanShift/TitanShift.ini", "TitanShift",
            "Titan Shift makes this file at its first game start. A change counts from the next start of the game.",
        [
            new("KeyTransform", SettingKind.Key, "Key to bite your hand and transform, and to change back to the Scout.", "F10"),
            new("KeyNext", SettingKind.Key, "Key to choose which Titan the next transformation makes.", "F11"),
            new("Health", SettingKind.Toggle, "Titans really hurt the Titan you play. When its health runs out you are the Scout again. Off: your Titan cannot be hurt.", "1"),
            new("Toughness", SettingKind.Number, "How much tougher your Titan is than the game's own numbers. 1 = the game's own damage, 4 = a quarter of it.", "4", 1, 20, 0.5, "x"),
            new("Regen", SettingKind.Number, "Health back per second, in percent of full, after 6 seconds without a hit. 0 = none.", "1.2", 0, 10, 0.1, "%/s"),
            new("Cooldown", SettingKind.Number, "Seconds before you can transform again after changing back. 0 = no wait.", "8", 0, 120, 1, "s"),
            new("BerserkSeconds", SettingKind.Number, "How long the Attack Titan's Berserk move lasts.", "25", 1, 120, 1, "s"),
            new("BlowsToKill", SettingKind.Number, "How many separate blows bring a Titan down. 1 = one blow.", "1", 1, 10, 1),
            new("AttackReach", SettingKind.Number, "How far your blows reach, in percent. 100 = normal, 60 = shorter.", "100", 30, 150, 5, "%"),
            new("PanelSize", SettingKind.Number, "Size of the move list and of the name card, in percent. 100 = normal, 130 = bigger.", "100", 60, 200, 5, "%"),
            new("Panel", SettingKind.Toggle, "Shows the move list (your keys) on screen.", "1"),
            new("DamageNumbers", SettingKind.Toggle, "Shows the damage numbers of your blows.", "1"),
            new("Blood", SettingKind.Toggle, "Blood effects.", "1"),
            new("HandBite", SettingKind.Toggle, "The Scout bites his hand before the transformation.", "1"),
            new("CameraScene", SettingKind.Toggle, "The camera shows the transformation as a scene.", "1"),
            new("ArrivalRoar", SettingKind.Toggle, "The Titan roars by himself when he has come, with the black bars. Off: you can move at once.", "0"),
            new("CameraShake", SettingKind.Toggle, "The camera shakes with the Titan's steps and blows.", "1"),
            new("BodyStays", SettingKind.Toggle, "After you change back, the Titan's body stays behind for a while.", "1"),
        ])),
        (4, new ConfigSpec("scripts/AOT3-No-Intro.ini", "NoIntro",
            "A change counts from the next start of the game.",
        [
            new("SkipLogos", SettingKind.Toggle, "Skips the company logos at game start.", "1"),
            new("SkipOpeningMovie", SettingKind.Toggle, "Skips the opening movie.", "1"),
            new("SkipPressAnyKey", SettingKind.Toggle, "Skips the 'press any key' title screen.", "1"),
            new("Log", SettingKind.Toggle, "Writes a log file (for bug reports).", "0"),
        ])),
    ];

    public static IEnumerable<ConfigSpec> ConfigsFor(Mod mod) =>
        Configs.Where(c => mod.Meta.NexusId == c.NexusId ||
                           mod.Files.ContainsKey(c.Spec.Rel) ||
                           (RelPath.Parent(c.Spec.Rel) is { } dir && !dir.Equals("scripts", RelPath.Comparison) &&
                            mod.Files.Keys.Any(f => RelPath.IsUnder(f, dir))))
               .Select(c => c.Spec);

    public static string? NoteFor(Mod mod) => mod.Meta.NexusId is { } id ? Notes.GetValueOrDefault(id) : null;

    public static string? BeforeRemovingFor(Mod mod) => mod.Meta.NexusId is { } id ? BeforeRemoving.GetValueOrDefault(id) : null;
}
