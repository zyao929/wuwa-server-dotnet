using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Wuwa.Unreal;

public sealed class UnrealPackageException : Exception
{
    public UnrealPackageException(string message) : base(message) { }
}

public sealed class UnrealArchiveReader
{
    public const uint PackageFileTag = 0x9E2A83C1u;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly UnicodeEncoding StrictUtf16 = new(false, false, true);

    public byte[] Data { get; }
    public string SourceName { get; }
    public long BaseOffset { get; }
    public long Position { get; set; }
    public long Length => Data.LongLength;
    public long Remaining => Length - Position;
    public long AbsolutePosition => BaseOffset + Position;

    public UnrealArchiveReader(byte[] data, string sourceName, long baseOffset = 0)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        SourceName = sourceName ?? string.Empty;
        BaseOffset = baseOffset;
    }

    public void Seek(long position)
    {
        if (position < 0 || position > Length)
            throw OutOfBounds($"seek {position}", 0);
        Position = position;
    }

    public void Skip(long count)
    {
        if (count < 0 || Position + count > Length)
            throw OutOfBounds($"skip {count}", 0);
        Position += count;
    }

    private UnrealPackageException OutOfBounds(string what, long needed) =>
        new($"{SourceName}: out-of-bounds {what} at position {Position} (need {needed}, remaining {Remaining}, length {Length})");

    private void Ensure(long count)
    {
        if (count < 0 || count > Remaining)
            throw OutOfBounds($"read {count}", count);
    }

    public byte ReadByte()
    {
        Ensure(1);
        return Data[Position++];
    }

    public bool ReadFlag()
    {
        return ReadByte() != 0;
    }

    public ushort ReadUInt16()
    {
        Ensure(2);
        var v = BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan((int)Position, 2));
        Position += 2;
        return v;
    }

    public short ReadInt16() => (short)ReadUInt16();

    public uint ReadUInt32()
    {
        Ensure(4);
        var v = BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan((int)Position, 4));
        Position += 4;
        return v;
    }

    public int ReadInt32() => (int)ReadUInt32();

    public ulong ReadUInt64()
    {
        Ensure(8);
        var v = BinaryPrimitives.ReadUInt64LittleEndian(Data.AsSpan((int)Position, 8));
        Position += 8;
        return v;
    }

    public long ReadInt64() => (long)ReadUInt64();

    public float ReadSingle()
    {
        var v = ReadUInt32();
        return BitConverter.Int32BitsToSingle((int)v);
    }

    public bool ReadBool32() => ReadUInt32() != 0;

    public byte[] ReadBytes(int count)
    {
        Ensure(count);
        var b = new byte[count];
        Buffer.BlockCopy(Data, (int)Position, b, 0, count);
        Position += count;
        return b;
    }

    public ReadOnlySpan<byte> ReadSpan(int count)
    {
        Ensure(count);
        var span = Data.AsSpan((int)Position, count);
        Position += count;
        return span;
    }

    public string ReadFString()
    {
        var meta = ReadFStringWithMeta();
        return meta.Value;
    }

    public (string Value, int RawLength, bool WasUtf16) ReadFStringWithMeta()
    {
        var n = ReadInt32();
        if (n == 0) return (string.Empty, 0, false);
        if (n == int.MinValue) throw new UnrealPackageException($"{SourceName}: invalid FString length {n} at {Position - 4}");
        if (n > 0)
        {
            if (n > Remaining) throw OutOfBounds($"FString length {n}", n);
            var raw = ReadSpan(n);
            string s;
            try { s = StrictUtf8.GetString(raw); }
            catch (Exception e) { throw new UnrealPackageException($"{SourceName}: invalid UTF-8 in FString length {n} at {Position - n}: {e.Message}"); }
            return (s.TrimEnd('\0'), n, false);
        }
        else
        {
            var count = -(long)n;
            if (count * 2 > Remaining) throw OutOfBounds($"UTF-16 FString length {count}", count * 2);
            var raw = ReadSpan((int)(count * 2));
            string s;
            try { s = StrictUtf16.GetString(raw); }
            catch (Exception e) { throw new UnrealPackageException($"{SourceName}: invalid UTF-16 in FString length {count} at {Position - count * 2}: {e.Message}"); }
            return (s.TrimEnd('\0'), n, true);
        }
    }

    public string ReadGuidHex()
    {
        var b = ReadBytes(16);
        return $"{b[0]:x2}{b[1]:x2}{b[2]:x2}{b[3]:x2}-{b[4]:x2}{b[5]:x2}-{b[6]:x2}{b[7]:x2}-{b[8]:x2}{b[9]:x2}-{b[10]:x2}{b[11]:x2}{b[12]:x2}{b[13]:x2}{b[14]:x2}{b[15]:x2}";
    }

    public FNameValue ReadFName(IReadOnlyList<NameEntryRecord>? names)
    {
        var index = ReadInt32();
        var number = ReadInt32();
        string text;
        if (names is null)
        {
            text = $"NameIndex_{index}";
        }
        else if (index < 0 || index >= names.Count)
        {
            throw new UnrealPackageException($"{SourceName}: FName index {index} out of range (name count {names.Count}) at {Position - 8}");
        }
        else
        {
            text = names[index].Name;
        }
        return new FNameValue { Index = index, Number = number, Name = text };
    }

    public static string Sha256Hex(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public string Sha256Range(long offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > Length)
            throw OutOfBounds($"hash range {offset}+{length}", length);
        return Sha256Hex(Data.AsSpan((int)offset, length));
    }
}
