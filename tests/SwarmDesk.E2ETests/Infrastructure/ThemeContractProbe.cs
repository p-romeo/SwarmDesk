using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using SwarmDesk.UI;

namespace SwarmDesk.E2ETests.Infrastructure;

/// <summary>
/// Opaque-box contract probe for the WPF-UI theme contract and ThemeService.
/// </summary>
public static class ThemeContractProbe
{
    public static readonly string[] SurfaceKeys =
    {
        "ApplicationBackgroundBrush",
        "CardBackgroundFillColorDefaultBrush",
        "CardBackgroundFillColorSecondaryBrush",
        "CardStrokeColorDefaultBrush",
        "ControlFillColorDefaultBrush",
        "ControlFillColorSecondaryBrush",
        "ControlStrokeColorDefaultBrush",
        "LayerFillColorDefaultBrush",
        "DividerStrokeColorDefaultBrush",
        "ContentDialogSmokeFill",
        "ContentDialogBackground",
        "ControlAltFillColorSecondaryBrush"
    };

    public static readonly string[] TextKeys =
    {
        "TextFillColorPrimaryBrush",
        "TextFillColorSecondaryBrush",
        "TextFillColorTertiaryBrush",
        "TextOnAccentFillColorPrimaryBrush"
    };

    public static readonly string[] AccentAndStatusKeys =
    {
        "SystemAccentColorPrimaryBrush",
        "AccentFillColorDefaultBrush",
        "AccentTextFillColorPrimaryBrush",
        "SystemFillColorSuccessBrush",
        "SystemFillColorSuccessBackgroundBrush",
        "SystemFillColorCautionBrush",
        "SystemFillColorCautionBackgroundBrush",
        "SystemFillColorCriticalBrush",
        "SystemFillColorCriticalBackgroundBrush"
    };

    public static readonly string[] HudKeys =
    {
        "ApplicationBackgroundBrush",
        "CardStrokeColorDefaultBrush",
        "SystemAccentColorPrimaryBrush",
        "TextFillColorPrimaryBrush"
    };

    public static readonly string[] AllSemanticKeys = SurfaceKeys
        .Concat(TextKeys)
        .Concat(AccentAndStatusKeys)
        .Concat(HudKeys)
        .Distinct()
        .ToArray();

    public static Assembly ProductAssembly => typeof(MainWindow).Assembly;

    public static Type? GetAppThemePreferenceType() =>
        ProductAssembly.GetType("SwarmDesk.Models.AppThemePreference");

    public static Type? GetThemeServiceType() =>
        ProductAssembly.GetType("SwarmDesk.Services.ThemeService");

    public static object GetThemeServiceInstance()
    {
        var type = GetThemeServiceType()
            ?? throw new Xunit.Sdk.XunitException("Contract missing: SwarmDesk.Services.ThemeService type not found.");

        var instanceProp = type.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
        if (instanceProp?.GetValue(null) is { } singleton)
            return singleton;

        return Activator.CreateInstance(type)
            ?? throw new Xunit.Sdk.XunitException("Failed to obtain ThemeService instance.");
    }

    public static bool GetIsDark()
    {
        var svc = GetThemeServiceInstance();
        var prop = svc.GetType().GetProperty("IsDark", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new Xunit.Sdk.XunitException("Contract missing: ThemeService.IsDark.");
        return (bool)(prop.GetValue(svc) ?? false);
    }

    public static string GetPreferenceName()
    {
        var svc = GetThemeServiceInstance();
        var prop = svc.GetType().GetProperty("Preference", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new Xunit.Sdk.XunitException("Contract missing: ThemeService.Preference.");
        return prop.GetValue(svc)?.ToString() ?? string.Empty;
    }

    public static bool IsSystemDarkTheme()
    {
        var svc = GetThemeServiceInstance();
        var method = svc.GetType().GetMethod("IsSystemDarkTheme", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)
            ?? throw new Xunit.Sdk.XunitException("Contract missing: ThemeService.IsSystemDarkTheme().");
        return (bool)(method.Invoke(svc, null) ?? false);
    }

    public static void ApplyTheme(object preferenceEnumOrName)
    {
        var svc = GetThemeServiceInstance();
        var enumType = GetAppThemePreferenceType()
            ?? throw new Xunit.Sdk.XunitException("Contract missing: SwarmDesk.Models.AppThemePreference.");
        var method = svc.GetType().GetMethod("ApplyTheme", BindingFlags.Public | BindingFlags.Instance, new[] { enumType })
            ?? throw new Xunit.Sdk.XunitException("Contract missing: ThemeService.ApplyTheme(AppThemePreference).");

        object arg = preferenceEnumOrName.GetType() == enumType
            ? preferenceEnumOrName
            : Enum.Parse(enumType, preferenceEnumOrName.ToString()!, ignoreCase: true);

        method.Invoke(svc, new[] { arg });
    }

    public static void ApplyWindowChrome(Window window)
    {
        var svc = GetThemeServiceInstance();
        var method = svc.GetType().GetMethod("ApplyWindowChrome", BindingFlags.Public | BindingFlags.Instance, new[] { typeof(Window) })
            ?? throw new Xunit.Sdk.XunitException("Contract missing: ThemeService.ApplyWindowChrome(Window).");
        method.Invoke(svc, new object[] { window });
    }

    public static EventInfo GetThemeChangedEvent()
    {
        var type = GetThemeServiceType()
            ?? throw new Xunit.Sdk.XunitException("Contract missing: SwarmDesk.Services.ThemeService.");
        return type.GetEvent("ThemeChanged", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new Xunit.Sdk.XunitException("Contract missing: ThemeService.ThemeChanged event.");
    }

    public static Brush? TryResolveBrush(string key, FrameworkElement? scope = null)
    {
        if (scope is not null && scope.TryFindResource(key) is Brush localBrush)
            return localBrush;

        return Application.Current?.TryFindResource(key) as Brush;
    }

    public static SolidColorBrush ResolveRequiredSolidBrush(string key, FrameworkElement? scope = null)
    {
        var brush = TryResolveBrush(key, scope)
            ?? throw new Xunit.Sdk.XunitException($"Semantic resource key '{key}' did not resolve to a Brush.");
        if (brush is not SolidColorBrush scb)
            throw new Xunit.Sdk.XunitException($"Semantic resource key '{key}' resolved to {brush.GetType().Name}, expected SolidColorBrush.");
        return scb;
    }
}
