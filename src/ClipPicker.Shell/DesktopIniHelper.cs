using System.IO;
using System.Text;

namespace ClipPicker.Shell;

/// <summary>
/// Writes and maintains desktop.ini FolderType templates and icon metadata for Explorer / IFileOpenDialog views.
/// </summary>
public static class DesktopIniHelper
{
    public static void ApplyFolderTemplate(string folderPath, string folderType, string? iconResource = null)
    {
        Directory.CreateDirectory(folderPath);
        string iniPath = Path.Combine(folderPath, "desktop.ini");
        string resolvedIcon = string.IsNullOrWhiteSpace(iconResource)
            ? @"%SystemRoot%\System32\shell32.dll,260"
            : iconResource;

        string content =
            $"""
            [.ShellClassInfo]
            IconResource={resolvedIcon}

            [ViewState]
            Mode=
            Vid=
            FolderType={folderType}
            """;

        if (File.Exists(iniPath))
        {
            string existing = File.ReadAllText(iniPath, Encoding.Unicode);
            if (string.Equals(existing, content, StringComparison.Ordinal))
            {
                EnsureFolderAttributes(folderPath, iniPath);
                return;
            }

            File.SetAttributes(iniPath, FileAttributes.Normal);
        }

        File.WriteAllText(iniPath, content, Encoding.Unicode);
        EnsureFolderAttributes(folderPath, iniPath);
    }

    private static void EnsureFolderAttributes(string folderPath, string iniPath)
    {
        File.SetAttributes(iniPath, FileAttributes.Hidden | FileAttributes.System);

        var dirInfo = new DirectoryInfo(folderPath);
        if ((dirInfo.Attributes & FileAttributes.ReadOnly) == 0)
        {
            dirInfo.Attributes |= FileAttributes.ReadOnly;
        }
    }
}
