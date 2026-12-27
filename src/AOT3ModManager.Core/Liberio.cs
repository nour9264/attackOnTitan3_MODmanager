using System.Text.Json;

namespace AOT3ModManager.Core;

/// <summary>
/// Project Liberio (the Liberio Edition launcher, not on Nexus), found through its own settings: the manager needs no path.
/// %LOCALAPPDATA%\LiberioLauncher\editions.json says where it is installed and which game folder its A.O.T. 3 edition uses,
/// and the edition starts from &lt;install&gt;\Games\aot3\A.O.T. 3 - Liberio Edition.exe. Liberio runs its own changes from its
/// own folder; it only reads the game folder. When it sees another mod loader there it refuses to start (up to 1.2.9), or
/// starts the game without it on purpose (since 1.2.10): the mods are simply not there.
/// </summary>
public sealed class LiberioInstall
{
    public required string InstallRoot { get; init; }
    public string? GameDirectory { get; init; }
    public bool Enabled { get; init; }
    public string? Version { get; init; }
    public string? EditionVersion { get; init; }
    /// <summary>Liberio's own record (install.json) says its A.O.T. 3 edition is installed.</summary>
    public bool EditionRegistered { get; init; }

    public string EditionExe => Path.Combine(InstallRoot, "Games", "aot3", "A.O.T. 3 - Liberio Edition.exe");
    /// <summary>Liberio itself, where its editions are installed, updated and removed.</summary>
    public string LauncherExe => Path.Combine(InstallRoot, "Liberio.exe");
    /// <summary>The A.O.T. 3 edition is installed in Liberio (it can be removed there while Liberio stays).</summary>
    public bool EditionInstalled => File.Exists(EditionExe);
    /// <summary>Installed as far as Liberio knows, but the exe is gone: something else removed it, usually an antivirus.</summary>
    public bool EditionRemoved => EditionRegistered && !EditionInstalled;
    public bool CanStart => EditionInstalled || File.Exists(LauncherExe);
    /// <summary>What starts the game: the edition, or Liberio itself when the edition is not installed yet.</summary>
    public string StartExe => EditionInstalled ? EditionExe : LauncherExe;

    /// <summary>The edition is set to this game folder.</summary>
    public bool Uses(string? gamePath) =>
        gamePath != null && GameDirectory != null &&
        string.Equals(Path.GetFullPath(GameDirectory).TrimEnd('\\', '/'), Path.GetFullPath(gamePath).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    public static LiberioInstall? Detect(string? localAppData = null)
    {
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var settings = Path.Combine(localAppData, "LiberioLauncher", "editions.json");
        if (!File.Exists(settings)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settings));
            var root = doc.RootElement;
            if (ModLoaderStatus.Str(root, "InstallRoot") is not { Length: > 0 } install) return null;
            string? game = null;
            var enabled = false;
            if (root.TryGetProperty("Games", out var games) && games.ValueKind == JsonValueKind.Object && games.TryGetProperty("aot3", out var aot3))
            {
                game = ModLoaderStatus.Str(aot3, "GameDirectory");
                enabled = ModLoaderStatus.Bool(aot3, "Enabled");
            }
            string? version = null, edition = null;
            var registered = false;
            var installJson = Path.Combine(install, "install.json");
            if (File.Exists(installJson))
            {
                using var inst = JsonDocument.Parse(File.ReadAllText(installJson));
                version = ModLoaderStatus.Str(inst.RootElement, "Version");
                if (inst.RootElement.TryGetProperty("Releases", out var rel) && rel.ValueKind == JsonValueKind.Object && rel.TryGetProperty("aot3", out var r))
                    edition = ModLoaderStatus.Str(r, "Version");
                registered = inst.RootElement.TryGetProperty("Editions", out var editions) && editions.ValueKind == JsonValueKind.Array &&
                             editions.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String && e.GetString() == "aot3");
            }
            return new LiberioInstall { InstallRoot = install, GameDirectory = game, Enabled = enabled, Version = version, EditionVersion = edition, EditionRegistered = registered };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
