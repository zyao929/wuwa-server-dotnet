using System.Buffers.Binary;

namespace Wuwa;

/// <summary>Port of the server's pure-JS ikcp implementation (same simplified behavior as the original Node server).</summary>
public sealed class Kcp
{
    public const int IKCP_RTO_NDL = 30, IKCP_RTO_MIN = 100, IKCP_RTO_DEF = 200, IKCP_RTO_MAX = 60000;
    public const byte IKCP_CMD_PUSH = 81, IKCP_CMD_ACK = 82, IKCP_CMD_WASK = 83, IKCP_CMD_WINS = 84;
    public const int IKCP_ASK_SEND = 1, IKCP_ASK_TELL = 2;
    public const int IKCP_WND_RCV = 128, IKCP_MTU_DEF = 1400, IKCP_OVERHEAD = 24;
    public const int IKCP_ACK_FAST = 3, IKCP_INTERVAL = 100, IKCP_DEADLINK = 20, IKCP_PROBE_INIT = 7000, IKCP_PROBE_LIMIT = 120000;

    private sealed class Segment
    {
        public uint conv, ts, sn, una, resendts;
        public byte cmd, frg;
        public ushort wnd;
        public int len;
        public byte[]? data;
        public uint xmit;
    }

    private readonly uint _conv;
    private readonly Action<byte[]> _output;
    private uint snd_una, snd_nxt, rcv_nxt, ts_recent, ts_lastack, ts_probe, probe_wait;
    private uint snd_wnd, rcv_wnd, rmt_wnd, cwnd, incr, probe;
    private int mtu, mss;
    private int stream;
    private readonly List<Segment> snd_queue = new(), snd_buf = new(), rcv_queue = new(), rcv_buf = new();
    private readonly List<(uint sn, uint ts)> acklist = new();
    private uint rx_rto = IKCP_RTO_DEF, rx_minrto = IKCP_RTO_MIN;
    private int nodelay, interval = IKCP_INTERVAL;
    private uint updated, ts_flush;
    private int dead_link = IKCP_DEADLINK;
    private uint[] wndSize = { 32, IKCP_WND_RCV };

    public uint Conv => _conv;
    public int RcvQueueCount => rcv_queue.Count;
    public int SndQueueCount => snd_queue.Count + snd_buf.Count;

    public Kcp(uint conv, Action<byte[]> output)
    {
        _conv = conv;
        _output = output;
        RcvWndSet();
    }

