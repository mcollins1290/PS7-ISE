using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Highlighting;
using Microsoft.Win32;

namespace PS7ISE;

public enum AppTheme { Light, Dark, System }

/// <summary>
/// Applies light or dark colours. Standard controls (menus, tabs, scrollbars, dialogs, title bar)
/// use WPF's built-in Fluent theme; the editor, syntax colours and console are set here.
/// </summary>
public static class Theme
{
    public static AppTheme Selected { get; private set; } = AppTheme.Light;
    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    private static bool _listening;
    private static Dictionary<string, HighlightingBrush?>? _lightSyntax;

    // Dark syntax colours (similar to VS Code's Dark+).
    private static readonly Dictionary<string, Color> DarkSyntax = new()
    {
        ["Comment"] = Rgb(0x6A, 0x99, 0x55),
        ["String"] = Rgb(0xCE, 0x91, 0x78),
        ["Char"] = Rgb(0xCE, 0x91, 0x78),
        ["NumberLiteral"] = Rgb(0xB5, 0xCE, 0xA8),
        ["Keywords"] = Rgb(0x56, 0x9C, 0xD6),
        ["Variable"] = Rgb(0x9C, 0xDC, 0xFE),
        ["ExceptionKeywords"] = Rgb(0xC5, 0x86, 0xC0),
        ["GotoKeywords"] = Rgb(0xC5, 0x86, 0xC0),
        ["ReferenceTypes"] = Rgb(0x4E, 0xC9, 0xB0),
        ["Command"] = Rgb(0xDC, 0xDC, 0xAA),
        ["Operators"] = Rgb(0xD4, 0xD4, 0xD4),
    };

    public static void Apply(AppTheme theme)
    {
        Selected = theme;
        IsDark = theme == AppTheme.Dark || (theme == AppTheme.System && WindowsUsesDarkMode());

#pragma warning disable WPF0001 // ThemeMode is marked experimental in .NET 10
        Application.Current.ThemeMode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001

        var r = Application.Current.Resources;
        void Set(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); r[key] = b; }

        if (IsDark)
        {
            Set("Ise.ChromeBorder", Rgb(0x3C, 0x3C, 0x3C));
            Set("Ise.PaneBorder", Rgb(0x3C, 0x3C, 0x3C));
            Set("Ise.ConsoleBackground", Rgb(0x18, 0x18, 0x18));
            Set("Ise.ConsoleForeground", Rgb(0xCC, 0xCC, 0xCC));
            Set("Ise.CommandBackground", Rgb(0x25, 0x25, 0x26));
            Set("Ise.CommandBorder", Rgb(0x45, 0x45, 0x45));
            Set("Ise.CommandForeground", Rgb(0xE6, 0xE6, 0xE6));
        }
        else
        {
            Set("Ise.ChromeBorder", Rgb(0xDD, 0xDD, 0xDD));
            Set("Ise.PaneBorder", Rgb(0xC8, 0xC8, 0xC8));
            Set("Ise.ConsoleBackground", Rgb(0x01, 0x24, 0x56));
            Set("Ise.ConsoleForeground", Rgb(0xEE, 0xED, 0xF0));
            Set("Ise.CommandBackground", Rgb(0x0B, 0x34, 0x70));
            Set("Ise.CommandBorder", Rgb(0x2A, 0x55, 0x99));
            Set("Ise.CommandForeground", Rgb(0xFF, 0xFF, 0xFF));
        }

        ApplySyntaxColors();

        if (theme == AppTheme.System && !_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- editor colours

    public static Brush EditorBackground => IsDark ? Frozen(0x1E, 0x1E, 0x1E) : Brushes.White;
    public static Brush EditorForeground => IsDark ? Frozen(0xD4, 0xD4, 0xD4) : Brushes.Black;
    public static Brush LineNumbers => IsDark ? Frozen(0x85, 0x85, 0x85) : Frozen(0x2B, 0x91, 0xAF);
    public static Brush CurrentLineBackground => IsDark ? Frozen(0x28, 0x28, 0x28) : Frozen(0xF3, 0xF6, 0xFB);
    public static Brush CurrentLineBorder => IsDark ? Frozen(0x33, 0x33, 0x33) : Frozen(0xE3, 0xE8, 0xF0);
    public static Brush Selection => IsDark ? Frozen(0x26, 0x4F, 0x78) : Frozen(0xAD, 0xD6, 0xFF);
    public static Brush ConsoleBackground => (Brush)Application.Current.Resources["Ise.ConsoleBackground"];
    public static Brush ConsoleForeground => (Brush)Application.Current.Resources["Ise.ConsoleForeground"];
    public static Brush ConsoleSelection => IsDark ? Frozen(0x26, 0x4F, 0x78) : FrozenA(0x90, 0x3A, 0x6E, 0xA5);

    private static void ApplySyntaxColors()
    {
        var def = HighlightingManager.Instance.GetDefinition("PowerShell");
        if (def == null) return;
        _lightSyntax ??= def.NamedHighlightingColors.ToDictionary(c => c.Name, c => (HighlightingBrush?)c.Foreground);
        foreach (var c in def.NamedHighlightingColors)
        {
            if (IsDark && DarkSyntax.TryGetValue(c.Name, out var color))
                c.Foreground = new SimpleHighlightingBrush(color);
            else if (!IsDark && _lightSyntax.TryGetValue(c.Name, out var original))
                c.Foreground = original;
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Selected != AppTheme.System || e.Category != UserPreferenceCategory.General) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (Selected == AppTheme.System && WindowsUsesDarkMode() != IsDark) Apply(AppTheme.System);
        });
    }

    public static bool WindowsUsesDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static Brush FrozenA(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
