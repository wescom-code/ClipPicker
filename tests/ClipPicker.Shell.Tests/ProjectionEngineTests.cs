using System.IO;
using System.Text;
using ClipPicker.Core.Models;
using ClipPicker.Shell;

namespace ClipPicker.Shell.Tests;

public sealed class ProjectionEngineTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _sourceDir;
    private readonly string _projRoot;

    public ProjectionEngineTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ClipPickerShellTests_{Guid.NewGuid():N}");
        _sourceDir = Path.Combine(_tempRoot, "Source");
        _projRoot = Path.Combine(_tempRoot, "Root");
        Directory.CreateDirectory(_sourceDir);
        Directory.CreateDirectory(_projRoot);
    }

    [Fact]
    public void Sync_FlatMode_ProjectsAllItemsAtRootWithGenericTemplate()
    {
        string sourceFile = CreateSourceFile("report.pdf", "pdf-bytes");
        var items = new List<VirtualClipboardItem>
        {
            new("id-1", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "report.pdf", sourceFile, SizeBytes: 9),
            new("id-2", ClipboardItemKind.Image, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-2), "shot.png", BinaryPayload: [1, 2, 3], SizeBytes: 3)
        };

        var engine = new ProjectionEngine();
        ProjectionResult result = engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.Flat,
            FileMode = FileProjectionMode.SmartHardlinkOrShortcut
        });

        Assert.True(result.Changed);
        Assert.Equal(2, result.ItemCount);

        string[] files = Directory.GetFiles(_projRoot)
            .Select(Path.GetFileName)
            .Where(n => n is not "desktop.ini" and not ".clippicker-manifest.json")
            .OrderBy(n => n)
            .ToArray()!;

        Assert.Equal(2, files.Length);
        Assert.StartsWith("00_", files[0]);
        Assert.Contains("[檔案]_report.pdf", files[0]);
        Assert.Contains("[截圖]_shot.png", files[1]);

        string ini = File.ReadAllText(Path.Combine(_projRoot, "desktop.ini"), Encoding.Unicode);
        Assert.Contains("FolderType=Generic", ini);
    }

    [Fact]
    public void Sync_IgnoresFilesInsideProjectionRoot_PreventsSelfCopyLoop()
    {
        string realFile = CreateSourceFile("installer.exe", "bin");
        string selfCopiedFile = Path.Combine(_projRoot, "00_093000_[目前]_installer.exe");
        File.WriteAllText(selfCopiedFile, "stale-or-copied");

        var items = new List<VirtualClipboardItem>
        {
            new("self-1", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "00_093000_[目前]_installer.exe", selfCopiedFile, SizeBytes: 15),
            new("real-1", ClipboardItemKind.File, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-1), "installer.exe", realFile, SizeBytes: 3)
        };

        var engine = new ProjectionEngine();
        ProjectionResult result = engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.Flat,
            FileMode = FileProjectionMode.ShortcutOnly
        });

        Assert.Equal(1, result.ItemCount);
        Assert.True(ProjectionEngine.IsPathInsideRoot(selfCopiedFile, _projRoot));
        Assert.False(ProjectionEngine.IsPathInsideRoot(realFile, _projRoot));

        string[] projected = Directory.GetFiles(_projRoot)
            .Select(Path.GetFileName)
            .Where(n => n is not "desktop.ini" and not ".clippicker-manifest.json")
            .ToArray()!;

        Assert.Single(projected);
        Assert.DoesNotContain("_00_", projected[0]);
    }

    [Fact]
    public void FormatProjectedFileName_SupportsCustomTemplatesAndCleansEmptyTokens()
    {
        var ts = new DateTimeOffset(new DateTime(2026, 12, 2, 9, 30, 15, DateTimeKind.Local));
        var item0 = new VirtualClipboardItem("1", ClipboardItemKind.File, ClipboardSource.LiveClipboard, ts, "合約.pdf", @"C:\合約.pdf");
        var item1 = new VirtualClipboardItem("2", ClipboardItemKind.Image, ClipboardSource.Ditto, ts, "截圖.png", BinaryPayload: [1]);

        string dateFirst = ProjectionEngine.FormatProjectedFileName(item0, 0, 2, FileNameTemplates.DateFirstNoIndex, appendLnkExtension: true);
        Assert.Equal("261202-093015_檔案_合約.pdf.lnk", dateFirst);

        string latestOnly = ProjectionEngine.FormatProjectedFileName(item1, 1, 2, "{index}_{latest}_{name}", appendLnkExtension: false);
        Assert.Equal("01_截圖.png", latestOnly);

        string fixed3Digits = ProjectionEngine.FormatProjectedFileName(item0, 5, 2, "{index:3}_[{type}]_{name}", appendLnkExtension: false);
        Assert.Equal("005_[檔案]_合約.pdf", fixed3Digits);

        string fixed4Digits = ProjectionEngine.FormatProjectedFileName(item1, 12, 2, "{index:4}_{name}", appendLnkExtension: false);
        Assert.Equal("0012_截圖.png", fixed4Digits);

        string singleDigit = ProjectionEngine.FormatProjectedFileName(item0, 2, 2, "{index:1}_{name}", appendLnkExtension: false);
        Assert.Equal("2_合約.pdf", singleDigit);

        string legacyTagAlias = ProjectionEngine.FormatProjectedFileName(item0, 0, 2, "{index}_{tag}_{name}", appendLnkExtension: false, isLatestBatch: true);
        Assert.Equal("00_[檔案]_合約.pdf", legacyTagAlias);
    }

    [Fact]
    public void Sync_CategorizedMode_PinsLatestAtRootAndGroupsOlderIntoSubfolders()
    {
        string fileA = CreateSourceFile("a.txt", "aaa");
        string fileB = CreateSourceFile("b.txt", "bbb");
        var items = new List<VirtualClipboardItem>
        {
            new("id-1", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "a.txt", fileA, SizeBytes: 3),
            new("id-2", ClipboardItemKind.File, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-1), "b.txt", fileB, SizeBytes: 3),
            new("id-3", ClipboardItemKind.Image, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-2), "img.png", BinaryPayload: [9, 8], SizeBytes: 2)
        };

        var engine = new ProjectionEngine();
        engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.CategorizedFolders,
            FileMode = FileProjectionMode.ShortcutOnly
        });

        Assert.Single(Directory.GetFiles(_projRoot, "*[檔案]_a.txt.lnk"));
        Assert.Single(Directory.GetFiles(Path.Combine(_projRoot, ProjectionEngine.FilesSubfolderName), "*.lnk"));
        Assert.Single(Directory.GetFiles(Path.Combine(_projRoot, ProjectionEngine.ImagesSubfolderName), "*.png"));

        // Switching back to Flat should clean up empty categorized subfolders and keep source files intact.
        engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.Flat,
            FileMode = FileProjectionMode.SmartHardlinkOrShortcut
        });

        Assert.False(Directory.Exists(Path.Combine(_projRoot, ProjectionEngine.FilesSubfolderName)));
        Assert.False(Directory.Exists(Path.Combine(_projRoot, ProjectionEngine.ImagesSubfolderName)));
        Assert.True(File.Exists(fileA));
        Assert.True(File.Exists(fileB));

        // ClearAll removes projected items without deleting original source files.
        engine.ClearAll(_projRoot);
        Assert.Empty(Directory.GetFiles(_projRoot, "*.lnk"));
        Assert.True(File.Exists(fileA));
    }

    [Fact]
    public void Sync_FlatPicturesTemplateMode_SetsPicturesFolderType()
    {
        var items = new List<VirtualClipboardItem>
        {
            new("id-1", ClipboardItemKind.Image, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "shot.png", BinaryPayload: [1, 2, 3], SizeBytes: 3)
        };

        var engine = new ProjectionEngine();
        engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.FlatPicturesTemplate
        });

        string ini = File.ReadAllText(Path.Combine(_projRoot, "desktop.ini"), Encoding.Unicode);
        Assert.Contains("FolderType=Pictures", ini);
    }

    [Fact]
    public void Sync_MultiFileLatestBatch_AllMarkedAsCurrentAndNeverTruncatedByMaxProjectedItems()
    {
        var items = new List<VirtualClipboardItem>();
        for (int i = 0; i < 5; i++)
        {
            string f = CreateSourceFile($"batch_{i}.txt", $"content-{i}");
            items.Add(new($"b-{i}", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now, $"batch_{i}.txt", f, SizeBytes: 9, BatchId: "batch-current"));
        }

        string oldFile = CreateSourceFile("old.txt", "old");
        items.Add(new("old-1", ClipboardItemKind.File, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-5), "old.txt", oldFile, SizeBytes: 3, BatchId: "batch-old"));

        var engine = new ProjectionEngine();
        // MaxProjectedItems is 3, smaller than the 5-file current batch.
        ProjectionResult flatResult = engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.Flat,
            FileMode = FileProjectionMode.ShortcutOnly,
            MaxProjectedItems = 3
        });

        Assert.Equal(5, flatResult.ItemCount);
        string[] flatFiles = Directory.GetFiles(_projRoot, "*.lnk");
        Assert.Equal(5, flatFiles.Length);
        Assert.All(flatFiles, path => Assert.Contains("[檔案]_batch_", Path.GetFileName(path)));

        // In CategorizedFolders mode, all 5 files from the latest batch should be pinned at root (and support explicit {latest}).
        ProjectionResult catResult = engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.CategorizedFolders,
            FileMode = FileProjectionMode.ShortcutOnly,
            FileNameTemplate = "{index}_{latest}_[{type}]_{name}",
            MaxProjectedItems = 10
        });

        Assert.Equal(6, catResult.ItemCount);
        Assert.Equal(5, Directory.GetFiles(_projRoot, "*[目前]*.lnk").Length);
        Assert.Single(Directory.GetFiles(Path.Combine(_projRoot, ProjectionEngine.FilesSubfolderName), "*.lnk"));
    }

    [Fact]
    public void Sync_Folders_CreateShortcutPreservingDottedNameAndCleanCategorizedFolder()
    {
        string folderLatest = Path.Combine(_sourceDir, "Project.v2.0");
        string folderOld = Path.Combine(_sourceDir, "ArchiveFolder");
        Directory.CreateDirectory(folderLatest);
        Directory.CreateDirectory(folderOld);

        var items = new List<VirtualClipboardItem>
        {
            new("dir-1", ClipboardItemKind.Folder, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "Project.v2.0", folderLatest, BatchId: "b1"),
            new("dir-2", ClipboardItemKind.Folder, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-3), "ArchiveFolder", folderOld, BatchId: "b2")
        };

        var engine = new ProjectionEngine();
        engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.Flat,
            FileMode = FileProjectionMode.SmartHardlinkOrShortcut
        });

        string[] flatLinks = Directory.GetFiles(_projRoot, "*.lnk").Select(Path.GetFileName).OrderBy(n => n).ToArray()!;
        Assert.Equal(2, flatLinks.Length);
        Assert.EndsWith("[資料夾]_Project.v2.0.lnk", flatLinks[0]);
        Assert.EndsWith("[資料夾]_ArchiveFolder.lnk", flatLinks[1]);

        engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.CategorizedFolders
        });

        Assert.Single(Directory.GetFiles(_projRoot, "*[資料夾]_Project.v2.0.lnk"));
        Assert.Single(Directory.GetFiles(Path.Combine(_projRoot, ProjectionEngine.FoldersSubfolderName), "*ArchiveFolder.lnk"));

        engine.ClearAll(_projRoot);
        Assert.True(Directory.Exists(folderLatest));
        Assert.True(Directory.Exists(folderOld));
    }

    [Fact]
    public void Sync_StoresManifestOutsideRoot_AndRemovesLegacyManifestInsideRoot()
    {
        string legacyManifest = Path.Combine(_projRoot, ".clippicker-manifest.json");
        File.WriteAllText(legacyManifest, "{}");

        var item = new VirtualClipboardItem("img-1", ClipboardItemKind.Image, ClipboardSource.Ditto, DateTimeOffset.Now, "clip_1.png", BinaryPayload: [1, 2, 3], SizeBytes: 3);
        var engine = new ProjectionEngine();
        engine.Sync([item], new ProjectionOptions { RootPath = _projRoot });

        Assert.False(File.Exists(legacyManifest));
        string expectedManifest = ProjectionEngine.ResolveManifestPath(_projRoot);
        Assert.True(File.Exists(expectedManifest));
        Assert.False(ProjectionEngine.IsPathInsideRoot(expectedManifest, _projRoot));
    }

    [Fact]
    public void TryConsumeUserDeletedEntry_DistinguishesUserDeleteFromInternalSync_AndPersistsInIgnoredStore()
    {
        string filePath = CreateSourceFile("keep.txt", "hello");
        var fileItem = new VirtualClipboardItem("f-1", ClipboardItemKind.File, ClipboardSource.Ditto, DateTimeOffset.Now, "keep.txt", filePath, SizeBytes: 5, BatchId: "b1");
        var imgItem = new VirtualClipboardItem("img-1", ClipboardItemKind.Image, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-1), "shot.png", BinaryPayload: [7, 8, 9], SizeBytes: 3, BatchId: "b2");

        var engine = new ProjectionEngine();
        var options = new ProjectionOptions { RootPath = _projRoot, FileMode = FileProjectionMode.ShortcutOnly };
        engine.Sync([fileItem, imgItem], options);

        // Internal sync removing imgItem should NOT be treated as a user delete.
        string projectedImgPath = Directory.GetFiles(_projRoot, "*shot.png").Single();
        engine.Sync([fileItem], options);
        Assert.False(engine.TryConsumeUserDeletedEntry(projectedImgPath, _projRoot, out _));

        // Re-sync both items, then simulate user pressing Delete on the projected image.
        engine.Sync([fileItem, imgItem], options);
        projectedImgPath = Directory.GetFiles(_projRoot, "*shot.png").Single();
        File.Delete(projectedImgPath);

        Assert.True(engine.TryConsumeUserDeletedEntry(projectedImgPath, _projRoot, out ManifestEntry? deleted));
        Assert.NotNull(deleted);
        Assert.Equal("shot.png", deleted!.DisplayName);

        string storePath = Path.Combine(_tempRoot, "ignored.json");
        var store = new IgnoredItemStore(storePath);
        store.AddFromManifest(deleted);

        var reloaded = new IgnoredItemStore(storePath);
        Assert.True(reloaded.IsIgnored(imgItem));
        Assert.False(reloaded.IsIgnored(fileItem));

        reloaded.Remove(deleted.IgnoreKey);
        Assert.False(new IgnoredItemStore(storePath).IsIgnored(imgItem));
    }

    [Fact]
    public void Sync_EnglishLabels_ProjectsEnglishTokensAndSubfolders()
    {
        string fileA = CreateSourceFile("latest.txt", "1");
        string fileB = CreateSourceFile("old.txt", "2");
        var items = new List<VirtualClipboardItem>
        {
            new("1", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "latest.txt", fileA, SizeBytes: 1, BatchId: "b1"),
            new("2", ClipboardItemKind.File, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-1), "old.txt", fileB, SizeBytes: 1, BatchId: "b2"),
            new("3", ClipboardItemKind.Image, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-2), "pic.png", BinaryPayload: [1, 2], SizeBytes: 2, BatchId: "b3")
        };

        var engine = new ProjectionEngine();
        engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.CategorizedFolders,
            FileMode = FileProjectionMode.ShortcutOnly,
            FileNameTemplate = "{index}_{latest}_[{type}]_{name}",
            Labels = ProjectionLabels.English
        });

        Assert.Single(Directory.GetFiles(_projRoot, "00_[Current]_[File]_latest.txt.lnk"));
        Assert.Single(Directory.GetFiles(Path.Combine(_projRoot, ProjectionLabels.English.FilesSubfolder), "*[File]_old.txt.lnk"));
        Assert.Single(Directory.GetFiles(Path.Combine(_projRoot, ProjectionLabels.English.ImagesSubfolder), "*[Image]_pic.png"));
    }

    [Fact]
    public void ProjectionStatsCalculator_SeparatesHardlinkSavedFromRealDiskBytes()
    {
        string bigSource = CreateSourceFile("big_file.bin", new string('A', 4096));
        byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4];

        var items = new List<VirtualClipboardItem>
        {
            new("f-1", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "big_file.bin", bigSource, SizeBytes: 4096, BatchId: "b1"),
            new("img-1", ClipboardItemKind.Image, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-1), "shot.png", BinaryPayload: pngBytes, SizeBytes: pngBytes.Length, BatchId: "b2")
        };

        var engine = new ProjectionEngine();
        ProjectionResult result = engine.Sync(items, new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.Flat,
            FileMode = FileProjectionMode.SmartHardlinkOrShortcut
        });

        ProjectionStats stats = ProjectionStatsCalculator.Calculate(_projRoot, result.ProjectedItems);

        Assert.Equal(2, stats.TotalItems);
        Assert.Equal(1, stats.FileCount);
        Assert.Equal(1, stats.ImageCount);
        Assert.Equal(4096 + pngBytes.Length, stats.ApparentBytes);
        Assert.Equal(4096, stats.HardlinkSavedBytes);
        Assert.Equal(pngBytes.Length, stats.RealDiskBytes);
        Assert.Equal("1.5 KB", ProjectionStatsCalculator.FormatBytes(1536));
    }

    [Fact]
    public void Sync_ReusesShiftedEntriesViaRename_WithoutRematerializing_AndPreservesHardlink()
    {
        string bigSource = CreateSourceFile("big_file.bin", new string('A', 4096));
        string newSource = CreateSourceFile("new_file.txt", "hello");
        byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4];

        var engine = new ProjectionEngine();
        var options = new ProjectionOptions
        {
            RootPath = _projRoot,
            LayoutMode = ProjectionLayoutMode.Flat,
            FileMode = FileProjectionMode.SmartHardlinkOrShortcut
        };

        var initialItems = new List<VirtualClipboardItem>
        {
            new("f-1", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now.AddMinutes(-1), "big_file.bin", bigSource, SizeBytes: 4096, BatchId: "b1"),
            new("img-1", ClipboardItemKind.Image, ClipboardSource.Ditto, DateTimeOffset.Now.AddMinutes(-2), "shot.png", BinaryPayload: pngBytes, SizeBytes: pngBytes.Length, BatchId: "b2")
        };

        ProjectionResult first = engine.Sync(initialItems, options);
        Assert.True(first.Changed);
        Assert.Equal(2, engine.LastMaterializedCount);
        Assert.Equal(0, engine.LastRenamedCount);

        var shiftedItems = new List<VirtualClipboardItem>
        {
            new("f-0", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "new_file.txt", newSource, SizeBytes: 5, BatchId: "b0"),
            initialItems[0],
            initialItems[1]
        };

        ProjectionResult second = engine.Sync(shiftedItems, options);
        Assert.True(second.Changed);
        Assert.Equal(1, engine.LastMaterializedCount);
        Assert.Equal(2, engine.LastRenamedCount);

        ProjectionStats stats = ProjectionStatsCalculator.Calculate(_projRoot, second.ProjectedItems);
        Assert.Equal(3, stats.TotalItems);
        Assert.Equal(4096 + 5, stats.HardlinkSavedBytes);
        Assert.Equal(pngBytes.Length, stats.RealDiskBytes);
    }

    [Fact]
    public void ProjectionStatsCalculator_WithItemCounts_UpdatesCountsAndPreservesBytes()
    {
        var previous = new ProjectionStats(1, 1, 0, 0, 0, ApparentBytes: 1000, HardlinkSavedBytes: 800, RealDiskBytes: 200);
        var items = new List<VirtualClipboardItem>
        {
            new("f-1", ClipboardItemKind.File, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "a.txt", "C:\\a.txt"),
            new("d-1", ClipboardItemKind.Folder, ClipboardSource.LiveClipboard, DateTimeOffset.Now, "dir", "C:\\dir"),
            new("i-1", ClipboardItemKind.Image, ClipboardSource.Ditto, DateTimeOffset.Now, "img.png", BinaryPayload: [1, 2]),
            new("t-1", ClipboardItemKind.Text, ClipboardSource.Ditto, DateTimeOffset.Now, "txt.txt", BinaryPayload: [3, 4])
        };

        ProjectionStats updated = ProjectionStatsCalculator.WithItemCounts(items, previous);

        Assert.Equal(4, updated.TotalItems);
        Assert.Equal(1, updated.FileCount);
        Assert.Equal(1, updated.FolderCount);
        Assert.Equal(1, updated.ImageCount);
        Assert.Equal(1, updated.TextCount);
        Assert.Equal(1000, updated.ApparentBytes);
        Assert.Equal(800, updated.HardlinkSavedBytes);
        Assert.Equal(200, updated.RealDiskBytes);
    }

    private string CreateSourceFile(string name, string content)
    {
        string path = Path.Combine(_sourceDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                foreach (string file in Directory.EnumerateFiles(_tempRoot, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore transient test cleanup issues.
        }
    }
}
