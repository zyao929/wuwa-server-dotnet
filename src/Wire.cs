using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Wuwa;

public static class Wire
{
    public const byte TYPE_REQUEST = 1, TYPE_RESPONSE = 2, TYPE_EXCEPTION = 3, TYPE_PUSH = 4;
    public const int MAX_FRAME_LEN = 0xFFFFF;
    public static int HeaderSize(byte type) => type switch
    {
        TYPE_REQUEST or TYPE_RESPONSE or TYPE_EXCEPTION => 16,
        TYPE_PUSH => 14,
        _ => throw new WireException($"unknown frame type {type}"),
    };

    public static byte[] EncodeFrame(byte type, uint seq, ushort rpcId, ushort msgId, byte[] payload, uint? crcForce = null)
    {
        var hdr = HeaderSize(type);
        var total = 3 + hdr + payload.Length;
        var outBuf = new byte[total];
        WriteU24(outBuf, 0, (uint)(total - 3));
        outBuf[3] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(4, 4), seq);
        if (hdr == 16)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(outBuf.AsSpan(8, 2), rpcId);
            BinaryPrimitives.WriteUInt16LittleEndian(outBuf.AsSpan(10, 2), msgId);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(outBuf.AsSpan(8, 2), msgId);
        }
        var crc = crcForce ?? Crc32.Compute(payload);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(hdr == 16 ? 12 : 10, 4), crc);
        Buffer.BlockCopy(payload, 0, outBuf, 3 + hdr, payload.Length);
        return outBuf;
    }

    private static void WriteU24(byte[] b, int off, uint v)
    {
        b[off] = (byte)v; b[off + 1] = (byte)(v >> 8); b[off + 2] = (byte)(v >> 16);
    }

    public static Frame DecodeFrame(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < 4) throw new WireException("short frame");
        var len = (int)(buf[0] | (buf[1] << 8) | (buf[2] << 16));
        var total = len + 3;
        if (buf.Length < total) throw new WireException("incomplete frame");
        var type = buf[3];
        var hdr = HeaderSize(type);
        if (len < hdr) throw new WireException($"len={len} < header {hdr}");
        var seq = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4));
        ushort rpcId = 0, msgId = 0;
        uint crc;
        if (hdr == 16)
        {
            rpcId = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(8, 2));
            msgId = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(10, 2));
            crc = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12, 4));
        }
        else
        {
            msgId = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(8, 2));
            crc = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(10, 4));
        }
        var payload = buf.Slice(3 + hdr, len - hdr).ToArray();
        return new Frame { Type = type, Seq = seq, RpcId = rpcId, MsgId = msgId, Crc = crc, Payload = payload };
    }
}

public sealed class Frame
{
    public byte Type;
    public uint Seq;
    public ushort RpcId;
    public ushort MsgId;
    public uint Crc;
    public byte[] Payload = Array.Empty<byte>();
}

public sealed class WireException : Exception
{
    public WireException(string msg) : base(msg) { }
}

public static class Crc32
{
    private static readonly uint[] Table = BuildTable();
    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1;
            t[i] = c;
        }
        return t;
    }
    public static uint Compute(ReadOnlySpan<byte> buf)
    {
        uint c = 0xFFFFFFFF;
        for (var i = 0; i < buf.Length; i++) c = Table[(c ^ buf[i]) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}

/// <summary>Validates CRC on every frame (0 is accepted for CrcCheckDisable clients, matching the client contract).</summary>
public sealed class FrameParser
{
    private byte[] _buf = new byte[4096];
    private int _len;
    public long Frames, CrcOk, CrcBad, BadResync;
    public bool AcceptZeroCrc { get; set; } = true;

    public List<Frame> Push(ReadOnlySpan<byte> chunk)
    {
        Append(chunk);
        var output = new List<Frame>();
        while (true)
        {
            if (_len < 4) break;
            var len = _buf[0] | (_buf[1] << 8) | (_buf[2] << 16);
            var total = len + 3;
            if (len < 10 || len > Wire.MAX_FRAME_LEN)
            {
                DropFirst(); BadResync++;
                continue;
            }
            if (_len < total) break;
            Frame f;
            try { f = Wire.DecodeFrame(_buf.AsSpan(0, total)); }
            catch { DropFirst(); BadResync++; continue; }
            var real = Crc32.Compute(f.Payload);
            if (f.Crc == 0)
            {
                // CRC32 of an empty payload is 0, which is a valid checksum even for CRC-enabled
                // clients; only non-empty zero-CRC frames indicate a client with DisableCrc.
                if (!AcceptZeroCrc && f.Payload.Length != 0) { Consume(total); CrcBad++; continue; }
                CrcOk++;
            }
            else if (f.Crc != real)
            {
                // Integrity failure: drop the whole frame (the old Node server kept it).
                CrcBad++;
                Consume(total);
                continue;
            }
            else CrcOk++;
            Consume(total);
            Frames++;
            output.Add(f);
        }
        return output;
    }

    private void Append(ReadOnlySpan<byte> chunk)
    {
        if (_len + chunk.Length > _buf.Length)
        {
            var cap = _buf.Length;
            while (cap < _len + chunk.Length) cap *= 2;
            if (cap > 4 * 1024 * 1024) cap = Math.Max(_len + chunk.Length, 4 * 1024 * 1024);
            Array.Resize(ref _buf, cap);
        }
        chunk.CopyTo(_buf.AsSpan(_len));
        _len += chunk.Length;
    }

    private void Consume(int n)
    {
        if (n >= _len) { _len = 0; return; }
        Buffer.BlockCopy(_buf, n, _buf, 0, _len - n);
        _len -= n;
    }

    private void DropFirst() => Consume(1);
}

public sealed class CryptoException : Exception
{
    public CryptoException(string msg) : base(msg) { }
}

public sealed class SessionCipher
{
    private readonly byte[] _key;
    public SessionCipher(byte[] key)
    {
        if (key.Length != 32) throw new CryptoException("AES key must be 32 bytes");
        _key = key.ToArray();
    }

    public byte[] Seal(byte[] plain, uint seq)
    {
        byte[] cipher;
        using (var aes = Aes.Create())
        {
            aes.KeySize = 256; aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.PKCS7; aes.Key = _key;
            using var enc = aes.CreateEncryptor();
            cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
        }
        return ApplyXor(cipher, seq);
    }

    public byte[] Open(byte[] cipher, uint seq)
    {
        if (cipher.Length == 0 || cipher.Length % 16 != 0) throw new CryptoException("bad cipher length");
        var un = ApplyXor(cipher, seq);
        try
        {
            using var aes = Aes.Create();
            aes.KeySize = 256; aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.PKCS7; aes.Key = _key;
            using var dec = aes.CreateDecryptor();
            return dec.TransformFinalBlock(un, 0, un.Length);
        }
        catch (CryptographicException e)
        {
            throw new CryptoException($"decrypt fail: {e.Message}");
        }
    }

    private byte[] ApplyXor(byte[] buf, uint seq)
    {
        if (buf.Length == 0) return buf;
        var p = (int)(seq % (uint)buf.Length);
        var outBuf = (byte[])buf.Clone();
        outBuf[p] ^= _key[(int)(seq % 32u)];
        return outBuf;
    }
}
