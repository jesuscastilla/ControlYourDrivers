using CommunityToolkit.Mvvm.ComponentModel;
using ControlYourDrivers.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace ControlYourDrivers.App.Services;

public sealed partial class AccentBackdropService : ObservableObject
{
    private readonly UISettings _uiSettings = new();
    private Window? _window;
    private FrameworkElement? _rootElement;

    [ObservableProperty] public partial string CurrentAccentHex { get; set; } = "#0078D4";
    [ObservableProperty] public partial string CurrentAccentLightHex { get; set; } = "#60CDFF";
    [ObservableProperty] public partial string CurrentAccentDarkHex { get; set; } = "#005A9E";
    [ObservableProperty] public partial string BackdropName { get; set; } = "Mica";

    public event EventHandler? AccentChanged;

    public void Attach(Window window, FrameworkElement rootElement, AppThemePreference themePreference)
    {
        _window = window;
        _rootElement = rootElement;

        if (MicaController.IsSupported())
        {
            window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
            BackdropName = "Mica (Windows 11)";
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            window.SystemBackdrop = new DesktopAcrylicBackdrop();
            BackdropName = "Desktop Acrylic (Windows 10)";
        }
        else
        {
            BackdropName = "Solid Fluent";
        }

        ApplyTheme(themePreference);
        ApplyLiveAccentResources();

        _uiSettings.ColorValuesChanged += (_, _) =>
        {
            _window?.DispatcherQueue.TryEnqueue(ApplyLiveAccentResources);
        };
    }

    public void ApplyTheme(AppThemePreference preference)
    {
        if (_rootElement is null) return;

        _rootElement.RequestedTheme = preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        ApplyLiveAccentResources();
    }

    public void ApplyLiveAccentResources()
    {
        var accent = SafeColor(UIColorType.Accent, Color.FromArgb(255, 0, 120, 212));
        var accentLight1 = SafeColor(UIColorType.AccentLight1, Color.FromArgb(255, 76, 194, 255));
        var accentLight2 = SafeColor(UIColorType.AccentLight2, Color.FromArgb(255, 118, 209, 255));
        var accentDark1 = SafeColor(UIColorType.AccentDark1, Color.FromArgb(255, 0, 90, 158));
        var accentDark2 = SafeColor(UIColorType.AccentDark2, Color.FromArgb(255, 0, 69, 120));

        var isDark = _rootElement?.ActualTheme == ElementTheme.Dark ||
                     (_rootElement?.ActualTheme == ElementTheme.Default &&
                      Application.Current.RequestedTheme == ApplicationTheme.Dark);

        CurrentAccentHex = ToHex(accent);
        CurrentAccentLightHex = ToHex(accentLight1);
        CurrentAccentDarkHex = ToHex(accentDark1);

        var res = Application.Current.Resources;

        UpdateSolidBrush(res, "LiveAccentBrush", accent);
        UpdateSolidBrush(res, "LiveAccentLightBrush", accentLight1);
        UpdateSolidBrush(res, "LiveAccentLight2Brush", accentLight2);
        UpdateSolidBrush(res, "LiveAccentDarkBrush", accentDark1);
        UpdateSolidBrush(res, "LiveAccentDark2Brush", accentDark2);
        UpdateSolidBrush(res, "LiveAccentTextBrush", isDark ? accentLight2 : accentDark1);
        UpdateSolidBrush(res, "LiveAccentSubtleBrush", Color.FromArgb(isDark ? (byte)46 : (byte)28, accent.R, accent.G, accent.B));
        UpdateSolidBrush(res, "LiveAccentBadgeBrush", Color.FromArgb(isDark ? (byte)70 : (byte)36, accent.R, accent.G, accent.B));
        UpdateSolidBrush(res, "LiveAccentBorderBrush", Color.FromArgb(isDark ? (byte)135 : (byte)105, accent.R, accent.G, accent.B));

        // Update hero gradient brush in place
        var gradStart = Color.FromArgb(isDark ? (byte)85 : (byte)42, accent.R, accent.G, accent.B);
        var gradEnd = Color.FromArgb(isDark ? (byte)24 : (byte)14, (isDark ? accentDark2 : accentLight2).R, (isDark ? accentDark2 : accentLight2).G, (isDark ? accentDark2 : accentLight2).B);

        if (res.TryGetValue("LiveAccentHeroGradientBrush", out var existing) && existing is LinearGradientBrush lgb && lgb.GradientStops.Count >= 2)
        {
            lgb.GradientStops[0].Color = gradStart;
            lgb.GradientStops[1].Color = gradEnd;
        }
        else
        {
            var newGrad = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            newGrad.GradientStops.Add(new GradientStop { Color = gradStart, Offset = 0 });
            newGrad.GradientStops.Add(new GradientStop { Color = gradEnd, Offset = 1 });
            res["LiveAccentHeroGradientBrush"] = newGrad;
        }

        // Update WinUI 3 TitleBar caption button hover colors if available
        try
        {
            if (_window?.AppWindow?.TitleBar is { } titleBar)
            {
                titleBar.BackgroundColor = Colors.Transparent;
                titleBar.InactiveBackgroundColor = Colors.Transparent;
                titleBar.ButtonBackgroundColor = Colors.Transparent;
                titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
                titleBar.ButtonHoverBackgroundColor = Color.FromArgb(40, accent.R, accent.G, accent.B);
                titleBar.ButtonPressedBackgroundColor = Color.FromArgb(75, accent.R, accent.G, accent.B);
                titleBar.ButtonForegroundColor = isDark ? Colors.White : Colors.Black;
                titleBar.ButtonInactiveForegroundColor = isDark
                    ? Color.FromArgb(160, 255, 255, 255)
                    : Color.FromArgb(160, 0, 0, 0);
            }
        }
        catch { /* Unsupported on older Win10 builds */ }

        AccentChanged?.Invoke(this, EventArgs.Empty);
    }

    private Color SafeColor(UIColorType type, Color fallback)
    {
        try { return _uiSettings.GetColorValue(type); }
        catch { return fallback; }
    }

    private static void UpdateSolidBrush(ResourceDictionary res, string key, Color color)
    {
        if (res.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            res[key] = new SolidColorBrush(color);
        }
    }

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
