using System.IO;
using Microsoft.Win32;

namespace ClipPicker.Shell;

/// <summary>
/// Manages per-user HKCU registry entries to pin ClipPicker into the File Explorer and IFileOpenDialog navigation pane.
/// </summary>
public static class ShellNavRegistrar
{
    public const string DefaultClsid = "{8F4C7A2B-3D91-4E8A-9B5C-2E1F0D7A6C41}";
    private const string ShellFolderHandlerClsid = "{0E5AAE11-A475-4c5b-AB00-C66DE400274E}";

    private static string ClsidSubKey(string guid) => $@"Software\Classes\CLSID\{guid}";
    private static string NameSpaceSubKey(string guid) => $@"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\{guid}";

    public static bool IsRegistered(string guid = DefaultClsid)
    {
        using RegistryKey? clsidKey = Registry.CurrentUser.OpenSubKey(ClsidSubKey(guid));
        using RegistryKey? nsKey = Registry.CurrentUser.OpenSubKey(NameSpaceSubKey(guid));
        if (clsidKey is null || nsKey is null)
        {
            return false;
        }

        object? pinned = clsidKey.GetValue("System.IsPinnedToNameSpaceTree");
        return pinned is int intVal && intVal == 1;
    }

    public static void Register(
        string targetFolder,
        string displayName = "ClipPicker",
        string? iconPath = null,
        string guid = DefaultClsid)
    {
        Directory.CreateDirectory(targetFolder);
        iconPath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shell32.dll") + ",260";

        using (RegistryKey clsidKey = Registry.CurrentUser.CreateSubKey(ClsidSubKey(guid)))
        {
            clsidKey.SetValue(null, displayName, RegistryValueKind.String);
            clsidKey.SetValue("System.IsPinnedToNameSpaceTree", 1, RegistryValueKind.DWord);
            clsidKey.SetValue("SortOrderIndex", 0x42, RegistryValueKind.DWord);

            using (RegistryKey iconKey = clsidKey.CreateSubKey("DefaultIcon"))
            {
                iconKey.SetValue(null, iconPath, RegistryValueKind.String);
            }

            using (RegistryKey inProcKey = clsidKey.CreateSubKey("InProcServer32"))
            {
                inProcKey.SetValue(null, @"%SystemRoot%\system32\shell32.dll", RegistryValueKind.ExpandString);
                inProcKey.SetValue("ThreadingModel", "Both", RegistryValueKind.String);
            }

            using (RegistryKey instanceKey = clsidKey.CreateSubKey("Instance"))
            {
                instanceKey.SetValue("CLSID", ShellFolderHandlerClsid, RegistryValueKind.String);

                using RegistryKey bagKey = instanceKey.CreateSubKey("InitPropertyBag");
                bagKey.SetValue("Attributes", 0x11, RegistryValueKind.DWord);
                bagKey.SetValue("TargetFolderPath", targetFolder, RegistryValueKind.String);
            }

            using (RegistryKey shellFolderKey = clsidKey.CreateSubKey("ShellFolder"))
            {
                shellFolderKey.SetValue("FolderValueFlags", 0x28, RegistryValueKind.DWord);
                shellFolderKey.SetValue("Attributes", unchecked((int)0xF080004D), RegistryValueKind.DWord);
            }
        }

        using (RegistryKey nsKey = Registry.CurrentUser.CreateSubKey(NameSpaceSubKey(guid)))
        {
            nsKey.SetValue(null, displayName, RegistryValueKind.String);
        }

        NativeShell.NotifyAssociationsChanged();
    }

    public static void Unregister(string guid = DefaultClsid)
    {
        Registry.CurrentUser.DeleteSubKeyTree(NameSpaceSubKey(guid), throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(ClsidSubKey(guid), throwOnMissingSubKey: false);
        NativeShell.NotifyAssociationsChanged();
    }
}