    public static int Itimediff(uint later, uint earlier) => unchecked((int)(later - earlier));
    private static uint NowMs() => unchecked((uint)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    private void RcvWndSet()
    {
        rcv_wnd = wndSize[1] * IKCP_WND_RCV;
        snd_wnd = wndSize[0];
    }

    public void SetMtu(int value)
    {
        if (value < 50) value = 50;
        mtu = value;
        mss = mtu - IKCP_OVERHEAD;
    }

    public void SetWndSize(uint snd, uint rcv)
    {
        if (snd > 0) wndSize[0] = snd;
        if (rcv > 0) wndSize[1] = rcv;
        RcvWndSet();
    }

    public void NoDelay(int nd, int intervalMs, int resend, bool nc)
    {
        if (nd >= 0) { nodelay = nd; rx_minrto = nd != 0 ? (uint)IKCP_RTO_NDL : (uint)IKCP_RTO_MIN; }
        if (intervalMs >= 0) interval = intervalMs < 10 ? 10 : intervalMs > 5000 ? 5000 : intervalMs;
        if (resend >= 0) dead_link = resend;
        if (nc) cwnd = 0;
    }

    public void SetStream(bool s) => stream = s ? 1 : 0;

    public int Send(byte[] data)
    {
        if (data.Length == 0) return 0;
        var size = data.Length;
        if (stream != 0)
        {
            var off = 0;
            while (off < size)
            {
                var n = Math.Min(mss, size - off);
                Enqueue(data.AsSpan(off, n), off + n == size);
                off += n;
            }
            return 0;
        }
        if (size <= mss)
        {
            Enqueue(data, true);
            return 0;
        }
        var count = (size + mss - 1) / mss;
        if (count >= IKCP_WND_RCV) return -2;
        for (var i = 0; i < count; i++)
        {
            var off = i * mss;
            Enqueue(data.AsSpan(off, Math.Min(mss, size - off)), i == count - 1);
        }
        return 0;
    }

    private void Enqueue(ReadOnlySpan<byte> chunk, bool last)
    {
        var seg = new Segment { data = chunk.ToArray(), len = chunk.Length, frg = last ? (byte)0 : (byte)1 };
        snd_queue.Add(seg);
    }

    public byte[]? Recv()
    {
        var size = PeekSize();
        if (size < 0) return null;
        var buf = new byte[size];
        var off = 0;
        while (rcv_queue.Count > 0)
        {
            var seg = rcv_queue[0];
            rcv_queue.RemoveAt(0);
            if (seg.data != null) Buffer.BlockCopy(seg.data, 0, buf, off, seg.len);
            off += seg.len;
            if (seg.frg == 0) break;
        }
        return buf;
    }

    private int PeekSize()
    {
        if (rcv_queue.Count == 0) return -1;
        var len = 0;
        foreach (var s in rcv_queue)
        {
            len += s.len;
            if (s.frg == 0) return len;
        }
        return -1;
    }

    public int Input(ReadOnlySpan<byte> data)
    {
        if (data.Length < IKCP_OVERHEAD) return -1;
        var off = 0;
        uint maxack = 0;
        var flag = false;
        var latest_ts = NowMs();
        while (off + IKCP_OVERHEAD <= data.Length)
        {
            var conv = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off, 4));
            var cmd = data[off + 4];
            var frg = data[off + 5];
            var wnd = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(off + 6, 2));
            var ts = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 8, 4));
            var sn = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 12, 4));
            var una = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 16, 4));
            var len = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 20, 4));
            off += IKCP_OVERHEAD;
            if ((long)off + len > data.Length) return -2;
            if (conv != _conv) return -3;
            if (cmd != IKCP_CMD_PUSH && cmd != IKCP_CMD_ACK && cmd != IKCP_CMD_WASK && cmd != IKCP_CMD_WINS) return -4;

            rmt_wnd = wnd;
            ParseUna(una);
            ShrinkBuf();

            if (cmd == IKCP_CMD_ACK)
            {
                if (Itimediff(snd_una, sn) < 0 && Itimediff(sn, snd_nxt) < 0) ParseAck(sn);
            }
            if (cmd == IKCP_CMD_PUSH)
            {
                if (Itimediff(sn, unchecked(rcv_nxt + rcv_wnd)) < 0)
                {
                    acklist.Add((sn, ts));
                    if (Itimediff(sn, rcv_nxt) >= 0)
                    {
                        var seg = new Segment
                        {
                            conv = conv, cmd = cmd, frg = frg, wnd = wnd, ts = ts, sn = sn, una = una, len = (int)len,
                            data = data.Slice(off, (int)len).ToArray(),
                        };
                        ParseData(seg);
                    }
                }
            }
            if (cmd == IKCP_CMD_WASK) probe |= IKCP_ASK_TELL;
            off += (int)len;
            if (cmd == IKCP_CMD_ACK)
            {
                if (Itimediff(sn, maxack) > 0) { maxack = sn; flag = true; }
            }
        }
        if (flag) ParseFastack(maxack);
        return 0;
    }

    private void ParseUna(uint una)
    {
        while (snd_buf.Count > 0)
        {
            var seg = snd_buf[0];
            if (Itimediff(una, seg.sn) > 0) snd_buf.RemoveAt(0);
            else break;
        }
    }

    private void ParseAck(uint sn)
    {
        for (var i = 0; i < snd_buf.Count; i++)
        {
            var seg = snd_buf[i];
            var diff = Itimediff(sn, seg.sn);
            if (diff == 0) { snd_buf.RemoveAt(i); return; }
            if (diff < 0) return;
        }
    }

    private void ParseFastack(uint sn)
    {
        foreach (var seg in snd_buf)
        {
            var diff = Itimediff(sn, seg.sn);
            if (diff < 0) break;
            if (diff > 0) continue;
            seg.resendts = 0;
        }
    }

    private void ParseData(Segment seg)
    {
        var sn = seg.sn;
        if (Itimediff(sn, unchecked(rcv_nxt + rcv_wnd)) >= 0) return;
        if (Itimediff(sn, rcv_nxt) < 0) return;
        var inserted = false;
        for (var i = 0; i < rcv_buf.Count; i++)
        {
            var diff = Itimediff(sn, rcv_buf[i].sn);
            if (diff == 0) return;
            if (diff < 0) { rcv_buf.Insert(i, seg); inserted = true; break; }
        }
        if (!inserted) rcv_buf.Add(seg);
        MoveRcvBuf();
    }

    private void MoveRcvBuf()
    {
        while (rcv_buf.Count > 0)
        {
            var seg = rcv_buf[0];
            if (Itimediff(seg.sn, rcv_nxt) != 0) break;
            rcv_buf.RemoveAt(0);
            rcv_queue.Add(seg);
            rcv_nxt = unchecked(rcv_nxt + 1);
        }
        while (rcv_queue.Count > rcv_wnd) rcv_queue.RemoveAt(0);
    }

    private void ShrinkBuf()
    {
        if (snd_buf.Count > 0) snd_una = snd_buf[0].sn;
        else snd_una = snd_nxt;
    }

    public void Update(uint current)
    {
        if (updated == 0) { updated = 1; ts_flush = current; }
        var slap = Itimediff(current, ts_flush);
        if (slap >= 10000 || slap < -10000) { ts_flush = current; slap = 0; }
        if (slap >= 0)
        {
            ts_flush = unchecked(ts_flush + (uint)interval);
            if (Itimediff(current, ts_flush) >= 0) ts_flush = current;
            Flush();
        }
    }

    private void Flush()
    {
        var current = NowMs();
        var change = snd_una;
        var segs = new List<Segment>();

        var cwndNow = cwnd != 0 ? Math.Min(snd_wnd, cwnd) : snd_wnd;
        while (Itimediff(snd_nxt, unchecked(snd_una + cwndNow)) < 0 && snd_queue.Count > 0)
        {
            var seg = snd_queue[0];
            snd_queue.RemoveAt(0);
            seg.conv = _conv;
            seg.cmd = IKCP_CMD_PUSH;
            seg.wnd = (ushort)rcv_wnd;
            seg.ts = current;
            seg.sn = snd_nxt;
            snd_nxt = unchecked(snd_nxt + 1);
            seg.una = rcv_nxt;
            seg.resendts = current;
            seg.xmit = 0;
            snd_buf.Add(seg);
        }

        var resent = 0;
        foreach (var seg in snd_buf)
        {
            if (seg.resendts != 0 && Itimediff(current, seg.resendts) < 0) continue;
            if (seg.resendts == 0 && seg.xmit > 0) continue;
            seg.resendts = unchecked(current + rx_rto);
            seg.xmit++;
            seg.ts = current;
            seg.wnd = (ushort)rcv_wnd;
            seg.una = rcv_nxt;
            segs.Add(seg);
            resent++;
            if (resent >= 8) break;
        }

        if (rmt_wnd == 0)
        {
            if (probe_wait == 0) { probe_wait = IKCP_PROBE_INIT; ts_probe = unchecked(current + probe_wait); }
            else if (Itimediff(current, ts_probe) >= 0)
            {
                if (probe_wait < IKCP_PROBE_LIMIT) probe_wait *= 2;
                probe_wait = Math.Min(probe_wait, (uint)IKCP_PROBE_LIMIT);
                ts_probe = unchecked(current + probe_wait);
                probe |= IKCP_ASK_SEND;
            }
        }
        else { ts_probe = 0; probe_wait = 0; }

        var acks = acklist.ToList();
        acklist.Clear();
        var snd = new List<byte[]>();
        foreach (var a in acks)
        {
            var b = new byte[IKCP_OVERHEAD];
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), _conv);
            b[4] = IKCP_CMD_ACK; b[5] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6, 2), (ushort)rcv_wnd);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8, 4), a.ts);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12, 4), a.sn);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16, 4), rcv_nxt);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(20, 4), 0);
            snd.Add(b);
            if (snd.Count >= 32) break;
        }

        foreach (var seg in segs)
        {
            var head = new byte[IKCP_OVERHEAD + seg.len];
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(0, 4), _conv);
            head[4] = seg.cmd; head[5] = seg.frg;
            BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(6, 2), (ushort)rcv_wnd);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(8, 4), seg.ts);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12, 4), seg.sn);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(16, 4), rcv_nxt);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(20, 4), (uint)seg.len);
            if (seg.data != null) Buffer.BlockCopy(seg.data, 0, head, IKCP_OVERHEAD, seg.len);
            snd.Add(head);
        }

        if ((probe & IKCP_ASK_SEND) != 0)
        {
            foreach (var cmd in new byte[] { IKCP_CMD_WASK, IKCP_CMD_WINS })
            {
                var b = new byte[IKCP_OVERHEAD];
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), _conv);
                b[4] = cmd; b[5] = 0;
                BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6, 2), (ushort)rcv_wnd);
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8, 4), current);
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12, 4), snd_una);
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16, 4), rcv_nxt);
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(20, 4), 0);
                snd.Add(b);
            }
            probe = 0;
        }

        if (snd.Count == 0) return;
        var total = snd.Sum(x => x.Length);
        if (total <= mtu)
        {
            _output(Concat(snd));
        }
        else
        {
            var batch = new List<byte[]>();
            var sz = 0;
            foreach (var b in snd)
            {
                if (sz + b.Length > mtu && batch.Count > 0)
                {
                    _output(Concat(batch));
                    batch.Clear(); sz = 0;
                }
                batch.Add(b); sz += b.Length;
            }
            if (batch.Count > 0) _output(Concat(batch));
        }
    }

    private static byte[] Concat(List<byte[]> parts)
    {
        var len = parts.Sum(x => x.Length);
        var buf = new byte[len];
        var off = 0;
        foreach (var p in parts) { Buffer.BlockCopy(p, 0, buf, off, p.Length); off += p.Length; }
        return buf;
    }
}
