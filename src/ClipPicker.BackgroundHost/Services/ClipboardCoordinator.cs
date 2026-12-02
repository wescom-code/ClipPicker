using System.IO;
using System.Security.Cryptography;
using ClipPicker.BackgroundHost.Settings;
using ClipPicker.Core.Models;
using ClipPicker.Core.Providers;
using ClipPicker.Shell;

namespace ClipPicker.BackgroundHost.Services;

/// <summary>
/// Merges LiveClipboardWatcher and DittoDbProvider streams, deduplicates items, and triggers ProjectionEngine syncs.
/// </summary>
public sealed class ClipboardCoordinator : IDisposable
{
    private readonly LiveClipboardWatcher _liveWatcher;
    private readonly ProjectionEngine _projectionEngine = new();
    private readonly IgnoredItemStore _ignoredStore = new();
    private readonly object _syncStateLock = new();
    private readonly string? _iconResourcePath;

    private AppSettings _settings;
    private FileSystemWatcher? _dittoWatcher;
    private FileSystemWatcher? _rootWatcher;
    private System.Threading.Timer? _debounceTimer;
    private string? _activeDittoPath;
    private DittoDbProvider? _dittoProvider;
    private bool _disposed;

    public event Action<int, string?>? SyncCompleted;

    public ClipboardCoordinator(AppSettings settings, LiveClipboardWatcher liveWatcher, string? iconResourcePath = null)
    {
        _settings = settings;
        _liveWatcher = liveWatcher;
        _iconResourcePath = iconResourcePath;
        ConfigureLiveFilters();

        _liveWatcher.ClipboardChanged += (_, _) => ScheduleSync(delayMs: 50);
    }

    public string? ActiveDittoDbPath => _activeDittoPath;
    public IgnoredItemStore IgnoredStore => _ignoredStore;

    public void UpdateSettings(AppSettings newSettings)
    {
        _settings = newSettings;
        ConfigureLiveFilters();
        ConfigureDittoWatcher();
        ScheduleSync(delayMs: 20);
    }

    public void Start()
    {
        ConfigureDittoWatcher();
        _liveWatcher.CaptureCurrentClipboard();
        SyncNow();
        ConfigureRootWatcher();
    }

    public void SyncNow()
    {
        if (_disposed)
        {
            return;
        }

        lock (_syncStateLock)
        {
            List<VirtualClipboardItem> merged = CollectMergedItems();
            ProjectionResult result = _projectionEngine.Sync(merged, _settings.ToProjectionOptions(_iconResourcePath));
            SyncCompleted?.Invoke(result.ItemCount, _activeDittoPath);
        }
    }

    public void ClearCache()
    {
        if (_disposed)
        {
            return;
        }

        lock (_syncStateLock)
        {
            _liveWatcher.ClearHistory();
            _dittoProvider?.ClearCache();
            _projectionEngine.ClearAll(ProjectionOptions.GetDefaultRootPath());
            SyncCompleted?.Invoke(0, _activeDittoPath);
        }
    }

    public void RestoreIgnoredItem(string key)
    {
        _ignoredStore.Remove(key);
        SyncNow();
    }

    public void ClearIgnoredItems()
    {
        _ignoredStore.Clear();
        SyncNow();
    }

    private void ConfigureLiveFilters()
    {
        _liveWatcher.ConfigureFilters(
            () => _settings.IsPaused,
            () => _settings.IncludeFiles,
            () => _settings.IncludeFolders,
            () => _settings.IncludeImages,
            () => _settings.IncludeText,
            () => _settings.ExcludedProcesses);
    }

    private void ConfigureDittoWatcher()
    {
        _dittoWatcher?.Dispose();
        _dittoWatcher = null;
        _activeDittoPath = null;

        if (!_settings.UseDittoHistory)
        {
            _dittoProvider = null;
            return;
        }

        string? resolved = DittoPathResolver.Resolve(_settings.CustomDittoDbPath);
        if (string.IsNullOrEmpty(resolved))
        {
            _dittoProvider = null;
            return;
        }

        _activeDittoPath = resolved;
        if (!string.Equals(_dittoProvider?.DbPath, resolved, StringComparison.OrdinalIgnoreCase))
        {
            _dittoProvider = new DittoDbProvider(resolved);
        }
        string? dir = Path.GetDirectoryName(resolved);
        string dbName = Path.GetFileName(resolved);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            return;
        }

