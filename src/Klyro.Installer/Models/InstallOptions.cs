using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Klyro.Installer.Models;

public enum ShortcutPlacement
{
    DesktopAndStartMenu,
    DesktopOnly,
    StartMenuOnly,
    None
}

public enum InstallationScope
{
    AllUsers,
    CurrentUser
}

public class InstallOptions
{
    public bool TermsAccepted { get; set; } = false;
    public InstallationScope Scope { get; set; } = InstallationScope.AllUsers;
    public string InstallDirectory { get; set; } = @"C:\Klyro";
    public ShortcutPlacement ShortcutChoice { get; set; } = ShortcutPlacement.DesktopAndStartMenu;
    public bool UnblockFiles { get; set; } = true;
    public bool GrantUserPermissions { get; set; } = true;
    public bool LaunchAfterInstall { get; set; } = true;
    public bool IsSilent { get; set; } = false;
    public bool IsAdministrator { get; set; } = false;

    public static string GetDefaultDirectory(InstallationScope scope)
    {
        return scope switch
        {
            InstallationScope.AllUsers => @"C:\Klyro",
            InstallationScope.CurrentUser => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                "Klyro"),
            _ => @"C:\Klyro"
        };
    }

    public static string GetAppVersionString()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoAttr))
            {
                int plusIdx = infoAttr.IndexOf('+');
                return plusIdx > 0 ? infoAttr[..plusIdx] : infoAttr;
            }

            var v = asm.GetName().Version;
            if (v != null)
            {
                return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
            }
        }
        catch { }

        return "2.1.0";
    }

    public static string GetArchitectureLabel()
    {
        return RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "ARM64",
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            _ => "x64"
        };
    }
}
