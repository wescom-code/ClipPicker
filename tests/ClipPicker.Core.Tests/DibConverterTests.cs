using System.Buffers.Binary;
using System.IO;
using System.Windows.Media.Imaging;
using ClipPicker.Core.Parsers;

namespace ClipPicker.Core.Tests;

public sealed class DibConverterTests
{
    [Fact]
    public void DibToPngBytes_Valid32BppDib_ProducesValidPng()
    {
        byte[] dib = BuildTestDib32Bpp(2, 2);

        byte[] bmp = DibConverter.DibToBmpBytes(dib);
        Assert.Equal((byte)'B', bmp[0]);
        Assert.Equal((byte)'M', bmp[1]);
        Assert.Equal(54u, BinaryPrimitives.ReadUInt32LittleEndian(bmp.AsSpan(10, 4)));

        byte[] png = DibConverter.DibToPngBytes(dib);
        Assert.True(DibConverter.IsPng(png));

        using var pngStream = new MemoryStream(png, writable: false);
        var decoder = new PngBitmapDecoder(pngStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Single(decoder.Frames);
        Assert.Equal(2, decoder.Frames[0].PixelWidth);
        Assert.Equal(2, decoder.Frames[0].PixelHeight);
    }

    [Fact]
    public void DibToBmpBytes_BitfieldsHeader40_Computes54Plus12Offset()
    {
        byte[] dib = BuildTestDib32Bpp(1, 1, compression: 3); // BI_BITFIELDS
        // Append 12 bytes for RGB masks before pixels (for test offset verification)
        byte[] dibWithMasks = new byte[dib.Length + 12];
        dib.AsSpan(0, 40).CopyTo(dibWithMasks);
        dib.AsSpan(40).CopyTo(dibWithMasks.AsSpan(52));

        byte[] bmp = DibConverter.DibToBmpBytes(dibWithMasks);
        Assert.Equal(66u, BinaryPrimitives.ReadUInt32LittleEndian(bmp.AsSpan(10, 4)));
    }

    [Fact]
    public void DibToBmpBytes_TooSmall_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => DibConverter.DibToBmpBytes(new byte[16]));
    }

    internal static byte[] BuildTestDib32Bpp(int width, int height, uint compression = 0)
    {
        int pixelBytes = width * height * 4;
        var dib = new byte[40 + pixelBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0, 4), 40); // biSize
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), height);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1); // biPlanes
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), 32); // biBitCount
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(16, 4), compression);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(20, 4), (uint)pixelBytes);

        // Fill BGRA pixels
        for (int i = 40; i < dib.Length; i += 4)
        {
            dib[i] = 0xFF;     // B
            dib[i + 1] = 0x80; // G
            dib[i + 2] = 0x20; // R
            dib[i + 3] = 0xFF; // A
        }

        return dib;
    }
}