        _dittoWatcher = new FileSystemWatcher(dir)
        {
            Filter = $"{dbName}*",
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true
        };
        _dittoWatcher.Changed += (_, _) => ScheduleSync(delayMs: 250);
        _dittoWatcher.Created += (_, _) => ScheduleSync(delayMs: 250);
    }

    private void ConfigureRootWatcher()
    {
        _rootWatcher?.Dispose();
        _rootWatcher = null;

        string rootPath = ProjectionOptions.GetDefaultRootPath();
        Directory.CreateDirectory(rootPath);

        _rootWatcher = new FileSystemWatcher(rootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName,
            EnableRaisingEvents = true
        };
        _rootWatcher.Deleted += (_, e) => OnRootFileDeleted(e.FullPath);
    }

    private void OnRootFileDeleted(string fullPath)
    {
        if (_disposed || !_settings.IgnoreOnManualDelete)
        {
            return;
        }

        try
        {
            if (_projectionEngine.TryConsumeUserDeletedEntry(fullPath, ProjectionOptions.GetDefaultRootPath(), out ManifestEntry? deleted) &&
                deleted is not null)
            {
                _ignoredStore.AddFromManifest(deleted);
                ScheduleSync(delayMs: 150);
            }
        }
        catch
        {
            // Ignore transient filesystem errors during watcher callback.
        }
    }

    private void ScheduleSync(int delayMs)
    {
        if (_disposed)
        {
            return;
        }

        _debounceTimer?.Dispose();
        _debounceTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                SyncNow();
            }
            catch
            {
                // Avoid crashing background timer thread on transient I/O errors.
            }
        }, null, delayMs, Timeout.Infinite);
    }

    private List<VirtualClipboardItem> CollectMergedItems()
    {
        var merged = new List<VirtualClipboardItem>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPayloads = new HashSet<string>(StringComparer.Ordinal);
        string projectionRoot = ProjectionOptions.GetDefaultRootPath();

        // 1. Live items first
        foreach (VirtualClipboardItem item in _liveWatcher.GetSnapshot())
        {
            if (!_ignoredStore.IsIgnored(item) && TryTrackUnique(item, projectionRoot, seenFiles, seenPayloads))
            {
                merged.Add(item);
            }
        }

        // 2. Ditto historical items (backfills past deleted, duplicate, or ignored clips until MaxProjectedItems is reached)
        int neededFromDitto = Math.Max(0, _settings.MaxProjectedItems - merged.Count);
        if (_settings.UseDittoHistory && _dittoProvider is not null && neededFromDitto > 0)
        {
            try
            {
                var dittoItems = _dittoProvider.QueryRecentItems(
                    new DittoQueryOptions(
                        MaxClips: neededFromDitto,
                        IncludeFiles: _settings.IncludeFiles,
                        IncludeFolders: _settings.IncludeFolders,
                        IncludeImages: _settings.IncludeImages,
                        IncludeText: _settings.IncludeText,
                        ValidateFileExists: true),
                    acceptItem: item => !_ignoredStore.IsIgnored(item) && TryTrackUnique(item, projectionRoot, seenFiles, seenPayloads));

                merged.AddRange(dittoItems);
            }
            catch
            {
                // Keep live clipboard functional even if Ditto.db is temporarily inaccessible.
            }
        }

        return merged;
    }

    private static bool TryTrackUnique(
        VirtualClipboardItem item,
        string projectionRoot,
        HashSet<string> seenFiles,
        HashSet<string> seenPayloads)
    {
        if (item.Kind is ClipboardItemKind.File or ClipboardItemKind.Folder)
        {
            if (string.IsNullOrWhiteSpace(item.SourceFilePath) ||
                ProjectionEngine.IsPathInsideRoot(item.SourceFilePath, projectionRoot))
            {
                return false;
            }

            return seenFiles.Add(item.SourceFilePath);
        }

        if (item.BinaryPayload is null || item.BinaryPayload.Length == 0)
        {
            return false;
        }

        string key = $"{item.Kind}:{Convert.ToHexString(SHA256.HashData(item.BinaryPayload))}";
        return seenPayloads.Add(key);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer?.Dispose();
        _dittoWatcher?.Dispose();
        _rootWatcher?.Dispose();
    }
}
