using System.Diagnostics;

namespace AOT3ModManager.Core;

/// <summary>
/// Mods made for .asi files often bring the Ultimate ASI Loader along, under whatever proxy name the author picked
/// (No-Intro: version.dll, Blood Enhanced: winmm.dll, the very same file). The AOT3 Mod Loader loads .asi files itself, so
/// next to it that copy would load every .asi twice, and beside AOT3.exe it makes Project Liberio leave the mods out.
/// </summary>
public static class AsiLoaders
{
    private static readonly Dictionary<string, (long Mtime, bool Is)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="rel"/> is a DLL beside AOT3.exe that only loads .asi files: version.dll (nothing else uses that name in
    /// this game's mods), or any proxy name whose version info says Ultimate ASI Loader.
    /// </summary>
    public static bool Is(string rel, string source)
    {
        if (rel.Contains('/')) return false;
        if (rel.Equals(Deployer.AsiLoader, RelPath.Comparison)) return true;
        return Deployer.LiberioProxyNames.Contains(rel, StringComparer.OrdinalIgnoreCase) && IsUltimateAsiLoader(source);
    }

    private static bool IsUltimateAsiLoader(string path)
    {
        if (!File.Exists(path)) return false;
        var mtime = File.GetLastWriteTimeUtc(path).Ticks;
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var c) && c.Mtime == mtime) return c.Is;
            var v = FileVersionInfo.GetVersionInfo(path);
            var found = new[] { v.ProductName, v.FileDescription, v.OriginalFilename }
                .Any(s => s != null && s.Replace('-', ' ').Contains("Ultimate ASI Loader", StringComparison.OrdinalIgnoreCase));
            Cache[path] = (mtime, found);
            return found;
        }
    }
}
