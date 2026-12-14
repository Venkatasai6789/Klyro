using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Klyro_App;

/// <summary>
/// Centralized provider for Microsoft Edge WebView2 environments and configurations.
/// Ensures consistent options, eliminates environment clashes, and applies modern desktop User-Agents.
/// </summary>
public static class WebViewEnvironmentHelper
{
    public const string ChromeDesktopUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static CoreWebView2Environment? _sharedEnvironment;
    private static readonly SemaphoreSlim _initLock = new(1, 1);

    /// <summary>
    /// Creates standardized options used for all exam and authentication WebView2 instances.
    /// </summary>
    public static CoreWebView2EnvironmentOptions CreateEnvironmentOptions()
    {
        return new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = "--process-per-tab --disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-blink-features=AutomationControlled"
        };
    }

    /// <summary>
    /// Gets or asynchronously creates the shared CoreWebView2Environment for the persistent Exam profile.
    /// Guarantees that LaunchPage (Screen 3 Google Sign-In) and MainPage (ExamWebView) share the identical runtime context.
    /// </summary>
    public static async Task<CoreWebView2Environment> GetOrCreateSharedEnvironmentAsync()
    {
        if (_sharedEnvironment != null)
        {
            return _sharedEnvironment;
        }

        await _initLock.WaitAsync();
        try
        {
            if (_sharedEnvironment != null)
            {
                return _sharedEnvironment;
            }

            var profileDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Klyro", "Profiles", "Exam");
            Directory.CreateDirectory(profileDir);

            var options = CreateEnvironmentOptions();
            _sharedEnvironment = await CoreWebView2Environment.CreateWithOptionsAsync(null, profileDir, options);
            return _sharedEnvironment;
        }
        finally
        {
            _initLock.Release();
        }
    }

    /// <summary>
    /// Configures CoreWebView2Settings with the desktop User-Agent and examination security flags.
    /// </summary>
    public static void ConfigureStandardSettings(CoreWebView2Settings settings, bool allowDevTools = false)
    {
        ArgumentNullException.ThrowIfNull(settings);

        settings.UserAgent = ChromeDesktopUserAgent;
        settings.AreDevToolsEnabled = allowDevTools;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsPinchZoomEnabled = false;
    }

    /// <summary>
    /// Applies Chrome desktop Client Hints (Sec-CH-UA / platform metadata) via CDP
    /// so Google's OAuth 2.0 consent flow treats the embedded auth surface identically to desktop Chrome.
    /// </summary>
    public static async Task ApplyChromeUserAgentOverrideAsync(CoreWebView2? coreWebView2)
    {
        if (coreWebView2 == null)
        {
            return;
        }

        try
        {
            const string cdpPayload = """
                {
                  "userAgent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
                  "acceptLanguage": "en-US,en;q=0.9",
                  "platform": "Win32",
                  "userAgentMetadata": {
                    "brands": [
                      { "brand": "Google Chrome", "version": "131" },
                      { "brand": "Chromium", "version": "131" },
                      { "brand": "Not_A Brand", "version": "24" }
                    ],
                    "fullVersionList": [
                      { "brand": "Google Chrome", "version": "131.0.6778.205" },
                      { "brand": "Chromium", "version": "131.0.6778.205" },
                      { "brand": "Not_A Brand", "version": "24.0.0.0" }
                    ],
                    "fullVersion": "131.0.6778.205",
                    "platform": "Windows",
                    "platformVersion": "15.0.0",
                    "architecture": "x86",
                    "model": "",
                    "mobile": false,
                    "bitness": "64",
                    "wow64": false
                  }
                }
                """;
            await coreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", cdpPayload);
        }
        catch { }
    }

    /// <summary>
    /// Checks whether the shared Exam WebView2 profile currently holds active Google authentication
    /// session cookies (enabling 1-click Google SSO on CodeChef and Google Forms).
    /// </summary>
    public static async Task<bool> HasActiveGoogleWebSessionAsync(CoreWebView2? coreWebView2)
    {
        if (coreWebView2?.CookieManager == null)
        {
            return false;
        }

        try
        {
            var cookies = await coreWebView2.CookieManager.GetCookiesAsync("https://accounts.google.com");
            foreach (var c in cookies)
            {
                if (c.Name is "SID" or "SSID" or "SAPISID" or "HSID" or "__Secure-1PSID" or "__Secure-3PSID")
                {
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    /// <summary>
    /// Clears all cookies from the shared Exam WebView2 profile so switching Google accounts
    /// or signing out never leaks previous student sessions into CodeChef or Google Forms.
    /// </summary>
    public static void ClearAllWebSessionCookies(CoreWebView2? coreWebView2)
    {
        try
        {
            coreWebView2?.CookieManager?.DeleteAllCookies();
        }
        catch { }
    }
}
