using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Wuwa.Unreal;

public static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();
    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }
    public static uint Crc32(ReadOnlySpan<byte> data, uint crc = 0)
    {
        var c = crc ^ 0xFFFFFFFFu;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length); s.Write(len);
        var typ = Encoding.ASCII.GetBytes(type); s.Write(typ); s.Write(data);
        var crc = Crc32(typ); crc = Crc32(data, crc);
        Span<byte> c = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(c, crc); s.Write(c);
    }
    public static byte[] WriteRgba32(int width, int height, byte[] rgba)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("PNG dimensions must be positive");
        if (rgba.Length != checked(width * height * 4)) throw new ArgumentException($"RGBA length {rgba.Length} != {width}*{height}*4");
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13]; BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0), (uint)width); BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8; ihdr[9] = 6; // RGBA8
        Chunk(ms, "IHDR", ihdr);
        using var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0); // filter None
            raw.Write(rgba, y * width * 4, width * 4);
        }
        var rawBytes = raw.ToArray();
        using var zout = new MemoryStream();
        using (var z = new ZLibStream(zout, CompressionLevel.Optimal, leaveOpen: true)) z.Write(rawBytes);
        Chunk(ms, "IDAT", zout.ToArray());
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }
    public static (bool Valid, int Width, int Height, string Error) Validate(byte[] png)
    {
        try
        {
            if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return (false, 0, 0, "bad signature");
            var p = 8; int width = 0, height = 0; var idat = new MemoryStream(); var sawIhdr = false; var sawIend = false;
            while (p + 12 <= png.Length)
            {
                var len = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(p)); var typ = Encoding.ASCII.GetString(png, p + 4, 4);
                if (len < 0 || p + 12 + len > png.Length) return (false, 0, 0, "chunk truncated");
                var data = png.AsSpan(p + 8, len);
                var want = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(p + 8 + len));
                var got = Crc32(png.AsSpan(p + 4, 4 + len));
                if (want != got) return (false, 0, 0, $"bad CRC {typ}");
                if (typ == "IHDR") { if (len != 13) return (false, 0, 0, "bad IHDR"); width = (int)BinaryPrimitives.ReadUInt32BigEndian(data); height = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]); sawIhdr = true; }
                else if (typ == "IDAT") idat.Write(data);
                else if (typ == "IEND") { sawIend = true; p += 12 + len; break; }
                p += 12 + len;
            }
            if (!sawIhdr || !sawIend || width <= 0 || height <= 0 || p != png.Length) return (false, width, height, "missing IHDR/IEND or trailing bytes");
            idat.Position = 0; using var z = new ZLibStream(idat, CompressionMode.Decompress); using var output = new MemoryStream(); z.CopyTo(output);
            var expected = checked(height * (1 + width * 4));
            if (output.Length != expected) return (false, width, height, $"inflated length {output.Length} != {expected}");
            return (true, width, height, string.Empty);
        }
        catch (Exception e) { return (false, 0, 0, e.Message); }
    }
}
