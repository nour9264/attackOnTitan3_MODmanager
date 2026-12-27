using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AOT3ModManager.Core;
using Microsoft.Win32;

namespace AOT3ModManager;

/// <summary>One line of the mods list.</summary>
public sealed class ModRow : INotifyPropertyChanged
{
    private bool _enabled;
    private int _priority;
    private string _status = "";

    public required Mod Mod { get; init; }

    public bool Enabled
    {
        get => _enabled;
        set { if (_enabled != value) { _enabled = value; Changed(nameof(Enabled)); } }
    }

    public int Priority
    {
        get => _priority;
        set { if (_priority != value) { _priority = value; Changed(nameof(Priority)); } }
    }

    public string Status
    {
        get => _status;
        set { if (_status != value) { _status = value; Changed(nameof(Status)); } }
    }

    /// <summary>The mod has settings files: the gear button shows.</summary>
    public bool HasSettings { get; init; }
    public Visibility SettingsVisibility => HasSettings ? Visibility.Visible : Visibility.Hidden;

    public string Name => Mod.DisplayName;
    public string ByAuthor => string.IsNullOrWhiteSpace(Mod.Meta.Author) ? "" : "  by " + Mod.Meta.Author;
    public string Version => Mod.Meta.Version ?? "";
    public int FileCount => Mod.Files.Count;

    public string Tag => Kind().Tag;
    public Brush TagBrush => Kind().Brush;

    /// <summary>The coloured chip in the TYPE column, worked out from what the mod puts where.</summary>
    private (string Tag, Brush Brush) Kind()
    {
        var files = Mod.Files.Keys;
        if (Mod.IsInstaller) return ("INSTALLER", TagBrushes.Installer);
        if (Mod.IsModLoader) return ("LOADER", TagBrushes.Loader);
        if (files.Any(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)))
            return ("PLUGIN", TagBrushes.Plugin);
        if (files.Any(f => f.EndsWith(".webm", StringComparison.OrdinalIgnoreCase))) return ("VIDEO", TagBrushes.Video);
        if (files.Any(f => RelPath.IsUnder(f, "asset/fdata"))) return ("DATA", TagBrushes.Data);
        if (files.Any(f => RelPath.IsUnder(f, "asset/archive"))) return ("TEXT", TagBrushes.Archive);
        if (files.Any(f => RelPath.IsUnder(f, "aot3mods"))) return ("ADD-ON", TagBrushes.Loader);
        return ("FILES", TagBrushes.Files);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One line of "Plugins at the last game start" on the Mod Loader tab.</summary>
public sealed record LoaderPluginRow(string Chip, Brush ChipBrush, string Name, string File, string Owner, string Detail);

/// <summary>One line of "What works and what does not": ✓ works, ✗ does not, ! needs a look, • for your information.</summary>
public sealed record CheckRow(string Icon, Brush IconBrush, string Text)
{
    public static CheckRow Ok(string text) => new("✓", TagBrushes.Running, text);
    public static CheckRow Bad(string text) => new("✗", TagBrushes.Failed, text);
    public static CheckRow Warn(string text) => new("!", TagBrushes.Warning, text);
    public static CheckRow Info(string text) => new("•", TagBrushes.Installer, text);
}

/// <summary>One line of the Crashes card: the same crash several times in a row is one line.</summary>
public sealed record CrashRow(string Chip, Brush ChipBrush, string When, string Title, string Detail, string File);

/// <summary>One line of the Keys tab.</summary>
public sealed record KeyRow(string Key, string Action, string Mod, string Source, string ClashText)
{
    public Visibility ClashVisibility => ClashText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Chip colours; the same in light and dark (white text on a saturated fill reads on both).</summary>
public static class TagBrushes
{
    public static readonly Brush Video = Make("#C0392B");
    public static readonly Brush Plugin = Make("#5B5FD6");
    public static readonly Brush Loader = Make("#8E44AD");
    public static readonly Brush Data = Make("#138D90");
    public static readonly Brush Archive = Make("#B7791F");
    public static readonly Brush Installer = Make("#5F6B7A");
    public static readonly Brush Files = Make("#3D7A4F");
    public static readonly Brush Running = Make("#2E9E5B");
    public static readonly Brush Failed = Make("#C0392B");
    public static readonly Brush Warning = Make("#B7791F");

    private static Brush Make(string hex)
    {
        var b = (Brush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ModRow> _rows = [];
    private readonly ManagerContext _ctx;
    private readonly IArchiveExtractor[] _extractors = [new ZipExtractor(), new SharpCompressExtractor()];
    private bool _busy;
    private bool _loadingSettings;

    public MainWindow()
    {
        _ctx = new ManagerContext(AppContext.BaseDirectory);
        App.Current.ApplyTheme(_ctx.Settings.Theme);
        InitializeComponent();
        ModsGrid.ItemsSource = _rows;
        CollectionViewSource.GetDefaultView(_rows).Filter = o =>
            o is ModRow r && (FilterBox.Text.Length == 0 || r.Name.Contains(FilterBox.Text, StringComparison.OrdinalIgnoreCase));
    }

    private void Window_SourceInitialized(object? sender, EventArgs e) => App.SetTitleBarDark(this, App.Current.IsDark);

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CollectionViewSource.GetDefaultView(_rows).Refresh();
    }

    // ---------------------------------------------------------------- settings tab

    private void LoadSettingsTab()
    {
        _loadingSettings = true;
        (_ctx.Settings.Theme switch
        {
            App.ThemeLight => ThemeLight,
            App.ThemeDark => ThemeDark,
            _ => ThemeSystem,
        }).IsChecked = true;
        HardLinksCheck.IsChecked = _ctx.Settings.UseHardLinks;
        (_ctx.Settings.AfterLaunch switch
        {
            "minimize" => AfterMinimize,
            "close" => AfterClose,
            _ => AfterKeep,
        }).IsChecked = true;
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        AboutText.Text = $"AOT3 Mod Manager {version}\nManager folder: {_ctx.ManagerDir}\n" +
                         "Original files are moved into _state\\backup while a mod replaces them, and moved back when you remove it.";
        _loadingSettings = false;
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        var mode = sender == ThemeLight ? App.ThemeLight : sender == ThemeDark ? App.ThemeDark : App.ThemeSystem;
        _ctx.Settings.Theme = mode;
        _ctx.SaveSettings();
        App.Current.ApplyTheme(mode);
    }

    private void AfterLaunch_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _ctx.Settings.AfterLaunch = sender == AfterMinimize ? "minimize" : sender == AfterClose ? "close" : "keep";
        _ctx.SaveSettings();
    }

    private void HardLinks_Click(object sender, RoutedEventArgs e)
    {
        _ctx.Settings.UseHardLinks = HardLinksCheck.IsChecked == true;
        _ctx.SaveSettings();
        Log(_ctx.Settings.UseHardLinks ? "Hard links on: mod files are linked into the game." : "Hard links off: mod files are copied into the game (next Apply).");
    }

