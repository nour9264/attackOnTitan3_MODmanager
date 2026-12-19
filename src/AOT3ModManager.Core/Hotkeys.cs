using System.Text.Json;
using System.Text.RegularExpressions;

namespace AOT3ModManager.Core;

/// <summary>One key of the modded game: what it does, which mod it belongs to, and where that was read.</summary>
public sealed class HotkeyEntry
{
    public required string Key { get; init; }
    public required string Action { get; init; }
    public required string Mod { get; init; }
    public required string Source { get; init; }
    /// <summary>Who else uses the same key (another mod, or the game itself). Null when nobody does.</summary>
    public string? Clash { get; set; }
}

/// <summary>
/// Every key the ticked mods use, read from where each mod keeps it:
///   * hotkeys.json of the Mod Loader family (AOT3 Hotkeys), with the player's own choices from %LOCALAPPDATA%\AOT3Mods\hotkeys.json,
///   * the mods' .ini files (Titan Shift's KeyTransform, Auto Just-Dodge's ToggleKey, Scout Travel's [Keys] ...),
///   * keys a mod has fixed in its code, as its page says (<see cref="Fixed"/>).
/// Two mods on one key, or a mod on a key the game itself uses (aot3-hotkeys\game_keys.json), are marked as a clash.
/// </summary>
public static class Hotkeys
{
    /// <summary>Keys that are not in any file: (a file of the mod, key, what it does). From the mods' pages and readmes, December 2026.</summary>
    private static readonly (string File, string Key, string Action)[] Fixed =
    [
        ("AoT3FirstPerson.asi", "Ctrl+F9", "First person on or off (holding R3 on a controller does the same)"),
        ("AoT3FirstPerson.asi", "Ctrl+PageUp / Ctrl+PageDown", "First person: wider or narrower view"),
        ("AoT3FirstPerson.asi", "Ctrl+Home / Ctrl+End", "First person: camera up or down in the head"),
        ("AoT3FirstPerson.asi", "Ctrl+Insert / Ctrl+Delete", "First person: camera forward or back in the head"),
        ("CharacterSwap.asi", "F3", "Opens the Character Swap menu"),
    ];

    /// <summary>What a key in a mod's .ini does when the file does not say it (the mod's page does).</summary>
    private static readonly (string File, string Key, string Action)[] IniLabels =
    [
        ("AutoDodge.ini", "ToggleKey", "Opens or closes the Auto Just-Dodge menu"),
        ("cloak_toggle.ini", "key", "Shows or hides the combat cloak"),
        ("scout-travel.ini", "Camp", "Camp (Ctrl + this key saves)"),
    ];

