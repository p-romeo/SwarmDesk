using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKeyPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string LightThemeSuffix = "Themes/Light.xaml";
    private const string DarkThemeSuffix = "Themes/Dark.xaml";

    private bool _appliedOnce;
    private bool _disposed;
    private bool _isHandlingSystemPreference;

    public static ThemeService Instance { get; } = new();

    public AppThemePreference Preference { get; private set; } = AppThemePreference.System;

    public bool IsDark { get; private set; }

    public event EventHandler? ThemeChanged;

    public ThemeService()
    {
        IsDark = IsSystemDarkTheme();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public bool IsSystemDarkTheme()
    {
        try
        {
            object? val = Registry.GetValue(PersonalizeKeyPath, "AppsUseLightTheme", 1);
            return val is int i && i == 0;
        }
        catch
        {
            return false;
        }
    }

    public void ApplyTheme(AppThemePreference preference)
    {
        bool newIsDark = preference switch
        {
            AppThemePreference.Dark => true,
            AppThemePreference.Light => false,
            _ => IsSystemDarkTheme()
        };

        bool changed = Preference != preference || IsDark != newIsDark || !_appliedOnce;
        Preference = preference;
        IsDark = newIsDark;
        _appliedOnce = true;

        if (Application.Current is { } app)
        {
            if (app.Dispatcher.CheckAccess())
                ApplyToApplicationResources(app, newIsDark);
            else
                app.Dispatcher.Invoke(() => ApplyToApplicationResources(app, newIsDark));
        }

        if (changed)
            ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void ApplyToApplicationResources(Application app, bool isDark)
    {
        try
        {
            app.ThemeMode = isDark ? ThemeMode.Dark : ThemeMode.Light;
        }
        catch
        {
            // Continue with custom ResourceDictionary swap if ThemeMode cannot be set
        }

        string targetUri = isDark
            ? "pack://application:,,,/SwarmDesk;component/Themes/Dark.xaml"
            : "pack://application:,,,/SwarmDesk;component/Themes/Light.xaml";

        var merged = app.Resources.MergedDictionaries;
        int existingIndex = -1;
        for (int i = 0; i < merged.Count; i++)
        {
            string? source = merged[i].Source?.OriginalString;
            if (source is not null &&
                (source.EndsWith(LightThemeSuffix, StringComparison.OrdinalIgnoreCase) ||
                 source.EndsWith(DarkThemeSuffix, StringComparison.OrdinalIgnoreCase)))
            {
                existingIndex = i;
                break;
            }
        }

        var nextDict = new ResourceDictionary { Source = new Uri(targetUri, UriKind.Absolute) };
        if (existingIndex >= 0)
            merged[existingIndex] = nextDict;
        else
            merged.Add(nextDict);
    }

    public void ApplyWindowChrome(Window window)
    {
        if (window is null) return;

        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkMode = IsDark ? 1 : 0;
            int darkHr = Win32Native.DwmSetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE,
                ref darkMode,
                sizeof(int));
            if (darkHr != 0)
            {
                Win32Native.DwmSetWindowAttribute(
                    hwnd,
                    Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1,
                    ref darkMode,
                    sizeof(int));
            }

            int cornerPref = Win32Native.DWMWCP_ROUND;
            Win32Native.DwmSetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE,
                ref cornerPref,
                sizeof(int));

            int backdrop = Win32Native.DWMSBT_MAINWINDOW;
            int backdropHr = Win32Native.DwmSetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_SYSTEMBACKDROP_TYPE,
                ref backdrop,
                sizeof(int));

            if (backdropHr == 0)
            {
                window.Background = Brushes.Transparent;
                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
                    target.BackgroundColor = Colors.Transparent;
                var margins = new Win32Native.MARGINS(-1);
                Win32Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);
            }
            else
            {
                window.SetResourceReference(Control.BackgroundProperty, "AppBackgroundBrush");
                var margins = new Win32Native.MARGINS(0);
                Win32Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);
            }
        }
        catch
        {
            window.SetResourceReference(Control.BackgroundProperty, "AppBackgroundBrush");
        }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || Preference != AppThemePreference.System) return;
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
            return;

        if (_isHandlingSystemPreference) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(() =>
        {
            if (_disposed || Preference != AppThemePreference.System || _isHandlingSystemPreference)
                return;

            _isHandlingSystemPreference = true;
            try
            {
                ApplyTheme(AppThemePreference.System);
            }
            finally
            {
                _isHandlingSystemPreference = false;
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
