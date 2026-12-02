using System.IO;

namespace ClipPicker.Shell;

/// <summary>
/// Controls how ClipPicker organizes projected files inside the navigation pane folder.
/// </summary>
public enum ProjectionLayoutMode
{
    /// <summary>
    /// Mode A (Default): Single flat folder sorted newest-first with FolderType=Generic.
    /// </summary>
    Flat = 0,

    /// <summary>
    /// Mode B: Latest clip pinned at root; historical items grouped into subfolders by kind.
    /// </summary>
    CategorizedFolders = 1,

    /// <summary>
    /// Mode C: Single flat folder with FolderType=Pictures so dialogs favor thumbnails and manual Group By.
    /// </summary>
    FlatPicturesTemplate = 2
}

/// <summary>
/// Controls how existing local files (CF_HDROP) are represented in the ClipPicker folder.
/// </summary>
public enum FileProjectionMode
{
    /// <summary>
    /// Uses an NTFS hardlink on the same volume (preserves real extension for file dialog filters) and falls back to .lnk across volumes.
    /// </summary>
    SmartHardlinkOrShortcut = 0,

    /// <summary>
    /// Always creates a Windows shortcut (.lnk) pointing to the original file.
    /// </summary>
    ShortcutOnly = 1,

    /// <summary>
    /// Copies small files (up to MaxCopyBytes) into the cache and falls back to .lnk for larger files.
    /// </summary>
    CopySmallFiles = 2
}

public static class FileNameTemplates
{
    public const string Default = "{index}_{time}_[{type}]_{name}";
    public const string WithDate = "{index}_{datetime}_[{type}]_{name}";
    public const string Minimal = "{index}_{name}";
    public const string DateFirstNoIndex = "{datetime}_{type}_{name}";
}

public sealed record ProjectionLabels(
    string FileWord,
    string FolderWord,
    string ImageWord,
    string TextWord,
    string LatestTag,
    string FilesSubfolder,
    string FoldersSubfolder,
    string ImagesSubfolder,
    string TextSubfolder)
{
    public static ProjectionLabels TraditionalChinese { get; } = new(
        FileWord: "檔案",
        FolderWord: "資料夾",
        ImageWord: "截圖",
        TextWord: "文字",
        LatestTag: "[目前]",
        FilesSubfolder: "歷史複製檔案",
        FoldersSubfolder: "歷史資料夾",
        ImagesSubfolder: "歷史截圖與圖片",
        TextSubfolder: "剪貼簿文字");

    public static ProjectionLabels English { get; } = new(
        FileWord: "File",
        FolderWord: "Folder",
        ImageWord: "Image",
        TextWord: "Text",
        LatestTag: "[Current]",
        FilesSubfolder: "Copied Files",
        FoldersSubfolder: "Copied Folders",
        ImagesSubfolder: "Screenshots & Images",
        TextSubfolder: "Clipboard Text");
}

public sealed record ProjectionOptions
{
    public string RootPath { get; init; } = GetDefaultRootPath();
    public ProjectionLayoutMode LayoutMode { get; init; } = ProjectionLayoutMode.Flat;
    public FileProjectionMode FileMode { get; init; } = FileProjectionMode.SmartHardlinkOrShortcut;
    public int MaxProjectedItems { get; init; } = 40;
    public long MaxCopyBytes { get; init; } = 10 * 1024 * 1024; // 10 MB
    public string FileNameTemplate { get; init; } = FileNameTemplates.Default;
    public string? IconResourcePath { get; init; }
    public string? ManifestPath { get; init; }
    public ProjectionLabels Labels { get; init; } = ProjectionLabels.TraditionalChinese;

    public static string GetDefaultAppDataDir()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "ClipPicker");
    }

    public static string GetDefaultRootPath() => Path.Combine(GetDefaultAppDataDir(), "Root");

    public static string GetDefaultManifestPath() => Path.Combine(GetDefaultAppDataDir(), "manifest.json");
}
