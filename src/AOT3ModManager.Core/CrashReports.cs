using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AOT3ModManager.Core;

/// <summary>One crash of the game: where it happened and which files were on the stack.</summary>
public sealed class CrashReport
{
    public required DateTime Time { get; init; }
    /// <summary>"Liberio" (its crash record) or "Mod Loader" (its crash dump).</summary>
    public required string Source { get; init; }
    public required string File { get; init; }
    /// <summary>"access violation", "stack overflow" ...</summary>
    public string Exception { get; init; } = "";
    /// <summary>The file the crash happened in ("Titan Shift.dll"), and the offset in it ("1d2b1").</summary>
    public string? Module { get; init; }
    public string? Offset { get; init; }
    /// <summary>The other files on the crashing thread's stack, nearest first, without the game and Windows.</summary>
    public List<string> StackModules { get; init; } = [];
    /// <summary>What the game was doing (Liberio's "last steps").</summary>
    public string? LastStep { get; init; }
    /// <summary>The game kept running after it (Liberio caught the fault).</summary>
    public bool Continued { get; init; }

    /// <summary>The file it crashed in when that is a mod (not the game or Windows). Otherwise null: the mods on the stack are only suspects.</summary>
    public string? Culprit => Module != null && !CrashReports.IsGameOrWindows(Module) ? Module : null;
}

