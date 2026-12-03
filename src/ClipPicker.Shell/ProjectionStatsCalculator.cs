using System.IO;
using ClipPicker.Core.Models;

namespace ClipPicker.Shell;

public sealed record ProjectionStats(
    int TotalItems,
    int FileCount,
    int FolderCount,
    int ImageCount,
    int TextCount,
    long ApparentBytes,
    long HardlinkSavedBytes,
    long RealDiskBytes)
{
    public static ProjectionStats Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Computes actual disk usage vs. NTFS hardlink-shared bytes in the ClipPicker Root folder.
/// </summary>
public static class ProjectionStatsCalculator
{
    public static ProjectionStats Calculate(string rootPath, IReadOnlyList<VirtualClipboardItem>? activeItems = null)
    {
        long apparentBytes = 0;
        long hardlinkSavedBytes = 0;
        long realDiskBytes = 0;
        int diskFileCount = 0;

        if (Directory.Exists(rootPath))
        {
            foreach (string file in Directory.EnumerateFiles(rootPath, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(file);
                if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, ".clippicker-manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    long len = new FileInfo(file).Length;
                    apparentBytes += len;
                    diskFileCount++;

                    if (NativeShell.GetNtfsLinkCount(file) > 1)
                    {
                        hardlinkSavedBytes += len;
                    }
                    else
                    {
                        realDiskBytes += len;
                    }
                }
                catch
                {
                    // Ignore transient file access errors during enumeration.
                }
            }
        }

        if (activeItems is null)
        {
            return new ProjectionStats(
                TotalItems: diskFileCount,
                FileCount: diskFileCount,
                FolderCount: 0,
                ImageCount: 0,
                TextCount: 0,
                ApparentBytes: apparentBytes,
                HardlinkSavedBytes: hardlinkSavedBytes,
                RealDiskBytes: realDiskBytes);
        }

        var (fileCount, folderCount, imageCount, textCount) = CountByKind(activeItems);

        return new ProjectionStats(
            TotalItems: activeItems.Count,
            FileCount: fileCount,
            FolderCount: folderCount,
            ImageCount: imageCount,
            TextCount: textCount,
            ApparentBytes: apparentBytes,
            HardlinkSavedBytes: hardlinkSavedBytes,
            RealDiskBytes: realDiskBytes);
    }

    /// <summary>
    /// Updates item counts from active items in memory while preserving previous byte statistics (zero disk I/O).
    /// </summary>
    public static ProjectionStats WithItemCounts(
        IReadOnlyList<VirtualClipboardItem> activeItems,
        ProjectionStats previousStats)
    {
        var (fileCount, folderCount, imageCount, textCount) = CountByKind(activeItems);
        return new ProjectionStats(
            TotalItems: activeItems.Count,
            FileCount: fileCount,
            FolderCount: folderCount,
            ImageCount: imageCount,
            TextCount: textCount,
            ApparentBytes: previousStats.ApparentBytes,
            HardlinkSavedBytes: previousStats.HardlinkSavedBytes,
            RealDiskBytes: previousStats.RealDiskBytes);
    }

    private static (int FileCount, int FolderCount, int ImageCount, int TextCount) CountByKind(
        IReadOnlyList<VirtualClipboardItem> activeItems)
    {
        int fileCount = 0, folderCount = 0, imageCount = 0, textCount = 0;
        foreach (VirtualClipboardItem item in activeItems)
        {
            switch (item.Kind)
            {
                case ClipboardItemKind.File:
                    fileCount++;
                    break;
                case ClipboardItemKind.Folder:
                    folderCount++;
                    break;
                case ClipboardItemKind.Image:
                    imageCount++;
                    break;
                case ClipboardItemKind.Text:
                    textCount++;
                    break;
            }
        }

        return (fileCount, folderCount, imageCount, textCount);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024)
        {
            return $"{kb:0.#} KB";
        }

        double mb = kb / 1024.0;
        if (mb < 1024)
        {
            return $"{mb:0.#} MB";
        }

        double gb = mb / 1024.0;
        return $"{gb:0.##} GB";
    }
}
