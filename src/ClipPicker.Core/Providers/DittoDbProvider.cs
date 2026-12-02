using System.IO;
using System.Text;
using ClipPicker.Core.Models;
using ClipPicker.Core.Parsers;
using Microsoft.Data.Sqlite;

namespace ClipPicker.Core.Providers;

public sealed record DittoQueryOptions(
    int MaxClips = 50,
    bool IncludeFiles = true,
    bool IncludeFolders = true,
    bool IncludeImages = true,
    bool IncludeText = false,
    bool ValidateFileExists = true);

/// <summary>
/// Reads historical clipboard entries from Ditto's SQLite database in strict read-only mode.
/// </summary>
public sealed class DittoDbProvider
{
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    private readonly string _dbPath;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;
    private readonly DibPngLruCache _pngCache;

    public string DbPath => _dbPath;
    public int PngConversionCount { get; private set; }
    public int PngCacheHitCount { get; private set; }
    public int CachedPngCount => _pngCache.Count;

    public DittoDbProvider(
        string dbPath,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null,
        int maxCachedPngs = 200)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
        {
            throw new ArgumentException("Database path cannot be empty.", nameof(dbPath));
        }

        _dbPath = dbPath;
        _fileExists = fileExists ?? File.Exists;
        _directoryExists = directoryExists ?? Directory.Exists;
        _pngCache = new DibPngLruCache(Math.Max(1, maxCachedPngs));
    }

    public void ClearCache() => _pngCache.Clear();

    public IReadOnlyList<VirtualClipboardItem> QueryRecentItems(
        DittoQueryOptions? options = null,
        Func<VirtualClipboardItem, bool>? acceptItem = null)
    {
        options ??= new DittoQueryOptions();
        if (!File.Exists(_dbPath))
        {
            return Array.Empty<VirtualClipboardItem>();
        }

        var formats = BuildRequestedFormats(options);
        if (formats.Count == 0)
        {
            return Array.Empty<VirtualClipboardItem>();
        }

        return ExecuteWithBusyRetry(() => ReadInternal(options, formats, acceptItem));
    }

    private List<VirtualClipboardItem> ReadInternal(
        DittoQueryOptions options,
        List<string> requestedFormats,
        Func<VirtualClipboardItem, bool>? acceptItem)
    {
        // Note: Explicitly omit Cache=Shared because SQLite discourages shared-cache mode with WAL databases.
        var connString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString();

        using var connection = new SqliteConnection(connString);
        connection.Open();

        bool hasDontAutoDelete = HasMainColumn(connection, "lDontAutoDelete");
        string pinnedSelect = hasDontAutoDelete ? "m.lDontAutoDelete" : "0 AS lDontAutoDelete";
        string formatPlaceholders = string.Join(", ", requestedFormats.Select((_, i) => $"@fmt{i}"));

        // Fetch the newest N distinct clip IDs that have at least one matching format, then load all matching rows for those clips.
        string sql = $"""
            WITH RecentClips AS (
                SELECT DISTINCT m.lID, m.lDate, m.mText, {pinnedSelect}
                FROM Main m
                INNER JOIN Data d ON d.lParentID = m.lID
                WHERE d.strClipBoardFormat IN ({formatPlaceholders})
                ORDER BY m.lDate DESC, m.lID DESC
                LIMIT @limit OFFSET @offset
            )
            SELECT rc.lID, rc.lDate, rc.mText, rc.lDontAutoDelete, d.strClipBoardFormat, d.ooData
            FROM RecentClips rc
            INNER JOIN Data d ON d.lParentID = rc.lID
            WHERE d.strClipBoardFormat IN ({formatPlaceholders})
            ORDER BY rc.lDate DESC, rc.lID DESC;
            """;

        int targetCount = Math.Max(1, options.MaxClips);
        var items = new List<VirtualClipboardItem>();
        var clipBuffer = new List<VirtualClipboardItem>();
        int offset = 0;
        const int maxPages = 10;

        for (int page = 0; page < maxPages && items.Count < targetCount; page++)
        {
            int pageSize = page == 0
                ? targetCount
                : Math.Clamp((targetCount - items.Count) * 2, 20, 100);

            var (clips, clipOrder) = ReadPage(connection, sql, requestedFormats, pageSize, offset);
            if (clipOrder.Count == 0)
            {
                break;
            }

            foreach (long clipId in clipOrder)
            {
                clipBuffer.Clear();
                ExtractItemsFromClip(clips[clipId], options, clipBuffer);
                foreach (VirtualClipboardItem candidate in clipBuffer)
                {
                    if (acceptItem is null || acceptItem(candidate))
                    {
                        items.Add(candidate);
                    }
                }

                if (items.Count >= targetCount)
                {
                    break;
                }
            }

            if (clipOrder.Count < pageSize)
            {
                break;
            }

            offset += clipOrder.Count;
        }

        return items;
    }

    private static (Dictionary<long, ClipGroup> Clips, List<long> ClipOrder) ReadPage(
        SqliteConnection connection,
        string sql,
        List<string> requestedFormats,
        int limit,
        int offset)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@limit", limit);
        command.Parameters.AddWithValue("@offset", offset);
        for (int i = 0; i < requestedFormats.Count; i++)
        {
            command.Parameters.AddWithValue($"@fmt{i}", requestedFormats[i]);
        }

        var clips = new Dictionary<long, ClipGroup>();
        var clipOrder = new List<long>();

        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long clipId = reader.GetInt64(0);
            long unixSeconds = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
            string summaryText = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            bool isPinned = !reader.IsDBNull(3) && reader.GetInt64(3) != 0;
            string format = reader.IsDBNull(4) ? string.Empty : reader.GetString(4);
            byte[] payload = reader.IsDBNull(5) ? Array.Empty<byte>() : (byte[])reader["ooData"];

            if (!clips.TryGetValue(clipId, out ClipGroup? group))
            {
                DateTimeOffset timestamp = unixSeconds > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime()
                    : DateTimeOffset.MinValue;
                group = new ClipGroup(clipId, unixSeconds, timestamp, summaryText, isPinned);
                clips[clipId] = group;
                clipOrder.Add(clipId);
            }

            group.Formats[format] = payload;
        }

        return (clips, clipOrder);
    }

    private void ExtractItemsFromClip(ClipGroup group, DittoQueryOptions options, List<VirtualClipboardItem> output)
    {
        if ((options.IncludeFiles || options.IncludeFolders) &&
            group.Formats.TryGetValue("CF_HDROP", out byte[]? hdropBytes) &&
            hdropBytes.Length > 0)
        {
            IReadOnlyList<string> paths = HdropParser.Parse(hdropBytes);
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                bool isExistingFile = _fileExists(path);
                bool isExistingDir = !isExistingFile && _directoryExists(path);

                ClipboardItemKind kind;
                if (isExistingFile)
                {
                    if (!options.IncludeFiles)
                    {
                        continue;
                    }

                    kind = ClipboardItemKind.File;
                }
                else if (isExistingDir)
                {
                    if (!options.IncludeFolders)
                    {
                        continue;
                    }

                    kind = ClipboardItemKind.Folder;
                }
                else
                {
                    if (options.ValidateFileExists || !options.IncludeFiles)
                    {
                        continue;
                    }

                    kind = ClipboardItemKind.File;
                }

                string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string displayName = Path.GetFileName(trimmed);
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = path;
                }

                long size = 0;
                if (kind == ClipboardItemKind.File && isExistingFile)
                {
                    try { size = new FileInfo(path).Length; } catch { /* ignore inaccessible metadata */ }
                }

                output.Add(new VirtualClipboardItem(
                    Id: $"ditto-{group.ClipId}-{(kind == ClipboardItemKind.Folder ? "dir" : "file")}-{i}",
                    Kind: kind,
                    Source: ClipboardSource.Ditto,
                    Timestamp: group.Timestamp,
                    DisplayName: displayName,
                    SourceFilePath: path,
                    SizeBytes: size,
                    IsPinned: group.IsPinned,
                    BatchId: $"ditto-{group.ClipId}"));
            }

            return;
        }

        if (options.IncludeImages)
        {
            byte[]? pngBytes = TryExtractPng(group);
            if (pngBytes is not null)
            {
                output.Add(new VirtualClipboardItem(
                    Id: $"ditto-{group.ClipId}-img",
                    Kind: ClipboardItemKind.Image,
                    Source: ClipboardSource.Ditto,
                    Timestamp: group.Timestamp,
                    DisplayName: $"clip_{group.ClipId}.png",
                    BinaryPayload: pngBytes,
                    SizeBytes: pngBytes.Length,
                    IsPinned: group.IsPinned));
                return;
            }
        }

        if (options.IncludeText && group.Formats.TryGetValue("CF_UNICODETEXT", out byte[]? textBytes) && textBytes.Length > 0)
        {
            string text = Encoding.Unicode.GetString(textBytes).TrimEnd('\0');
            if (!string.IsNullOrWhiteSpace(text))
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(text);
                output.Add(new VirtualClipboardItem(
                    Id: $"ditto-{group.ClipId}-txt",
                    Kind: ClipboardItemKind.Text,
                    Source: ClipboardSource.Ditto,
                    Timestamp: group.Timestamp,
                    DisplayName: $"clip_{group.ClipId}.txt",
                    BinaryPayload: utf8,
                    SizeBytes: utf8.Length,
                    IsPinned: group.IsPinned));
            }
        }
    }

    private byte[]? TryExtractPng(ClipGroup group)
    {
        if (group.Formats.TryGetValue("PNG", out byte[]? pngData) && DibConverter.IsPng(pngData))
        {
            return pngData;
        }

        foreach (string format in new[] { "CF_DIBV5", "CF_DIB" })
        {
            if (group.Formats.TryGetValue(format, out byte[]? dibData) && dibData.Length >= 40)
            {
                var cacheKey = new DibCacheKey(group.ClipId, group.UnixSeconds, format, dibData.Length);
                if (_pngCache.TryGet(cacheKey, out byte[]? cachedPng))
                {
                    PngCacheHitCount++;
                    return cachedPng;
                }

                try
                {
                    byte[] converted = DibConverter.DibToPngBytes(dibData);
                    PngConversionCount++;
                    _pngCache.Set(cacheKey, converted);
                    return converted;
                }
                catch
                {
                    // Skip malformed DIB payloads without failing the entire query.
                }
            }
        }

        return null;
    }

    private static bool HasMainColumn(SqliteConnection connection, string columnName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA table_info(Main);";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> BuildRequestedFormats(DittoQueryOptions options)
    {
        var formats = new List<string>();
        if (options.IncludeFiles || options.IncludeFolders)
        {
            formats.Add("CF_HDROP");
        }

        if (options.IncludeImages)
        {
            formats.Add("PNG");
            formats.Add("CF_DIB");
            formats.Add("CF_DIBV5");
        }

        if (options.IncludeText)
        {
            formats.Add("CF_UNICODETEXT");
        }

        return formats;
    }

    private static T ExecuteWithBusyRetry<T>(Func<T> action)
    {
        const int maxAttempts = 4;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (SqliteException ex) when (attempt < maxAttempts && (ex.SqliteErrorCode == SqliteBusy || ex.SqliteErrorCode == SqliteLocked))
            {
                Thread.Sleep(40 * attempt);
            }
        }
    }

    private sealed class ClipGroup(long clipId, long unixSeconds, DateTimeOffset timestamp, string summaryText, bool isPinned)
    {
        public long ClipId { get; } = clipId;
        public long UnixSeconds { get; } = unixSeconds;
        public DateTimeOffset Timestamp { get; } = timestamp;
        public string SummaryText { get; } = summaryText;
        public bool IsPinned { get; } = isPinned;
        public Dictionary<string, byte[]> Formats { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly record struct DibCacheKey(long ClipId, long UnixSeconds, string Format, int DibByteLength);

    private sealed class DibPngLruCache(int maxEntries)
    {
        private readonly object _lock = new();
        private readonly Dictionary<DibCacheKey, (LinkedListNode<DibCacheKey> Node, byte[] PngBytes)> _map = new();
        private readonly LinkedList<DibCacheKey> _lru = new();

        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _map.Count;
                }
            }
        }

        public bool TryGet(DibCacheKey key, out byte[]? pngBytes)
        {
            lock (_lock)
            {
                if (_map.TryGetValue(key, out var entry))
                {
                    _lru.Remove(entry.Node);
                    _lru.AddFirst(entry.Node);
                    pngBytes = entry.PngBytes;
                    return true;
                }

                pngBytes = null;
                return false;
            }
        }

        public void Set(DibCacheKey key, byte[] pngBytes)
        {
            lock (_lock)
            {
                if (_map.TryGetValue(key, out var existing))
                {
                    _lru.Remove(existing.Node);
                    var promoted = _lru.AddFirst(key);
                    _map[key] = (promoted, pngBytes);
                    return;
                }

                if (_map.Count >= maxEntries && _lru.Last is not null)
                {
                    DibCacheKey oldest = _lru.Last.Value;
                    _lru.RemoveLast();
                    _map.Remove(oldest);
                }

                var node = _lru.AddFirst(key);
                _map[key] = (node, pngBytes);
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _map.Clear();
                _lru.Clear();
            }
        }
    }
}
