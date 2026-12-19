namespace AOT3ModManager.Core;

/// <summary>A saved setup of the mods list under a name the player chose: the order (top first) and which mods are ticked.</summary>
public sealed class Preset
{
    public string Name { get; set; } = "";
    public List<string> Order { get; set; } = [];
    public List<string> Enabled { get; set; } = [];
}

/// <summary>presets.json next to the exe.</summary>
public sealed class PresetList
{
    public List<Preset> Presets { get; set; } = [];

    public Preset? Find(string name) => Presets.FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves <paramref name="list"/> under <paramref name="name"/>, replacing a preset of the same name (in its place).</summary>
    public Preset Save(string name, ModList list)
    {
        var preset = new Preset { Name = name.Trim(), Order = [.. list.Order], Enabled = [.. list.Enabled] };
        var i = Presets.FindIndex(p => p.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) Presets[i] = preset;
        else Presets.Add(preset);
        return preset;
    }

    public bool Delete(string name) => Presets.RemoveAll(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;

    /// <summary>
    /// The mods list with <paramref name="preset"/> loaded over the installed mods (<paramref name="installed"/>, top first):
    /// the preset's mods in its order with its ticks, then mods installed after it was saved, unticked, in their current order.
    /// The preset's mods that are not installed any more are left out and returned in Missing.
    /// </summary>
    public static (ModList List, List<string> Missing) Apply(Preset preset, IReadOnlyList<string> installed)
    {
        var present = new HashSet<string>(installed, RelPath.Comparer);
        var order = preset.Order.Where(present.Contains).Distinct(RelPath.Comparer).ToList();
        var placed = new HashSet<string>(order, RelPath.Comparer);
        order.AddRange(installed.Where(id => !placed.Contains(id)));
        var list = new ModList
        {
            Order = order,
            Enabled = preset.Enabled.Where(placed.Contains).Distinct(RelPath.Comparer).ToList(),
        };
        var missing = preset.Order.Concat(preset.Enabled).Where(id => !present.Contains(id)).Distinct(RelPath.Comparer).ToList();
        return (list, missing);
    }
}
