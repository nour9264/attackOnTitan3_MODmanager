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
        Deployer.Plan(enabledMods, conflicts);
        var missing = Requirements.Missing(enabledMods, InstalledMods());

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
            if (row.Enabled)
            {
                var lost = conflicts.Count(c => c.LoserIds.Contains(row.Mod.Id) && !c.Rel.Equals(Deployer.DInput8, StringComparison.OrdinalIgnoreCase));
                var won = conflicts.Count(c => c.WinnerId == row.Mod.Id);
                if (lost > 0) notes.Add($"{lost} file(s) overridden by a mod above");
                if (won > 0) notes.Add($"overrides {won} file(s) of mods below");
            }
            row.Status = string.Join("  ·  ", notes);
        }

        UpdateModLoaderUi(conflicts);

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

            if (ProxyClashText(conflicts) is { } clash)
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
    private void UpdateModLoaderUi(List<Conflict> conflicts)
    {
        var loader = _ctx.ModLoader;
        var on = _ctx.Settings.UseModLoader;
        var inGame = loader != null && _ctx.Store.LoadManifest().Entries.Any(e =>
            e.ModId.Equals(loader.Id, StringComparison.OrdinalIgnoreCase) && e.Rel.Equals(Deployer.DInput8, StringComparison.OrdinalIgnoreCase));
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
        UseModLoaderCheck.Visibility = RemoveModLoaderButton.Visibility = loader != null ? Visibility.Visible : Visibility.Collapsed;
        _loadingSettings = true;
        UseModLoaderCheck.IsChecked = on;
        _loadingSettings = false;

        WelcomeCard.Visibility = !_ctx.Settings.ModLoaderPrompted && loader == null && _ctx.GamePath != null ? Visibility.Visible : Visibility.Collapsed;

        var clash = conflicts.Any(c => c.Rel.Equals(Deployer.DInput8, StringComparison.OrdinalIgnoreCase));
        StatusActionButton.Visibility = clash ? Visibility.Visible : Visibility.Collapsed;
        StatusActionButton.Content = loader == null ? "Install Mod Loader..." : "Turn on Mod Loader";
    }

    private void ModLoaderPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (_ctx.ModLoader != null && _ctx.Settings.UseModLoader)
        {
            Tabs.SelectedIndex = 1; // Settings > Mod Loader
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
        Log("You can install the Mod Loader any time: click the Mod Loader lamp under the title, or Settings > Mod Loader.");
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
        FullVerifyButton.ToolTip = "Compares every game data file with the original sizes and fingerprints built into the manager " +
                                   "(reads the whole game, takes a while), and lists leftovers of mods.";
        SteamVerifyButton.Visibility = IsSteamCopy() ? Visibility.Visible : Visibility.Collapsed;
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
        if (ModsGrid.SelectedItem is not ModRow row) return;
        var i = _rows.IndexOf(row);
        var j = i + delta;
        if (j < 0 || j >= _rows.Count) return;
        _rows.Move(i, j);
        Renumber();
        SaveList();
        UpdateStatus();
        ModsGrid.SelectedItem = row;
        ModsGrid.ScrollIntoView(row);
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
        Deployer.Plan(enabled, planConflicts);
        if (ProxyClashText(planConflicts) is { } clash &&
            MessageBox.Show(this, clash + "\n\nApply anyway?", "Only one dinput8.dll mod can run",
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
            try
            {
                _ctx.LaunchGame();
                Log("Game launched.");
                switch (_ctx.Settings.AfterLaunch)
                {
                    case "minimize": WindowState = WindowState.Minimized; break;
                    case "close": Close(); break;
                }
            }
            catch (Exception ex)
            {
                Log("ERROR launching the game: " + ex.Message);
            }
        }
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

    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        if (_ctx.GamePath == null) return;
        VerifyResult? result = null;
        await RunBusy("Verify", async () =>
        {
            Log("Checking the original files the manager has ever replaced...");
            var game = _ctx.GamePath!;
            result = await Task.Run(() => VanillaVerifier.Quick(game, _ctx.Store));
        });
        if (result != null) ShowVerify(result, full: false);
    }

    private async void FullVerify_Click(object sender, RoutedEventArgs e)
    {
        var game = _ctx.GamePath;
        if (game == null) return;
        var list = VanillaVerifier.BuiltInList;

        var answer = MessageBox.Show(this,
            $"This reads all {list.Count} game data files (about 130 GB) and compares them with the original sizes and fingerprints " +
            "built into the manager. It can take 10-30 minutes. Continue?",
            "Full verify", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        VerifyResult? result = null;
        await RunBusy("Full Verify", async () =>
        {
            BusyBar.IsIndeterminate = false;
            var progress = new Progress<(int Done, int Total, string File)>(p =>
            {
                BusyBar.Maximum = p.Total;
                BusyBar.Value = p.Done;
                ProgressText.Text = $"{p.Done}/{p.Total}  {p.File}";
            });
            var excluded = _ctx.ExcludedFromGame;
            result = await Task.Run(() => VanillaVerifier.Full(game, _ctx.Store, list, excluded, progress));
        });
        if (result != null) ShowVerify(result, full: true);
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

    private void ShowVerify(VerifyResult r, bool full)
    {
        var sb = new StringBuilder();
        if (r.AppliedFiles > 0) sb.AppendLine($"{r.AppliedFiles} file(s) from mods are applied right now (expected while mods are on).");
        foreach (var f in r.Mismatched) sb.AppendLine("Different from original: " + f);
        foreach (var f in r.Missing) sb.AppendLine("Missing: " + f);
        if (full) foreach (var f in r.Extra) sb.AppendLine("Not part of the game: " + f);

        string summary;
        if (full && r.LikelyUpdated)
            summary = $"{r.Mismatched.Count} game files differ from the manager's list: the game was most likely updated since this version " +
                      "of the manager. Steam users: use Steam's 'Verify integrity of game files' instead.";
        else if (r.IsVanilla && (!full || r.Extra.Count == 0))
            summary = full
                ? $"All {r.Checked} game files match the originals and no mod files are left. The game is 100% vanilla."
                : $"Vanilla. No mod files are applied, and the {r.Checked} original file(s) the manager ever replaced are back and match their fingerprints.";
        else if (r.IsVanilla)
            summary = $"All {r.Checked} game files match the originals, but {r.Extra.Count} extra file(s) are in the folder (see log).";
        else
            summary = "The game is NOT vanilla right now (see log for the files).";

        foreach (var line in sb.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)) Log(line.TrimEnd());
        Log(summary);
        MessageBox.Show(this, summary, full ? "Full verify" : "Verify vanilla", MessageBoxButton.OK,
            r.IsVanilla ? MessageBoxImage.Information : MessageBoxImage.Warning);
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
