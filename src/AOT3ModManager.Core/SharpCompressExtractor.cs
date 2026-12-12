using SharpCompress.Archives;
using SharpCompress.Readers;

namespace AOT3ModManager.Core;

/// <summary>.rar / .7z / .tar(.gz) through SharpCompress. Every entry path is checked so nothing lands outside the target folder.</summary>
public sealed class SharpCompressExtractor : IArchiveExtractor
{
    public bool CanOpen(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".rar" or ".7z" or ".zip" or ".tar" or ".gz" or ".tgz";
    }

    public void Extract(string archivePath, string destDir, Action<string>? log = null)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath, new ReaderOptions());

        // Solid archives (and 7z) must be read front to back in one pass; the others entry by entry.
        if (archive.IsSolid || archive.Type == SharpCompress.Common.ArchiveType.SevenZip)
        {
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                if (reader.Entry.IsDirectory) continue;
                using var output = CreateTarget(destDir, reader.Entry.Key);
                if (output != null) reader.WriteEntryTo(output);
            }
            return;
        }

        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory) continue;
            using var output = CreateTarget(destDir, entry.Key);
            if (output == null) continue;
            using var input = entry.OpenEntryStream();
            input.CopyTo(output);
        }
    }

    private static FileStream? CreateTarget(string destDir, string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        var dest = RelPath.ToFull(destDir, key); // throws on "../" tricks
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        return File.Create(dest);
    }
}
