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
    public const int CRC_UNKNOWN = 0, CRC_REQUIRED = 1, CRC_ZERO_MODE = 2;
    // Mode is learned from the first frame with a non-empty payload:
    //   - CRC=0            => client uses DisableCrc (zero-CRC mode)
    //   - CRC==CRC32(body) => CRC-enabled mode
    // Empty-payload frames have CRC32(empty)=0 and never lock the mode.
    // This runs inside the per-frame loop so frames in the same Kcp.Recv() chunk are checked in order.
    public int CrcMode { get; private set; } = CRC_UNKNOWN;
    public bool LegacyAcceptAnyZeroCrc { get; set; } = Environment.GetEnvironmentVariable("WUWA_ALLOW_ZERO_CRC") == "1";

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
            var ok = false;
            if (LegacyAcceptAnyZeroCrc)
            {
                ok = f.Crc == 0 || f.Crc == real;
            }
            else if (f.Payload.Length == 0)
            {
                // CRC32(empty)=0 is a valid checksum in every mode; never use it to infer the mode.
                ok = f.Crc == 0;
            }
            else if (CrcMode == CRC_ZERO_MODE)
            {
                // DisableCrc clients send zero; accept a valid non-zero CRC too.
                ok = f.Crc == 0 || f.Crc == real;
            }
            else if (CrcMode == CRC_REQUIRED)
            {
                ok = f.Crc != 0 && f.Crc == real;
            }
            else
            {
                if (f.Crc == 0) { CrcMode = CRC_ZERO_MODE; ok = true; }
                else if (f.Crc == real) { CrcMode = CRC_REQUIRED; ok = true; }
            }
            if (!ok)
            {
                // Integrity failure: drop the whole frame (the old Node server kept it).
                CrcBad++;
                Consume(total);
                continue;
            }
            CrcOk++;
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


/// <summary>Self-test for FrameParser CRC mode learning across frames in one chunk.</summary>
public static class WireCrcSelfTest
{
    static byte[] Cat(params byte[][] parts)
    {
        var total = parts.Sum(p => p.Length);
        var b = new byte[total]; var o = 0;
        foreach (var p in parts) { Buffer.BlockCopy(p, 0, b, o, p.Length); o += p.Length; }
        return b;
    }
    public static int Run()
    {
        int pass = 0, fail = 0;
        void Check(string name, bool ok)
        {
            if (ok) { pass++; Console.WriteLine($"  ok   {name}"); }
            else { fail++; Console.WriteLine($"  FAIL {name}"); }
        }
        var p1 = new byte[] { 1, 2, 3 };
        var p2 = new byte[] { 4, 5, 6, 7 };
        // Batch: first frame CRC-enabled, second frame non-empty zero CRC -> second must be dropped by same Push call.
        var a = new FrameParser();
        var chunkA = Cat(
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 1, 1, 22643, p1),
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 2, 2, 22643, p2, crcForce: 0));
        var outA = a.Push(chunkA);
        Check("batch: non-empty CRC frame then zero-CRC frame in same chunk -> only first accepted", outA.Count == 1 && a.CrcMode == FrameParser.CRC_REQUIRED && a.CrcBad == 1);
        // Empty payload CRC=0 must not lock mode; next non-empty zero-CRC frame switches to zero mode in same chunk.
        var b = new FrameParser();
        var chunkB = Cat(
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 1, 1, 22643, Array.Empty<byte>()),
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 2, 2, 17423, p1, crcForce: 0),
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 3, 3, 17423, p2, crcForce: 0));
        var outB = b.Push(chunkB);
        Check("empty-payload CRC=0 does not lock mode; following non-empty zero-CRC sets zero mode", outB.Count == 3 && b.CrcMode == FrameParser.CRC_ZERO_MODE && b.CrcBad == 0);
        // Required mode accepts empty payload CRC=0 and valid non-empty CRC, rejects bad CRC.
        var c = new FrameParser();
        var okc = c.Push(Cat(
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 1, 1, 22643, p1),
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 2, 2, 17423, Array.Empty<byte>()),
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 3, 3, 17423, p2)));
        var badc = c.Push(Wire.EncodeFrame(Wire.TYPE_REQUEST, 4, 4, 17423, p2, crcForce: 123));
        Check("required mode: empty payload CRC=0 and valid frames accepted, bad CRC dropped", okc.Count == 3 && badc.Count == 0 && c.CrcBad == 1);
        // Legacy override accepts zero CRC even after required mode.
        var d = new FrameParser { LegacyAcceptAnyZeroCrc = true };
        var outD = d.Push(Cat(
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 1, 1, 22643, p1),
            Wire.EncodeFrame(Wire.TYPE_REQUEST, 2, 2, 17423, p2, crcForce: 0)));
        Check("legacy WUWA_ALLOW_ZERO_CRC mode accepts zero CRC", outD.Count == 2 && d.CrcBad == 0);
        Console.WriteLine($"[wire-crc-selftest] {pass} 通过 / {fail} 失败");
        return fail == 0 ? 0 : 1;
    }
}