/// <summary>
/// Reads why the game crashed, from what is already on disk:
///   * Project Liberio's crash records, %LOCALAPPDATA%\LiberioLauncher\Games\aot3\crash-*.txt (module+offset of the fault and the stack),
///   * the Mod Loader's crash dumps, &lt;game&gt;\aot3mods\crashdumps\*.dmp (Windows minidumps: the exception, the module list and
///     the crashing thread's stack, scanned for return addresses inside the loaded files).
/// </summary>
public static class CrashReports
{
    private static readonly Dictionary<string, (DateTime Stamp, CrashReport? Report)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static List<CrashReport> Read(string? gameRoot, string? localAppData = null, int max = 12)
    {
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var files = new List<(string Path, Func<string, CrashReport?> Parse)>();
        var liberio = Path.Combine(localAppData, "LiberioLauncher", "Games", "aot3");
        if (Directory.Exists(liberio)) files.AddRange(Directory.EnumerateFiles(liberio, "crash-*.txt").Select(f => (f, (Func<string, CrashReport?>)ReadLiberio)));
        var dumps = gameRoot != null ? Path.Combine(gameRoot, "aot3mods", "crashdumps") : null;
        if (dumps != null && Directory.Exists(dumps)) files.AddRange(Directory.EnumerateFiles(dumps, "*.dmp").Select(f => (f, (Func<string, CrashReport?>)ReadMinidump)));

        var reports = new List<CrashReport>();
        foreach (var (path, parse) in files.OrderByDescending(f => System.IO.File.GetLastWriteTimeUtc(f.Path)).Take(max))
        {
            var stamp = System.IO.File.GetLastWriteTimeUtc(path);
            if (!Cache.TryGetValue(path, out var c) || c.Stamp != stamp)
            {
                CrashReport? r;
                try { r = parse(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException or ArgumentException) { r = null; }
                Cache[path] = c = (stamp, r);
            }
            if (c.Report != null) reports.Add(c.Report);
        }
        return reports.OrderByDescending(r => r.Time).ToList();
    }

    // ---------------------------------------------------------------- Liberio crash records

    private static readonly Regex LiberioFault = new(@"^exception:\s*(?<what>.+?)\s*(\([0-9a-f]+\))?\s+at\s+(?<mod>.+?)\+(?<off>[0-9a-f]+)\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex LiberioStack = new(@"^\s*\d+\s+\[rsp\+[0-9a-f]+\]\s+(?<mod>.+?)\+[0-9a-f]+\s*$", RegexOptions.IgnoreCase);

    public static CrashReport? ReadLiberio(string path)
    {
        var lines = System.IO.File.ReadAllLines(path);
        DateTime? time = null;
        string? what = null, module = null, offset = null, step = null;
        var stack = new List<string>();
        var inSteps = false;
        foreach (var line in lines)
        {
            if (line.StartsWith("time:") && DateTime.TryParse(line[5..].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t)) time = t;
            else if (LiberioFault.Match(line) is { Success: true } f) { what = f.Groups["what"].Value; module = f.Groups["mod"].Value; offset = f.Groups["off"].Value; }
            else if (LiberioStack.Match(line) is { Success: true } s) stack.Add(s.Groups["mod"].Value);
            else if (line.StartsWith("last steps")) inSteps = true;
            else if (inSteps && line.Trim().Length > 0 && !line.StartsWith("continued")) step = Regex.Replace(line.Trim(), @"^\d+\s+", "");
        }
        // A jump to a bad address is in no file ("exception: access violation (c0000005) at 0000000000000000").
        if (module == null) what = lines.FirstOrDefault(l => l.StartsWith("exception:"))?[10..].Split(" (", 2)[0].Trim();
        if (what == null) return null;
        return new CrashReport
        {
            Time = time ?? System.IO.File.GetLastWriteTime(path),
            Source = "Liberio",
            File = path,
            Exception = what ?? "",
            Module = module,
            Offset = offset,
            StackModules = OthersOnStack(stack, module),
            LastStep = step,
            Continued = lines.Any(l => l.StartsWith("continued")),
        };
    }

    // ---------------------------------------------------------------- Windows minidumps (MINIDUMP_HEADER and its streams)

    private const uint ThreadListStream = 3, ModuleListStream = 4, ExceptionStream = 6;

    public static CrashReport? ReadMinidump(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs);
        if (br.ReadUInt32() != 0x504D444D) return null; // "MDMP"
        br.ReadUInt32();
        var count = br.ReadUInt32();
        var dirRva = br.ReadUInt32();
        br.ReadUInt32();
        var stamp = br.ReadUInt32();

        var streams = new Dictionary<uint, (uint Size, uint Rva)>();
        fs.Position = dirRva;
        for (var i = 0; i < count; i++)
        {
            var type = br.ReadUInt32();
            var size = br.ReadUInt32();
            var rva = br.ReadUInt32();
            streams.TryAdd(type, (size, rva));
        }
        if (!streams.TryGetValue(ExceptionStream, out var ex)) return null;

        // MINIDUMP_EXCEPTION_STREAM: thread id, alignment, MINIDUMP_EXCEPTION (code, flags, record, address, ...)
        fs.Position = ex.Rva;
        var threadId = br.ReadUInt32();
        br.ReadUInt32();
        var code = br.ReadUInt32();
        br.ReadUInt32();
        br.ReadUInt64();
        var address = br.ReadUInt64();

        // MINIDUMP_MODULE: base (8), size (4), checksum, time stamp, name RVA, VS_FIXEDFILEINFO (52), CV and misc records, reserved = 108 bytes
        var modules = new List<(ulong Base, uint Size, string Name, bool Windows)>();
        if (streams.TryGetValue(ModuleListStream, out var ml))
        {
            fs.Position = ml.Rva;
            var n = br.ReadUInt32();
            var raw = new List<(ulong, uint, uint)>();
            for (var i = 0; i < n; i++)
            {
                var start = fs.Position;
                var b = br.ReadUInt64();
                var s = br.ReadUInt32();
                br.ReadUInt32();
                br.ReadUInt32();
                var nameRva = br.ReadUInt32();
                raw.Add((b, s, nameRva));
                fs.Position = start + 108;
            }
            foreach (var (b, s, nameRva) in raw)
            {
                fs.Position = nameRva;
                var len = br.ReadUInt32();
                var full = Encoding.Unicode.GetString(br.ReadBytes((int)Math.Min(len, 1024)));
                // Everything loaded from the Windows folder (system DLLs, drivers) is Windows, whatever its name.
                modules.Add((b, s, Path.GetFileName(full), full.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase)));
            }
        }
        string? ModuleAt(ulong a, out ulong off, bool skipWindows = false)
        {
            foreach (var m in modules)
                if (a >= m.Base && a < m.Base + m.Size)
                {
                    off = a - m.Base;
                    return skipWindows && m.Windows ? null : m.Name;
                }
            off = 0;
            return null;
        }

        // The crashing thread's stack: every 8-byte value that points into a loaded file, nearest first.
        var stack = new List<string>();
        if (streams.TryGetValue(ThreadListStream, out var tl))
        {
            fs.Position = tl.Rva;
            var n = br.ReadUInt32();
            for (var i = 0; i < n; i++)
            {
                var start = fs.Position;
                var id = br.ReadUInt32();
                fs.Position = start + 24; // id, suspend count, priority class, priority, TEB
                br.ReadUInt64();
                var size = br.ReadUInt32();
                var rva = br.ReadUInt32();
                fs.Position = start + 48;
                if (id != threadId) continue;
                fs.Position = rva;
                var bytes = br.ReadBytes((int)Math.Min(size, 256 * 1024));
                for (var p = 0; p + 8 <= bytes.Length; p += 8)
                    if (ModuleAt(BitConverter.ToUInt64(bytes, p), out _, skipWindows: true) is { } m) stack.Add(m);
                break;
            }
        }

        var module = ModuleAt(address, out var offset);
        return new CrashReport
        {
            Time = stamp != 0 ? DateTimeOffset.FromUnixTimeSeconds(stamp).LocalDateTime : System.IO.File.GetLastWriteTime(path),
            Source = "Mod Loader",
            File = path,
            Exception = ExceptionName(code),
            Module = module,
            Offset = module != null ? offset.ToString("x") : null,
            StackModules = OthersOnStack(stack, module),
        };
    }

