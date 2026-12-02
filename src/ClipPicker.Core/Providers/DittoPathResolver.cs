using System.Diagnostics;
using System.IO;

namespace ClipPicker.Core.Providers;

/// <summary>
/// Locates the active Ditto Clipboard Manager SQLite database across standard, Store, and portable installs.
/// </summary>
public static class DittoPathResolver
{
    private const string StorePackagePrefix = "60145ScottBrogden.ditto-cp";

    public static string? Resolve(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
        {
            return customPath;
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
        {
            string standardDb = Path.Combine(appData, "Ditto", "Ditto.db");
            if (File.Exists(standardDb))
            {
                return standardDb;
            }
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            string packagesDir = Path.Combine(localAppData, "Packages");
            if (Directory.Exists(packagesDir))
            {
                foreach (string pkgDir in Directory.EnumerateDirectories(packagesDir, $"{StorePackagePrefix}*"))
                {
                    string storeDb = Path.Combine(pkgDir, "LocalCache", "Local", "Ditto_WindowsApp", "Ditto.db");
                    if (File.Exists(storeDb))
                    {
                        return storeDb;
                    }
                }
            }
        }

        return ResolveFromRunningProcess();
    }

    private static string? ResolveFromRunningProcess()
    {
        try
        {
            foreach (Process process in Process.GetProcessesByName("Ditto"))
            {
                try
                {
                    string? exePath = process.MainModule?.FileName;
                    if (string.IsNullOrEmpty(exePath))
                    {
                        continue;
                    }

                    string? exeDir = Path.GetDirectoryName(exePath);
                    if (string.IsNullOrEmpty(exeDir))
                    {
                        continue;
                    }

                    string portableDb = Path.Combine(exeDir, "Ditto.db");
                    if (File.Exists(portableDb))
                    {
                        return portableDb;
                    }
                }
                catch
                {
                    // Ignore elevated or inaccessible process handles.
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch
        {
            // Process enumeration failed; treat as not found.
        }

        return null;
    }
}