    private void OpenManagerFolder_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_ctx.ManagerDir);
    private void OpenBackupFolder_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_ctx.Store.BackupDir);

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var log = Path.Combine(_ctx.StateDir, "log.txt");
        if (File.Exists(log)) Process.Start(new ProcessStartInfo(log) { UseShellExecute = true });
    }

    // ---------------------------------------------------------------- start-up

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        Title = $"AOT3 Mod Manager {version}";
        Log($"AOT3 Mod Manager {version}");
        Log($"Manager folder: {_ctx.ManagerDir}");

        if (_ctx.GamePath == null)
        {
            Log("Game folder not found next to the manager. Press Browse... and pick the folder that has AOT3.exe.");
        }
        else
        {
            Log($"Game folder: {_ctx.GamePath}");
            try
            {
                if (_ctx.CreateDeployer(Log).Recover())
                    Log("The last session stopped in the middle of a step. That step was finished/undone, the game folder is consistent.");
            }
            catch (Exception ex)
            {
                Log("ERROR while recovering the last session: " + ex.Message);
            }
        }
        foreach (var w in _ctx.SetupWarnings()) Log("! " + w);
        LoadSettingsTab();
        Reload();
        _ = RefreshNexusAsync(force: false);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_busy) return;
        MessageBox.Show(this, "Please wait until the current operation finishes.", "Busy", MessageBoxButton.OK, MessageBoxImage.Information);
        e.Cancel = true;
    }

    // ---------------------------------------------------------------- list

    private void Reload()
    {
        var selectedId = (ModsGrid.SelectedItem as ModRow)?.Mod.Id;
        _rows.Clear();
        GamePathBox.Text = _ctx.GamePath ?? "(not set - press Browse...)";

        if (_ctx.GamePath != null)
        {
            try
            {
                var enabled = _ctx.EnabledIds();
                var manifest = _ctx.Store.LoadManifest();
                foreach (var m in _ctx.LoadMods())
                    _rows.Add(new ModRow { Mod = m, Enabled = enabled.Contains(m.Id), HasSettings = ModConfig.Find(m, _ctx.GamePath, manifest).Count > 0 });
            }
            catch (Exception ex)
            {
                Log("ERROR reading mods: " + ex.Message);
            }
        }

        Renumber();
        UpdateStatus();
        UpdateButtons();
        RefreshPresets();
        if (selectedId != null)
            ModsGrid.SelectedItem = _rows.FirstOrDefault(r => r.Mod.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase));
    }

    private void Renumber()
    {
        for (var i = 0; i < _rows.Count; i++) _rows[i].Priority = i + 1;
    }

    private List<Mod> EnabledMods() => _rows.Where(r => r.Enabled).Select(r => r.Mod).ToList();

    /// <summary>What Apply puts into the game: the ticked mods plus the built-in Mod Loader on top.</summary>
    private List<Mod> EffectiveMods() => _ctx.WithModLoader(EnabledMods());

    /// <summary>Every installed mod, the built-in Mod Loader included (for requirement checks).</summary>
    private List<Mod> InstalledMods() => _ctx.ModLoader is { } l ? [l, .. _rows.Select(r => r.Mod)] : _rows.Select(r => r.Mod).ToList();

    private void SaveList() => _ctx.SaveList(_rows.Select(r => (r.Mod.Id, r.Enabled)));

    /// <summary>Plugins of each mod as the Mod Loader reported them at the last game start (empty without Mod Loader).</summary>
    private Dictionary<string, List<PluginStatus>> _pluginStatus = new(StringComparer.OrdinalIgnoreCase);
    private string? _pluginStatusWritten;

    private void UpdateStatus()
    {
        var enabledMods = EffectiveMods();
        var conflicts = new List<Conflict>();
        var planned = Deployer.Plan(enabledMods, conflicts, options: _ctx.LoaderOptions);
        var missing = Requirements.Missing(enabledMods, InstalledMods());
        var servedByLoader = enabledMods.Any(m => m.IsModLoader) && _ctx.Settings.ServeFileMods;
        var performance = EnabledMods().Where(KnownMods.IsPerformanceMod).ToList();
        var intoGame = servedByLoader && _ctx.Settings.OutfitsOnIndexMods ? KnownMods.IndexModsUnderOutfitFramework(EnabledMods()) : [];
        var outfitClashes = _ctx.Settings.OutfitsOnIndexMods ? [] : KnownMods.IndexModsUnderOutfitFramework(EnabledMods());
        _crashes = ReadCrashes();
        var manifestNow = _ctx.Store.LoadManifest();
        var recentCrashes = _crashes.Where(c => c.Culprit != null && c.Time > DateTime.Now.AddDays(-7)).ToList();

        _pluginStatus = new(StringComparer.OrdinalIgnoreCase);
        _pluginStatusWritten = null;
        if (_ctx.GamePath != null && ModLoaderStatus.Read(_ctx.GamePath) is { } loaderStatus)
        {
            _pluginStatus = loaderStatus.ByMod(_ctx.Store.LoadManifest());
            _pluginStatusWritten = loaderStatus.Written;
        }

        foreach (var row in _rows)
        {
            var notes = new List<string>();
            if (row.Mod.IsInstaller)
            {
                row.Status = "Has its own installer: run it yourself (Open Mod Folder > tool). Not managed.";
                continue;
            }
            foreach (var need in missing.Where(x => x.Mod == row.Mod))
                notes.Add($"⚠ Needs {need.Needs.Name} ({(need.Installed ? "tick it" : "not installed")})");
            if (_pluginStatus.TryGetValue(row.Mod.Id, out var plugins))
                foreach (var p in plugins.Where(p => p.Failed))
                    notes.Add($"✗ Mod Loader could not load {RelPath.FileName(p.File)}: {ModLoaderStatus.ExplainError(p.Error)}");
            if (row.Mod.Meta.NexusUpdate is { } update) notes.Add($"⬆ Update on Nexus: v{update}");
            if (KnownMods.NoteFor(row.Mod) is { } known) notes.Add("ℹ " + known);
            else if (!string.IsNullOrWhiteSpace(row.Mod.Meta.Description)) notes.Add(row.Mod.Meta.Description!);
            if (row.Mod.Warnings.Count > 0)
                notes.Add("⚠ " + row.Mod.Warnings[0] + (row.Mod.Warnings.Count > 1 ? $" (+{row.Mod.Warnings.Count - 1} more)" : ""));
            if (row.Enabled && conflicts.FirstOrDefault(c => c.Rel.Equals(Deployer.DInput8, StringComparison.OrdinalIgnoreCase)) is { } proxy &&
                proxy.LoserIds.Contains(row.Mod.Id))
                notes.Insert(0, $"✗ NOT running: without the Mod Loader only one dinput8.dll mod runs ('{proxy.Winner}' is used)");
            if (recentCrashes.Where(c => ModOf(c.Culprit!, manifestNow) == row.Mod).ToList() is { Count: > 0 } crashed)
                notes.Insert(0, $"✗ Crashed the game {crashed.Count} time(s), newest {crashed[0].Time:dd MMM HH:mm}" +
                                (crashed.All(c => c.Source == "Liberio") ? " with Liberio" : "") + " (Mod Loader tab > Crashes)");
            if (outfitClashes.Contains(row.Mod))
                notes.Insert(0, "⚠ Does not work together with Outfit Framework (both bring their own root.rdb): untick one of them");
            if (intoGame.Contains(row.Mod))
                notes.Add("in the game folder itself, so that Outfit Framework builds on top of it (originals backed up)");
            if (row.Enabled && _ctx.Settings.LiberioMode && KnownMods.IsOutfitFramework(row.Mod))
                notes.Add("ℹ With Liberio: the outfits Liberio itself adds are not there (both change the same lists)");
            if (row.Enabled && performance.Count > 1 && performance.Contains(row.Mod))
                notes.Insert(0, "⚠ Keep one: " + string.Join(", ", performance.Where(m => m != row.Mod).Select(m => $"'{m.DisplayName}'")) +
                                " change the same part of the game (stutter or crashes together)");
            if (row.Enabled && servedByLoader && !intoGame.Contains(row.Mod) && row.Mod.Files.Keys.Any(f => RelPath.IsUnder(f, "asset")))
                notes.Add("served by the Mod Loader (game files untouched)");
            if (row.Enabled)
            {
                var lost = conflicts.Count(c => c.LoserIds.Contains(row.Mod.Id) && !c.Rel.Equals(Deployer.DInput8, StringComparison.OrdinalIgnoreCase));
                var won = conflicts.Count(c => c.WinnerId == row.Mod.Id);
                if (lost > 0) notes.Add($"{lost} file(s) overridden by a mod above");
                if (won > 0) notes.Add($"overrides {won} file(s) of mods below");
            }
            row.Status = string.Join("  ·  ", notes);
        }

        UpdateModLoaderUi(conflicts, planned);

        if (_ctx.GamePath == null)
        {
            SetStatus("Choose the game folder (the one with AOT3.exe).", "StatusNeutral");
            return;
        }

        try
        {
            var applied = _ctx.Store.LoadManifest().Entries.Count;
            if (_ctx.HasPendingChanges(enabledMods))
                SetStatus("●  Changes not applied yet — press Apply.", "StatusPending");
            else if (applied == 0)
                SetStatus("●  Game is vanilla: no mod files are in the game folder.", "StatusVanilla");
            else
                SetStatus($"●  {enabledMods.Count} mod(s) applied — {applied} file(s) in the game come from mods.", "StatusApplied");

            foreach (var clash in new[] { ProxyClashText(conflicts), HookClashText(), OutfitClashText(), LiberioClashText(planned) }.OfType<string>())
            {
                StatusText.Text += "\n⚠  " + clash;
                StatusBorder.SetResourceReference(Border.BackgroundProperty, "StatusPending");
            }
        }
        catch (Exception ex)
        {
            SetStatus("Could not read the manager state: " + ex.Message, "StatusError");
        }
    }

    // ---------------------------------------------------------------- Mod Loader lamp, first-start card, install

    /// <summary>The lamp under the title, the first-start card, the Settings section and the button on the dinput8 warning.</summary>
    private void UpdateModLoaderUi(List<Conflict> conflicts, Dictionary<string, (Mod Mod, string Source)> planned)
    {
        var loader = _ctx.ModLoader;
        var on = _ctx.Settings.UseModLoader;
        var manifest = _ctx.Store.LoadManifest();
        var entry = loader == null ? null : manifest.Entries.FirstOrDefault(e => e.ModId.Equals(loader.Id, StringComparison.OrdinalIgnoreCase) &&
            (e.Rel.Equals(Deployer.DInput8, StringComparison.OrdinalIgnoreCase) || e.Rel.Equals(Deployer.LiberioEntry, StringComparison.OrdinalIgnoreCase)));
        var inGame = entry != null;
        var version = loader?.Meta.Version is { } v ? $" v{v}" : "";
        var update = loader?.Meta.NexusUpdate is { } u ? $" Version {u} is on Nexus." : "";

        var (color, text, tip) = loader switch
        {
            null => ("#7A8796", "Mod Loader: not installed",
                "Not installed. Mods that each bring a dinput8.dll cannot run together. Click to install it."),
            _ when !on => ("#E0A526", "Mod Loader: turned off",
                $"Mod Loader{version} is installed but turned off in Settings. Click to turn it on."),
            _ when inGame => ("#3DDC84", "Mod Loader: active",
                $"Mod Loader{version} is in the game: mods that bring a dinput8.dll run together.{update}"),
            _ when EnabledMods().Count > 0 => ("#E0A526", "Mod Loader: press Apply",
                $"Mod Loader{version} is ready and goes into the game with your mods. Press Apply.{update}"),
            _ => ("#36C5C8", "Mod Loader: ready",
                $"Mod Loader{version} is ready. It goes into the game with your mods when you Apply.{update}"),
        };
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        ModLoaderDot.Fill = brush;
        ModLoaderGlow.Color = brush.Color;
        ModLoaderText.Text = text;
        ModLoaderPill.ToolTip = tip;

        SettingsModLoaderText.Text = tip;
        SettingsModLoaderButton.Content = loader == null ? "Install Mod Loader..." : "Update Mod Loader...";
        UseModLoaderCheck.Visibility = RemoveModLoaderButton.Visibility = AlwaysHookCheck.Visibility = loader != null ? Visibility.Visible : Visibility.Collapsed;
        _loadingSettings = true;
        UseModLoaderCheck.IsChecked = on;
        AlwaysHookCheck.IsChecked = _ctx.Settings.AlwaysLoadAot3Hook;
        _loadingSettings = false;

        WelcomeCard.Visibility = !_ctx.Settings.ModLoaderPrompted && loader == null && _ctx.GamePath != null ? Visibility.Visible : Visibility.Collapsed;

        var clash = conflicts.Any(c => c.Rel.Equals(Deployer.DInput8, StringComparison.OrdinalIgnoreCase));
        StatusActionButton.Visibility = clash ? Visibility.Visible : Visibility.Collapsed;
        StatusActionButton.Content = loader == null ? "Install Mod Loader..." : "Turn on Mod Loader";

        UpdateLoaderTab(loader, brush, text, entry, manifest, planned, conflicts);
    }

    // ---------------------------------------------------------------- Mod Loader tab

    /// <summary>The Mod Loader tab: what the lamp says, bigger, plus file mods, Liberio mode and what the loader reported.</summary>
    private void UpdateLoaderTab(Mod? loader, SolidColorBrush lamp, string lampText, ManifestEntry? entry, Manifest manifest,
        Dictionary<string, (Mod Mod, string Source)> planned, List<Conflict> conflicts)
    {
        var game = _ctx.GamePath;
        var status = game != null ? ModLoaderStatus.Read(game) : null;
        var fileStatus = game != null ? FileModsStatus.Read(game) : null;
        var dumps = _ctx.CrashDumps();
        var applies = loader != null && _ctx.Settings.UseModLoader;

        LoaderHeroDot.Fill = lamp;
        LoaderHeroGlow.Color = lamp.Color;
        LoaderHeroTitle.Text = loader == null ? "Not installed" : $"{loader.DisplayName} {(loader.Meta.Version is { } v ? "v" + v : "")} · {lampText.Replace("Mod Loader: ", "")}";

        var facts = new List<string>();
        if (entry != null) facts.Add(entry.Rel.Equals(Deployer.LiberioEntry, StringComparison.OrdinalIgnoreCase) ? "In the game as XAudio2_9.dll (Liberio Mode)" : "In the game as dinput8.dll");
        if (loader?.Meta.NexusUpdate is { } update) facts.Add($"⬆ v{update} on Nexus");
        if (status != null)
        {
            facts.Add("Last game start " + (status.Written ?? "?").Replace('T', ' '));
            facts.Add($"{status.Plugins.Count(p => p.Loaded)} loaded · {status.Plugins.Count(p => p.Off)} off · {status.Plugins.Count(p => p.Failed)} failed");
        }
        else if (loader != null)
        {
            facts.Add("Not started with the game yet");
        }
        if (dumps.Count > 0) facts.Add($"{dumps.Count} crash dump(s), newest {dumps[0].LastWriteTime:yyyy-MM-dd HH:mm}");
        LoaderFacts.ItemsSource = facts;
        LoaderCrashButton.IsEnabled = dumps.Count > 0;

        // File mods: which mods the loader serves, and what it said last time.
        _loadingSettings = true;
        ServeFileModsCheck.IsChecked = _ctx.Settings.ServeFileMods;
        LoaderOpenAtStartCheck.IsChecked = _ctx.LoaderSetting("GUI", "OpenAtStart") == "1";
        LoaderCrashDumpsCheck.IsChecked = _ctx.LoaderSetting("CrashDump", "EnableDumping") != "0";
        _loadingSettings = false;
        LoaderOpenAtStartCheck.IsEnabled = LoaderCrashDumpsCheck.IsEnabled = game != null;

        var lines = new List<string>();
        var served = _ctx.FileModOrder(EnabledMods());
        served.Reverse(); // top of the list first, as the player sees it
        if (!_ctx.Settings.ServeFileMods) lines.Add("Off: asset files replace the game's own files (the originals wait in the backup folder).");
        else if (!applies) lines.Add("⚠ Needs the Mod Loader: until it is installed and on, asset files replace the game's own files.");
        else if (served.Count == 0) lines.Add("No ticked mod changes game files.");
        else lines.Add($"✓ {served.Count} mod(s) served, top wins: {string.Join(", ", served)}");
        if (_ctx.Settings.ServeFileMods && _ctx.LoaderSetting("FileMods", "Enable") == "0")
            lines.Add("⚠ File mods are switched off in ModLoader-settings.ini ([FileMods] Enable=0): the game gets its own files.");
        if (fileStatus != null)
        {
            lines.Add($"Last game start: {fileStatus.Mods.Count(m => m.On)} file mod(s) on, {fileStatus.Served} of {fileStatus.Overrides} file(s) read by the game" +
                      (fileStatus.Active ? "." : " (not active)."));
            foreach (var c in fileStatus.Conflicts.Take(4))
                lines.Add($"  • '{c.Winner}' wins on {RelPath.FileName(c.What.Replace('\\', '/'))}" +
                          (c.Kind == "entries" ? $" ({c.Count} archive entries)" : "") + $" over {string.Join(", ", c.Mods.Where(m => m != c.Winner).Select(m => $"'{m}'"))}");
            foreach (var n in fileStatus.Notes.Take(3)) lines.Add("  ℹ " + n);
        }
        FileModsInfo.Text = string.Join("\n", lines);

        // Liberio: what would still make it leave the mods out once the list is applied.
        lines = [];
        var blockers = Deployer.LiberioBlockers(planned);
        if (!_ctx.Settings.LiberioMode)
        {
            lines.Add(blockers.Count == 0 ? "Off. Nothing in the planned game folder keeps Liberio from starting." : "Off. With the Mod Loader as dinput8.dll, Liberio starts the game without your mods (before Liberio 1.2.10: not at all).");
        }
        else
        {
            if (!applies) lines.Add("⚠ Needs the Mod Loader: Liberio Mode only changes where the Mod Loader's files go.");
            lines.Add(blockers.Count == 0 ? "✓ After Apply your mods load together with Liberio." : $"✗ With {blockers.Count} file(s) Liberio leaves all your mods out:");
            foreach (var b in blockers.Take(6)) lines.Add($"  • {b.Rel} from '{b.ModName}': {b.Reason}. Untick it to use Liberio.");
            if (status?.LiberioEntry == true) lines.Add("✓ Last game start: the game loaded the Mod Loader as XAudio2_9.dll.");
            else if (status != null && entry?.Rel.Equals(Deployer.LiberioEntry, StringComparison.OrdinalIgnoreCase) == true)
                lines.Add("The game has not been started since Liberio Mode was applied.");
            lines.Add("ℹ Use this switch, not the loader's own Liberio Mode ON.bat: the manager puts the files there at Apply and takes them out again.");
        }
        LiberioInfo.Text = string.Join("\n", lines);

        var liberio = LiberioInstall.Detect();
        var liberioOn = _ctx.Settings.LiberioMode;
        LiberioModeChipText.Text = liberioOn ? "ON" : "OFF";
        LiberioModeChip.Background = liberioOn ? TagBrushes.Running : TagBrushes.Installer;
        LiberioToggleButton.Content = liberioOn ? "Turn Liberio Mode OFF" : "Turn Liberio Mode ON";
        LiberioToggleButton.IsEnabled = applies && game != null;
        LiberioStartButton.Visibility = liberioOn && liberio is { CanStart: true } ? Visibility.Visible : Visibility.Collapsed;
        LiberioFoundText.Text = liberio == null
            ? "Project Liberio is not installed on this PC (the manager looks for %LOCALAPPDATA%\\LiberioLauncher). You do not need to give it a path."
            : $"Found Project Liberio {liberio.Version}" + (liberio.EditionInstalled ? $" (A.O.T. 3 Edition {liberio.EditionVersion})" : 
                  liberio.EditionRemoved ? " (its A.O.T. 3 Edition is installed but the exe is gone: most likely your antivirus took it away)"
                  : " (its A.O.T. 3 Edition is not installed: install it in Liberio)") +
              $" in {liberio.InstallRoot}. The manager finds it by itself, no path needed. " +
              (liberio.Uses(game) ? "✓ It is set to this game folder."
                  : liberio.GameDirectory == null ? "! It has no game folder yet: choose the game folder in Liberio."
                  : $"! It is set to another game folder ({liberio.GameDirectory}). Liberio Mode works only for the folder Liberio starts.");

        // What works and what does not, in one place.
        var checks = new List<CheckRow>();
        var pending = game != null && _ctx.HasPendingChanges(EffectiveMods());
        if (loader == null) checks.Add(CheckRow.Bad("Mod Loader is not installed: only one dinput8.dll mod can run, no file mods."));
        else
        {
            checks.Add(loader.Meta.NexusUpdate is { } nu ? CheckRow.Warn($"Mod Loader v{loader.Meta.Version} is installed, v{nu} is on Nexus: Update Mod Loader...")
                                                         : CheckRow.Ok($"Mod Loader v{loader.Meta.Version} is installed."));
            checks.Add(!_ctx.Settings.UseModLoader ? CheckRow.Warn("Mod Loader is turned off (Options below).")
                : entry != null ? CheckRow.Ok($"Mod Loader is in the game as {entry.Rel}.")
                : CheckRow.Info("Mod Loader goes into the game with the next Apply that has mods."));
        }
        checks.Add(game == null ? CheckRow.Bad("No game folder chosen.") : pending ? CheckRow.Warn("Changes not applied yet: press Apply.") : CheckRow.Ok("The game folder matches your list."));
        if (status == null) checks.Add(CheckRow.Info("No game start with the Mod Loader yet: Apply, play once, then look here again."));
        else
        {
            var running = status.Plugins.Count(p => p.Loaded);
            checks.Add(CheckRow.Ok($"Last game start ({(status.Written ?? "?").Replace('T', ' ')}): {running} plugin(s) running."));
            foreach (var p in status.Plugins.Where(p => p.Failed).Take(4))
                checks.Add(CheckRow.Bad($"{RelPath.FileName(p.File)} {(p.Crashed ? "crashed" : "failed")}" + (p.Error != 0 ? $": {ModLoaderStatus.ExplainError(p.Error)}" : "")));
            foreach (var p in status.Plugins.Where(p => p.Loaded && p.Effect is "refused" or "needs-early" or "failed").Take(3))
                checks.Add(CheckRow.Warn($"{RelPath.FileName(p.File)} loaded but did nothing (patch {p.Effect})."));
            if (!status.Plugins.Any(p => p.Failed)) checks.Add(CheckRow.Ok("No plugin failed to load."));
        }
        UpdateCrashCard(manifest);
        if (_crashes.FirstOrDefault(c => c.Time > DateTime.Now.AddDays(-1)) is { } lastCrash)
            checks.Add(lastCrash.Culprit is { } culprit
                ? CheckRow.Bad($"The game crashed {lastCrash.Time:HH:mm} in {DescribeModule(culprit, manifest)} (Crashes card).")
                : CheckRow.Warn($"The game crashed {lastCrash.Time:HH:mm} in its own code ({lastCrash.Module ?? "unknown"}); see the Crashes card for suspects."));
        else checks.Add(CheckRow.Ok("No crash in the last 24 hours."));
        if (_ctx.Settings.ServeFileMods && applies)
            checks.Add(fileStatus?.Conflicts.Count > 0 ? CheckRow.Warn($"File mods: {fileStatus.Conflicts.Count} conflict(s) at the last start (File Mods card).")
                     : served.Count == 0 ? CheckRow.Info("File mods: no ticked mod changes game files.")
                     : CheckRow.Ok($"File mods: {served.Count} mod(s) served by the Mod Loader."));
        foreach (var need in Requirements.Missing(EffectiveMods(), InstalledMods()).Take(3))
            checks.Add(CheckRow.Bad($"{need.Mod.DisplayName} needs {need.Needs.Name} ({(need.Installed ? "tick it" : "not installed")})."));
        if (ProxyClashText(conflicts) != null) checks.Add(CheckRow.Bad("Several dinput8.dll mods without the Mod Loader: only the top one runs."));
        if (HookClashText() != null) checks.Add(CheckRow.Bad("AOT3 Hook and Titan Shift together crash the game."));
        if (OutfitClashText() is { } outfitClash) checks.Add(CheckRow.Bad(outfitClash));
        if (liberioOn) checks.Add(blockers.Count == 0 ? CheckRow.Ok("Liberio Mode: your mods load together with Liberio.") : CheckRow.Bad($"Liberio Mode: {blockers.Count} file(s) make Liberio leave all your mods out."));
        if (liberioOn && Rtss.HooksGame()) checks.Add(CheckRow.Warn("RivaTuner (RTSS) is running: Liberio's character menu will open without its characters. Close it, or exclude AOT3.exe in it."));
        if (!liberioOn && liberio != null) checks.Add(CheckRow.Info("Liberio Mode is off: start the game from Steam. Liberio would start it without your mods."));
        var keyClashes = UpdateKeysTab(manifest);
        checks.Add(keyClashes == 0 ? CheckRow.Ok("No two mods use the same key.") : CheckRow.Warn($"{keyClashes} key(s) are used twice: see the Keys tab."));
        LoaderChecklist.ItemsSource = checks;

        // What the loader itself reported: every candidate file, its kind and state.
        var owner = manifest.Entries.ToDictionary(e => e.Rel, e => e.ModId, RelPath.Comparer);
        var names = _rows.ToDictionary(r => r.Mod.Id, r => r.Mod.DisplayName, StringComparer.OrdinalIgnoreCase);
        if (loader != null) names[loader.Id] = loader.DisplayName;
        LoaderPluginsList.ItemsSource = status?.Plugins.Select(p =>
        {
            var (chip, chipBrush) = p.Failed ? (p.Crashed ? "CRASHED" : "FAILED", TagBrushes.Failed)
                : p.Off ? ("OFF", TagBrushes.Installer)
                : p.Loaded ? (p.Effect is "refused" or "needs-early" or "failed" ? "NO EFFECT" : "RUNNING", p.Effect is "refused" or "needs-early" or "failed" ? TagBrushes.Warning : TagBrushes.Running)
                : (p.State.ToUpperInvariant(), TagBrushes.Warning);
            var from = owner.TryGetValue(p.File, out var id) ? names.GetValueOrDefault(id, id)
                : RelPath.FileName(p.File).StartsWith("aot3_", StringComparison.OrdinalIgnoreCase) ? "Mod Loader / AOT3 mods"
                : game != null && !File.Exists(RelPath.ToFull(game, p.File)) ? "not in the game any more"
                : "not put there by the manager";
            var kind = p.Kind switch
            {
                "dinput8-proxy" => "another mod's dinput8.dll" + (p.Mode.Length > 0 ? $", runs {p.Mode}" : ""),
                "early" => "plugin, loads before the game",
                "plugin" => "plugin",
                "old-hook" => "old AOT3 Hook (never loaded)",
                "loader-copy" => "a second copy of the Mod Loader (never loaded)",
                "not-a-dll" => "not a 64 bit DLL",
                _ => p.Kind,
            };
            var detail = kind;
            if (p.Effect.Length > 0) detail += $" · patch {p.Effect}";
            if (p.Failed && p.Error != 0) detail += $" · error {p.Error}: {ModLoaderStatus.ExplainError(p.Error)}";
            if (p.Note.Length > 0 && p.Kind != "dinput8-proxy") detail += " · " + p.Note;
            return new LoaderPluginRow(chip, chipBrush, RelPath.FileName(p.File), p.File, from, detail);
        }).ToList();
        LoaderPluginsSummary.Text = status == null
            ? (loader == null ? "Install the Mod Loader to see what it loads." : "The Mod Loader writes this list at every game start. Apply, play once, then come back here.")
            : $"Written by the Mod Loader at {(status.Written ?? "?").Replace('T', ' ')}. Its window (Ctrl+F10 in the game) has a switch for each of them.";
    }

    // ---------------------------------------------------------------- crashes

    private List<CrashReport> _crashes = [];

    private List<CrashReport> ReadCrashes()
    {
        try { return CrashReports.Read(_ctx.GamePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// The installed mod a crashed file belongs to: the mod whose file the manager put into the game under that name, also when it
    /// is not applied any more (its own file names, and the names its dinput8.dll gets: "&lt;mod&gt;.asi", plugins\&lt;mod&gt;.dll).
    /// </summary>
    private Mod? ModOf(string module, Manifest manifest)
    {
        bool Named(string rel) => RelPath.FileName(rel).Equals(module, StringComparison.OrdinalIgnoreCase);
        var mods = _rows.Select(r => r.Mod).ToList();
        if (manifest.Entries.FirstOrDefault(e => Named(e.Rel)) is { } e)
            return mods.FirstOrDefault(m => m.Id.Equals(e.ModId, StringComparison.OrdinalIgnoreCase))
                   ?? (_ctx.ModLoader is { } l && l.Id.Equals(e.ModId, StringComparison.OrdinalIgnoreCase) ? l : null);
        return mods.FirstOrDefault(m => m.Files.Keys.Any(Named) ||
                                        m.Files.ContainsKey(Deployer.DInput8) && (Named(Deployer.ProxyAsiName(m)) || Named(Deployer.ProxyPluginName(m))));
    }

    /// <summary>"Titan Shift - Play as the Shifters", "Project Liberio", or the file name when no installed mod has it.</summary>
    private string DescribeModule(string module, Manifest manifest) =>
        ModOf(module, manifest)?.DisplayName
        ?? (module.StartsWith("Liberio.", StringComparison.OrdinalIgnoreCase) ? "Project Liberio"
            : module.StartsWith("aot3_", StringComparison.OrdinalIgnoreCase) ? $"Mod Loader ({module})"
            : module);

    private void UpdateCrashCard(Manifest manifest)
    {
        // The same crash several times in a row (same file and place) is one line.
        var groups = new List<List<CrashReport>>();
        foreach (var c in _crashes)
        {
            if (groups.Count > 0 && groups[^1][0] is var last && last.Source == c.Source && last.Module == c.Module && last.Offset == c.Offset) groups[^1].Add(c);
            else groups.Add([c]);
        }
        CrashList.ItemsSource = groups.Take(8).Select(g =>
        {
            var c = g[0];
            var times = g.Count > 1 ? $"  ×{g.Count}" : "";
            var title = c.Culprit is { } culprit
                ? $"Crashed in {DescribeModule(culprit, manifest)} ({c.Module}+{c.Offset})"
                : c.Module == null ? "Crashed at an address outside every loaded file"
                : c.Module.StartsWith("Liberio.", StringComparison.OrdinalIgnoreCase) ? $"Crashed in Project Liberio ({c.Module}+{c.Offset})"
                : $"Crashed in the game's own code ({c.Module}+{c.Offset})";
            var details = new List<string> { c.Exception };
            if (c.LastStep != null) details.Add("while: " + c.LastStep);
            var others = c.StackModules.Select(m => DescribeModule(m, manifest)).Distinct().Take(5).ToList();
            if (others.Count > 0) details.Add((c.Culprit == null ? "mods on that thread's stack (suspects, not proof): " : "also on the stack: ") + string.Join(", ", others));
            if (c.Continued) details.Add("Liberio caught it and the game went on");
            details.Add(c.Source == "Liberio" ? "from Liberio's crash record" : "from the Mod Loader's crash dump");
            var (chip, brush) = c.Culprit != null ? ("MOD", TagBrushes.Failed) : c.Module?.StartsWith("Liberio.", StringComparison.OrdinalIgnoreCase) == true ? ("LIBERIO", TagBrushes.Loader) : ("GAME", TagBrushes.Warning);
            return new CrashRow(chip, brush, c.Time.ToString("dd MMM HH:mm") + times, title, string.Join(" · ", details), c.File);
        }).ToList();
        var liberioDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiberioLauncher", "Games", "aot3");
        LiberioCrashFolderButton.Visibility = Directory.Exists(liberioDir) ? Visibility.Visible : Visibility.Collapsed;
        CrashSummary.Text = _crashes.Count == 0
            ? "No crash recorded. When the game crashes, Liberio and the Mod Loader write what happened, and it shows here."
            : "Read from Liberio's crash records and the Mod Loader's crash dumps. 'Crashed in' a mod means the fault was inside that mod's own code: " +
              "untick it, or send the crash file (hover a line to see it) to its author.";
    }

    private void LiberioCrashFolder_Click(object sender, RoutedEventArgs e) =>
        OpenInExplorer(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiberioLauncher", "Games", "aot3"));

    /// <summary>Liberio mode is on but something in the planned game folder still makes Liberio leave the mods out. Null when fine.</summary>
    private string? LiberioClashText(Dictionary<string, (Mod Mod, string Source)> planned)
    {
        if (!_ctx.Settings.LiberioMode || Deployer.LiberioBlockers(planned) is not { Count: > 0 } blockers) return null;
        return $"Liberio Mode: Project Liberio will start the game without any of your mods (older versions refuse to start) because of " +
               $"{string.Join(", ", blockers.Select(b => $"{b.Rel} ('{b.ModName}')"))}. Untick it to play the others with Liberio.";
    }

    private void ServeFileMods_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _ctx.Settings.ServeFileMods = ServeFileModsCheck.IsChecked == true;
        _ctx.SaveSettings();
        Log(_ctx.Settings.ServeFileMods
            ? "File mods on: the Mod Loader serves your mods' game files from aot3mods\\files. Press Apply: the game's own files go back in place."
            : "File mods off: your mods' game files replace the game's own files again (with backups). Press Apply.");
        UpdateStatus();
    }

    /// <summary>Liberio Mode on or off, applied to the game at once so the folder is right before Liberio (or Steam) starts it.</summary>
    private async void LiberioMode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _ctx.GamePath == null) return;
        var on = !_ctx.Settings.LiberioMode;
        var answer = MessageBox.Show(this, on
                ? "Turn Liberio Mode ON?\n\nThe manager applies your mods at once: the Mod Loader goes in as XAudio2_9.dll, other mods' dinput8.dll into plugins, " +
                  ".asi files into plugins\\asi. Then start the game with Liberio (not Steam).\n\nClose the game and Liberio first."
                : "Turn Liberio Mode OFF?\n\nThe manager applies your mods at once with the Mod Loader as dinput8.dll again. Then start the game from Steam (Liberio would start it without your mods).",
            "Liberio Mode", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;
        _ctx.Settings.LiberioMode = on;
        _ctx.SaveSettings();
        Log(on ? "Liberio Mode ON: applying (Mod Loader as XAudio2_9.dll, dinput8.dll mods into plugins, .asi files into plugins\\asi)."
               : "Liberio Mode OFF: applying (Mod Loader as dinput8.dll again).");
        await ApplyAsync(EffectiveMods(), launch: false);
    }

    private void LiberioStart_Click(object sender, RoutedEventArgs e) => ApplyLaunchLiberio_Click(sender, e);

    /// <summary>The bottom bar's Liberio button (shown only when Project Liberio is installed): Liberio Mode on, Apply, start Liberio.</summary>
    private async void ApplyLaunchLiberio_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _ctx.GamePath is not { } game || LiberioInstall.Detect() is not { CanStart: true } liberio) return;
        if (!liberio.Uses(game) &&
            MessageBox.Show(this, $"Liberio is set to another game folder:\n{liberio.GameDirectory ?? "(none)"}\n\nThe manager puts your mods into:\n{game}\n\n" +
                                  "Choose this game folder in Liberio, or Browse... to Liberio's folder here. Start anyway?",
                "Apply & Launch Liberio", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (!_ctx.Settings.LiberioMode)
        {
            if (MessageBox.Show(this, "Liberio starts the game without your mods while the Mod Loader is the game's dinput8.dll (older versions refuse to start).\n\nTurn Liberio Mode on? The Mod Loader then goes in " +
                                      "as XAudio2_9.dll, other mods' dinput8.dll into plugins and .asi files into plugins\\asi. Turn it off on the Mod Loader tab " +
                                      "to play from Steam again.", "Apply & Launch Liberio", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            _ctx.Settings.LiberioMode = true;
            _ctx.SaveSettings();
            Log("Liberio Mode ON.");
        }
        await ApplyAsync(EffectiveMods(), launch: true);
    }

    private void KeysRefresh_Click(object sender, RoutedEventArgs e) => UpdateStatus();

    /// <summary>Fills the Keys tab with the keys of the applied mods (and the Mod Loader). Returns how many of them clash.</summary>
    private int UpdateKeysTab(Manifest manifest)
    {
        if (_ctx.GamePath is not { } game)
        {
            KeysList.ItemsSource = null;
            KeysSummary.Text = "Choose the game folder first.";
            return 0;
        }
        // The mods that are in the game now (applied), the Mod Loader with them; every installed one only on request.
        var all = KeysAllCheck.IsChecked == true;
        var applied = manifest.Entries.Select(e => e.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mods = _rows.Where(r => all || applied.Contains(r.Mod.Id)).Select(r => r.Mod).ToList();
        if (_ctx.ModLoader is { } loader && (all || applied.Contains(loader.Id))) mods.Insert(0, loader);
        List<HotkeyEntry> keys;
        try { keys = Hotkeys.Collect(mods, game, manifest); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            KeysSummary.Text = "Could not read the mods' key settings: " + ex.Message;
            return 0;
        }
        var inGame = mods.Where(m => applied.Contains(m.Id)).Select(m => m.DisplayName).ToList();
        KeysList.ItemsSource = keys.Select(k => new KeyRow(k.Key, k.Action,
            inGame.Any(t => k.Mod.StartsWith(t, StringComparison.OrdinalIgnoreCase)) ? k.Mod : k.Mod + "  (not applied)", k.Source, k.Clash ?? "")).ToList();
        var clashes = keys.Count(k => k.Clash != null);
        KeysSummary.Text = keys.Count == 0
            ? (all ? "None of your mods has keys the manager knows of." : "No applied mod has keys the manager knows of. Apply your mods, or tick 'Also mods that are not applied'.")
            : $"{keys.Count} key(s) of {(all ? "all your installed mods" : "the mods in the game now")}{(clashes > 0 ? $", {clashes} of them used twice (red)" : "")}. " +
              "Keys from AOT3 Hotkeys (the Mod Loader family) are changed in the Mod Loader window: Ctrl+F10, Keys tab. Keys in a mod's .ini: the gear on the Mods tab, or the file named here.";
        return clashes;
    }

    private void LoaderIniCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || _ctx.GamePath == null) return;
        try
        {
            if (sender == LoaderOpenAtStartCheck) _ctx.SetLoaderSetting("GUI", "OpenAtStart", LoaderOpenAtStartCheck.IsChecked == true ? "1" : "0");
            else _ctx.SetLoaderSetting("CrashDump", "EnableDumping", LoaderCrashDumpsCheck.IsChecked == true ? "1" : "0");
            Log($"Saved {ManagerContext.LoaderSettingsFile}. It counts from the next game start.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, ManagerContext.LoaderSettingsFile, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        UpdateStatus();
    }

    private void LoaderRefresh_Click(object sender, RoutedEventArgs e) => UpdateStatus();

    private void LoaderLog_Click(object sender, RoutedEventArgs e) => OpenGameFile("aot3_modloader.log");
    private void LoaderIni_Click(object sender, RoutedEventArgs e) => OpenGameFile(ManagerContext.LoaderSettingsFile);

    private void LoaderCrashDumps_Click(object sender, RoutedEventArgs e)
    {
        if (_ctx.GamePath is { } g) OpenInExplorer(Path.Combine(g, "aot3mods", "crashdumps"));
    }

    private void OpenGameFile(string name)
    {
        if (_ctx.GamePath is not { } g) return;
        var path = Path.Combine(g, name);
        if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        else Log($"{name} is not there yet: the Mod Loader writes it at the next game start (or when you save its settings).");
    }

    private void ModLoaderPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (_ctx.ModLoader != null && _ctx.Settings.UseModLoader)
        {
            Tabs.SelectedIndex = 1; // the Mod Loader tab
            return;
        }
        InstallModLoader_Click(sender, e);
    }

    private void UseModLoader_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _ctx.Settings.UseModLoader = UseModLoaderCheck.IsChecked == true;
        _ctx.SaveSettings();
        Log(_ctx.Settings.UseModLoader ? "Mod Loader turned on: it goes into the game with your mods. Press Apply." : "Mod Loader turned off. Press Apply to take it out of the game.");
        UpdateStatus();
    }

    private void AlwaysHook_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _ctx.Settings.AlwaysLoadAot3Hook = AlwaysHookCheck.IsChecked == true;
        _ctx.SaveSettings();
        Log(_ctx.Settings.AlwaysLoadAot3Hook ? "AOT3 Hook will always be loaded. Press Apply." : "AOT3 Hook is loaded only for mods that need it. Press Apply.");
        UpdateStatus();
    }

    /// <summary>Outfit Framework and a mod with its own root.rdb are both ticked. Null when fine.</summary>
    private string? OutfitClashText() =>
        !_ctx.Settings.OutfitsOnIndexMods && KnownMods.IndexModsUnderOutfitFramework(EnabledMods()) is { Count: > 0 } clashes
            ? $"Outfit Framework and {string.Join(", ", clashes.Select(m => $"'{m.DisplayName}'"))} both bring their own root.rdb (the game's file index), and the game takes only one: " +
              "the files the other one adds are not found. Untick one of them."
            : null;

    /// <summary>AOT3 Hook is on (a mod needs it, or Settings) together with Titan Shift: the game crashes. Null when fine.</summary>
    private string? HookClashText()
    {
        var enabled = EnabledMods();
        if (_ctx.ModLoader == null || !_ctx.Settings.UseModLoader || !_ctx.Aot3HookOn(enabled)) return null;
        var clashing = enabled.Where(KnownMods.ClashesWithAot3Hook).Select(m => $"'{m.DisplayName}'").ToList();
        if (clashing.Count == 0) return null;
        var why = enabled.Where(KnownMods.NeedsAot3Hook).Select(m => $"'{m.DisplayName}'").ToList();
        return $"AOT3 Hook ({(why.Count > 0 ? "needed by " + string.Join(", ", why) : "turned on in Settings")}) and {string.Join(", ", clashing)} " +
               "both hook the keyboard: the game crashes a few seconds into play. Untick one of them.";
    }

    private void RemoveModLoader_Click(object sender, RoutedEventArgs e)
    {
        if (_ctx.ModLoader is not { } loader) return;
        if (MessageBox.Show(this, $"Delete the built-in {loader.DisplayName} from the manager?\n\nMods that each bring a dinput8.dll will not run together any more. You can install it again later.",
                "Remove Mod Loader", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        if (_ctx.RemoveModLoader() is { } error)
        {
            MessageBox.Show(this, error, "Remove Mod Loader", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Log("Removed the built-in Mod Loader.");
        Reload();
    }

    private void WelcomeNotNow_Click(object sender, RoutedEventArgs e)
    {
        _ctx.Settings.ModLoaderPrompted = true;
        _ctx.SaveSettings();
        WelcomeCard.Visibility = Visibility.Collapsed;
        Log("You can install the Mod Loader any time: click the Mod Loader lamp under the title, or the Mod Loader tab.");
    }

    private void GetModLoader_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(KnownMods.NexusFilesUrl(KnownMods.ModLoaderId)) { UseShellExecute = true });

    /// <summary>
    /// Installed but not ticked: tick it. Not installed: install the download from the Downloads folder, or send the
    /// player to its Nexus page (the manager never ships it: its license wants players to get it from there).
    /// </summary>
    private async void InstallModLoader_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _ctx.GamePath == null) return;
        _ctx.Settings.ModLoaderPrompted = true;
        _ctx.SaveSettings();

        // Installed but turned off (the button on the dinput8 warning): just turn it on.
        if (_ctx.ModLoader != null && !_ctx.Settings.UseModLoader && sender != SettingsModLoaderButton)
        {
            _ctx.Settings.UseModLoader = true;
            _ctx.SaveSettings();
            Log("Mod Loader turned on. Press Apply: mods with their own dinput8.dll will then run together.");
            UpdateStatus();
            return;
        }

        var zip = KnownMods.FindModLoaderDownload(DownloadsFolder());
        if (zip != null && _ctx.ModLoader?.Meta.Source is { } installedFrom &&
            Path.GetFileName(zip).Equals(installedFrom, StringComparison.OrdinalIgnoreCase))
            zip = null; // that one is installed already; look for a newer download
        if (zip != null)
        {
            var what = _ctx.ModLoader == null ? "Install it?" : $"Replace the installed v{_ctx.ModLoader.Meta.Version} with it?";
            if (MessageBox.Show(this, $"Found the Mod Loader in your Downloads folder:\n\n{Path.GetFileName(zip)}\n\n{what}", "Mod Loader",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
        }
        else
        {
            var answer = MessageBox.Show(this,
                (_ctx.ModLoader == null ? "The Mod Loader is not in your Downloads folder yet.\n\n" : $"No newer Mod Loader than v{_ctx.ModLoader.Meta.Version} is in your Downloads folder.\n\n") +
                "Yes: open its Nexus page. Download the main file there, then press Install Mod Loader again.\n" +
                "No: choose the downloaded file yourself.",
                "Install Mod Loader", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes) { GetModLoader_Click(sender, e); return; }
            if (answer != MessageBoxResult.No) return;
            var dlg = new OpenFileDialog { Title = "Choose the Mod Loader download", Filter = "Mod archives (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z" };
            if (dlg.ShowDialog(this) != true) return;
            zip = dlg.FileName;
        }

        Mod? installed = null;
        await RunBusy("Install Mod Loader", async () =>
        {
            installed = await Task.Run(() => _ctx.InstallModLoader(zip, _extractors, Log));
        });
        if (installed != null)
        {
            _ctx.Settings.UseModLoader = true;
            _ctx.SaveSettings();
            Log($"{installed.DisplayName} v{installed.Meta.Version} is built into the manager now ({installed.Files.Count} files in _system). " +
                "It goes into the game with your mods: press Apply.");
            Reload();
            _ = RefreshNexusAsync(force: false);
        }
        else
        {
            MessageBox.Show(this, $"'{Path.GetFileName(zip)}' did not turn out to be the AOT3 Mod Loader. It was installed as a normal mod.",
                "Install Mod Loader", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>The user's Downloads folder, also when it was moved to another drive.</summary>
    private static string DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var path) == 0) return path;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id,
        uint flags, IntPtr token, out string path);

    /// <summary>
    /// Several ticked mods bring dinput8.dll and no Mod Loader is ticked: only the top one can run. That switches the
    /// others off completely (Titan Shift stops transforming), so it is said out loud, with the way out.
    /// </summary>
    private string? ProxyClashText(List<Conflict> conflicts)
    {
        if (conflicts.FirstOrDefault(c => c.Rel.Equals(Deployer.DInput8, StringComparison.OrdinalIgnoreCase)) is not { } clash) return null;
        var way = _ctx.ModLoader != null
            ? "Turn the Mod Loader on to run them all together."
            : "Install the Mod Loader (Nexus mod #13) to run them all together, or move the one you want to the top.";
        return $"Only one dinput8.dll mod can run without the Mod Loader: '{clash.Winner}' runs, " +
               $"{string.Join(", ", clash.Losers.Select(l => $"'{l}'"))} will NOT run. {way}";
    }

    /// <summary><paramref name="brushKey"/> is a theme brush (Status*), so the bar follows light/dark switches.</summary>
    private void SetStatus(string text, string brushKey)
    {
        StatusText.Text = text;
        StatusBorder.SetResourceReference(Border.BackgroundProperty, brushKey);
    }

    private void UpdateButtons()
    {
        var idle = !_busy;
        ModsGrid.IsEnabled = idle;
        SidePanel.IsEnabled = idle;
        foreach (var child in BottomBar.Children.OfType<Button>()) child.IsEnabled = idle && _ctx.GamePath != null;
        FullVerifyButton.ToolTip = "Compares every game data file with its original size and fingerprint, and lists what mods left behind. " +
                                   "The first check reads the whole game; after that only changed files are read again.";
        SteamVerifyButton.Visibility = IsSteamCopy() ? Visibility.Visible : Visibility.Collapsed;
        LaunchLiberioButton.Visibility = LiberioInstall.Detect() is { CanStart: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ModCheck_Click(object sender, RoutedEventArgs e)
    {
        SaveList();
        UpdateStatus();
    }

    private void ModsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        NexusButton.IsEnabled = (ModsGrid.SelectedItem as ModRow)?.Mod.Meta.NexusId != null;
        EditButton.IsEnabled = ModsGrid.SelectedItem is ModRow;
        UpdateButton.IsEnabled = (ModsGrid.SelectedItem as ModRow)?.Mod.Meta.NexusUpdate != null;
        UpdateButton.Content = (ModsGrid.SelectedItem as ModRow)?.Mod.Meta.NexusUpdate is { } v ? $"⬆  Update to v{v}" : "⬆  Update";
        UpdateButton.Style = (Style)FindResource(UpdateButton.IsEnabled ? "PrimaryButton" : typeof(Button));
        VariantButton.IsEnabled = (ModsGrid.SelectedItem as ModRow)?.Mod.Meta.Variants is { Count: > 0 };
        if (ModsGrid.SelectedItem is not ModRow row) { DetailsText.Text = ""; return; }
        var m = row.Mod;
        var sb = new StringBuilder();
        sb.AppendLine(m.DisplayName);
        if (!string.IsNullOrWhiteSpace(m.Meta.Author)) sb.AppendLine("by " + m.Meta.Author);
        if (m.Meta.NexusId is { } nexusId) sb.AppendLine($"Nexus mod #{nexusId}" + (m.Meta.Version != null ? $" · v{m.Meta.Version}" : ""));
        if (m.Meta.NexusUpdate is { } update) sb.AppendLine($"⬆ Version {update} is on Nexus (Open Nexus Page).");
        if (KnownMods.NoteFor(m) is { } known) sb.AppendLine("ℹ " + known);
        if (!string.IsNullOrWhiteSpace(m.Meta.Description)) sb.AppendLine(m.Meta.Description);
        if (Requirements.Of(m) is { Count: > 0 } needs) sb.AppendLine("Needs: " + string.Join(", ", needs.Select(r => r.Name)));
        if (_pluginStatus.TryGetValue(m.Id, out var plugins))
        {
            sb.AppendLine();
            sb.AppendLine($"Mod Loader, last game start{(_pluginStatusWritten != null ? $" ({_pluginStatusWritten.Replace('T', ' ')})" : "")}:");
            foreach (var p in plugins) sb.AppendLine($"  {(p.Loaded ? "✓" : p.Failed ? "✗" : "•")} {RelPath.FileName(p.File)}: {p.Describe()}");
        }
        sb.AppendLine();
        sb.AppendLine($"Files ({m.Files.Count}):");
        foreach (var f in m.Files.Keys.OrderBy(k => k).Take(25)) sb.AppendLine("  " + f);
        if (m.Files.Count > 25) sb.AppendLine($"  ... and {m.Files.Count - 25} more");
        foreach (var w in m.Warnings) sb.AppendLine("⚠ " + w);
        DetailsText.Text = sb.ToString();
    }

    // ---------------------------------------------------------------- side buttons

    private void Up_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => MoveSelected(+1);

    private void MoveSelected(int delta)
    {
        if (ModsGrid.SelectedItem is ModRow row) MoveRow(row, _rows.IndexOf(row) + delta);
    }

    /// <summary>Puts <paramref name="row"/> at place <paramref name="to"/> of the list and saves the order (the arrows and drag &amp; drop).</summary>
    private void MoveRow(ModRow row, int to)
    {
        var from = _rows.IndexOf(row);
        if (from < 0 || to < 0 || to >= _rows.Count || to == from) return;
        _rows.Move(from, to);
        Renumber();
        SaveList();
        UpdateStatus();
        ModsGrid.SelectedItem = row;
        ModsGrid.ScrollIntoView(row);
    }

    // ---------------------------------------------------------------- drag a mod to another place in the list

    private Point _dragStart;
    private ModRow? _dragRow;
    private DataGridRow? _dropMarked;

    private void ModsGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Not from the tick box or the gear: those are clicks.
        var source = e.OriginalSource as DependencyObject;
        _dragRow = FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(source) == null ? FindAncestor<DataGridRow>(source)?.Item as ModRow : null;
        _dragStart = e.GetPosition(ModsGrid);
    }

    private void ModsGrid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragRow is not { } row || e.LeftButton != MouseButtonState.Pressed) return;
        var moved = e.GetPosition(ModsGrid) - _dragStart;
        if (Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        _dragRow = null;
        DragDrop.DoDragDrop(ModsGrid, new DataObject(typeof(ModRow), row), DragDropEffects.Move);
        MarkDrop(null, false);
    }

    private void ModsGrid_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(ModRow))) return; // files: the window installs them
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        var (next, below) = DropTarget(e);
        MarkDrop(next, below);
        // Near the top or bottom edge: scroll, so a mod can be dragged past what is on screen.
        if (FindChild<ScrollViewer>(ModsGrid) is { } scroll)
        {
            var y = e.GetPosition(ModsGrid).Y;
            if (y < 60) scroll.LineUp();
            else if (y > ModsGrid.ActualHeight - 24) scroll.LineDown();
        }
    }

    private void ModsGrid_DragLeave(object sender, DragEventArgs e) => MarkDrop(null, false);

    private void ModsGrid_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(ModRow)) is not ModRow row) return;
        e.Handled = true;
        var (next, below) = DropTarget(e);
        MarkDrop(null, false);
        if (next == null || next == row) return;
        var to = _rows.IndexOf(next) + (below ? 1 : 0);
        if (to > _rows.IndexOf(row)) to--;
        MoveRow(row, to);
    }

    /// <summary>
    /// The mod a dragged one lands next to, and whether below it. Over the column headers = above the first mod,
    /// under the last row = below the last mod (of the filtered list).
    /// </summary>
    private (ModRow? Next, bool Below) DropTarget(DragEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<DataGridRow>(source) is { Item: ModRow r } row) return (r, e.GetPosition(row).Y > row.ActualHeight / 2);
        var items = ModsGrid.Items;
        if (items.Count == 0) return (null, false);
        return FindAncestor<System.Windows.Controls.Primitives.DataGridColumnHeadersPresenter>(source) != null
            ? ((ModRow)items[0], false)
            : ((ModRow)items[items.Count - 1], true);
    }

    /// <summary>The accent line where the dragged mod would go: on top of <paramref name="next"/>'s row, or under it.</summary>
    private void MarkDrop(ModRow? next, bool below)
    {
        _dropMarked?.ClearValue(BorderBrushProperty);
        _dropMarked?.ClearValue(BorderThicknessProperty);
        _dropMarked = next == null ? null : ModsGrid.ItemContainerGenerator.ContainerFromItem(next) as DataGridRow;
        if (_dropMarked == null) return;
        _dropMarked.BorderBrush = (Brush)FindResource("Accent");
        _dropMarked.BorderThickness = below ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        // Text runs are not visuals: they climb the logical tree to their TextBlock.
        while (d != null && d is not T)
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if ((child as T ?? FindChild<T>(child)) is { } found) return found;
        }
        return null;
    }

    // ---------------------------------------------------------------- presets

    /// <summary>Fills the presets dropdown, keeping the chosen one (or choosing <paramref name="select"/>).</summary>
    private void RefreshPresets(string? select = null)
    {
        select ??= PresetBox.SelectedItem as string;
        var names = _ctx.LoadPresets().Presets.Select(p => p.Name).ToList();
        PresetBox.ItemsSource = names;
        PresetBox.SelectedItem = names.FirstOrDefault(n => n.Equals(select, StringComparison.OrdinalIgnoreCase));
    }

    private void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        LoadPresetButton.IsEnabled = DeletePresetButton.IsEnabled = PresetBox.SelectedItem is string;

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        if (_ctx.GamePath == null || AskName("Save preset", PresetBox.SelectedItem as string ?? "") is not { } name) return;
        if (_ctx.LoadPresets().Find(name) is { } existing &&
            MessageBox.Show(this, $"Replace the preset '{existing.Name}' with the list as it is now?", "Save preset",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        SaveList();
        _ctx.SavePreset(name);
        RefreshPresets(name);
        Log($"Saved preset '{name}': {EnabledMods().Count} of {_rows.Count} mod(s) ticked, in the list's order.");
    }

    private void LoadPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_ctx.GamePath == null || PresetBox.SelectedItem is not string name) return;
        if (_ctx.LoadPreset(name) is not { } missing)
        {
            RefreshPresets();
            return;
        }
        Reload();
        Log($"Loaded preset '{name}': {EnabledMods().Count} mod(s) ticked. Press Apply to put it in the game.");
        if (missing.Count > 0) Log($"  ! {missing.Count} mod(s) of this preset are not installed any more: {string.Join(", ", missing)}");
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if (PresetBox.SelectedItem is not string name) return;
        if (MessageBox.Show(this, $"Delete the preset '{name}'?\n\nYour mods and the list stay as they are.", "Delete preset",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        _ctx.DeletePreset(name);
        RefreshPresets();
        Log($"Deleted preset '{name}'.");
    }

    /// <summary>"Name?" with a text box. Returns the trimmed name, or null on Cancel or an empty name.</summary>
    private string? AskName(string title, string initial)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 4, 0, 12) };
        var save = new Button { Content = "Save", IsDefault = true, Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "NAME", Foreground = (Brush)FindResource("TextMuted"), FontSize = 11, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var dlg = new Window
        {
            Title = title, Content = panel, Owner = this, Width = 380, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("SurfaceSolid"), Foreground = (Brush)FindResource("Text"),
            FontFamily = (FontFamily)FindResource("UiFont"),
        };
        dlg.SourceInitialized += (_, _) => App.SetTitleBarDark(dlg, App.Current.IsDark);
        dlg.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        save.Click += (_, _) => dlg.DialogResult = true;
        return dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose downloaded mods",
            Filter = "Mod archives (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z|All files (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) == true) await InstallPaths(dlg.FileNames);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !_busy ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_busy || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        await InstallPaths(paths);
    }

    private async Task InstallPaths(IReadOnlyList<string> paths)
    {
        if (_ctx.GamePath == null)
        {
            MessageBox.Show(this, "Choose the game folder first (Browse...).", "Install", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await RunBusy("Install", async () =>
        {
            foreach (var path in paths)
            {
                try
                {
                    var mod = await Task.Run(() => _ctx.Install(path, _extractors, Log));
                    if (mod.UpdatedFrom != null)
                    {
                        // An update keeps the old version's tick and place in the list.
                        Log($"Updated '{mod.DisplayName}' from v{mod.UpdatedFrom} to v{mod.Meta.Version} ({mod.Files.Count} file(s)). " +
                            "If it is ticked, press Apply to put the new version in the game.");
                    }
                    else
                    {
                        var list = _ctx.Repo.LoadList();
                        if (!list.Enabled.Contains(mod.Id, StringComparer.OrdinalIgnoreCase)) list.Enabled.Add(mod.Id);
                        _ctx.Repo.SaveList(list);
                        Log($"Installed '{mod.DisplayName}' ({mod.Files.Count} file(s)). It is ticked; press Apply to put it in the game.");
                    }
                    foreach (var f in mod.Files.Keys.OrderBy(k => k).Take(10)) Log("    -> " + f);
                    foreach (var w in mod.Warnings) Log("  ! " + w);
                }
                catch (Exception ex)
                {
                    Log($"ERROR installing {Path.GetFileName(path)}: {ex.Message}");
                }
            }
        });
        await RefreshNexusAsync(force: false); // real names and authors for what was just installed
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (ModsGrid.SelectedItem is not ModRow row) return;
        var answer = MessageBox.Show(this,
            $"Delete '{row.Mod.DisplayName}' from the mods folder?\n\n{row.Mod.Folder}",
            "Remove mod", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        var error = _ctx.DeleteMod(row.Mod);
        if (error != null)
        {
            MessageBox.Show(this, error, "Remove mod", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Log($"Removed '{row.Mod.DisplayName}'.");
        Reload();
    }

    private void OpenModFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ModsGrid.SelectedItem is ModRow row) OpenInExplorer(row.Mod.Folder);
    }

    private void OpenModsFolder_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_ctx.ModsDir);

    private void Variant_Click(object sender, RoutedEventArgs e)
    {
        if (ModsGrid.SelectedItem is not ModRow { Mod.Meta.Variants: { Count: > 0 } variants } row) return;
        foreach (var (target, set) in variants.ToList())
        {
            var choices = new[] { set.Current }.Concat(set.Others).ToList();
            var list = new ListBox
            {
                ItemsSource = choices.Select(RelPathFileName).ToList(), SelectedIndex = 0, Margin = new Thickness(0, 8, 0, 8), MinHeight = 80,
                Background = Brushes.Transparent, BorderBrush = (Brush)FindResource("Line"), Foreground = (Brush)FindResource("Text"),
            };
            var ok = new Button { Content = "Use this one", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)FindResource("PrimaryButton") };
            var panel = new DockPanel { Margin = new Thickness(12) };
            var title = new TextBlock { Text = $"Which version of {target}?", TextWrapping = TextWrapping.Wrap };
            DockPanel.SetDock(title, Dock.Top);
            DockPanel.SetDock(ok, Dock.Bottom);
            panel.Children.Add(title);
            panel.Children.Add(ok);
            panel.Children.Add(list);
            var dlg = new Window
            {
                Title = row.Mod.DisplayName, Content = panel, Owner = this, Width = 440, Height = 280,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
                Background = (Brush)FindResource("SurfaceSolid"), Foreground = (Brush)FindResource("Text"),
                FontFamily = (FontFamily)FindResource("UiFont"),
            };
            dlg.SourceInitialized += (_, _) => App.SetTitleBarDark(dlg, App.Current.IsDark);
            ok.Click += (_, _) => dlg.DialogResult = true;
            if (dlg.ShowDialog() != true || list.SelectedIndex <= 0) continue;

            try
            {
                ModRepository.ChooseVariant(row.Mod, target, choices[list.SelectedIndex]);
                Log($"'{row.Mod.DisplayName}': {target} now uses {RelPathFileName(choices[list.SelectedIndex])}. Press Apply to put it in the game.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Choose variant", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        Reload();
    }

    private static string RelPathFileName(string rel) => RelPath.FileName(rel);

    private void ModSettings_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ModRow row || _ctx.GamePath == null) return;
        ModsGrid.SelectedItem = row;
        var files = ModConfig.Find(row.Mod, _ctx.GamePath, _ctx.Store.LoadManifest());
        if (files.Count == 0) return;
        new ModSettingsWindow(this, _ctx, row.Mod, files).ShowDialog();
        UpdateStatus();
    }

    private void OpenNexus_Click(object sender, RoutedEventArgs e)
    {
        if (ModsGrid.SelectedItem is ModRow { Mod.Meta.NexusId: { } id })
            Process.Start(new ProcessStartInfo($"https://www.nexusmods.com/attackontitan3/mods/{id}") { UseShellExecute = true });
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        Reload();
        await RefreshNexusAsync(force: true, showSummary: true);
    }

    /// <summary>Opens the mod's Files tab: Nexus only hands out downloads to signed-in users, so the user downloads it there.</summary>
    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (ModsGrid.SelectedItem is not ModRow { Mod: { Meta.NexusId: { } id, Meta.NexusUpdate: { } version } mod }) return;
        OpenNexusFiles(id);
        Log($"'{mod.DisplayName}': download v{version} from the page that just opened, then drop it here (or Install Mod...). " +
            "It replaces the old version and keeps its place and tick.");
    }

    /// <summary>"These mods have updates — which ones?" A tick per mod (all ticked). Returns the ticked ones, or none on Not Now.</summary>
    private List<Mod> ChooseUpdates(List<Mod> updates, string footnote)
    {
        var boxes = updates.Select(m => new CheckBox
        {
            IsChecked = true, Margin = new Thickness(0, 0, 0, 10), Tag = m,
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Inlines =
                {
                    new System.Windows.Documents.Run(m.DisplayName) { FontWeight = FontWeights.SemiBold },
                    new System.Windows.Documents.Run($"   v{m.Meta.Version}  →  v{m.Meta.NexusUpdate}") { Foreground = (Brush)FindResource("Accent") },
                },
            },
        }).ToList();

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = $"{updates.Count} update(s) on Nexus", FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(new TextBlock
        {
            Text = "Tick the mods to update. Their Nexus pages open; download the new file on each page and drop it here. " +
                   "It replaces the old version and keeps its place in the list and its tick.",
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 16),
        });
        var list = new StackPanel();
        foreach (var b in boxes) list.Children.Add(b);
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (footnote.Length > 0)
            panel.Children.Add(new TextBlock { Text = footnote, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });

        var update = new Button { Content = "Update Selected", IsDefault = true, Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(8, 0, 0, 0) };
        var later = new Button { Content = "Not Now", IsCancel = true, Margin = new Thickness(0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(later);
        buttons.Children.Add(update);
        panel.Children.Add(buttons);
        foreach (var b in boxes) b.Click += (_, _) => update.IsEnabled = boxes.Any(x => x.IsChecked == true);

        var dlg = new Window
        {
            Title = "Check for updates", Content = panel, Owner = this, Width = 520, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("SurfaceSolid"), Foreground = (Brush)FindResource("Text"),
            FontFamily = (FontFamily)FindResource("UiFont"),
        };
        dlg.SourceInitialized += (_, _) => App.SetTitleBarDark(dlg, App.Current.IsDark);
        update.Click += (_, _) => dlg.DialogResult = true;
        if (dlg.ShowDialog() != true) return [];
        return boxes.Where(b => b.IsChecked == true).Select(b => (Mod)b.Tag).ToList();
    }

    private static void OpenNexusFiles(int nexusId) =>
        Process.Start(new ProcessStartInfo($"https://www.nexusmods.com/attackontitan3/mods/{nexusId}?tab=files") { UseShellExecute = true });

    // ---------------------------------------------------------------- Nexus info + edit

    private bool _nexusBusy;

    /// <summary>
    /// Fills in name, author, summary and update info from Nexus for mods that came from there. Runs in the
    /// background; without internet the mods simply keep the names from their file names.
    /// </summary>
    private async Task RefreshNexusAsync(bool force, bool showSummary = false)
    {
        if (_nexusBusy || _ctx.GamePath == null) return;
        var due = InstalledMods().Where(m => m.Meta.NexusId != null &&
            (force || m.Meta.NexusCheckedUtc == null || DateTime.UtcNow - m.Meta.NexusCheckedUtc > TimeSpan.FromHours(6))).ToList();
        var notFromNexus = _rows.Count(r => r.Mod.Meta.NexusId == null);
        if (due.Count == 0)
        {
            if (showSummary)
                MessageBox.Show(this, "None of the installed mods came from Nexus, so there is nothing to check.", "Check for updates",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _nexusBusy = true;
        try
        {
            var info = await NexusClient.FetchAsync(due.Select(m => m.Meta.NexusId!.Value).ToList());
            var changed = 0;
            var now = DateTime.UtcNow;
            foreach (var mod in due)
            {
                if (!info.TryGetValue(mod.Meta.NexusId!.Value, out var i)) continue;
                if (NexusClient.ApplyTo(mod, i, now)) changed++;
                ModRepository.SaveMeta(mod);
            }
            var updates = due.Where(m => m.Meta.NexusUpdate != null).ToList();
            Log($"Nexus: checked {info.Count} mod(s){(changed > 0 ? $", updated info of {changed}" : "")}.");
            foreach (var m in updates) Log($"  ⬆ '{m.DisplayName}' v{m.Meta.Version} -> v{m.Meta.NexusUpdate} is on Nexus.");
            if (!_busy) Reload();

            if (showSummary)
            {
                var others = notFromNexus > 0 ? $"\n\n({notFromNexus} mod(s) did not come from Nexus and cannot be checked.)" : "";
                if (updates.Count == 0)
                {
                    MessageBox.Show(this, $"All {due.Count} mod(s) from Nexus are up to date.{others}", "Check for updates",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    var chosen = ChooseUpdates(updates, others.Trim());
                    foreach (var m in chosen) OpenNexusFiles(m.Meta.NexusId!.Value);
                    if (chosen.Count > 0)
                        Log($"Opened {chosen.Count} Nexus page(s). Download each new file there and drop it here: it replaces the old version and keeps its place and tick.");
                }
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log("Nexus: could not reach nexusmods.com (offline?). Mods keep their current names.");
            if (showSummary)
                MessageBox.Show(this, "Could not reach nexusmods.com. Check your internet connection and try again.", "Check for updates",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _nexusBusy = false;
        }
    }

    private void EditInfo_Click(object sender, RoutedEventArgs e)
    {
        if (ModsGrid.SelectedItem is not ModRow row) return;
        var mod = row.Mod;
        TextBox Field(string? text, bool multiline = false) => new()
        {
            Text = text ?? "", Margin = new Thickness(0, 4, 0, 12), AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multiline ? 110 : double.NaN, VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        };
        TextBlock Label(string text) => new() { Text = text, Foreground = (Brush)FindResource("TextMuted"), FontSize = 11, FontWeight = FontWeights.SemiBold };

        var name = Field(mod.Meta.Name ?? mod.DisplayName);
        var author = Field(mod.Meta.Author);
        var description = Field(mod.Meta.Description, multiline: true);
        var save = new Button { Content = "Save", IsDefault = true, Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(8, 0, 0, 0) };
        var useNexus = new Button { Content = "Use Nexus Info", Visibility = mod.Meta.NexusId != null ? Visibility.Visible : Visibility.Collapsed };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(useNexus);
        buttons.Children.Add(save);

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(Label("NAME"));
        panel.Children.Add(name);
        panel.Children.Add(Label("AUTHOR"));
        panel.Children.Add(author);
        panel.Children.Add(Label("DESCRIPTION"));
        panel.Children.Add(description);
        panel.Children.Add(buttons);

        var dlg = new Window
        {
            Title = "Edit mod info", Content = panel, Owner = this, Width = 480, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("SurfaceSolid"), Foreground = (Brush)FindResource("Text"),
            FontFamily = (FontFamily)FindResource("UiFont"),
        };
        dlg.SourceInitialized += (_, _) => App.SetTitleBarDark(dlg, App.Current.IsDark);
        var result = "";
        save.Click += (_, _) => { result = "save"; dlg.DialogResult = true; };
        useNexus.Click += (_, _) => { result = "nexus"; dlg.DialogResult = true; };
        if (dlg.ShowDialog() != true) return;

        if (result == "nexus")
        {
            mod.Meta.UserEdited = false;
            mod.Meta.NexusCheckedUtc = null;
            ModRepository.SaveMeta(mod);
            Log($"'{mod.DisplayName}': using the info from Nexus again.");
            Reload();
            _ = RefreshNexusAsync(force: false);
            return;
        }

        mod.Meta.Name = string.IsNullOrWhiteSpace(name.Text) ? mod.Meta.Name : name.Text.Trim();
        mod.Meta.Author = string.IsNullOrWhiteSpace(author.Text) ? null : author.Text.Trim();
        mod.Meta.Description = string.IsNullOrWhiteSpace(description.Text) ? null : description.Text.Trim();
        mod.Meta.UserEdited = true;
        ModRepository.SaveMeta(mod);
        Log($"Saved info of '{mod.DisplayName}'.");
        Reload();
    }

    private void BrowseGame_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose the Attack on Titan 3 folder (the one with AOT3.exe)" };
        if (dlg.ShowDialog(this) != true) return;
        var error = _ctx.SetGamePath(dlg.FolderName);
        if (error != null)
        {
            MessageBox.Show(this, error, "Game folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Log($"Game folder set to {_ctx.GamePath}");
        foreach (var w in _ctx.SetupWarnings()) Log("! " + w);
        Reload();
    }

    // ---------------------------------------------------------------- main actions

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAsync(EffectiveMods(), launch: false);
    private async void ApplyLaunch_Click(object sender, RoutedEventArgs e) => await ApplyAsync(EffectiveMods(), launch: true);

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.Enabled = false;
        SaveList();
        await ApplyAsync([], launch: false);
    }

    private async Task ApplyAsync(List<Mod> enabled, bool launch)
    {
        if (_ctx.GamePath == null) return;
        if (_ctx.IsGameRunning())
        {
            MessageBox.Show(this, "Attack on Titan 3 is running. Close the game first, then apply.", "Apply", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SaveList();

        // dinput8.dll mods that will not run because another one takes the file.
        var planConflicts = new List<Conflict>();
        var planned = Deployer.Plan(enabled, planConflicts, options: _ctx.LoaderOptions);
        if (ProxyClashText(planConflicts) is { } clash &&
            MessageBox.Show(this, clash + "\n\nApply anyway?", "Only one dinput8.dll mod can run",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (HookClashText() is { } hookClash &&
            MessageBox.Show(this, hookClash + "\n\nApply anyway?", "These mods crash the game together",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (OutfitClashText() is { } outfitClash &&
            MessageBox.Show(this, outfitClash + "\n\nApply anyway?", "These mods do not work together",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (LiberioClashText(planned) is { } liberioClash &&
            MessageBox.Show(this, liberioClash + "\n\nApply anyway?", "Liberio Mode",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        // Ticked mods that need another mod which is not ticked (AI Companions without Mod Loader would do nothing).
        var missing = Requirements.Missing(enabled, InstalledMods());
        if (missing.Count > 0)
        {
            var lines = string.Join("\n", missing.Select(x =>
                $"•  {x.Mod.DisplayName} needs {x.Needs.Name} ({(x.Installed ? "installed but not ticked" : "not installed: get it from Nexus")})"));
            if (MessageBox.Show(this, lines + "\n\nThose mods will not work without it. Apply anyway?", "Missing requirements",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }

        // Mods about to be taken out that need something done in game first (Combat Uniform: back to Scout uniform).
        var applied = _ctx.Store.LoadManifest().Entries.Select(x => x.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leaving = _rows.Select(r => r.Mod).Where(m => applied.Contains(m.Id) && !enabled.Contains(m))
            .Select(m => (m, note: KnownMods.BeforeRemovingFor(m))).Where(x => x.note != null).ToList();
        if (leaving.Count > 0)
        {
            var text = string.Join("\n\n", leaving.Select(x => $"{x.m.DisplayName}:\n{x.note}"));
            if (MessageBox.Show(this, text + "\n\nDid you do this? Press No to go back to the game first.", "Before removing",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }

        var report = await RunApply(enabled, force: false);
        if (report == null) return;

        if (report.Blocked.Count > 0)
        {
            var list = string.Join("\n", report.Blocked.Take(12).Select(b => $"• {b.Rel} — {b.Reason}"));
            var more = report.Blocked.Count > 12 ? $"\n...and {report.Blocked.Count - 12} more (see log)" : "";
            var answer = MessageBox.Show(this,
                "These files were changed by something other than the manager, so they were left alone:\n\n" + list + more +
                "\n\nYes = force it: put the manager's version in place (restoring the original backup when removing a mod).\n" +
                "No = leave them as they are.",
                "Files changed outside the manager", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes)
                report = await RunApply(enabled, force: true);
            if (report == null) return;
        }

        if (!report.Success)
        {
            MessageBox.Show(this, string.Join("\n\n", report.Errors), "Apply failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        if (launch && report.Blocked.Count == 0)
        {
            var exe = Path.Combine(_ctx.GamePath, GameIndex.GameExe);
            try
            {
                // Liberio Mode: the game is started by Liberio's A.O.T. 3 edition (Steam would start it without Liberio).
                if (_ctx.Settings.LiberioMode && LiberioInstall.Detect() is { CanStart: true } liberio)
                {
                    if (liberio.EditionRemoved)
                    {
                        ShowAntivirus(LaunchProblem.Removed(liberio.EditionExe), liberio.EditionExe);
                        return;
                    }
                    if (Rtss.HooksGame() &&
                        MessageBox.Show(this, Rtss.WhatToDo + "\n\nYour mods are applied. Start anyway?", "RivaTuner and Liberio",
                            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        Log("Not started: RivaTuner is running. Close it (or exclude AOT3.exe in it), then press Apply & Launch Liberio again.");
                        return;
                    }
                    exe = liberio.StartExe;
                    Process.Start(new ProcessStartInfo(liberio.StartExe) { WorkingDirectory = Path.GetDirectoryName(liberio.StartExe)!, UseShellExecute = true });
                    Log(liberio.EditionInstalled ? "Started A.O.T. 3 - Liberio Edition."
                        : "Opened Liberio: its A.O.T. 3 Edition is not installed. Install it there, then start it (or press Apply & Launch Liberio again).");
                }
                else
                {
                    _ctx.LaunchGame();
                    Log(_ctx.Settings.LiberioMode
                        ? "Game launched directly: Liberio Mode is on but Project Liberio is not installed, so the game starts without it (your mods still load)."
                        : "Game launched.");
                }
                switch (_ctx.Settings.AfterLaunch)
                {
                    case "minimize": WindowState = WindowState.Minimized; break;
                    case "close": Close(); break;
                }
            }
            catch (Exception ex)
            {
                Log("ERROR launching the game: " + ex.Message);
                if (LaunchProblem.IsAntivirus(ex)) ShowAntivirus(LaunchProblem.Blocked(exe), exe);
                else MessageBox.Show(this, $"The game did not start:\n\n{ex.Message}", "Launch", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    /// <summary>The antivirus stopped or removed what should start the game. What to do about it stays the player's decision.</summary>
    private void ShowAntivirus(string text, string exe)
    {
        Log($"NOT started: the antivirus stopped or removed {exe}. Your mods are applied.");
        if (MessageBox.Show(this, text + "\n\nOpen Windows Security now?", "Stopped by your antivirus", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { Process.Start(new ProcessStartInfo("windowsdefender:") { UseShellExecute = true }); }
        catch (Win32Exception) { Log("Windows Security could not be opened. Open your antivirus from the Start menu."); }
    }

    private async Task<ApplyReport?> RunApply(List<Mod> enabled, bool force)
    {
        ApplyReport? report = null;
        await RunBusy(enabled.Count == 0 ? "Restore Vanilla" : "Apply", async () =>
        {
            Log(enabled.Count == 0 ? "Restoring vanilla game files..." : $"Applying {enabled.Count} mod(s){(force ? " (forced)" : "")}...");
            // A mod like the Mod Loader is ~3,800 files: the window shows the first lines, log.txt gets all of them.
            var steps = 0;
            void StepLog(string line)
            {
                if ((line.StartsWith("+ ") || line.StartsWith("- ")) && Interlocked.Increment(ref steps) > MaxStepLines) LogToFile(line);
                else Log(line);
            }
            report = await Task.Run(() => _ctx.CreateDeployer(StepLog).Apply(enabled, force));
            if (steps > MaxStepLines) Log($"... and {steps - MaxStepLines} more file(s) (all listed in _state\\log.txt).");
            LogReport(report);
        });
        return report;
    }

    private void LogReport(ApplyReport r)
    {
        if (r.RecoveredFromCrash) Log("Recovered an interrupted step from last time.");
        foreach (var c in r.Conflicts) Log($"Conflict: {c.Rel} — using '{c.Winner}' over {string.Join(", ", c.Losers.Select(l => $"'{l}'"))}");
        foreach (var n in r.Notes) Log("Note: " + n);
        foreach (var b in r.Blocked) Log($"Left alone: {b.Rel} — {b.Reason}");
        foreach (var e in r.Errors) Log("ERROR: " + e);
        Log($"Done: {r.Deployed} file(s) put in, {r.Removed} taken out, {r.Unchanged} unchanged.");
    }

    /// <summary>
    /// One check for everything: every original game file (the built-in list, the files the manager ever backed up, the
    /// DLC files the player added), and what mods left behind. The first run reads the whole game; after that only files
    /// whose size or time stamp changed are read again (_state\hash-cache.json).
    /// </summary>
    private async void FullVerify_Click(object sender, RoutedEventArgs e)
    {
        var game = _ctx.GamePath;
        if (game == null) return;
        var list = VanillaVerifier.BuiltInList;
        var known = _ctx.Store.LoadKnownFiles();
        var firstRun = !File.Exists(Path.Combine(_ctx.StateDir, "hash-cache.json"));
        if (firstRun && MessageBox.Show(this,
                $"The first check reads all {list.Count + known.Count} game data files (about 130 GB) and compares them with the original sizes and " +
                "fingerprints. It can take 10-30 minutes. After that only files that changed are read again, so it takes seconds. Continue?",
                "Verify game", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        VerifyResult? result = null;
        await RunBusy("Verify", async () =>
        {
            BusyBar.IsIndeterminate = false;
            var progress = new Progress<(int Done, int Total, string File)>(p =>
            {
                BusyBar.Maximum = p.Total;
                BusyBar.Value = p.Done;
                ProgressText.Text = $"{p.Done}/{p.Total}  {p.File}";
            });
            var excluded = _ctx.ExcludedFromGame;
            var cache = _ctx.Store.HashCache();
            result = await Task.Run(() => VanillaVerifier.Full(game, _ctx.Store, list, excluded, progress, known: known, cache: cache));
        });
        if (result == null) return;

        // Files under asset\ that no list knows: DLC or languages the player added by hand. Asked once, then checked like the rest.
        if (result.Unlisted.Count > 0)
        {
            var folders = result.Unlisted.Select(f => RelPath.Parent(f) ?? "").Distinct().Take(4).Select(d => "  " + d.Replace('/', '\\'));
            var answer = MessageBox.Show(this,
                $"{result.Unlisted.Count} file(s) under asset are not in the manager's list of original files:\n\n{string.Join("\n", folders)}\n\n" +
                "Are they part of your game (DLC or a language you added yourself)?\n\nYes: remember them as your game's own files and check them " +
                "from now on.\nNo: leave them unchecked.",
                "Files the manager does not know", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                var unlisted = result.Unlisted;
                List<GameFile> added = [];
                await RunBusy("Remember files", async () => added = await Task.Run(() => VanillaVerifier.Fingerprint(game, unlisted)));
                _ctx.Store.SaveKnownFiles([.. known.Where(k => !added.Any(a => a.Rel.Equals(k.Rel, RelPath.Comparison))), .. added]);
                Log($"Remembered {added.Count} file(s) as part of your game. The next Verify Game checks them too.");
                result.Unlisted.Clear();
                result.Checked += added.Count;
            }
        }
        ShowVerify(result);
    }

    /// <summary>A game installed through Steam lives in a "steamapps\common" folder.</summary>
    private bool IsSteamCopy() =>
        _ctx.GamePath is { } g && g.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Steam's own "Verify integrity of game files" for Attack on Titan 3 (app 2916700).</summary>
    private void SteamVerify_Click(object sender, RoutedEventArgs e)
    {
        if (_ctx.Store.LoadManifest().Entries.Count > 0 &&
            MessageBox.Show(this, "Mods are applied right now. Steam's check would put the original files back over them, behind the manager's back.\n\n" +
                                  "Press Restore Vanilla first. Continue anyway?", "Verify with Steam",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        Process.Start(new ProcessStartInfo("steam://validate/2916700") { UseShellExecute = true });
        Log("Asked Steam to verify the game files.");
    }

    private void ShowVerify(VerifyResult r)
    {
        var sb = new StringBuilder();
        if (r.AppliedFiles > 0) sb.AppendLine($"{r.AppliedFiles} file(s) from mods are applied right now (expected while mods are on).");
        foreach (var f in r.Mismatched) sb.AppendLine("Different from original: " + f);
        foreach (var f in r.Missing) sb.AppendLine("Missing: " + f);
        foreach (var f in r.Leftovers) sb.AppendLine("Mod code left in the game: " + f);
        foreach (var f in r.ModData) sb.AppendLine("Left by a mod (log or settings, harmless): " + f);
        foreach (var f in r.Unlisted.Take(20)) sb.AppendLine("Not checked (not in any list): " + f);

        var notes = new List<string>();
        if (r.ModData.Count > 0) notes.Add($"{r.ModData.Count} log or settings file(s) the mods wrote are still in their folders (harmless, listed in the log).");
        if (r.Unlisted.Count > 0) notes.Add($"{r.Unlisted.Count} file(s) under asset are in no list and were not checked.");
        string summary;
        if (r.LikelyUpdated)
            summary = $"{r.Mismatched.Count} game files differ from the manager's list: the game was most likely updated since this version " +
                      "of the manager. Steam users: use Steam's 'Verify integrity of game files' instead.";
        else if (r.IsVanilla)
            summary = $"The game is vanilla: all {r.Checked} game files match the originals and no mod code is left." +
                      (notes.Count > 0 ? "\n\n" + string.Join("\n", notes) : "");
        else
            summary = "The game is NOT vanilla right now:\n" + string.Join("\n", new[]
            {
                r.AppliedFiles > 0 ? $"  • {r.AppliedFiles} mod file(s) are applied (Restore Vanilla takes them out)" : null,
                r.Mismatched.Count > 0 ? $"  • {r.Mismatched.Count} game file(s) differ from the original" : null,
                r.Missing.Count > 0 ? $"  • {r.Missing.Count} game file(s) are missing" : null,
                r.Leftovers.Count > 0 ? $"  • mod code is left in the game: {string.Join(", ", r.Leftovers.Take(3).Select(RelPath.FileName))}" : null,
            }.OfType<string>()) + "\n\nThe files are listed in the log.";

        foreach (var line in sb.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)) Log(line.TrimEnd());
        Log(summary.Replace("\n\n", " ").Replace('\n', ' '));
        MessageBox.Show(this, summary, "Verify game", MessageBoxButton.OK, r.IsVanilla ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    // ---------------------------------------------------------------- helpers

    private async Task RunBusy(string what, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        BusyBar.Visibility = Visibility.Visible;
        BusyBar.IsIndeterminate = true;
        ProgressText.Text = what + "...";
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log($"ERROR ({what}): {ex.Message}");
            MessageBox.Show(this, ex.Message, what, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            BusyBar.Visibility = Visibility.Collapsed;
            ProgressText.Text = "";
            Reload();
        }
    }

    private void Log(string line)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => Log(line));
            return;
        }
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        LogBox.ScrollToEnd();
        LogToFile(line);
    }

    private const int MaxStepLines = 40;
    private readonly object _logFileLock = new();

    private void LogToFile(string line)
    {
        lock (_logFileLock)
        {
            try { File.AppendAllText(Path.Combine(_ctx.StateDir, "log.txt"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}"); }
            catch { /* the log file is a convenience only */ }
        }
    }

    private static void OpenInExplorer(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}