    public static string ExceptionName(uint code) => code switch
    {
        0xC0000005 => "access violation",
        0xC00000FD => "stack overflow",
        0xC0000409 => "stack buffer overrun",
        0xC0000374 => "heap corruption",
        0xC000001D => "illegal instruction",
        0xC0000094 => "division by zero",
        0x80000003 => "breakpoint",
        0x80000001 => "guard page violation",
        0xE06D7363 => "C++ exception",
        _ => $"exception 0x{code:x8}",
    };

    private static readonly HashSet<string> GameAndWindows = new(StringComparer.OrdinalIgnoreCase)
    {
        "AOT3.exe", "ntdll.dll", "KERNELBASE.dll", "kernel32.dll", "ucrtbase.dll", "msvcrt.dll", "user32.dll", "win32u.dll", "gdi32.dll",
        "combase.dll", "rpcrt4.dll", "d3d12.dll", "D3D12Core.dll", "dxgi.dll", "dxcore.dll", "xinput1_4.dll", "dinput8.dll", "XAudio2_9.dll",
        "steam_api64.dll", "sl.interposer.dll", "VCRUNTIME140.dll", "VCRUNTIME140_1.dll", "MSVCP140.dll", "nvwgf2umx.dll", "amdxc64.dll",
    };

    /// <summary>The game's own libraries beside AOT3.exe (NVIDIA Streamline and DLSS, AMD FidelityFX, Intel XeSS).</summary>
    private static readonly string[] GameLibraryPrefixes = ["sl.", "amd_", "libxe", "nvngx",
        // overlays and driver helpers that hook every game (RivaTuner, NVIDIA telemetry, Steam, Discord)
        "RTSSHooks", "NvTelemetry", "GameOverlayRenderer", "DiscordHook", "nvspcap", "NvCamera"];

    /// <summary>The game itself, its own libraries, Windows, the graphics driver or the Mod Loader's own entry: not a mod to blame.</summary>
    public static bool IsGameOrWindows(string module) =>
        GameAndWindows.Contains(module) || module.StartsWith("api-ms-", StringComparison.OrdinalIgnoreCase) ||
        GameLibraryPrefixes.Any(p => module.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ||
        module.StartsWith("nv", StringComparison.OrdinalIgnoreCase) && module.EndsWith("umx.dll", StringComparison.OrdinalIgnoreCase);

    private static List<string> OthersOnStack(IEnumerable<string> stack, string? crashedIn) =>
        stack.Where(m => !IsGameOrWindows(m) && !m.Equals(crashedIn, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
