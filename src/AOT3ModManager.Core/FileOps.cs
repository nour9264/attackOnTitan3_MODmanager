using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AOT3ModManager.Core;

public static class FileOps
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Same as <see cref="Json"/> but on one line (journal.log).</summary>
    public static readonly JsonSerializerOptions JsonLine = new(Json) { WriteIndented = false };

    public static T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        using var s = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(s, Json);
    }

    /// <summary>Write to a temp file, flush to disk, then swap it in. A crash leaves either the old or the new file, never half of one.</summary>
    public static void WriteJsonAtomic<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, value, Json);
            fs.Flush(true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    public static string Md5(string path, CancellationToken ct = default)
    {
        using var md5 = MD5.Create();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            md5.TransformBlock(buffer, 0, read, null, 0);
        }
        md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexStringLower(md5.Hash!);
    }

    public static string Md5Text(string text) => Convert.ToHexStringLower(MD5.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    /// <summary>Deletes a file even if it is marked read-only. Missing file is fine.</summary>
    public static void DeleteFile(string path)
    {
        if (!File.Exists(path)) return;
        var attr = File.GetAttributes(path);
        if ((attr & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    /// <summary>Moves a file (instant on the same drive). Never overwrites.</summary>
    public static void MoveFile(string src, string dst)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Move(src, dst, overwrite: false);
    }

    /// <summary>
    /// Puts a copy of <paramref name="src"/> at <paramref name="dst"/>. Uses a hard link when possible
    /// (instant, no extra disk space), otherwise a normal copy. Never overwrites.
    /// </summary>
    public static bool PlaceFile(string src, string dst, bool allowHardLink)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        if (File.Exists(dst)) throw new IOException($"Target already exists: {dst}");
        if (allowHardLink && TryHardLink(src, dst)) return true;
        File.Copy(src, dst, overwrite: false);
        return false;
    }

    public static (long size, long mtime) Stamp(string path)
    {
        var fi = new FileInfo(path);
        return (fi.Length, fi.LastWriteTimeUtc.Ticks);
    }

    private static bool TryHardLink(string src, string dst)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return CreateHardLinkW(dst, src, IntPtr.Zero);
            return link(src, dst) == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [DllImport("libc", SetLastError = true)]
    private static extern int link(string oldpath, string newpath);
}
