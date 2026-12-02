using System.Buffers.Binary;
using System.IO;
using System.Windows.Media.Imaging;

namespace ClipPicker.Core.Parsers;

/// <summary>
/// Converts raw Win32 CF_DIB / CF_DIBV5 buffers into standard BMP and PNG image payloads.
/// </summary>
public static class DibConverter
{
    private const int BitmapFileHeaderSize = 14;
    private const int BitmapInfoHeaderSize = 40;
    private const uint BiBitfields = 3;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Returns true if the buffer starts with the 8-byte PNG signature.
    /// </summary>
    public static bool IsPng(ReadOnlySpan<byte> data) =>
        data.Length >= PngSignature.Length && data[..PngSignature.Length].SequenceEqual(PngSignature);

    /// <summary>
    /// Prepends a 14-byte BITMAPFILEHEADER to a raw CF_DIB / CF_DIBV5 payload.
    /// </summary>
    public static byte[] DibToBmpBytes(ReadOnlySpan<byte> dibBytes)
    {
        if (dibBytes.Length < BitmapInfoHeaderSize)
        {
            throw new ArgumentException("DIB payload is smaller than BITMAPINFOHEADER (40 bytes).", nameof(dibBytes));
        }

        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes[..4]);
        if (headerSize < BitmapInfoHeaderSize || headerSize > (uint)dibBytes.Length)
        {
            throw new ArgumentException($"Invalid DIB header size: {headerSize}.", nameof(dibBytes));
        }

        ushort bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dibBytes.Slice(14, 2));
        uint compression = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(16, 4));
        uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(32, 4));

        uint colorTableBytes = CalculateColorTableBytes(headerSize, bitCount, compression, clrUsed);
        uint pixelOffset = BitmapFileHeaderSize + headerSize + colorTableBytes;
        uint totalSize = (uint)(BitmapFileHeaderSize + dibBytes.Length);

        var bmp = new byte[totalSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2, 4), totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10, 4), pixelOffset);
        dibBytes.CopyTo(bmp.AsSpan(BitmapFileHeaderSize));

        return bmp;
    }

    /// <summary>
    /// Converts a raw CF_DIB / CF_DIBV5 payload to PNG bytes using Windows Imaging Component (WIC).
    /// </summary>
    public static byte[] DibToPngBytes(ReadOnlySpan<byte> dibBytes)
    {
        if (IsPng(dibBytes))
        {
            return dibBytes.ToArray();
        }

        byte[] bmpBytes = DibToBmpBytes(dibBytes);
        using var bmpStream = new MemoryStream(bmpBytes, writable: false);
        var decoder = new BmpBitmapDecoder(bmpStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

        if (decoder.Frames.Count == 0)
        {
            throw new InvalidDataException("Decoded BMP contains no frames.");
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(decoder.Frames[0]);

        using var pngStream = new MemoryStream();
        encoder.Save(pngStream);
        return pngStream.ToArray();
    }

    private static uint CalculateColorTableBytes(uint headerSize, ushort bitCount, uint compression, uint clrUsed)
    {
        if (clrUsed > 0)
        {
            return clrUsed * 4u;
        }

        if (bitCount <= 8)
        {
            return (1u << bitCount) * 4u;
        }

        // BITMAPINFOHEADER (40 bytes) stores 3 DWORD color masks after the header when BI_BITFIELDS is used.
        // BITMAPV4HEADER (108) and BITMAPV5HEADER (124) include those masks inside headerSize already.
        if (headerSize == BitmapInfoHeaderSize && compression == BiBitfields)
        {
            return 12u;
        }

        return 0u;
    }
}
