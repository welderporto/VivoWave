using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace VivoWaveInstaller;

/// <summary>
/// Cria atalhos reais .lnk no Windows via COM (IShellLinkW + IPersistFile) e registra o desinstalador no Registro do Usuário.
/// </summary>
public static class ShortcutHelper
{
    private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\VivoWave";

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    public static string GetDefaultInstallDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VivoWave");

    public static string GetLegacyInstallDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VivoWave");

    public static string GetDesktopShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "VivoWave.lnk");

    public static string GetStartMenuFolderPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "VivoWave");

    public static string GetLegacyStartMenuFolderPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "VivoWave");

    public static void CreateShortcut(string shortcutPath, string targetExe, string workingDir, string description, string args = "")
    {
        string? parent = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var link = (IShellLinkW)new ShellLink();
        link.SetPath(targetExe);
        link.SetWorkingDirectory(workingDir);
        link.SetDescription(description);
        link.SetIconLocation(targetExe, 0);
        if (!string.IsNullOrWhiteSpace(args))
            link.SetArguments(args);

        var file = (IPersistFile)link;
        file.Save(shortcutPath, false);
    }

    public static void RegisterUninstallEntry(string installDir, string exePath, string uninstallExePath, long sizeBytes)
    {
        using var key = Registry.LocalMachine.CreateSubKey(UninstallRegPath, writable: true);
        key.SetValue("DisplayName", "VivoWave");
        key.SetValue("DisplayVersion", MainWindow.AppVersion);
        key.SetValue("Publisher", "VivoWave");
        key.SetValue("DisplayIcon", exePath);
        key.SetValue("InstallLocation", installDir);
        key.SetValue("UninstallString", $"\"{uninstallExePath}\" --uninstall");
        key.SetValue("EstimatedSize", (int)Math.Max(1, sizeBytes / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);
        }
        catch { }
    }

    public static string? ReadInstallLocation()
    {
        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(UninstallRegPath);
            string? val = hklm?.GetValue("InstallLocation")?.ToString();
            if (!string.IsNullOrWhiteSpace(val)) return val;

            using var hkcu = Registry.CurrentUser.OpenSubKey(UninstallRegPath);
            return hkcu?.GetValue("InstallLocation")?.ToString();
        }
        catch
        {
            return null;
        }
    }

    public static string? ReadInstalledVersion()
    {
        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(UninstallRegPath);
            string? val = hklm?.GetValue("DisplayVersion")?.ToString();
            if (!string.IsNullOrWhiteSpace(val)) return val;

            using var hkcu = Registry.CurrentUser.OpenSubKey(UninstallRegPath);
            return hkcu?.GetValue("DisplayVersion")?.ToString();
        }
        catch
        {
            return null;
        }
    }

    public static void RemoveLegacyStartMenuShortcuts()
    {
        try
        {
            string legacyDir = GetLegacyStartMenuFolderPath();
            if (Directory.Exists(legacyDir))
            {
                string appLnk = Path.Combine(legacyDir, "VivoWave.lnk");
                string uninstLnk = Path.Combine(legacyDir, "Desinstalar VivoWave.lnk");
                if (File.Exists(appLnk)) File.Delete(appLnk);
                if (File.Exists(uninstLnk)) File.Delete(uninstLnk);
                if (!Directory.EnumerateFileSystemEntries(legacyDir).Any())
                    Directory.Delete(legacyDir);
            }
        }
        catch { }
    }

    public static void RemoveShortcutsAndRegistry()
    {
        string desktop = GetDesktopShortcutPath();
        if (File.Exists(desktop)) File.Delete(desktop);

        foreach (string startMenuDir in new[] { GetStartMenuFolderPath(), GetLegacyStartMenuFolderPath() })
        {
            if (Directory.Exists(startMenuDir))
            {
                string appLnk = Path.Combine(startMenuDir, "VivoWave.lnk");
                string uninstLnk = Path.Combine(startMenuDir, "Desinstalar VivoWave.lnk");
                if (File.Exists(appLnk)) File.Delete(appLnk);
                if (File.Exists(uninstLnk)) File.Delete(uninstLnk);
                if (!Directory.EnumerateFileSystemEntries(startMenuDir).Any())
                    Directory.Delete(startMenuDir);
            }
        }

        Registry.LocalMachine.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);
    }
}
