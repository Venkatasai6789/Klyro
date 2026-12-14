using System;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Klyro_App;

/// <summary>
/// Coordinates Light, Dark, and System (default) themes across MainWindow, Pages, WebView2, and Windows chrome.
/// </summary>
public static class KlyroThemeManager
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    private static readonly UISettings SystemUiSettings = new();
    private static bool _initialized;
    private static Window? _window;
    private static FrameworkElement? _rootElement;
    private static DispatcherQueue? _dispatcherQueue;
    private static ResourceDictionary? _themeDictionaryHost;

    public static event EventHandler<ElementTheme>? ThemeChanged;

    public static KlyroThemePreference CurrentPreference { get; private set; } = KlyroThemePreference.System;

    public static ElementTheme EffectiveTheme { get; private set; } = ElementTheme.Light;

    public static bool IsDark => EffectiveTheme == ElementTheme.Dark;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        CurrentPreference = ThemePreferenceService.LoadPreference();
        EffectiveTheme = ResolveEffectiveTheme(CurrentPreference);
        SystemUiSettings.ColorValuesChanged += SystemUiSettings_ColorValuesChanged;
    }

    public static void AttachWindow(Window window, FrameworkElement rootElement)
    {
        Initialize();
        _window = window;
        _rootElement = rootElement;
        _dispatcherQueue = window.DispatcherQueue;
        ApplyCurrentThemeToWindow();
    }

    public static void SetPreference(KlyroThemePreference preference, bool persist = true)
    {
        Initialize();
        CurrentPreference = preference;
        if (persist)
        {
            ThemePreferenceService.SavePreference(preference);
        }

        ElementTheme nextEffective = ResolveEffectiveTheme(preference);
        bool changed = nextEffective != EffectiveTheme;
        EffectiveTheme = nextEffective;

        ApplyCurrentThemeToWindow();

        if (changed || persist)
        {
            ThemeChanged?.Invoke(null, EffectiveTheme);
        }
    }

    public static void ApplyToWebView(CoreWebView2? coreWebView2)
    {
        if (coreWebView2?.Profile == null)
        {
            return;
        }

        try
        {
            coreWebView2.Profile.PreferredColorScheme = CurrentPreference switch
            {
                KlyroThemePreference.Light => CoreWebView2PreferredColorScheme.Light,
                KlyroThemePreference.Dark => CoreWebView2PreferredColorScheme.Dark,
                _ => CoreWebView2PreferredColorScheme.Auto
            };
        }
        catch
        {
            // Older WebView2 runtimes or restricted contexts may ignore PreferredColorScheme safely.
        }
    }

    public static Color ResolveColor(string key, Color fallback = default)
    {
        var dict = GetActiveThemeDictionary();
        if (dict != null && dict.TryGetValue(key, out object? val))
        {
            if (val is Color color)
            {
                return color;
            }
            if (val is SolidColorBrush brush)
            {
                return brush.Color;
            }
        }

        if (Application.Current?.Resources != null &&
            Application.Current.Resources.TryGetValue(key, out object? appVal))
        {
            if (appVal is Color appColor)
            {
                return appColor;
            }
            if (appVal is SolidColorBrush appBrush)
            {
                return appBrush.Color;
            }
        }

        return fallback == default ? Colors.Transparent : fallback;
    }

    public static SolidColorBrush ResolveBrush(string key, Color fallback = default)
    {
        return new SolidColorBrush(ResolveColor(key, fallback));
    }

    public static ElementTheme ResolveEffectiveTheme(KlyroThemePreference preference)
    {
        return preference switch
        {
            KlyroThemePreference.Light => ElementTheme.Light,
            KlyroThemePreference.Dark => ElementTheme.Dark,
            _ => IsWindowsDarkModeEnabled() ? ElementTheme.Dark : ElementTheme.Light
        };
    }

    private static bool IsWindowsDarkModeEnabled()
    {
        try
        {
            Color bg = SystemUiSettings.GetColorValue(UIColorType.Background);
            double luminance = (0.299 * bg.R) + (0.587 * bg.G) + (0.114 * bg.B);
            return luminance < 128.0;
        }
        catch
        {
            return false;
        }
    }

    private static void SystemUiSettings_ColorValuesChanged(UISettings sender, object args)
    {
        if (CurrentPreference != KlyroThemePreference.System)
        {
            return;
        }

        var dq = _dispatcherQueue ?? _window?.DispatcherQueue;
        if (dq == null)
        {
            return;
        }

        dq.TryEnqueue(() =>
        {
            if (CurrentPreference != KlyroThemePreference.System)
            {
                return;
            }

            ElementTheme next = ResolveEffectiveTheme(KlyroThemePreference.System);
            if (next != EffectiveTheme)
            {
                EffectiveTheme = next;
                ApplyCurrentThemeToWindow();
                ThemeChanged?.Invoke(null, EffectiveTheme);
            }
        });
    }

    private static void ApplyCurrentThemeToWindow()
    {
        if (_rootElement != null)
        {
            _rootElement.RequestedTheme = EffectiveTheme;
        }

        if (_window != null)
        {
            try
            {
                IntPtr hWnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
                if (hWnd != IntPtr.Zero)
                {
                    int useDark = IsDark ? 1 : 0;
                    _ = DwmSetWindowAttribute(hWnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                }

                if (_window.AppWindow?.TitleBar != null)
                {
                    Color canvasBg = ResolveColor("CanvasBgColor", IsDark ? Color.FromArgb(255, 6, 6, 6) : Color.FromArgb(255, 234, 234, 234));
                    Color ink = ResolveColor("InkPrimaryColor", IsDark ? Color.FromArgb(255, 245, 245, 245) : Color.FromArgb(255, 20, 20, 20));
                    _window.AppWindow.TitleBar.BackgroundColor = canvasBg;
                    _window.AppWindow.TitleBar.ForegroundColor = ink;
                }
            }
            catch { }
        }
    }

    private static ResourceDictionary? GetActiveThemeDictionary()
    {
        if (_themeDictionaryHost == null && Application.Current?.Resources?.MergedDictionaries != null)
        {
            foreach (var merged in Application.Current.Resources.MergedDictionaries)
            {
                if (merged.ThemeDictionaries != null &&
                    merged.ThemeDictionaries.ContainsKey("Light") &&
                    merged.ThemeDictionaries.ContainsKey("Dark"))
                {
                    _themeDictionaryHost = merged;
                    break;
                }
            }
        }

        if (_themeDictionaryHost?.ThemeDictionaries == null)
        {
            return null;
        }

        string themeKey = IsDark ? "Dark" : "Light";
        if (_themeDictionaryHost.ThemeDictionaries.TryGetValue(themeKey, out object? raw) &&
            raw is ResourceDictionary rd)
        {
            return rd;
        }

        return null;
    }
}
