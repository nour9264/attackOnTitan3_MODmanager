namespace AOT3ModManager.Core;

public sealed record MissingRequirement(Mod Mod, Requirement Needs, bool Installed);

/// <summary>"AI Companions needs Mod Loader and Menu Creation": checks ticked mods against their Nexus requirements.</summary>
public static class Requirements
{
    /// <summary>From Nexus when known, otherwise the built-in list (works offline and for mods installed before).</summary>
    public static IReadOnlyList<Requirement> Of(Mod mod) => mod.Meta.Requires ?? KnownMods.RequiresFor(mod);

    private static bool Provides(Mod m, Requirement r) =>
        m.Meta.NexusId == r.NexusId || (r.NexusId == KnownMods.ModLoaderId && m.IsModLoader);

    public static List<MissingRequirement> Missing(IReadOnlyList<Mod> enabled, IReadOnlyList<Mod> installed)
    {
        var missing = new List<MissingRequirement>();
        foreach (var mod in enabled)
            foreach (var r in Of(mod))
                if (!enabled.Any(m => Provides(m, r)))
                    missing.Add(new MissingRequirement(mod, r, installed.Any(m => Provides(m, r))));
        return missing;
    }
}
