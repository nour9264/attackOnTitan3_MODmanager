using System.Diagnostics;
using Microsoft.Win32;

namespace AOT3ModManager.Core;

/// <summary>
/// RivaTuner Statistics Server, the on-screen display of MSI Afterburner. It writes its own hook of the picture back over
/// Project Liberio's: Liberio's overlay is then never called ("the overlay is not ready" in its log), and the character menu
/// of Another Mode opens without its characters. The game itself and the other mods are not affected.
/// </summary>
public static class Rtss
{
    /// <summary>RTSS is running and would hook the game.</summary>
    public static bool HooksGame()
    {
        try
        {
            var running = Process.GetProcessesByName("RTSS");
            foreach (var p in running) p.Dispose();
            return running.Length > 0 && !IsExcluded(ProfilesDir());
        }
        catch (InvalidOperationException) { return false; }
    }

    private static string? ProfilesDir()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Unwinder\RTSS");
        return key?.GetValue("InstallDir") is string { Length: > 0 } dir ? Path.Combine(dir, "Profiles") : null;
    }

    /// <summary>
    /// The player's own RTSS settings leave the game alone: AOT3.exe is in its list with "Application detection level: None"
    /// (EnableHooking 0 in Profiles\AOT3.exe.cfg), or that is the setting for every program (Profiles\Global).
    /// </summary>
    public static bool IsExcluded(string? profilesDir)
    {
        if (profilesDir == null) return false;
        foreach (var name in new[] { GameIndex.GameExe + ".cfg", "Global" })
        {
            try
            {
                var file = Path.Combine(profilesDir, name);
                if (File.Exists(file) && IniDocument.Load(file).Get("Hooking", "EnableHooking") is { } v) return v == "0";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    public const string WhatToDo =
        "RivaTuner (RTSS, the on-screen display of MSI Afterburner) is running. With Project Liberio it switches Liberio's overlay off: " +
        "the character menu (Change Appearance > People) opens without the characters. Your mods are not the cause.\n\n" +
        "To fix it, do one of these before the start:\n" +
        "  •  Close RivaTuner (its icon near the clock > Exit). Or:\n" +
        "  •  Keep it for your other games: in RivaTuner press Add, choose AOT3.exe, and set 'Application detection level' to None. " +
        "The manager then stops asking.";
}