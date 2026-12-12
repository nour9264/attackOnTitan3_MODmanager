using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AOT3ModManager;

public partial class App : Application
{
    public const string ThemeSystem = "system";
    public const string ThemeLight = "light";
    public const string ThemeDark = "dark";

    private string _themeMode = ThemeSystem;

    public static new App Current => (App)Application.Current;

    /// <summary>True when the dark colours are showing (after resolving "system").</summary>
    public bool IsDark { get; private set; } = true;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Follow Windows live while the theme is "system".
        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category == UserPreferenceCategory.General && _themeMode == ThemeSystem)
                Dispatcher.Invoke(() => ApplyTheme(ThemeSystem));
        };
    }

    /// <summary>"system" follows the Windows app mode (Settings > Personalization > Colors).</summary>
    public void ApplyTheme(string? mode)
    {
        _themeMode = mode is ThemeLight or ThemeDark ? mode : ThemeSystem;
        IsDark = _themeMode switch
        {
            ThemeLight => false,
            ThemeDark => true,
            _ => !WindowsUsesLightTheme(),
        };
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri(IsDark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative),
        };
        foreach (Window w in Windows) SetTitleBarDark(w, IsDark);
    }

    private static bool WindowsUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Dark or light window title bar (Windows 10 2004+ / 11).</summary>
    public static void SetTitleBarDark(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var value = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
    }

    private const int DwmwaUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.ToString(), "AOT3 Mod Manager - unexpected error",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
