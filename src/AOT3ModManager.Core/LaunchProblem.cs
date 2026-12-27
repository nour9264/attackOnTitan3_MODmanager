using System.ComponentModel;

namespace AOT3ModManager.Core;

/// <summary>Why the game (or Project Liberio) did not start, in words a player can act on.</summary>
public static class LaunchProblem
{
    // winerror.h: Windows did not start the file because the antivirus found something in it, or removed it for that.
    private const int VirusInfected = 225, VirusDeleted = 226;

    public static bool IsAntivirus(Exception ex) => ex is Win32Exception { NativeErrorCode: VirusInfected or VirusDeleted };

    public static string Blocked(string exe) =>
        $"Your antivirus stopped this file, so nothing was started:\n\n{exe}\n\n" + WhatToDo;

    /// <summary>Liberio lists its edition as installed, but the exe is gone: what an antivirus leaves behind when it takes a file away.</summary>
    public static string Removed(string exe) =>
        $"Liberio's A.O.T. 3 Edition is installed, but its exe is missing:\n\n{exe}\n\nMost likely your antivirus took it away (quarantine).\n\n" + WhatToDo;

    private const string WhatToDo =
        "The mod manager cannot tell whether this is a false alarm. Tools that load code into a game are often reported by mistake, but check first: " +
        "ask on the file's own page or Discord whether others see the same.\n\n" +
        "If you trust it: open your antivirus, find this entry (Windows Security > Protection history) and restore only this file. If it does not come back, " +
        "install it again. There is no need to turn the antivirus off.\n\n" +
        "Your mods are applied; only the start is missing.";
}