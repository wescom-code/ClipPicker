using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using ClipPicker.BackgroundHost.Localization;
using ClipPicker.Core.Models;
using ClipPicker.Core.Parsers;
using ClipPicker.Shell;

namespace ClipPicker.BackgroundHost.Services;

/// <summary>
/// Listens to WM_CLIPBOARDUPDATE on the STA thread and maintains an in-memory rolling history of live clipboard items.
/// </summary>
public sealed class LiveClipboardWatcher : NativeWindow, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    private readonly List<VirtualClipboardItem> _liveHistory = [];
    private readonly int _maxHistory;
    private long _batchCounter;
    private bool _disposed;
    private Func<bool> _isPaused = () => false;
    private Func<bool> _includeFiles = () => true;
    private Func<bool> _includeFolders = () => true;
    private Func<bool> _includeImages = () => true;
    private Func<bool> _includeText = () => false;
    private Func<IReadOnlyCollection<string>> _excludedProcesses = () => Array.Empty<string>();

    public event EventHandler? ClipboardChanged;

    public LiveClipboardWatcher(int maxHistory = 50)
    {
        _maxHistory = maxHistory;
        CreateHandle(new CreateParams());
        AddClipboardFormatListener(Handle);
    }

    public void ConfigureFilters(
        Func<bool> isPaused,
        Func<bool> includeFiles,
        Func<bool> includeFolders,
        Func<bool> includeImages,
        Func<bool> includeText,
        Func<IReadOnlyCollection<string>> excludedProcesses)
    {
        _isPaused = isPaused;
        _includeFiles = includeFiles;
        _includeFolders = includeFolders;
        _includeImages = includeImages;
        _includeText = includeText;
        _excludedProcesses = excludedProcesses;
    }

    public IReadOnlyList<VirtualClipboardItem> GetSnapshot()
    {
        lock (_liveHistory)
        {
            return _liveHistory.ToList();
        }
    }

    public void ClearHistory()
    {
        lock (_liveHistory)
        {
            _liveHistory.Clear();
        }
    }

    public void CaptureCurrentClipboard()
    {
        if (_isPaused() || IsForegroundProcessExcluded())
        {
            return;
        }

        List<VirtualClipboardItem> captured = ReadClipboardWithRetry();
        if (captured.Count == 0)
        {
            return;
        }

        lock (_liveHistory)
        {
            // Insert newest items in order while keeping the most recent copy at the front.
            for (int i = captured.Count - 1; i >= 0; i--)
            {
                VirtualClipboardItem item = captured[i];
                _liveHistory.RemoveAll(existing => IsSameContent(existing, item));
                _liveHistory.Insert(0, item);
            }

            int keepCount = Math.Max(_maxHistory, captured.Count);
            if (_liveHistory.Count > keepCount)
            {
                _liveHistory.RemoveRange(keepCount, _liveHistory.Count - keepCount);
            }
        }

        ClipboardChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            CaptureCurrentClipboard();
        }

        base.WndProc(ref m);
    }

    private List<VirtualClipboardItem> ReadClipboardWithRetry()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                return ReadClipboardCore();
            }
            catch (ExternalException)
            {
                // Clipboard temporarily locked by source app.
                Thread.Sleep(40);
            }
            catch
            {
                return [];
            }
        }

        return [];
    }

    private List<VirtualClipboardItem> ReadClipboardCore()
    {
        var results = new List<VirtualClipboardItem>();
        DateTimeOffset now = DateTimeOffset.Now;

        if ((_includeFiles() || _includeFolders()) && System.Windows.Clipboard.ContainsFileDropList())
        {
            StringCollection files = System.Windows.Clipboard.GetFileDropList();
            string projectionRoot = ProjectionOptions.GetDefaultRootPath();
            string batchId = $"live-batch-{Interlocked.Increment(ref _batchCounter)}";
            for (int i = 0; i < files.Count; i++)
            {
                string? path = files[i];
                if (string.IsNullOrWhiteSpace(path) ||
                    ProjectionEngine.IsPathInsideRoot(path, projectionRoot))
                {
                    continue;
                }

                bool isFile = File.Exists(path);
                bool isDir = !isFile && Directory.Exists(path);
                if (isFile && _includeFiles())
                {
                    long size = 0;
                    try { size = new FileInfo(path).Length; } catch { /* ignore */ }

                    results.Add(new VirtualClipboardItem(
                        Id: $"live-file-{ComputeShortHash(path)}",
                        Kind: ClipboardItemKind.File,
                        Source: ClipboardSource.LiveClipboard,
                        Timestamp: now,
                        DisplayName: Path.GetFileName(path),
                        SourceFilePath: path,
                        SizeBytes: size,
                        BatchId: batchId));
                }
                else if (isDir && _includeFolders())
                {
                    string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string dirName = Path.GetFileName(trimmed);
                    if (string.IsNullOrWhiteSpace(dirName))
                    {
                        dirName = path;
                    }

                    results.Add(new VirtualClipboardItem(
                        Id: $"live-dir-{ComputeShortHash(path)}",
                        Kind: ClipboardItemKind.Folder,
                        Source: ClipboardSource.LiveClipboard,
                        Timestamp: now,
                        DisplayName: dirName,
                        SourceFilePath: path,
                        BatchId: batchId));
                }
            }

            if (results.Count > 0)
            {
                return results;
            }
        }

        if (_includeImages())
        {
            byte[]? pngBytes = TryReadClipboardImageAsPng();
            if (pngBytes is not null)
            {
                string hash = ComputeShortHash(pngBytes);
                results.Add(new VirtualClipboardItem(
                    Id: $"live-img-{hash}",
                    Kind: ClipboardItemKind.Image,
                    Source: ClipboardSource.LiveClipboard,
                    Timestamp: now,
                    DisplayName: $"{AppStrings.ScreenshotPrefix}_{now:HHmmss}.png",
                    BinaryPayload: pngBytes,
                    SizeBytes: pngBytes.Length));
                return results;
            }
        }

        if (_includeText() && System.Windows.Clipboard.ContainsText())
        {
            string text = System.Windows.Clipboard.GetText();
            if (!string.IsNullOrWhiteSpace(text))
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(text);
                string hash = ComputeShortHash(utf8);
                results.Add(new VirtualClipboardItem(
                    Id: $"live-txt-{hash}",
                    Kind: ClipboardItemKind.Text,
                    Source: ClipboardSource.LiveClipboard,
                    Timestamp: now,
                    DisplayName: $"{AppStrings.TextPrefix}_{now:HHmmss}.txt",
                    BinaryPayload: utf8,
                    SizeBytes: utf8.Length));
            }
        }

        return results;
    }

    private static byte[]? TryReadClipboardImageAsPng()
    {
        System.Windows.IDataObject? dataObj = System.Windows.Clipboard.GetDataObject();
        if (dataObj is null)
        {
            return null;
        }

        if (dataObj.GetDataPresent("PNG") && dataObj.GetData("PNG") is Stream pngStream)
        {
            using var ms = new MemoryStream();
            pngStream.CopyTo(ms);
            byte[] raw = ms.ToArray();
            if (DibConverter.IsPng(raw))
            {
                return raw;
            }
        }

        if (dataObj.GetDataPresent(System.Windows.DataFormats.Dib) &&
            dataObj.GetData(System.Windows.DataFormats.Dib) is Stream dibStream)
        {
            using var ms = new MemoryStream();
            dibStream.CopyTo(ms);
            byte[] dibBytes = ms.ToArray();
            if (dibBytes.Length >= 40)
            {
                return DibConverter.DibToPngBytes(dibBytes);
            }
        }

        if (System.Windows.Clipboard.ContainsImage())
        {
            BitmapSource? bitmap = System.Windows.Clipboard.GetImage();
            if (bitmap is not null)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        return null;
    }

    private bool IsForegroundProcessExcluded()
    {
        IReadOnlyCollection<string> excluded = _excludedProcesses();
        if (excluded.Count == 0)
        {
            return false;
        }

        try
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == nint.Zero)
            {
                return false;
            }

            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0)
            {
                return false;
            }

            using Process proc = Process.GetProcessById((int)pid);
            return excluded.Any(name => string.Equals(proc.ProcessName, name, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSameContent(VirtualClipboardItem a, VirtualClipboardItem b)
    {
        if (a.Kind != b.Kind)
        {
            return false;
        }

        if (a.Kind is ClipboardItemKind.File or ClipboardItemKind.Folder)
        {
            return string.Equals(a.SourceFilePath, b.SourceFilePath, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(a.Id, b.Id, StringComparison.Ordinal);
    }

    private static string ComputeShortHash(string text) =>
        ComputeShortHash(Encoding.UTF8.GetBytes(text));

    private static string ComputeShortHash(byte[] data)
    {
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (Handle != nint.Zero)
        {
            RemoveClipboardFormatListener(Handle);
            DestroyHandle();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
}
