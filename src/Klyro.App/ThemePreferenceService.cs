using System;
using System.IO;
using System.Text.Json;

namespace Klyro_App;

public enum KlyroThemePreference
{
    System = 0,
    Light = 1,
    Dark = 2
}

/// <summary>
/// Persists the candidate's theme selection (defaulting strictly to <see cref="KlyroThemePreference.System"/>)
/// under LocalApplicationData inside the UI layer without touching Klyro.Core.
/// </summary>
public static class ThemePreferenceService
{
    public const string DefaultFileName = "theme_preference.json";
    private static readonly object SyncLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private sealed class ThemePreferenceRecord
    {
        public string Preference { get; set; } = nameof(KlyroThemePreference.System);
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public static string GetStoragePath()
    {
        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Klyro");
        return Path.Combine(baseDir, DefaultFileName);
    }

    public static KlyroThemePreference? GetCommandLineOverride(string[]? args = null)
    {
        string[] cmdArgs = args ?? Environment.GetCommandLineArgs();
        for (int i = 0; i < cmdArgs.Length; i++)
        {
            string arg = cmdArgs[i];
            if (arg.Equals("--theme", StringComparison.OrdinalIgnoreCase) && i + 1 < cmdArgs.Length)
            {
                if (TryParsePreference(cmdArgs[i + 1], out var parsed))
                {
                    return parsed;
                }
            }
            else if (arg.StartsWith("--theme=", StringComparison.OrdinalIgnoreCase))
            {
                string raw = arg["--theme=".Length..];
                if (TryParsePreference(raw, out var parsed))
                {
                    return parsed;
                }
            }
            else if (arg.Equals("--theme-light", StringComparison.OrdinalIgnoreCase))
            {
                return KlyroThemePreference.Light;
            }
            else if (arg.Equals("--theme-dark", StringComparison.OrdinalIgnoreCase))
            {
                return KlyroThemePreference.Dark;
            }
            else if (arg.Equals("--theme-system", StringComparison.OrdinalIgnoreCase))
            {
                return KlyroThemePreference.System;
            }
        }

        return null;
    }

    public static KlyroThemePreference LoadPreference()
    {
        var cliOverride = GetCommandLineOverride();
        if (cliOverride.HasValue)
        {
            return cliOverride.Value;
        }

        lock (SyncLock)
        {
            try
            {
                string path = GetStoragePath();
                if (!File.Exists(path))
                {
                    return KlyroThemePreference.System;
                }

                string json = File.ReadAllText(path);
                var record = JsonSerializer.Deserialize<ThemePreferenceRecord>(json, JsonOptions);
                if (record != null && TryParsePreference(record.Preference, out var parsed))
                {
                    return parsed;
                }
            }
            catch
            {
                // Always fall back cleanly to System default on first flight or read errors.
            }

            return KlyroThemePreference.System;
        }
    }

    public static void SavePreference(KlyroThemePreference preference)
    {
        lock (SyncLock)
        {
            try
            {
                string path = GetStoragePath();
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var record = new ThemePreferenceRecord
                {
                    Preference = preference.ToString(),
                    UpdatedAtUtc = DateTime.UtcNow
                };

                string tempPath = path + ".tmp";
                string json = JsonSerializer.Serialize(record, JsonOptions);
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, path, overwrite: true);
            }
            catch
            {
                // Persistence must never interrupt UI or exam flow.
            }
        }
    }

    public static void Reset()
    {
        lock (SyncLock)
        {
            try
            {
                string path = GetStoragePath();
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch { }
        }
    }

    private static bool TryParsePreference(string? raw, out KlyroThemePreference preference)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            string normalized = raw.Trim();
            if (normalized.Equals("system", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("default", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                preference = KlyroThemePreference.System;
                return true;
            }
            if (normalized.Equals("light", StringComparison.OrdinalIgnoreCase))
            {
                preference = KlyroThemePreference.Light;
                return true;
            }
            if (normalized.Equals("dark", StringComparison.OrdinalIgnoreCase))
            {
                preference = KlyroThemePreference.Dark;
                return true;
            }
        }

        preference = KlyroThemePreference.System;
        return false;
    }
}
