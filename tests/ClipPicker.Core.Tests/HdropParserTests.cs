using System.Buffers.Binary;
using System.IO;
using System.Text;
using ClipPicker.Core.Parsers;

namespace ClipPicker.Core.Tests;

public sealed class HdropParserTests
{
    [Fact]
    public void Parse_UnicodeMultiFile_ReturnsAllPaths()
    {
        byte[] buffer = BuildDropFiles(["C:\\Temp\\報告.pdf", "D:\\Media\\clip 01.png"], wide: true);

        IReadOnlyList<string> paths = HdropParser.Parse(buffer);

        Assert.Equal(["C:\\Temp\\報告.pdf", "D:\\Media\\clip 01.png"], paths);
    }

    [Fact]
    public void Parse_AnsiSingleFile_ReturnsPath()
    {
        byte[] buffer = BuildDropFiles(["C:\\Temp\\sample.txt"], wide: false);

        IReadOnlyList<string> paths = HdropParser.Parse(buffer);

        Assert.Equal(["C:\\Temp\\sample.txt"], paths);
    }

    [Fact]
    public void Parse_TooShortOrInvalidOffset_ReturnsEmpty()
    {
        Assert.Empty(HdropParser.Parse([1, 2, 3]));

        var invalidOffset = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(invalidOffset.AsSpan(0, 4), 10); // < 20
        Assert.Empty(HdropParser.Parse(invalidOffset));
    }

    internal static byte[] BuildDropFiles(IEnumerable<string> paths, bool wide)
    {
        Encoding encoding = wide ? Encoding.Unicode : Encoding.ASCII;
        byte[] nullChar = wide ? [0, 0] : [0];

        using var ms = new MemoryStream();
        var header = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), 20); // pFiles = 20
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16, 4), wide ? 1 : 0); // fWide
        ms.Write(header);

        foreach (string path in paths)
        {
            ms.Write(encoding.GetBytes(path));
            ms.Write(nullChar);
        }

        ms.Write(nullChar); // Double-null terminator
        return ms.ToArray();
    }
}
