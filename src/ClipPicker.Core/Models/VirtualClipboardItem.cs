namespace ClipPicker.Core.Models;

/// <summary>
/// Categorizes the payload type of a clipboard item projected into the virtual folder.
/// </summary>
public enum ClipboardItemKind
{
    File,
    Image,
    Text,
    Folder
}

/// <summary>
/// Identifies where the clipboard entry originated.
/// </summary>
public enum ClipboardSource
{
    LiveClipboard,
    Ditto
}

/// <summary>
/// Unified representation of a clipboard item ready for projection into the ClipPicker folder.
/// </summary>
public sealed record VirtualClipboardItem(
    string Id,
    ClipboardItemKind Kind,
    ClipboardSource Source,
    DateTimeOffset Timestamp,
    string DisplayName,
    string? SourceFilePath = null,
    byte[]? BinaryPayload = null,
    long SizeBytes = 0,
    bool IsPinned = false,
    string? BatchId = null);