    private static readonly Regex KeyName = new("key|hotkey|toggle", RegexOptions.IgnoreCase);
    private static readonly HashSet<string> Modifiers = new(StringComparer.OrdinalIgnoreCase) { "Ctrl", "Shift", "Alt" };
    private static readonly HashSet<string> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Insert", "Delete", "Home", "End", "PageUp", "PageDown", "Pause", "Space", "Tab", "Backspace", "Enter", "Esc",
        "Up", "Down", "Left", "Right", "NumpadPlus", "NumpadMinus",
    };

    public static List<HotkeyEntry> Collect(IReadOnlyList<Mod> mods, string gameRoot, Manifest manifest, string? dataDir = null)
    {
        dataDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AOT3Mods");
        var overrides = ReadOverrides(Path.Combine(dataDir, "hotkeys.json"));
        var keys = new List<HotkeyEntry>();
        Dictionary<string, string>? gameKeys = null;

        foreach (var mod in mods)
        {
            // hotkeys.json (AOT3 Hotkeys): the declared default, or the player's own choice.
            foreach (var (rel, src) in mod.Files.Where(f => RelPath.FileName(f.Key).Equals("hotkeys.json", RelPath.Comparison) && RelPath.IsUnder(f.Key, "aot3mods/mods")))
                keys.AddRange(FromHotkeysJson(src, mod, overrides));
            if (gameKeys == null && mod.Files.FirstOrDefault(f => f.Key.EndsWith("aot3-hotkeys/game_keys.json", RelPath.Comparison)).Value is { } gk)
                gameKeys = ReadGameKeys(gk);

            // .ini files: the ones the settings window knows, and the ones a mod writes beside its own DLL at its first start.
            var inis = ModConfig.Find(mod, gameRoot, manifest).Where(c => c.Exists).Select(c => (c.Rel, c.FullPath, c.Spec)).ToList();
            foreach (var code in mod.Files.Keys.Where(f => f.EndsWith(".asi", RelPath.Comparison) || f.EndsWith(".dll", RelPath.Comparison)))
            {
                // Another mod's dinput8.dll goes in as "<mod>.asi", and its .ini is named after that (Autododge.asi, AutoDodge.ini).
                var stem = RelPath.FileName(code).Equals(Deployer.DInput8, RelPath.Comparison)
                    ? Path.GetFileNameWithoutExtension(Deployer.ProxyAsiName(mod))
                    : Path.GetFileNameWithoutExtension(RelPath.FileName(code));
                // beside AOT3.exe, beside the DLL, or in a folder of its own name beside AOT3.exe (Titan Shift: TitanShift\TitanShift.ini)
                foreach (var rel in new[] { stem + ".ini", (RelPath.Parent(code) is { } d ? d + "/" : "") + stem + ".ini", $"{stem}/{stem}.ini" }.Distinct(RelPath.Comparer))
                {
                    var full = RelPath.ToFull(gameRoot, rel);
                    if (File.Exists(full) && !inis.Any(i => i.Rel.Equals(rel, RelPath.Comparison))) inis.Add((rel, full, null));
                }
            }
            // Parts of the Mod Loader family keep their settings in %LOCALAPPDATA%\AOT3Mods\<part>.ini (Scout Travel).
            foreach (var part in mod.Files.Keys.Where(f => RelPath.IsUnder(f, "aot3mods/mods")).Select(f => f.Split('/')[2]).Distinct(RelPath.Comparer))
            {
                var full = Path.Combine(dataDir, part + ".ini");
                if (File.Exists(full)) inis.Add((@"%LOCALAPPDATA%\AOT3Mods\" + part + ".ini", full, null));
            }
            foreach (var (rel, full, spec) in inis) keys.AddRange(FromIni(rel, full, spec, mod));

            foreach (var (file, key, action) in Fixed)
                if (mod.Files.Keys.Any(f => RelPath.FileName(f).Equals(file, RelPath.Comparison)))
                    keys.Add(new HotkeyEntry { Key = key, Action = action, Mod = mod.DisplayName, Source = "fixed in the mod (its page or readme)" });
        }

        MarkClashes(keys, gameKeys ?? new());
        return keys.OrderBy(k => SortKey(k.Key)).ThenBy(k => k.Mod, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<HotkeyEntry> FromHotkeysJson(string path, Mod mod, Dictionary<string, Dictionary<string, string>> overrides)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or JsonException) { yield break; }
        using (doc)
        {
            var root = doc.RootElement;
            var id = ModLoaderStatus.Str(root, "mod") ?? "";
            var title = ModLoaderStatus.Str(root, "title") ?? mod.DisplayName;
            if (!root.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array) yield break;
            foreach (var a in actions.EnumerateArray())
            {
                var actionId = ModLoaderStatus.Str(a, "id") ?? "";
                var mine = overrides.GetValueOrDefault(id)?.GetValueOrDefault(actionId);
                var key = mine ?? ModLoaderStatus.Str(a, "default") ?? "";
                if (key.Length == 0) continue; // no key by default (a controller button only, or for the player to choose)
                yield return new HotkeyEntry
                {
                    Key = key,
                    Action = ModLoaderStatus.Str(a, "label") ?? actionId,
                    Mod = title.Equals(mod.DisplayName, StringComparison.OrdinalIgnoreCase) ? title : $"{mod.DisplayName} · {title}",
                    Source = mine != null ? "your choice in the Mod Loader window (Keys)" : "AOT3 Hotkeys default, change it in the Mod Loader window (Keys)",
                };
            }
        }
    }

    private static IEnumerable<HotkeyEntry> FromIni(string rel, string full, ConfigSpec? spec, Mod mod)
    {
        IniDocument doc;
        try { doc = IniDocument.Load(full); }
        catch (IOException) { yield break; }
        foreach (var (section, name, value, comment, _) in doc.Entries())
        {
            var keysSection = section.Equals("Keys", StringComparison.OrdinalIgnoreCase);
            if (!keysSection && !KeyName.IsMatch(name)) continue;
            if (KeyText(value, keysSection) is not { } key) continue;
            var described = spec?.Settings.FirstOrDefault(s => s.Key.Equals(name, StringComparison.OrdinalIgnoreCase))?.Description
                            ?? IniLabels.FirstOrDefault(l => RelPath.FileName(rel).Equals(l.File, StringComparison.OrdinalIgnoreCase) &&
                                                             l.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Action;
            yield return new HotkeyEntry
            {
                Key = key,
                // In a [Keys] section the comment on top describes the section, not its first key.
                Action = described ?? (comment.Length is > 0 and < 120 && !keysSection ? comment : Humanize(name)),
                Mod = mod.DisplayName,
                Source = $"{rel.Replace('/', '\\')}  {name}={value}",
            };
        }
    }

    /// <summary>"F10", "Ctrl+Shift+C", 0x74 (a Windows key code), or a bare number in a [Keys] section (Scout Travel: 7 = F7).</summary>
    public static string? KeyText(string value, bool keysSection = false)
    {
        var v = value.Trim();
        if (v.Length == 0) return null;
        if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && int.TryParse(v[2..], System.Globalization.NumberStyles.HexNumber, null, out var vk))
            return vk switch
            {
                >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
                >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
                0x2D => "Insert", 0x2E => "Delete", 0x24 => "Home", 0x23 => "End", 0x21 => "PageUp", 0x22 => "PageDown", 0x13 => "Pause",
                _ => null,
            };
        if (keysSection && int.TryParse(v, out var n) && n is >= 1 and <= 24) return $"F{n}";
        var parts = v.Split('+', StringSplitOptions.TrimEntries);
        var last = parts[^1];
        var isKey = Regex.IsMatch(last, @"^F([1-9]|1[0-9]|2[0-4])$", RegexOptions.IgnoreCase) || (last.Length == 1 && char.IsLetterOrDigit(last[0])) || NamedKeys.Contains(last);
        if (!isKey || parts[..^1].Any(m => !Modifiers.Contains(m))) return null;
        // A lone digit outside [Keys] is a switch (KeySounds=0), not a key.
        if (parts.Length == 1 && last.Length == 1 && char.IsDigit(last[0]) && !keysSection) return null;
        return string.Join("+", parts.Select(p => p.Length == 1 ? p.ToUpperInvariant() : char.ToUpperInvariant(p[0]) + p[1..]));
    }

    private static void MarkClashes(List<HotkeyEntry> keys, Dictionary<string, string> gameKeys)
    {
        static IEnumerable<string> Each(string key) => key.Split(" / ").Select(k => k.Replace(" ", "").ToUpperInvariant());
        foreach (var k in keys)
        {
            var others = keys.Where(o => o != k && Each(o.Key).Intersect(Each(k.Key)).Any() && !(o.Mod == k.Mod && o.Action == k.Action))
                .Select(o => $"'{o.Mod}' ({o.Action})").Distinct().ToList();
            foreach (var single in Each(k.Key))
                if (gameKeys.FirstOrDefault(g => g.Key.Equals(single, StringComparison.OrdinalIgnoreCase)).Value is { } what)
                    others.Add($"the game: {single} {what}");
            if (others.Count > 0) k.Clash = "Also used by " + string.Join("; ", others);
        }
    }

    private static Dictionary<string, Dictionary<string, string>> ReadOverrides(string path)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("bindings", out var b) || b.ValueKind != JsonValueKind.Object) return result;
            foreach (var mod in b.EnumerateObject().Where(m => m.Value.ValueKind == JsonValueKind.Object))
                foreach (var action in mod.Value.EnumerateObject().Where(a => a.Value.ValueKind == JsonValueKind.Object))
                    if (ModLoaderStatus.Str(action.Value, "key") is { } key)
                        (result.TryGetValue(mod.Name, out var m) ? m : result[mod.Name] = new(StringComparer.OrdinalIgnoreCase))[action.Name] = key;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        return result;
    }

    private static Dictionary<string, string> ReadGameKeys(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("keys", out var k) && k.ValueKind == JsonValueKind.Object
                ? k.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.OrdinalIgnoreCase)
                : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return new(); }
    }

    private static string Humanize(string name) => Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");

    /// <summary>F-keys in number order first, then the rest by name.</summary>
    private static string SortKey(string key)
    {
        var last = key.Split(" / ")[0].Split('+')[^1];
        return Regex.Match(last, @"^F(\d+)$", RegexOptions.IgnoreCase) is { Success: true } m ? $"0{int.Parse(m.Groups[1].Value):D2}{key}" : "1" + key;
    }
}
