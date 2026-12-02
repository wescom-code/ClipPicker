using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace ClipPicker.Core.Parsers;

/// <summary>
/// Parses Win32 CF_HDROP (DROPFILES) binary payloads into file/folder paths.
/// </summary>
public static class HdropParser
{
    private const int DropFilesHeaderSize = 20;

    static HdropParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// Extracts all file paths from a raw DROPFILES binary buffer.
    /// </summary>
    public static IReadOnlyList<string> Parse(ReadOnlySpan<byte> dropFilesBytes)
    {
        if (dropFilesBytes.Length < DropFilesHeaderSize)
        {
            return Array.Empty<string>();
        }

        uint pFiles = BinaryPrimitives.ReadUInt32LittleEndian(dropFilesBytes[..4]);
        bool isWide = BinaryPrimitives.ReadInt32LittleEndian(dropFilesBytes.Slice(16, 4)) != 0;

        if (pFiles < DropFilesHeaderSize || pFiles >= (uint)dropFilesBytes.Length)
        {
            return Array.Empty<string>();
        }

        ReadOnlySpan<byte> payload = dropFilesBytes[(int)pFiles..];
        return isWide ? ParseUnicodePaths(payload) : ParseAnsiPaths(payload);
    }

    private static List<string> ParseUnicodePaths(ReadOnlySpan<byte> payload)
    {
        var results = new List<string>();
        int offset = 0;

        while (offset + 1 < payload.Length)
        {
            int start = offset;
            while (offset + 1 < payload.Length &&
                   (payload[offset] != 0 || payload[offset + 1] != 0))
            {
                offset += 2;
            }

            if (offset == start)
            {
                // Double null terminator reached.
                break;
            }

            string path = Encoding.Unicode.GetString(payload.Slice(start, offset - start));
            if (!string.IsNullOrWhiteSpace(path))
            {
                results.Add(path);
            }

            offset += 2;
        }

        return results;
    }

    private static List<string> ParseAnsiPaths(ReadOnlySpan<byte> payload)
    {
        var results = new List<string>();
        Encoding encoding = GetAnsiEncoding();
        int offset = 0;

        while (offset < payload.Length)
        {
            int start = offset;
            while (offset < payload.Length && payload[offset] != 0)
            {
                offset++;
            }

            if (offset == start)
            {
                break;
            }

            string path = encoding.GetString(payload.Slice(start, offset - start));
            if (!string.IsNullOrWhiteSpace(path))
            {
                results.Add(path);
            }

            offset++;
        }

        return results;
    }

    private static Encoding GetAnsiEncoding()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        catch
        {
            return Encoding.Latin1;
        }
    }
}
