using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClipPicker.Core.Models;

namespace ClipPicker.Shell;

public sealed record IgnoredEntry(
    string Key,
    string DisplayName,
    ClipboardItemKind Kind,
    DateTimeOffset IgnoredAt);

/// <summary>
/// Persists user-hidden clipboard items so they stay excluded from ClipPicker without modifying Ditto.db.
/// </summary>
public sealed class IgnoredItemStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _storePath;
    private readonly object _lock = new();
    private Dictionary<string, IgnoredEntry> _entries;

    public IgnoredItemStore(string? storePath = null)
    {
        _storePath = string.IsNullOrWhiteSpace(storePath)
            ? Path.Combine(ProjectionOptions.GetDefaultAppDataDir(), "ignored.json")
            : storePath;
        _entries = Load();
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public bool IsIgnored(VirtualClipboardItem item)
    {
        string key = ProjectionEngine.ComputeIgnoreKey(item);
        lock (_lock)
        {
            return _entries.ContainsKey(key);
        }
    }

    public void AddFromManifest(ManifestEntry manifestEntry)
    {
        var entry = new IgnoredEntry(
            manifestEntry.IgnoreKey,
            manifestEntry.DisplayName,
            manifestEntry.Kind,
            DateTimeOffset.Now);

        lock (_lock)
        {
            _entries[entry.Key] = entry;
            Save();
        }
    }

    public void Remove(string key)
    {
        lock (_lock)
        {
            if (_entries.Remove(key))
            {
                Save();
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            if (_entries.Count == 0)
            {
                return;
            }

            _entries.Clear();
            Save();
        }
    }

    public IReadOnlyList<IgnoredEntry> GetAll()
    {
        lock (_lock)
        {
            return _entries.Values
                .OrderByDescending(e => e.IgnoredAt)
                .ToList();
        }
    }

    private Dictionary<string, IgnoredEntry> Load()
    {
        if (!File.Exists(_storePath))
        {
            return new Dictionary<string, IgnoredEntry>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            string json = File.ReadAllText(_storePath, Encoding.UTF8);
            var list = JsonSerializer.Deserialize<List<IgnoredEntry>>(json, JsonOptions);
            if (list is null)
            {
                return new Dictionary<string, IgnoredEntry>(StringComparer.OrdinalIgnoreCase);
            }

            return list.ToDictionary(e => e.Key, e => e, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, IgnoredEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void Save()
    {
        string? dir = Path.GetDirectoryName(_storePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var list = _entries.Values.OrderByDescending(e => e.IgnoredAt).ToList();
        File.WriteAllText(_storePath, JsonSerializer.Serialize(list, JsonOptions), Encoding.UTF8);
    }
}
