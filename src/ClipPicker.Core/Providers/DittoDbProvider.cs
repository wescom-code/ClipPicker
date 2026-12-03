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
    public long BlobBytesReadCount { get; private set; }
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

    public (long MaxId, long ClipCount, long MaxDate) GetMainStateSignature()
    {
        if (!File.Exists(_dbPath))
        {
            return (0, 0, 0);
        }

        try
        {
            return ExecuteWithBusyRetry(() =>
            {
                var connString = new SqliteConnectionStringBuilder
                {
                    DataSource = _dbPath,
                    Mode = SqliteOpenMode.ReadOnly
                }.ToString();

                using var connection = new SqliteConnection(connString);
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT COALESCE(MAX(lID), 0), COUNT(*), COALESCE(MAX(lDate), 0) FROM Main;";
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
                }

                return (0, 0, 0);
            });
        }
        catch
        {
            return (0, 0, 0);
        }
    }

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

        // Phase 1: Fetch metadata & BLOB byte lengths only (avoids loading cached CF_DIB BLOBs from SQLite).
        string metaSql = $"""
            WITH RecentClips AS (
                SELECT DISTINCT m.lID, m.lDate, m.mText, {pinnedSelect}
                FROM Main m
                INNER JOIN Data d ON d.lParentID = m.lID
                WHERE d.strClipBoardFormat IN ({formatPlaceholders})
                ORDER BY m.lDate DESC, m.lID DESC
                LIMIT @limit OFFSET @offset
            )
            SELECT rc.lID, rc.lDate, rc.mText, rc.lDontAutoDelete, d.rowid, d.strClipBoardFormat, COALESCE(LENGTH(d.ooData), 0)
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

            var (clips, clipOrder) = ReadPageMetadata(connection, metaSql, requestedFormats, pageSize, offset);
            if (clipOrder.Count == 0)
            {
                break;
            }

            List<long> neededRowIds = CollectNeededBlobRowIds(clips, clipOrder, options);
            if (neededRowIds.Count > 0)
            {
                LoadBlobsForRowIds(connection, clips, neededRowIds);
            }

            foreach (long clipId in clipOrder)
            {
                clipBuffer.Clear();
                ExtractItemsFromClip(connection, clips[clipId], options, clipBuffer);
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

    private static (Dictionary<long, ClipGroup> Clips, List<long> ClipOrder) ReadPageMetadata(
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
            long dataRowId = reader.GetInt64(4);
            string format = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);
            int dataLen = reader.IsDBNull(6) ? 0 : (int)Math.Min(int.MaxValue, reader.GetInt64(6));

            if (!clips.TryGetValue(clipId, out ClipGroup? group))
            {
                DateTimeOffset timestamp = unixSeconds > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime()
                    : DateTimeOffset.MinValue;
                group = new ClipGroup(clipId, unixSeconds, timestamp, summaryText, isPinned);
                clips[clipId] = group;
                clipOrder.Add(clipId);
            }

            group.FormatMeta[format] = (dataRowId, dataLen);
        }

        return (clips, clipOrder);
    }

    private List<long> CollectNeededBlobRowIds(
        Dictionary<long, ClipGroup> clips,
        List<long> clipOrder,
        DittoQueryOptions options)
    {
        var needed = new List<long>();
        foreach (long clipId in clipOrder)
        {
            ClipGroup group = clips[clipId];

            if ((options.IncludeFiles || options.IncludeFolders) &&
                group.FormatMeta.TryGetValue("CF_HDROP", out var hdropMeta) &&
                hdropMeta.Length > 0)
            {
                needed.Add(hdropMeta.RowId);
                continue;
            }

            if (options.IncludeImages)
            {
                if (group.FormatMeta.TryGetValue("PNG", out var pngMeta) && pngMeta.Length > 0)
                {
                    var key = new DibCacheKey(group.ClipId, group.UnixSeconds, "PNG", pngMeta.Length);
                    if (!_pngCache.Contains(key))
                    {
                        needed.Add(pngMeta.RowId);
                    }

                    continue;
                }

                bool queuedDib = false;
                foreach (string fmt in new[] { "CF_DIBV5", "CF_DIB" })
                {
                    if (group.FormatMeta.TryGetValue(fmt, out var dibMeta) && dibMeta.Length >= 40)
                    {
                        var key = new DibCacheKey(group.ClipId, group.UnixSeconds, fmt, dibMeta.Length);
                        if (!_pngCache.Contains(key))
                        {
                            needed.Add(dibMeta.RowId);
                        }

                        queuedDib = true;
                        break;
                    }
                }

                if (queuedDib)
                {
                    continue;
                }
            }

            if (options.IncludeText &&
                group.FormatMeta.TryGetValue("CF_UNICODETEXT", out var txtMeta) &&
                txtMeta.Length > 0)
            {
                needed.Add(txtMeta.RowId);
            }
        }

        return needed;
    }

    private void LoadBlobsForRowIds(SqliteConnection connection, Dictionary<long, ClipGroup> clips, List<long> rowIds)
    {
        var rowToGroup = new Dictionary<long, (ClipGroup Group, string Format)>(rowIds.Count);
        foreach (ClipGroup group in clips.Values)
        {
            foreach (var kv in group.FormatMeta)
            {
                rowToGroup[kv.Value.RowId] = (group, kv.Key);
            }
        }

        const int batchSize = 100;
        for (int start = 0; start < rowIds.Count; start += batchSize)
        {
            int count = Math.Min(batchSize, rowIds.Count - start);
            string placeholders = string.Join(", ", Enumerable.Range(0, count).Select(i => $"@id{i}"));

            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT rowid, ooData FROM Data WHERE rowid IN ({placeholders});";
            for (int i = 0; i < count; i++)
            {
                cmd.Parameters.AddWithValue($"@id{i}", rowIds[start + i]);
            }

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long rowId = reader.GetInt64(0);
                byte[] payload = reader.IsDBNull(1) ? Array.Empty<byte>() : (byte[])reader[1];
                BlobBytesReadCount += payload.Length;

                if (rowToGroup.TryGetValue(rowId, out var target))
                {
                    target.Group.Formats[target.Format] = payload;
                }
            }
        }
    }

    /// <summary>
    /// Ensures a BLOB format recorded during phase 1 is materialized (e.g. if evicted mid-page or needed for fallback).
    /// </summary>
    private bool TryGetOrLoadFormatBlob(SqliteConnection connection, ClipGroup group, string format, out byte[] payload)
    {
        if (group.Formats.TryGetValue(format, out byte[]? existing))
        {
            payload = existing;
            return true;
        }

        if (!group.FormatMeta.TryGetValue(format, out var meta) || meta.Length <= 0)
        {
            payload = Array.Empty<byte>();
            return false;
        }

        LoadBlobsForRowIds(connection, new Dictionary<long, ClipGroup> { [group.ClipId] = group }, new List<long> { meta.RowId });
        if (group.Formats.TryGetValue(format, out byte[]? loaded))
        {
            payload = loaded;
            return true;
        }

        payload = Array.Empty<byte>();
        return false;
    }

    private void ExtractItemsFromClip(SqliteConnection connection, ClipGroup group, DittoQueryOptions options, List<VirtualClipboardItem> output)
    {
        if ((options.IncludeFiles || options.IncludeFolders) &&
            TryGetOrLoadFormatBlob(connection, group, "CF_HDROP", out byte[] hdropBytes) &&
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
            byte[]? pngBytes = TryExtractPng(connection, group);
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

        if (options.IncludeText && TryGetOrLoadFormatBlob(connection, group, "CF_UNICODETEXT", out byte[] textBytes) && textBytes.Length > 0)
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

    private byte[]? TryExtractPng(SqliteConnection connection, ClipGroup group)
    {
        if (group.FormatMeta.TryGetValue("PNG", out var pngMeta) && pngMeta.Length > 0)
        {
            var pngKey = new DibCacheKey(group.ClipId, group.UnixSeconds, "PNG", pngMeta.Length);
            if (_pngCache.TryGet(pngKey, out byte[]? cachedDirectPng))
            {
                PngCacheHitCount++;
                return cachedDirectPng;
            }

            if (TryGetOrLoadFormatBlob(connection, group, "PNG", out byte[] pngData) && DibConverter.IsPng(pngData))
            {
                _pngCache.Set(pngKey, pngData);
                return pngData;
            }
        }

        foreach (string format in new[] { "CF_DIBV5", "CF_DIB" })
        {
            if (!group.FormatMeta.TryGetValue(format, out var meta) || meta.Length < 40)
            {
                continue;
            }

            var cacheKey = new DibCacheKey(group.ClipId, group.UnixSeconds, format, meta.Length);
            if (_pngCache.TryGet(cacheKey, out byte[]? cachedPng))
            {
                PngCacheHitCount++;
                return cachedPng;
            }

            if (TryGetOrLoadFormatBlob(connection, group, format, out byte[] dibData) && dibData.Length >= 40)
            {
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
        public Dictionary<string, (long RowId, int Length)> FormatMeta { get; } = new(StringComparer.OrdinalIgnoreCase);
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

        public bool Contains(DibCacheKey key)
        {
            lock (_lock)
            {
                return _map.ContainsKey(key);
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
