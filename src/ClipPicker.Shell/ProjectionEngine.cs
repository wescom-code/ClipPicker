using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClipPicker.Core.Models;

namespace ClipPicker.Shell;

/// <summary>
/// Synchronizes unified VirtualClipboardItem entries into the local ClipPicker folder.
/// </summary>
public sealed partial class ProjectionEngine
{
    public const string FilesSubfolderName = "歷史複製檔案";
    public const string FoldersSubfolderName = "歷史資料夾";
    public const string ImagesSubfolderName = "歷史截圖與圖片";
    public const string TextSubfolderName = "剪貼簿文字";

    private static readonly string[] CategorySubfolders =
    [
        FilesSubfolderName,
        FoldersSubfolderName,
        ImagesSubfolderName,
        TextSubfolderName,
        ProjectionLabels.English.FilesSubfolder,
        ProjectionLabels.English.FoldersSubfolder,
        ProjectionLabels.English.ImagesSubfolder,
        ProjectionLabels.English.TextSubfolder
    ];

    private const string LegacyManifestFileName = ".clippicker-manifest.json";

    private readonly object _syncLock = new();
    private readonly Dictionary<string, DateTimeOffset> _suppressedDeletes = new(StringComparer.OrdinalIgnoreCase);

    public int LastMaterializedCount { get; private set; }
    public int LastRenamedCount { get; private set; }

    public static string ComputeIgnoreKey(VirtualClipboardItem item)
    {
        if (item.Kind is ClipboardItemKind.File or ClipboardItemKind.Folder &&
            !string.IsNullOrWhiteSpace(item.SourceFilePath))
        {
            string normalized = Path.GetFullPath(item.SourceFilePath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return $"path:{normalized}";
        }

        if (item.BinaryPayload is { Length: > 0 })
        {
            string hash = Convert.ToHexString(SHA256.HashData(item.BinaryPayload));
            return $"{item.Kind.ToString().ToLowerInvariant()}:{hash}";
        }

        return $"id:{item.Id}";
    }

    public static string ResolveManifestPath(string rootPath, string? explicitManifestPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitManifestPath))
        {
            return explicitManifestPath;
        }

        string normalizedRoot = Path.GetFullPath(rootPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string defaultRoot = Path.GetFullPath(ProjectionOptions.GetDefaultRootPath())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(normalizedRoot, defaultRoot, StringComparison.OrdinalIgnoreCase))
        {
            return ProjectionOptions.GetDefaultManifestPath();
        }

