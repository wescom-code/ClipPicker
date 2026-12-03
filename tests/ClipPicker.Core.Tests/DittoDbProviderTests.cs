using System.IO;
using System.Text;
using ClipPicker.Core.Models;
using ClipPicker.Core.Parsers;
using ClipPicker.Core.Providers;
using Microsoft.Data.Sqlite;

namespace ClipPicker.Core.Tests;

public sealed class DittoDbProviderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _existingFilePath;
    private readonly string _existingFolderPath;

    public DittoDbProviderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ClipPickerTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "Ditto.db");
        _existingFilePath = Path.Combine(_tempDir, "real_doc.txt");
        _existingFolderPath = Path.Combine(_tempDir, "SampleFolder.v1");
        File.WriteAllText(_existingFilePath, "hello clippicker");
        Directory.CreateDirectory(_existingFolderPath);

        CreateSampleDittoDb();
    }

    [Fact]
    public void QueryRecentItems_ExtractsFilesFoldersImagesAndRespectsValidation()
    {
        var provider = new DittoDbProvider(_dbPath);

        IReadOnlyList<VirtualClipboardItem> items = provider.QueryRecentItems(new DittoQueryOptions(
            MaxClips: 10,
            IncludeFiles: true,
            IncludeFolders: true,
            IncludeImages: true,
            IncludeText: false,
            ValidateFileExists: true));

        // Expected: clip 3 (image), clip 2 (existing file + existing folder), clip 1 skipped (text disabled)
        Assert.Equal(3, items.Count);

        Assert.Equal(ClipboardItemKind.Image, items[0].Kind);
        Assert.True(DibConverter.IsPng(items[0].BinaryPayload!));

        Assert.Equal(ClipboardItemKind.File, items[1].Kind);
        Assert.Equal(_existingFilePath, items[1].SourceFilePath);
        Assert.True(items[1].IsPinned);

        Assert.Equal(ClipboardItemKind.Folder, items[2].Kind);
        Assert.Equal(_existingFolderPath, items[2].SourceFilePath);
        Assert.Equal("SampleFolder.v1", items[2].DisplayName);

        IReadOnlyList<VirtualClipboardItem> withoutFolders = provider.QueryRecentItems(new DittoQueryOptions(
            MaxClips: 10,
            IncludeFiles: true,
            IncludeFolders: false,
            IncludeImages: true,
            IncludeText: false,
            ValidateFileExists: true));
        Assert.DoesNotContain(withoutFolders, x => x.Kind == ClipboardItemKind.Folder);
    }

    [Fact]
    public void QueryRecentItems_IncludeTextAndSkipValidation_ReturnsAllEntries()
    {
        var provider = new DittoDbProvider(_dbPath);

        IReadOnlyList<VirtualClipboardItem> items = provider.QueryRecentItems(new DittoQueryOptions(
            MaxClips: 10,
            IncludeFiles: true,
            IncludeFolders: true,
            IncludeImages: true,
            IncludeText: true,
            ValidateFileExists: false));

        // clip 3 (1 image) + clip 2 (3 paths: file + folder + missing) + clip 1 (1 text) = 5 items
        Assert.Equal(5, items.Count);
        Assert.Contains(items, x => x.Kind == ClipboardItemKind.Text && Encoding.UTF8.GetString(x.BinaryPayload!) == "Sample clip text");

        var clip2HdropItems = items.Where(x => x.Kind is ClipboardItemKind.File or ClipboardItemKind.Folder).ToList();
        Assert.Equal(3, clip2HdropItems.Count);
        Assert.NotNull(clip2HdropItems[0].BatchId);
        Assert.All(clip2HdropItems, x => Assert.Equal(clip2HdropItems[0].BatchId, x.BatchId));
    }

    [Fact]
    public void QueryRecentItems_CachesDibToPngAcrossQueries_AndEvictsLru()
    {
        var provider = new DittoDbProvider(_dbPath, maxCachedPngs: 1);

        var first = provider.QueryRecentItems(new DittoQueryOptions(MaxClips: 10, IncludeFiles: false, IncludeFolders: false, IncludeImages: true));
        Assert.Single(first);
        Assert.Equal(1, provider.PngConversionCount);
        Assert.Equal(0, provider.PngCacheHitCount);
        long bytesAfterFirstQuery = provider.BlobBytesReadCount;
        Assert.True(bytesAfterFirstQuery > 0);
        var stateBeforeInsert = provider.GetMainStateSignature();

        // Second query reuses cached PNG without re-encoding or reading the BLOB from SQLite again.
        var second = provider.QueryRecentItems(new DittoQueryOptions(MaxClips: 10, IncludeFiles: false, IncludeFolders: false, IncludeImages: true));
        Assert.Single(second);
        Assert.Equal(1, provider.PngConversionCount);
        Assert.Equal(1, provider.PngCacheHitCount);
        Assert.Equal(bytesAfterFirstQuery, provider.BlobBytesReadCount);
        Assert.Equal(stateBeforeInsert, provider.GetMainStateSignature());
        Assert.Equal(first[0].BinaryPayload, second[0].BinaryPayload);

        // Insert a second CF_DIB clip; maxCachedPngs=1 should evict the older one.
        using (var conn = new SqliteConnection($"Data Source={_dbPath};"))
        {
            conn.Open();
            InsertClip(conn, 1700000400, "Screenshot 2", false, "CF_DIB", DibConverterTests.BuildTestDib32Bpp(3, 3));
        }

        Assert.NotEqual(stateBeforeInsert, provider.GetMainStateSignature());

        var third = provider.QueryRecentItems(new DittoQueryOptions(MaxClips: 10, IncludeFiles: false, IncludeFolders: false, IncludeImages: true));
        Assert.Equal(2, third.Count);
        // Clip 4 converted (count=2), Clip 3 was still in cache before Clip 4 inserted or vice-versa depending on DESC order:
        // Clip 4 runs first (evicts Clip 3), so Clip 3 also re-converts (count=3).
        Assert.Equal(3, provider.PngConversionCount);

        // Next query with maxCachedPngs=1: Clip 4 misses (evicted by Clip 3) or ClearCache resets.
        provider.ClearCache();
        provider.QueryRecentItems(new DittoQueryOptions(MaxClips: 1, IncludeFiles: false, IncludeFolders: false, IncludeImages: true));
        Assert.Equal(4, provider.PngConversionCount);
    }

    [Fact]
    public void QueryRecentItems_BackfillsPastDeletedDuplicatesAndIgnoredClips()
    {
        string f1 = Path.Combine(_tempDir, "f1.txt");
        string f2 = Path.Combine(_tempDir, "f2.txt");
        string f3 = Path.Combine(_tempDir, "f3.txt");
        string ignoredFile = Path.Combine(_tempDir, "ignored.txt");
        string deletedFile = Path.Combine(_tempDir, "gone.txt");
        File.WriteAllText(f1, "1");
        File.WriteAllText(f2, "2");
        File.WriteAllText(f3, "3");
        File.WriteAllText(ignoredFile, "x");

        using (var conn = new SqliteConnection($"Data Source={_dbPath};"))
        {
            conn.Open();
            // Insert newest clips containing deleted, ignored, and duplicate entries before older valid files.
            InsertClip(conn, 1700000400, f1, false, "CF_HDROP", HdropParserTests.BuildDropFiles([f1], wide: true));
            InsertClip(conn, 1700000410, f2, false, "CF_HDROP", HdropParserTests.BuildDropFiles([f2], wide: true));
            InsertClip(conn, 1700000420, f3, false, "CF_HDROP", HdropParserTests.BuildDropFiles([f3], wide: true));
            InsertClip(conn, 1700000430, ignoredFile, false, "CF_HDROP", HdropParserTests.BuildDropFiles([ignoredFile], wide: true));
            InsertClip(conn, 1700000440, deletedFile, false, "CF_HDROP", HdropParserTests.BuildDropFiles([deletedFile], wide: true));
            InsertClip(conn, 1700000450, f3, false, "CF_HDROP", HdropParserTests.BuildDropFiles([f3], wide: true)); // duplicate of f3
        }

        var provider = new DittoDbProvider(_dbPath);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = provider.QueryRecentItems(
            new DittoQueryOptions(MaxClips: 3, IncludeFiles: true, IncludeFolders: false, IncludeImages: false),
            acceptItem: item =>
                !string.Equals(item.SourceFilePath, ignoredFile, StringComparison.OrdinalIgnoreCase) &&
                seen.Add(item.SourceFilePath!));

        Assert.Equal(3, results.Count);
        Assert.Equal([f3, f2, f1], results.Select(r => r.SourceFilePath).ToArray());
    }

    private void CreateSampleDittoDb()
    {
        using var conn = new SqliteConnection($"Data Source={_dbPath};");
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE Main (
                lID INTEGER PRIMARY KEY AUTOINCREMENT,
                lDate INTEGER,
                mText TEXT,
                lDontAutoDelete INTEGER DEFAULT 0
            );
            CREATE TABLE Data (
                lID INTEGER PRIMARY KEY AUTOINCREMENT,
                lParentID INTEGER,
                strClipBoardFormat TEXT,
                ooData BLOB
            );
            """;
        cmd.ExecuteNonQuery();

        // Clip 1: Text
        InsertClip(conn, 1700000100, "Sample clip text", false, "CF_UNICODETEXT",
            Encoding.Unicode.GetBytes("Sample clip text\0"));

        // Clip 2: CF_HDROP with 1 existing file, 1 existing folder, and 1 missing file
        string missingFile = Path.Combine(_tempDir, "deleted_file.pdf");
        InsertClip(conn, 1700000200, _existingFilePath, true, "CF_HDROP",
            HdropParserTests.BuildDropFiles([_existingFilePath, _existingFolderPath, missingFile], wide: true));

        // Clip 3: CF_DIB image
        InsertClip(conn, 1700000300, "Screenshot", false, "CF_DIB",
            DibConverterTests.BuildTestDib32Bpp(2, 2));
    }

    private static void InsertClip(SqliteConnection conn, long lDate, string mText, bool pinned, string format, byte[] data)
    {
        using var mainCmd = conn.CreateCommand();
        mainCmd.CommandText = "INSERT INTO Main (lDate, mText, lDontAutoDelete) VALUES (@d, @t, @p); SELECT last_insert_rowid();";
        mainCmd.Parameters.AddWithValue("@d", lDate);
        mainCmd.Parameters.AddWithValue("@t", mText);
        mainCmd.Parameters.AddWithValue("@p", pinned ? 1 : 0);
        long clipId = (long)mainCmd.ExecuteScalar()!;

        using var dataCmd = conn.CreateCommand();
        dataCmd.CommandText = "INSERT INTO Data (lParentID, strClipBoardFormat, ooData) VALUES (@pid, @fmt, @blob);";
        dataCmd.Parameters.AddWithValue("@pid", clipId);
        dataCmd.Parameters.AddWithValue("@fmt", format);
        dataCmd.Parameters.AddWithValue("@blob", data);
        dataCmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient test cleanup file locks.
        }
    }
}
