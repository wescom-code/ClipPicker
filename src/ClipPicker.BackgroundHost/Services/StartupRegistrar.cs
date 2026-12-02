using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace ClipPicker.BackgroundHost.Services;

/// <summary>
/// Manages HKCU Run entry for launching ClipPicker automatically at Windows sign-in.
/// </summary>
public static class StartupRegistrar
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ClipPicker";

    public static void SetEnabled(bool enabled)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        if (key is null)
        {
            return;
        }

        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        string? exePath = ResolveExecutablePath();
        if (!string.IsNullOrEmpty(exePath))
        {
            key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
        }
    }

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
    }

    private static string? ResolveExecutablePath()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath) &&
            !Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(processPath))
        {
            return processPath;
        }

        string? entryDll = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrEmpty(entryDll))
        {
            string appHostExe = Path.ChangeExtension(entryDll, ".exe");
            if (File.Exists(appHostExe))
            {
                return appHostExe;
            }
        }

        return null;
    }
}
