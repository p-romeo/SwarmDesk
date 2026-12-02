using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using SwarmDesk.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace SwarmDesk.Services;

public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKeyPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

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
                ApplyWpfUiTheme(newIsDark);
            else
                app.Dispatcher.Invoke(() => ApplyWpfUiTheme(newIsDark));
        }

        if (changed)
            ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void ApplyWpfUiTheme(bool isDark)
    {
        // Do NOT set experimental .NET 9 Application.ThemeMode so SwarmOverlayWindow stays 100% transparent.
        var targetTheme = isDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        ApplicationThemeManager.Apply(targetTheme, WindowBackdropType.Mica, updateAccent: true);
        ApplicationAccentColorManager.ApplySystemAccent();

        if (Application.Current is { } app)
        {
            foreach (Window window in app.Windows)
            {
                if (window is Overlay.SwarmOverlayWindow overlay)
                    overlay.EnsureTransparentGlass();
            }
        }
    }

    public void ApplyWindowChrome(Window window)
    {
        if (window is null) return;

        // Never override DWM attributes on the transparent SwarmOverlayWindow.
        if (window is Overlay.SwarmOverlayWindow)
            return;

        try
        {
            var theme = IsDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
            if (window is FluentWindow fw)
            {
                fw.WindowBackdropType = WindowBackdropType.Mica;
                fw.WindowCornerPreference = WindowCornerPreference.Round;
                WindowBackgroundManager.UpdateBackground(fw, theme, WindowBackdropType.Mica);
            }
            else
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
            }
        }
        catch
        {
            // Ignore if DWM backdrop is unsupported on the host session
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