        string? parentDir = Path.GetDirectoryName(normalizedRoot);
        return Path.Combine(string.IsNullOrEmpty(parentDir) ? normalizedRoot : parentDir, "clippicker-manifest.json");
    }

    /// <summary>
    /// Returns true if the given file path resides inside the projection root directory (prevents recursive self-copy loops).
    /// </summary>
    public static bool IsPathInsideRoot(string? filePath, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }

        try
        {
            string fullFile = Path.GetFullPath(filePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(fullFile, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return fullFile.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static string FormatProjectedFileName(
        VirtualClipboardItem item,
        int index,
        int indexDigits,
        string? template,
        bool appendLnkExtension,
        bool? isLatestBatch = null,
        ProjectionLabels? labels = null)
    {
        ProjectionLabels activeLabels = labels ?? ProjectionLabels.TraditionalChinese;
        string safeRawName = SanitizeFileName(item.DisplayName);
        string stem = item.Kind == ClipboardItemKind.Folder
            ? safeRawName
            : Path.GetFileNameWithoutExtension(safeRawName);
        string ext = item.Kind == ClipboardItemKind.Folder
            ? string.Empty
            : Path.GetExtension(safeRawName);
        if (string.IsNullOrEmpty(stem))
        {
            stem = safeRawName;
            ext = string.Empty;
        }

        string activeTemplate = string.IsNullOrWhiteSpace(template)
            ? FileNameTemplates.Default
            : template.Trim();

        bool isLatest = isLatestBatch ?? (index == 0);
        DateTime localTime = item.Timestamp.LocalDateTime;
        string defaultIndexStr = index.ToString().PadLeft(indexDigits, '0');
        string latestStr = isLatest ? activeLabels.LatestTag : string.Empty;
        string typeStr = GetKindWord(item.Kind, activeLabels);
        string bracketedTypeStr = $"[{typeStr}]";

        string rendered = IndexTokenRegex().Replace(activeTemplate, match =>
        {
            int digits = indexDigits;
            if (match.Groups[1].Success && int.TryParse(match.Groups[1].Value, out int customDigits))
            {
                digits = Math.Clamp(customDigits, 1, 8);
            }

            return index.ToString().PadLeft(digits, '0');
        });

        rendered = rendered
            .Replace("{latest}", latestStr, StringComparison.OrdinalIgnoreCase)
            .Replace("{tag}", bracketedTypeStr, StringComparison.OrdinalIgnoreCase)
            .Replace("{type}", typeStr, StringComparison.OrdinalIgnoreCase)
            .Replace("{datetime}", localTime.ToString("yyMMdd-HHmmss"), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", localTime.ToString("yyMMdd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", localTime.ToString("HHmmss"), StringComparison.OrdinalIgnoreCase)
            .Replace("{name}", stem, StringComparison.OrdinalIgnoreCase);

        // Collapse duplicate underscores/dashes caused by empty tokens like {latest} on non-zero indices.
        rendered = DuplicateUnderscoresRegex().Replace(rendered, "_").Trim('_', '-', ' ');
        rendered = SanitizeFileName(rendered);
        if (string.IsNullOrWhiteSpace(rendered))
        {
            rendered = $"{defaultIndexStr}_{stem}";
        }

        string fullFileName = rendered + ext;
        if (appendLnkExtension && !fullFileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            fullFileName += ".lnk";
        }

        return TruncatePreservingExtension(fullFileName, 140);
    }

    public ProjectionResult Sync(IReadOnlyList<VirtualClipboardItem> items, ProjectionOptions options)
    {
        lock (_syncLock)
        {
            Directory.CreateDirectory(options.RootPath);

            string folderType = options.LayoutMode == ProjectionLayoutMode.FlatPicturesTemplate
                ? "Pictures"
                : "Generic";
            DesktopIniHelper.ApplyFolderTemplate(options.RootPath, folderType, options.IconResourcePath);

            var allValidItems = items
                .Where(item => item.Kind is not (ClipboardItemKind.File or ClipboardItemKind.Folder) ||
                               !IsPathInsideRoot(item.SourceFilePath, options.RootPath))
                .ToList();

            int latestBatchCount = CountLatestBatchItems(allValidItems);
            int effectiveLimit = Math.Max(latestBatchCount, Math.Max(0, options.MaxProjectedItems));
            var filteredItems = allValidItems.Take(effectiveLimit).ToList();

            var desiredEntries = BuildDesiredEntries(filteredItems, latestBatchCount, options);
            string manifestPath = ResolveManifestPath(options.RootPath, options.ManifestPath);
            RemoveLegacyManifestInRoot(options.RootPath);

            var previousManifest = LoadManifest(manifestPath);

            bool changed = ApplyEntries(options, desiredEntries, previousManifest);
            if (changed || !File.Exists(manifestPath))
            {
                SaveManifest(manifestPath, desiredEntries);
                if (changed)
                {
                    NativeShell.NotifyDirectoryUpdated(options.RootPath);
                }
            }

            return new ProjectionResult(
                desiredEntries.Count,
                changed,
                desiredEntries.Select(e => e.Item).ToList());
        }
    }

    public void ClearAll(string rootPath, string? explicitManifestPath = null)
    {
        lock (_syncLock)
        {
            if (!Directory.Exists(rootPath))
            {
                return;
            }

            foreach (string file in EnumerateProjectedFiles(rootPath))
            {
                string rel = Path.GetRelativePath(rootPath, file);
                MarkSuppressedDelete(rel);
                SafeDeleteFile(file);
            }

            foreach (string subfolder in CategorySubfolders)
            {
                string subPath = Path.Combine(rootPath, subfolder);
                if (Directory.Exists(subPath) && !Directory.EnumerateFileSystemEntries(subPath).Any())
                {
                    Directory.Delete(subPath, recursive: false);
                }
            }

            RemoveLegacyManifestInRoot(rootPath);
            string manifestPath = ResolveManifestPath(rootPath, explicitManifestPath);
            SafeDeleteFile(manifestPath);
            NativeShell.NotifyDirectoryUpdated(rootPath);
        }
    }

    public bool TryConsumeUserDeletedEntry(
        string fullDeletedPath,
        string rootPath,
        out ManifestEntry? deletedEntry,
        string? explicitManifestPath = null)
    {
        deletedEntry = null;
        if (string.IsNullOrWhiteSpace(fullDeletedPath) || !IsPathInsideRoot(fullDeletedPath, rootPath))
        {
            return false;
        }

        lock (_syncLock)
        {
            PruneSuppressedDeletes();

            string rel = Path.GetRelativePath(rootPath, fullDeletedPath);
            if (string.Equals(rel, "desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rel, LegacyManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (File.Exists(fullDeletedPath))
            {
                return false;
            }

            if (_suppressedDeletes.Remove(rel))
            {
                return false;
            }

            string manifestPath = ResolveManifestPath(rootPath, explicitManifestPath);
            var manifest = LoadManifest(manifestPath);
            if (!manifest.TryGetValue(rel, out ManifestEntry? entry))
            {
                return false;
            }

            manifest.Remove(rel);
            SaveManifestDictionary(manifestPath, manifest);
            deletedEntry = entry;
            return true;
        }
    }

    private static int CountLatestBatchItems(List<VirtualClipboardItem> items)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        string? latestBatchId = items[0].BatchId;
        if (string.IsNullOrEmpty(latestBatchId))
        {
            return 1;
        }

        int count = 0;
        while (count < items.Count && string.Equals(items[count].BatchId, latestBatchId, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static List<ProjectedEntry> BuildDesiredEntries(
        List<VirtualClipboardItem> items,
        int latestBatchCount,
        ProjectionOptions options)
    {
        var entries = new List<ProjectedEntry>();
        var usedRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (options.LayoutMode == ProjectionLayoutMode.CategorizedFolders)
        {
            BuildCategorizedEntries(items, latestBatchCount, options, entries, usedRelativePaths);
        }
        else
        {
            BuildFlatEntries(items, latestBatchCount, options, entries, usedRelativePaths);
        }

        return entries;
    }

    private static void BuildFlatEntries(
        List<VirtualClipboardItem> items,
        int latestBatchCount,
        ProjectionOptions options,
        List<ProjectedEntry> entries,
        HashSet<string> usedRelativePaths)
    {
        int digits = Math.Max(2, items.Count.ToString().Length);

        for (int i = 0; i < items.Count; i++)
        {
            VirtualClipboardItem item = items[i];
            bool isLatestBatch = i < latestBatchCount;
            string strategy = ResolveStrategy(item, options);
            bool appendLnk = strategy == "shortcut";

            string baseFileName = FormatProjectedFileName(item, i, digits, options.FileNameTemplate, appendLnk, isLatestBatch, options.Labels);
            string uniqueRelPath = EnsureUniquePath(baseFileName, usedRelativePaths);

            entries.Add(CreateEntry(uniqueRelPath, item, strategy));
        }
    }

    private static void BuildCategorizedEntries(
        List<VirtualClipboardItem> items,
        int latestBatchCount,
        ProjectionOptions options,
        List<ProjectedEntry> entries,
        HashSet<string> usedRelativePaths)
    {
        if (items.Count == 0)
        {
            return;
        }

        int rootDigits = Math.Max(2, latestBatchCount.ToString().Length);
        for (int i = 0; i < latestBatchCount; i++)
        {
            VirtualClipboardItem latest = items[i];
            string latestStrategy = ResolveStrategy(latest, options);
            string latestName = EnsureUniquePath(
                FormatProjectedFileName(
                    latest,
                    i,
                    rootDigits,
                    options.FileNameTemplate,
                    latestStrategy == "shortcut",
                    isLatestBatch: true,
                    labels: options.Labels),
                usedRelativePaths);
            entries.Add(CreateEntry(latestName, latest, latestStrategy));
        }

        ProjectionLabels labels = options.Labels;
        int fileIdx = 1, folderIdx = 1, imgIdx = 1, txtIdx = 1;
        for (int i = latestBatchCount; i < items.Count; i++)
        {
            VirtualClipboardItem item = items[i];
            (string folder, int seq) = item.Kind switch
            {
                ClipboardItemKind.File => (labels.FilesSubfolder, fileIdx++),
                ClipboardItemKind.Folder => (labels.FoldersSubfolder, folderIdx++),
                ClipboardItemKind.Image => (labels.ImagesSubfolder, imgIdx++),
                _ => (labels.TextSubfolder, txtIdx++)
            };

            string strategy = ResolveStrategy(item, options);
            bool appendLnk = strategy == "shortcut";
            string fileName = FormatProjectedFileName(item, seq, 2, options.FileNameTemplate, appendLnk, isLatestBatch: false, labels: labels);
            string relPath = EnsureUniquePath(Path.Combine(folder, fileName), usedRelativePaths);
            entries.Add(CreateEntry(relPath, item, strategy));
        }
    }

    private static ProjectedEntry CreateEntry(string relativePath, VirtualClipboardItem item, string strategy)
    {
        string signature = $"{item.Id}|{strategy}|{item.SizeBytes}|{item.SourceFilePath}";
        return new ProjectedEntry(relativePath, signature, item, strategy);
    }

    private static string ResolveStrategy(VirtualClipboardItem item, ProjectionOptions options) =>
        item.Kind switch
        {
            ClipboardItemKind.File => ResolveFileStrategy(item, options),
            ClipboardItemKind.Folder => "shortcut",
            _ => "binary"
        };

    private static string ResolveFileStrategy(VirtualClipboardItem item, ProjectionOptions options)
    {
        string? source = item.SourceFilePath;
        if (string.IsNullOrEmpty(source) || Directory.Exists(source))
        {
            return "shortcut";
        }

        try
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            {
                return "shortcut";
            }
        }
        catch
        {
            return "shortcut";
        }

        return options.FileMode switch
        {
            FileProjectionMode.ShortcutOnly => "shortcut",
            FileProjectionMode.CopySmallFiles when item.SizeBytes > 0 && item.SizeBytes <= options.MaxCopyBytes => "copy",
            FileProjectionMode.CopySmallFiles => "shortcut",
            FileProjectionMode.SmartHardlinkOrShortcut when IsSameVolume(source, options.RootPath) => "hardlink",
            _ => "shortcut"
        };
    }

    private static bool IsSameVolume(string pathA, string pathB)
    {
        string? rootA = Path.GetPathRoot(Path.GetFullPath(pathA));
        string? rootB = Path.GetPathRoot(Path.GetFullPath(pathB));
        return !string.IsNullOrEmpty(rootA) && string.Equals(rootA, rootB, StringComparison.OrdinalIgnoreCase);
    }

    private bool ApplyEntries(
        ProjectionOptions options,
        List<ProjectedEntry> desired,
        Dictionary<string, ManifestEntry> previousManifest)
    {
        bool changed = false;
        int materializedCount = 0;
        int renamedCount = 0;

        var exactMatchRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unmatchedDesired = new List<ProjectedEntry>();
        var neededSignatureCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (ProjectedEntry entry in desired)
        {
            string destPath = Path.Combine(options.RootPath, entry.RelativePath);
            if (File.Exists(destPath) &&
                previousManifest.TryGetValue(entry.RelativePath, out ManifestEntry? oldEntry) &&
                string.Equals(oldEntry.Signature, entry.Signature, StringComparison.Ordinal))
            {
                exactMatchRels.Add(entry.RelativePath);
            }
            else
            {
                unmatchedDesired.Add(entry);
                neededSignatureCounts[entry.Signature] = neededSignatureCounts.GetValueOrDefault(entry.Signature) + 1;
            }
        }

        var reusableBySignature = new Dictionary<string, Queue<(string RelPath, string FullPath)>>(StringComparer.Ordinal);

        foreach (string existingFullPath in EnumerateProjectedFiles(options.RootPath))
        {
            string rel = Path.GetRelativePath(options.RootPath, existingFullPath);
            if (exactMatchRels.Contains(rel))
            {
                continue;
            }

            if (previousManifest.TryGetValue(rel, out ManifestEntry? oldEntry) &&
                neededSignatureCounts.TryGetValue(oldEntry.Signature, out int remaining) &&
                remaining > 0)
            {
                neededSignatureCounts[oldEntry.Signature] = remaining - 1;
                if (!reusableBySignature.TryGetValue(oldEntry.Signature, out var queue))
                {
                    queue = new Queue<(string, string)>();
                    reusableBySignature[oldEntry.Signature] = queue;
                }

                queue.Enqueue((rel, existingFullPath));
            }
            else
            {
                MarkSuppressedDelete(rel);
                SafeDeleteFile(existingFullPath);
                changed = true;
            }
        }

        // Pair reusable existing files with desired entries that have a new RelativePath.
        var movePlan = new List<(string OldRel, string OldFullPath, ProjectedEntry Entry, string DestPath)>();
        var entriesToMaterialize = new List<ProjectedEntry>();

        foreach (ProjectedEntry entry in unmatchedDesired)
        {
            string destPath = Path.Combine(options.RootPath, entry.RelativePath);
            if (reusableBySignature.TryGetValue(entry.Signature, out var queue) && queue.Count > 0)
            {
                (string oldRel, string oldFull) = queue.Dequeue();
                movePlan.Add((oldRel, oldFull, entry, destPath));
            }
            else
            {
                entriesToMaterialize.Add(entry);
            }
        }

        // Execute renames in reverse order so shifting indices down (e.g. 00->01, 01->02) moves directly without temp staging.
        var deferredToStage = new List<(string StagePath, ProjectedEntry Entry, string DestPath)>();
        for (int i = movePlan.Count - 1; i >= 0; i--)
        {
            var (oldRel, oldFullPath, entry, destPath) = movePlan[i];
            if (!File.Exists(oldFullPath))
            {
                entriesToMaterialize.Add(entry);
                continue;
            }

            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            if (!File.Exists(destPath))
            {
                if (TryMoveProjectedFile(oldRel, oldFullPath, destPath))
                {
                    renamedCount++;
                    changed = true;
                }
                else
                {
                    entriesToMaterialize.Add(entry);
                }
            }
            else
            {
                // Destination is occupied by another pending move (cycle/swap): stage to a temp path first.
                string stagePath = Path.Combine(options.RootPath, $".clippicker_stage_{Guid.NewGuid():N}");
                if (TryMoveProjectedFile(oldRel, oldFullPath, stagePath))
                {
                    deferredToStage.Add((stagePath, entry, destPath));
                    changed = true;
                }
                else
                {
                    entriesToMaterialize.Add(entry);
                }
            }
        }

        foreach (var (stagePath, entry, destPath) in deferredToStage)
        {
            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            if (TryMoveProjectedFile(Path.GetFileName(stagePath), stagePath, destPath))
            {
                renamedCount++;
            }
            else
            {
                SafeDeleteFile(stagePath);
                entriesToMaterialize.Add(entry);
            }
        }

        foreach (ProjectedEntry entry in entriesToMaterialize)
        {
            string destPath = Path.Combine(options.RootPath, entry.RelativePath);
            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            MaterializeEntry(entry, destPath);
            materializedCount++;
            changed = true;
        }

        foreach (string subfolder in CategorySubfolders)
        {
            string subPath = Path.Combine(options.RootPath, subfolder);
            if (Directory.Exists(subPath) && !Directory.EnumerateFileSystemEntries(subPath).Any())
            {
                Directory.Delete(subPath, recursive: false);
                changed = true;
            }
        }

        LastMaterializedCount = materializedCount;
        LastRenamedCount = renamedCount;
        return changed;
    }

    private bool TryMoveProjectedFile(string oldRelPath, string sourcePath, string destPath)
    {
        try
        {
            MarkSuppressedDelete(oldRelPath);
            File.Move(sourcePath, destPath, overwrite: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void MaterializeEntry(ProjectedEntry entry, string destPath)
    {
        VirtualClipboardItem item = entry.Item;
        if (item.Kind is ClipboardItemKind.File or ClipboardItemKind.Folder && !string.IsNullOrEmpty(item.SourceFilePath))
        {
            if (entry.Strategy == "hardlink")
            {
                if (NativeShell.CreateHardLinkW(destPath, item.SourceFilePath, nint.Zero))
                {
                    // Never modify timestamps on hardlinks because that mutates the original file.
                    return;
                }

                string lnkPath = destPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? destPath
                    : destPath + ".lnk";
                NativeShell.CreateShortcut(lnkPath, item.SourceFilePath);
                TryApplyTimestamp(lnkPath, item.Timestamp);
                return;
            }

            if (entry.Strategy == "copy" && File.Exists(item.SourceFilePath))
            {
                File.Copy(item.SourceFilePath, destPath, overwrite: true);
                return;
            }

            NativeShell.CreateShortcut(destPath, item.SourceFilePath);
            TryApplyTimestamp(destPath, item.Timestamp);
            return;
        }

        if (item.BinaryPayload is not null)
        {
            File.WriteAllBytes(destPath, item.BinaryPayload);
            TryApplyTimestamp(destPath, item.Timestamp);
        }
    }

    private static void TryApplyTimestamp(string path, DateTimeOffset timestamp)
    {
        if (timestamp <= DateTimeOffset.MinValue.AddDays(1))
        {
            return;
        }

        try
        {
            File.SetLastWriteTime(path, timestamp.LocalDateTime);
        }
        catch
        {
            // Timestamp alignment is best-effort only.
        }
    }

    private static IEnumerable<string> EnumerateProjectedFiles(string rootPath)
    {
        if (!Directory.Exists(rootPath))
        {
            yield break;
        }

        foreach (string file in Directory.EnumerateFiles(rootPath, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, LegacyManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return file;
        }
    }

    private void MarkSuppressedDelete(string relativePath)
    {
        PruneSuppressedDeletes();
        _suppressedDeletes[relativePath] = DateTimeOffset.UtcNow;
    }

    private void PruneSuppressedDeletes()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddSeconds(-5);
        foreach (string key in _suppressedDeletes.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
        {
            _suppressedDeletes.Remove(key);
        }
    }

    private void RemoveLegacyManifestInRoot(string rootPath)
    {
        string legacyPath = Path.Combine(rootPath, LegacyManifestFileName);
        if (File.Exists(legacyPath))
        {
            MarkSuppressedDelete(LegacyManifestFileName);
            SafeDeleteFile(legacyPath);
        }
    }

    private static Dictionary<string, ManifestEntry> LoadManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            string json = File.ReadAllText(manifestPath);
            var data = JsonSerializer.Deserialize<Dictionary<string, ManifestEntry>>(json);
            return data is not null
                ? new Dictionary<string, ManifestEntry>(data, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveManifest(string manifestPath, List<ProjectedEntry> entries)
    {
        var dict = entries.ToDictionary(
            e => e.RelativePath,
            e => new ManifestEntry(e.Signature, ComputeIgnoreKey(e.Item), e.Item.DisplayName, e.Item.Kind),
            StringComparer.OrdinalIgnoreCase);
        SaveManifestDictionary(manifestPath, dict);
    }

    private static void SaveManifestDictionary(string manifestPath, Dictionary<string, ManifestEntry> dict)
    {
        string? dir = Path.GetDirectoryName(manifestPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(manifestPath, JsonSerializer.Serialize(dict), Encoding.UTF8);
    }

    private static string GetKindWord(ClipboardItemKind kind, ProjectionLabels labels) => kind switch
    {
        ClipboardItemKind.File => labels.FileWord,
        ClipboardItemKind.Folder => labels.FolderWord,
        ClipboardItemKind.Image => labels.ImageWord,
        _ => labels.TextWord
    };

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        string cleaned = new string(chars).Trim();
        return string.IsNullOrEmpty(cleaned) ? "clip_item" : cleaned;
    }

    private static string TruncatePreservingExtension(string fileName, int maxLength)
    {
        if (fileName.Length <= maxLength)
        {
            return fileName;
        }

        string ext = Path.GetExtension(fileName);
        string stem = Path.GetFileNameWithoutExtension(fileName);
        int keepStem = Math.Max(8, maxLength - ext.Length);
        return stem[..Math.Min(stem.Length, keepStem)] + ext;
    }

    private static string EnsureUniquePath(string relativePath, HashSet<string> usedPaths)
    {
        if (usedPaths.Add(relativePath))
        {
            return relativePath;
        }

        string? dir = Path.GetDirectoryName(relativePath);
        string stem = Path.GetFileNameWithoutExtension(relativePath);
        string ext = Path.GetExtension(relativePath);

        for (int n = 2; ; n++)
        {
            string candidateName = $"{stem}_{n}{ext}";
            string candidate = string.IsNullOrEmpty(dir) ? candidateName : Path.Combine(dir, candidateName);
            if (usedPaths.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static void SafeDeleteFile(string path)
    {
        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch
        {
            // File may be temporarily open in a host dialog; next sync will clean it up.
        }
    }

    [GeneratedRegex(@"\{index(?::(\d+))?\}", RegexOptions.IgnoreCase)]
    private static partial Regex IndexTokenRegex();

    [GeneratedRegex(@"_{2,}")]
    private static partial Regex DuplicateUnderscoresRegex();

    private sealed record ProjectedEntry(string RelativePath, string Signature, VirtualClipboardItem Item, string Strategy);
}

public sealed record ManifestEntry(string Signature, string IgnoreKey, string DisplayName, ClipboardItemKind Kind);

public sealed record ProjectionResult(
    int ItemCount,
    bool Changed,
    IReadOnlyList<VirtualClipboardItem>? ProjectedItems = null);
