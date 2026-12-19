using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AOT3ModManager.Core;

namespace AOT3ModManager;

/// <summary>
/// The gear button of a mod: its .ini settings with a control and an explanation each. Apply writes the values into the
/// file and leaves the rest of it (comments, order) as the mod wrote it.
/// </summary>
public sealed class ModSettingsWindow : Window
{
    /// <summary>One editable value: where it goes and how to read it back from its control.</summary>
    private sealed record Field(ModConfigFile File, string Section, string Key, SettingSpec? Spec, Func<string> Read, Action<string> Write);

    private readonly ManagerContext _ctx;
    private readonly List<Field> _fields = [];
    private readonly List<ChoiceBox> _dropdowns = [];
    private readonly TextBlock _status;

    public ModSettingsWindow(Window owner, ManagerContext ctx, Mod mod, IReadOnlyList<ModConfigFile> files)
    {
        _ctx = ctx;
        Owner = owner;
        Title = $"{mod.DisplayName} - settings";
        Width = 620;
        Height = 760;
        MinWidth = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "SurfaceSolid");
        SetResourceReference(ForegroundProperty, "Text");
        FontFamily = (FontFamily)FindResource("UiFont");
        SourceInitialized += (_, _) => App.SetTitleBarDark(this, App.Current.IsDark);

        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 10) };
        body.Children.Add(new TextBlock { Text = mod.DisplayName, FontSize = 20, FontWeight = FontWeights.Bold });
        body.Children.Add(Muted("Changes are written into the mod's own settings file when you press Apply.", 12, new Thickness(0, 4, 0, 14)));
        foreach (var file in files) body.Children.Add(FileCard(file));

        _status = Muted("", 12, new Thickness(0, 0, 12, 0));
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextWrapping = TextWrapping.Wrap;
        var apply = new Button { Content = "Apply", IsDefault = true, Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(26, 7, 26, 7), Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Close", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var defaults = new Button { Content = "Defaults", Margin = new Thickness(0), ToolTip = "Puts every setting the manager knows back to the mod's default (press Apply to save)." };
        defaults.Visibility = _fields.Any(f => f.Spec != null) ? Visibility.Visible : Visibility.Collapsed;
        apply.Click += (_, _) => Apply();
        defaults.Click += (_, _) => { foreach (var f in _fields.Where(f => f.Spec != null)) f.Write(f.Spec!.Default); _status.Text = "Defaults set. Press Apply to save them."; };

        var bar = new DockPanel { Margin = new Thickness(22, 10, 22, 16), LastChildFill = true };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(defaults);
        right.Children.Add(cancel);
        right.Children.Add(apply);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(_status);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
    }

    private UIElement FileCard(ModConfigFile file)
    {
        var card = new StackPanel();
        card.Children.Add(new TextBlock { Text = file.Rel.Replace('/', '\\'), Style = (Style)FindResource("SectionTitle") });
        if (file.Spec?.Note is { Length: > 0 } note) card.Children.Add(Muted(note, 12, new Thickness(0, 0, 0, 8)));

        IniDocument? doc = null;
        if (file.Exists)
        {
            try { doc = IniDocument.Load(file.FullPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { card.Children.Add(Muted("Could not read it: " + ex.Message, 12, new Thickness(0, 0, 0, 8))); }
        }
        else
        {
            card.Children.Add(Muted("The file is not there yet. Apply makes it with the values below, or start the game once with the mod on.", 12, new Thickness(0, 0, 0, 8)));
        }

        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (file.Spec is { } spec)
        {
            foreach (var s in spec.Settings)
            {
                shown.Add(s.Key);
                card.Children.Add(Row(file, spec.Section, s.Key, doc?.Get(spec.Section, s.Key) ?? s.Default, s, null));
            }
        }
        if (doc != null)
        {
            // keys the manager has no description for: shown with the comment the mod wrote above them
            foreach (var e in doc.Entries().Where(e => !shown.Contains(e.Key)))
                card.Children.Add(Row(file, e.Section, e.Key, e.Value, null, e.Comment, e.Choices));
            FollowParents(file);
        }

        return new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(16, 14, 16, 6), Margin = new Thickness(0, 0, 0, 14), Child = card };
    }

    private UIElement Row(ModConfigFile file, string section, string key, string value, SettingSpec? spec, string? comment, IniChoices? choices = null)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });

        var text = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        text.Children.Add(new TextBlock { Text = Pretty(key), FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        var explanation = spec?.Description ?? comment;
        if (!string.IsNullOrWhiteSpace(explanation)) text.Children.Add(Muted(explanation!, 12, new Thickness(0, 2, 0, 0)));
        if (spec != null) text.Children.Add(Muted($"Default: {DefaultText(spec)}", 11, new Thickness(0, 2, 0, 0)));
        row.Children.Add(text);

        var (control, read, write) = spec == null && choices != null ? Dropdown(file, section, key, choices, value) : Control(spec, value);
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(control);
        _fields.Add(new Field(file, section, key, spec, read, write));
        return row;
    }

    /// <summary>A dropdown the mod describes in its own .ini (see <see cref="IniChoices"/>).</summary>
    private (FrameworkElement, Func<string>, Action<string>) Dropdown(ModConfigFile file, string section, string key, IniChoices choices, string value)
    {
        var combo = new ComboBox { DisplayMemberPath = nameof(IniChoice.Label), MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Right };
        var box = new ChoiceBox(file, section, key, combo, choices, value);
        _dropdowns.Add(box);
        box.Fill(choices.Items, value);
        return (combo, () => (combo.SelectedItem as IniChoice)?.Value ?? value, v => box.Select(v));
    }

    /// <summary>Second dropdowns ("choices when Character = ...") get the entries of what their first dropdown shows, now and on every change.</summary>
    private void FollowParents(ModConfigFile file)
    {
        foreach (var child in _dropdowns.Where(d => d.File == file && d.Choices.DependsOn != null))
        {
            var parent = _dropdowns.FirstOrDefault(d => d.File == file && d.Section.Equals(child.Section, StringComparison.OrdinalIgnoreCase) &&
                                                        d.Key.Equals(child.Choices.DependsOn, StringComparison.OrdinalIgnoreCase));
            if (parent == null) continue;
            child.Fill(child.Choices.For(parent.Value), child.Initial);
            // a changed first dropdown: a value the new list does not have is dropped, not kept as an entry (it belonged
            // to the old choice); with three dropdowns in a row the third then follows the second's new value
            parent.Combo.SelectionChanged += (_, _) => child.Fill(child.Choices.For(parent.Value), child.Value, keepUnknown: false);
        }
    }

    private sealed record ChoiceBox(ModConfigFile File, string Section, string Key, ComboBox Combo, IniChoices Choices, string Initial)
    {
        public string? Value => (Combo.SelectedItem as IniChoice)?.Value;

        /// <summary>Shows these entries and selects the one with this value; a value the list does not have stays as an entry of its own (unless keepUnknown is false: then the first entry is selected).</summary>
        public void Fill(IReadOnlyList<IniChoice> items, string? value, bool keepUnknown = true)
        {
            var list = items.ToList();
            if (keepUnknown && value != null && value.Trim().Length > 0 && !list.Any(i => Same(i.Value, value)) && Same(value, Initial)) list.Add(new IniChoice(value.Trim(), value.Trim()));
            Combo.ItemsSource = list;
            Combo.SelectedItem = list.FirstOrDefault(i => value != null && Same(i.Value, value)) ?? list.FirstOrDefault();
        }

        public void Select(string value)
        {
            if (Combo.ItemsSource is IEnumerable<IniChoice> items && items.FirstOrDefault(i => Same(i.Value, value)) is { } hit) Combo.SelectedItem = hit;
        }

        private static bool Same(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private (FrameworkElement, Func<string>, Action<string>) Control(SettingSpec? spec, string value)
    {
        switch (spec?.Kind)
        {
            case SettingKind.Toggle:
            {
                var box = new CheckBox { Content = "On", IsChecked = value.Trim() != "0", HorizontalAlignment = HorizontalAlignment.Right };
                return (box, () => box.IsChecked == true ? "1" : "0", v => box.IsChecked = v.Trim() != "0");
            }
            case SettingKind.Key:
            {
                var combo = new ComboBox { ItemsSource = Enumerable.Range(1, 12).Select(i => $"F{i}").ToList(), Width = 100, HorizontalAlignment = HorizontalAlignment.Right };
                combo.SelectedItem = value.Trim().ToUpperInvariant();
                return (combo, () => combo.SelectedItem as string ?? spec.Default, v => combo.SelectedItem = v.ToUpperInvariant());
            }            case SettingKind.Number:
            {
                var slider = new Slider { Minimum = spec.Min, Maximum = spec.Max, SmallChange = spec.Step, LargeChange = spec.Step * 5,
                    TickFrequency = spec.Step, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
                var box = new TextBox { Width = 64, Margin = new Thickness(8, 0, 0, 0), TextAlignment = TextAlignment.Right, Padding = new Thickness(6, 4, 6, 4) };
                var unit = new TextBlock { Text = spec.Unit ?? "", Width = 30, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                unit.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                var syncing = false;
                void Show(double v)
                {
                    syncing = true;
                    slider.Value = Math.Clamp(v, spec.Min, spec.Max);
                    box.Text = Format(v);
                    syncing = false;
                }
                slider.ValueChanged += (_, e) => { if (!syncing) { syncing = true; box.Text = Format(e.NewValue); syncing = false; } };
                box.LostFocus += (_, _) => { if (TryNumber(box.Text, out var v)) Show(Math.Clamp(v, spec.Min, spec.Max)); else box.Text = Format(slider.Value); };
                Show(TryNumber(value, out var start) ? start : TryNumber(spec.Default, out var d) ? d : spec.Min);
                var panel = new DockPanel();
                DockPanel.SetDock(unit, Dock.Right);
                DockPanel.SetDock(box, Dock.Right);
                panel.Children.Add(unit);
                panel.Children.Add(box);
                panel.Children.Add(slider);
                return (panel, () => TryNumber(box.Text, out var v) ? Format(Math.Clamp(v, spec.Min, spec.Max)) : Format(slider.Value),
                    v => { if (TryNumber(v, out var n)) Show(n); });
            }
            default:
            {
                var box = new TextBox { Text = value, Padding = new Thickness(6, 4, 6, 4) };
                return (box, () => box.Text.Trim(), v => box.Text = v);
            }
        }
    }

    private void Apply()
    {
        var saved = new List<string>();
        try
        {
            foreach (var group in _fields.GroupBy(f => f.File))
            {
                var file = group.Key;
                var doc = file.Exists ? IniDocument.Load(file.FullPath)
                    : IniDocument.Empty($"; {Path.GetFileName(file.FullPath)} - written by AOT3 Mod Manager. Delete it to get the mod's defaults back.");
                foreach (var f in group) doc.Set(f.Section, f.Key, f.Read());
                doc.Save(file.FullPath);
                _ctx.AcceptPlayerEdit(file.Rel);
                saved.Add(file.Rel.Replace('/', '\\'));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not save: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var running = Process.GetProcessesByName("AOT3").Length > 0;
        _status.Text = $"Saved {string.Join(", ", saved)}. " + (running ? "The game is running: restart it to use the new settings." : "Used from the next game start.");
    }

    private static string Format(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private static bool TryNumber(string s, out double v) =>
        double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    private static string DefaultText(SettingSpec s) => s.Kind switch
    {
        SettingKind.Toggle => s.Default == "0" ? "off" : "on",
        _ => s.Default + (s.Unit is { } u && u != "x" ? $" {u}" : ""),
    };

    /// <summary>"BlowsToKill" -> "Blows To Kill".</summary>
    private static string Pretty(string key) =>
        System.Text.RegularExpressions.Regex.Replace(key, "(?<=[a-z0-9])(?=[A-Z])", " ");

    private TextBlock Muted(string text, double size, Thickness margin)
    {
        var t = new TextBlock { Text = text, FontSize = size, Margin = margin, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        return t;
    }
}
