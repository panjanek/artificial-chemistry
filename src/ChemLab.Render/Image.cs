using System.Buffers.Binary;
using System.IO.Compression;

namespace ChemLab;

/// <summary>A picture with 8 bits each for red, green and blue.</summary>
public sealed class Image(int width, int height)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    /// <summary>Rows from top to bottom, three bytes per pixel.</summary>
    public byte[] Pixels { get; } = new byte[width * height * 3];

    public (byte r, byte g, byte b) this[int x, int y]
    {
        get { int o = (y * Width + x) * 3; return (Pixels[o], Pixels[o + 1], Pixels[o + 2]); }
    }

    public void Fill(byte r, byte g, byte b)
    {
        for (int o = 0; o < Pixels.Length; o += 3) (Pixels[o], Pixels[o + 1], Pixels[o + 2]) = (r, g, b);
    }

    public void FillRectangle(int x, int y, int width, int height, byte r, byte g, byte b)
    {
        for (int py = Math.Max(0, y); py < Math.Min(Height, y + height); py++)
            for (int px = Math.Max(0, x); px < Math.Min(Width, x + width); px++)
                (Pixels[(py * Width + px) * 3], Pixels[(py * Width + px) * 3 + 1], Pixels[(py * Width + px) * 3 + 2]) = (r, g, b);
    }

    /// <summary>Copies another picture into this one with its top left corner at (x, y).</summary>
    public void Insert(Image other, int x, int y)
    {
        for (int row = 0; row < other.Height; row++)
            other.Pixels.AsSpan(row * other.Width * 3, other.Width * 3).CopyTo(Pixels.AsSpan(((y + row) * Width + x) * 3));
    }

    /// <summary>Draws light text on a slightly darkened strip, so that it is readable on any picture.</summary>
    public void Label(string text, int x, int y, int scale)
    {
        int right = Math.Min(Width, x + Font.Width(text) * scale + 2 * scale), bottom = Math.Min(Height, y + Font.Height * scale + 2 * scale);
        for (int py = Math.Max(0, y - 2 * scale); py < bottom; py++)
            for (int o = (py * Width + Math.Max(0, x - 2 * scale)) * 3, end = (py * Width + right) * 3; o < end; o++) Pixels[o] = (byte)(Pixels[o] * 2 / 5);
        for (int i = 0; i < text.Length; i++)
            for (int cx = 0; cx < 5; cx++)
                for (int cy = 0; cy < Font.Height; cy++)
                    if (Font.IsSet(text[i], cx, cy)) Block(x + (i * Font.Advance + cx) * scale, y + cy * scale, scale);

        void Block(int left, int top, int size)
        {
            for (int py = Math.Max(0, top); py < Math.Min(Height, top + size); py++)
                for (int px = Math.Max(0, left); px < Math.Min(Width, left + size); px++)
                    Pixels.AsSpan((py * Width + px) * 3, 3).Fill(225);
        }
    }

    public void SavePng(string path)
    {
        using var file = File.Create(path);
        WritePng(file);
    }

    public void WritePng(Stream stream)
    {
        stream.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        (header[8], header[9]) = (8, 2); // 8 bits per channel, RGB
        Chunk("IHDR"u8, header);

        // Every row stores the difference to the row above, which compresses smooth pictures better.
        int stride = Width * 3;
        var rows = new byte[Height * (stride + 1)];
        for (int y = 0; y < Height; y++)
        {
            int to = y * (stride + 1), from = y * stride;
            rows[to++] = 2;
            for (int i = 0; i < stride; i++) rows[to + i] = (byte)(Pixels[from + i] - (y > 0 ? Pixels[from + i - stride] : 0));
        }
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(rows);
        Chunk("IDAT"u8, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        Chunk("IEND"u8, []);

        void Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            stream.Write(number);
            stream.Write(type);
            stream.Write(data);
            BinaryPrimitives.WriteUInt32BigEndian(number, ~Checksum(Checksum(~0u, type), data));
            stream.Write(number);
        }
    }

    static readonly uint[] ChecksumTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ c >> 1 : c >> 1;
        return c;
    }).ToArray();

    static uint Checksum(uint c, ReadOnlySpan<byte> data)
    {
        foreach (byte d in data) c = ChecksumTable[(c ^ d) & 255] ^ c >> 8;
        return c;
    }
}

/// <summary>A small fixed-width font for labels: five columns of seven pixels per letter.</summary>
static class Font
{
    public const int Height = 8, Advance = 6;
    public static int Width(string text) => text.Length * Advance - 1;

    /// <summary>Characters 32 to 126. Each column is a byte whose lowest bit is the top pixel; the eighth is for descenders.</summary>
    static readonly byte[] Columns = Convert.FromHexString(
        "0000000000" + "00005F0000" + "0007000700" + "147F147F14" + "242A7F2A12" + "2313086462" + "3649562050" + "0008070300" + // space ! " # $ % & '
        "001C224100" + "0041221C00" + "2A1C7F1C2A" + "08083E0808" + "0080703000" + "0808080808" + "0000606000" + "2010080402" + // ( ) * + , - . /
        "3E5149453E" + "00427F4000" + "4261514946" + "2141454B31" + "1814127F10" + "2745454539" + "3C4A494930" + "0171090503" + // 0 - 7
        "3649494936" + "064949291E" + "0000140000" + "0040340000" + "0008142241" + "1414141414" + "4122140800" + "0201590906" + // 8 9 : ; < = > ?
        "3E415D594E" + "7E1111117E" + "7F49494936" + "3E41414122" + "7F4141413E" + "7F49494941" + "7F09090901" + "3E41495A3A" + // @ A - G
        "7F0808087F" + "00417F4100" + "2040413F01" + "7F08142241" + "7F40404040" + "7F020C027F" + "7F0408107F" + "3E4141413E" + // H - O
        "7F09090906" + "3E4151215E" + "7F09192946" + "4649494931" + "01017F0101" + "3F4040403F" + "1F2040201F" + "3F4038403F" + // P - W
        "6314081463" + "0304780403" + "6151494543" + "007F414100" + "0204081020" + "0041417F00" + "0402010204" + "4040404040" + // X Y Z [ \ ] ^ _
        "0001020400" + "2054545478" + "7F48444438" + "3844444420" + "384444487F" + "3854545418" + "087E090102" + "18A4A4A47C" + // ` a - g
        "7F08040478" + "00447D4000" + "4080847D00" + "7F10284400" + "00417F4000" + "7C04180478" + "7C08040478" + "3844444438" + // h - o
        "FC24242418" + "18242424FC" + "7C08040408" + "4854545420" + "043F444020" + "3C4040207C" + "1C2040201C" + "3C4030403C" + // p - w
        "4428102844" + "1CA0A0A07C" + "4464544C44" + "0008364100" + "00007F0000" + "0041360800" + "0804081008");                // x y z { | } ~

    public static bool IsSet(char c, int x, int y) => c is >= ' ' and <= '~' && (Columns[(c - ' ') * 5 + x] >> y & 1) != 0;
}
