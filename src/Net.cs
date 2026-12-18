using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Wuwa;

public sealed class Session
{
    public string Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    public string Key = "";
    public IPEndPoint? Remote;
    public Kcp? Kcp;
    public FrameParser Parser = new();
    public SessionCipher? Cipher;
    public uint SendSeq;
    // Client request Seq replay window. Protocol evidence (3.8 client Core/Net/Net.js):
    //   OX(): SeqNo = hX < Int32Max ? ++hX : (hX = 1); first request SeqNo is 1; wraps 2147483647 -> 1.
    // Upside frames travel over an ordered KCP stream, so the normal case is strictly increasing by 1.
    // The server additionally tolerates small gaps/out-of-order resend inside a 64-frame window.
    // Seq 0 is never sent by the client and is rejected. A forward gap is capped at 1,000,000 as a
    // safety bound (not an official server rule; mark pending official verification) to stop a forged
    // far-future Seq from resetting the replay window.
    public const long SeqWrapMax = 0x7FFFFFFFL;
    public const uint SeqMaxForwardGap = 1_000_000;
    public long RecvSeqMax = -1;
    public ulong RecvSeqMask;
    public long ReplayRejected;
    public bool AcceptSeq(uint seq)
    {
        if (seq == 0) return false;
        long cur = seq;
        if (RecvSeqMax < 0) { RecvSeqMax = cur; RecvSeqMask = 1; return true; }
        // Official client wraps exactly at Int32Max and continues at 1 (or a small gap after KCP loss).
        if (RecvSeqMax == SeqWrapMax && cur < SeqWrapMax)
        {
            if (cur > SeqMaxForwardGap) return false;
            RecvSeqMax = cur; RecvSeqMask = 1; return true;
        }
        if (cur > RecvSeqMax)
        {
            var shift = cur - RecvSeqMax;
            if (shift > SeqMaxForwardGap) return false;
            RecvSeqMask = shift >= 64 ? 1UL : ((RecvSeqMask << (int)shift) | 1UL);
            RecvSeqMax = cur;
            return true;
        }
        var diff = RecvSeqMax - cur;
        if (diff >= 64) return false;
        var bit = 1UL << (int)diff;
        if ((RecvSeqMask & bit) != 0) return false;
        RecvSeqMask |= bit;
        return true;
    }
    public long LastActive;
    public string? AccountId;
    public long PlayerId;
    public bool InGame;
    public bool IsKcp = true;
    public long FramesIn, FramesOut;

    public byte[] OpenFrame(Frame f)
    {
        return Cipher is null ? f.Payload : Cipher.Open(f.Payload, f.Seq);
    }

    public void SendFrame(byte type, ushort msgId, ushort rpcId, byte[] payload, bool encrypt = true)
    {
        var seq = SendSeq++;
        if (encrypt && Cipher != null) payload = Cipher.Seal(payload, seq);
        var frame = Wire.EncodeFrame(type, seq, rpcId, msgId, payload);
        if (Kcp != null)
        {
            Kcp.Send(frame);
            Kcp.Update((uint)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        FramesOut++;
    }
}

public sealed class Ctx
{
    public Session Session = null!;
    public int MsgId;
    public ushort RpcId;
    public JsonObject Req = new();
    public Dispatcher D = null!;
    public Action<JsonObject> Respond = _ => { };
    public Action<int, JsonObject> Push = (_, _) => { };
    public Action<string> Exception = _ => { };
    public GameConfig Config = null!;
    public PlayerStore Store = null!;
    public PbSchema Pb = null!;
    public TokenStore Tokens = null!;
    public GameRuntime Rt = null!;

    public JsonObject? Player => Session.PlayerId > 0 ? Store.Get(Session.PlayerId) : null;
    public JsonObject? OwnPlayer()
    {
        var p = Player;
        if (p is null) return null;
        if (!Rt.DevMode && (Session.AccountId is null || J.Str(p["accountId"]) != Session.AccountId)) return null;
        return p;
    }
}

public sealed class Dispatcher
{
    public PbSchema Pb { get; }
    public GameConfig Config { get; }
    public Dictionary<int, int> ReqToResp { get; } = new();
    public Dictionary<int, Action<Ctx>> Handlers { get; } = new();
    public long Received, Handled, Unhandled, SkeletonHandled;

    public Dispatcher(PbSchema pb, GameConfig config)
    {
        Pb = pb; Config = config;
        var nd = J.ReadObjFile(Path.Combine(Paths.DataDir, "netdef.json"));
        if (nd["requestIds"] is JsonArray req && nd["responseIds"] is JsonArray rsp)
        {
            var n = Math.Min(req.Count, rsp.Count);
            for (var i = 0; i < n; i++) ReqToResp[J.Int(req[i])] = J.Int(rsp[i]);
        }
    }

    public int ResponseOf(int reqId) => ReqToResp.TryGetValue(reqId, out var rid) ? rid : 0;

    public void Register(int reqId, Action<Ctx> handler) => Handlers[reqId] = handler;

    public void InstallSkeletons()
    {
        var plan = J.ReadFile(Path.Combine(Paths.DataDir, "handler_plan.json")) as JsonArray;
        if (plan is null) return;
        var scalarInt = new HashSet<string> { "int32", "int64", "uint32", "uint64", "sint32", "sint64", "fixed32", "fixed64", "sfixed32", "sfixed64", "float", "double" };
        int reg = 0, echoedGroups = 0;
        foreach (var pn in plan)
        {
            if (pn is not JsonObject p) continue;
            var reqId = J.Int(p["reqId"]);
            var rspId = J.Int(p["rspId"]);
            if (rspId == 0 || reqId == 0) continue;
            var rspFields = p["rspFields"] as JsonArray ?? new JsonArray();
            var reqFields = p["reqFields"] as JsonArray ?? new JsonArray();
            var defaults = new JsonObject();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fn in rspFields)
            {
                if (fn is not JsonObject f) continue;
                var name = J.Str(f["name"]);
                if (name.Length == 0) continue;
                var rep = J.Bool(f["rep"]);
                if (rep) continue;
                var type = J.Str(f["type"]);
                if (type == "string") { defaults[name] = ""; names.Add(name); }
                else if (type == "bool") { defaults[name] = false; names.Add(name); }
                else if (type == "bytes") { defaults[name] = ""; names.Add(name); }
                else if (scalarInt.Contains(type)) { defaults[name] = 0L; names.Add(name); }
            }
            var echo = new List<string>();
            foreach (var rn in reqFields)
            {
                if (rn is not JsonObject rf) continue;
                var name = J.Str(rf["name"]);
                if (name.Length > 0 && names.Contains(name)) echo.Add(name);
            }
            if (echo.Count > 0) echoedGroups++;
            var echoCopy = echo.ToArray();
            // Default strict: unimplemented requests must not look successful. Set WUWA_LEGACY_SKELETON=1
            // to restore the old default/echo response for compatibility with clients/tests that relied
            // on fake successes (official server behavior for unimplemented requests is unverified).
            var strictSkeleton = Environment.GetEnvironmentVariable("WUWA_LEGACY_SKELETON") != "1";
            Register(reqId, ctx =>
            {
                SkeletonHandled++;
                if (strictSkeleton)
                {
                    ctx.Exception($"not implemented: {reqId}");
                    return;
                }
                var req = ctx.Req;
                var outObj = (JsonObject)defaults.DeepClone();
                foreach (var name in echoCopy)
                {
                    if (req.TryGetPropertyValue(name, out var v) && v != null) outObj[name] = v.DeepClone();
                }
                ctx.Respond(outObj);
            });
            reg++;
        }
        Log.Info($"[skeletons] registered {reg} fallback handlers (echo groups {echoedGroups})");
    }

    public void Dispatch(Ctx ctx)
    {
        Received++;
        if (!Handlers.TryGetValue(ctx.MsgId, out var fn))
        {
            Unhandled++;
            ctx.Exception($"unhandled request {ctx.MsgId}");
            return;
        }
        Handled++;
        try { fn(ctx); }
        catch (Exception e)
        {
            Log.Warn($"[dispatch] msg {ctx.MsgId} error: {e.Message}");
            ctx.Exception($"handler error {ctx.MsgId}: {e.Message}");
        }
    }
}

public sealed class GameLink
{
    private readonly Dispatcher _d;
    private readonly PbSchema _pb;
    private readonly GameRuntime _rt;
    public long DecodeFail, DecryptFail, BadType, ReplayRejected;

    public GameLink(Dispatcher d, PbSchema pb, GameRuntime rt) { _d = d; _pb = pb; _rt = rt; }

    public void OnFrame(Session s, Frame f)
    {
        s.FramesIn++;
        if (f.Type != Wire.TYPE_REQUEST)
        {
            BadType++;
            return;
        }
        if (!s.AcceptSeq(f.Seq))
        {
            s.ReplayRejected++; ReplayRejected++;
            return;
        }
        // Lock the CRC mode from the first frame: CRC-enabled clients must keep non-zero CRC for the
        // session; clients with DisableCrc start with a zero CRC. Client evidence: Net.js reads the
        // DisableCrc switch and passes it to KCP connect. Official server behavior is not yet verified.
        if (s.FramesIn == 1 && Environment.GetEnvironmentVariable("WUWA_ALLOW_ZERO_CRC") != "1")
            s.Parser.AcceptZeroCrc = f.Crc == 0;
        byte[] plain;
        try { plain = s.OpenFrame(f); }
        catch (Exception e) { DecryptFail++; Log.Warn($"[link] decrypt fail msgId={f.MsgId}: {e.Message}"); return; }

        JsonObject req;
        try { req = _pb.Decode(f.MsgId, plain); }
        catch (Exception e)
        {
            DecodeFail++;
            Log.Warn($"[link] decode {f.MsgId} fail: {e.Message}");
            var errRid = _d.ResponseOf(f.MsgId); if (errRid == 0) errRid = f.MsgId;
            s.SendFrame(Wire.TYPE_EXCEPTION, (ushort)errRid, f.RpcId, Encoding.UTF8.GetBytes("decode error"));
            return;
        }

        var ctx = new Ctx
        {
            Session = s, MsgId = f.MsgId, RpcId = f.RpcId, Req = req, D = _d,
            Config = _rt.Config, Store = _rt.Store, Pb = _pb, Tokens = _rt.Tokens, Rt = _rt,
            Respond = obj =>
            {
                var rid = _d.ResponseOf(f.MsgId);
                if (rid == 0) { Log.Warn($"[link] no response id for {f.MsgId}"); return; }
                byte[] body;
                try { body = _pb.Encode(rid, obj); }
                catch (Exception e) { Log.Warn($"[link] encode {rid} fail: {e.Message}"); return; }
                s.SendFrame(Wire.TYPE_RESPONSE, (ushort)rid, f.RpcId, body);
            },
            Push = (id, obj) =>
            {
                byte[] body;
                try { body = _pb.Encode(id, obj); }
                catch (Exception e) { Log.Warn($"[link] encode push {id} fail: {e.Message}"); return; }
                s.SendFrame(Wire.TYPE_PUSH, (ushort)id, 0, body);
            },
            Exception = msg =>
            {
                var rid = _d.ResponseOf(f.MsgId); if (rid == 0) rid = f.MsgId;
                s.SendFrame(Wire.TYPE_EXCEPTION, (ushort)rid, f.RpcId, Encoding.UTF8.GetBytes(msg));
            },
        };
        lock (_rt.Gate)
        {
            try { _d.Dispatch(ctx); }
            catch (Exception e) { Log.Warn($"[link] dispatch {f.MsgId} error: {e.Message}"); }
        }
    }
}

public sealed class UdpKcpServer
{
    private readonly GameRuntime _rt;
    private Socket? _sock;
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _perIp = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Timer? _timer;
    public int Port { get; }
    public int MaxSessions { get; }
    public int MaxPerIp { get; }
    public long IdleMs { get; }
    public long PacketsIn, PacketsOut, SessionsCreated, SessionsDroppedLimit, SessionsDroppedIdle;

    public UdpKcpServer(GameRuntime rt, int port)
    {
        _rt = rt; Port = port;
        MaxSessions = int.TryParse(Environment.GetEnvironmentVariable("WUWA_MAX_SESSIONS"), out var ms) && ms > 0 ? ms : 2000;
        MaxPerIp = int.TryParse(Environment.GetEnvironmentVariable("WUWA_MAX_SESSIONS_PER_IP"), out var mp) && mp > 0 ? mp : 16;
        IdleMs = long.TryParse(Environment.GetEnvironmentVariable("WUWA_IDLE_MS"), out var idle) && idle > 0 ? idle : 600000;
    }

    public void Start()
    {
        var bind = _rt.KcpBind;
        _sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _sock.Bind(new IPEndPoint(IPAddress.Parse(bind), Port));
        _cts = new CancellationTokenSource();
        _ = Task.Run(ReceiveLoop);
        _timer = new Timer(_ => Tick(), null, 10, 10);
        Log.Info($"[kcp] game link ready on {Port}/udp (bind {bind}, maxSessions={MaxSessions}, perIp={MaxPerIp}, idle={IdleMs}ms)");
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _timer?.Dispose(); } catch { }
        try { _sock?.Close(); } catch { }
        lock (_gate) { _sessions.Clear(); _perIp.Clear(); }
    }

    private async Task ReceiveLoop()
    {
        var buf = new byte[65535];
        var any = new IPEndPoint(IPAddress.Any, 0);
        while (_cts is { IsCancellationRequested: false })
        {
            try
            {
                var res = await _sock!.ReceiveFromAsync(new ArraySegment<byte>(buf), SocketFlags.None, any, _cts.Token);
                var msg = new byte[res.ReceivedBytes];
                Buffer.BlockCopy(buf, 0, msg, 0, msg.Length);
                OnDatagram(msg, (IPEndPoint)res.RemoteEndPoint);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception e) { Log.Warn($"[udp] recv error: {e.Message}"); await Task.Delay(50); }
        }
    }

    public void OnDatagram(byte[] msg, IPEndPoint remote)
    {
        PacketsIn++;
        lock (_gate)
        {
            var key = remote.ToString();
            if (!_sessions.TryGetValue(key, out var s))
            {
                if (msg.Length < Kcp.IKCP_OVERHEAD) return; // never create a session from a runt packet
                var conv = BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(0, 4));
                s = CreateSession(remote, key, conv);
                if (s is null) return;
            }
            else if (msg.Length >= 4)
            {
                var conv = BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(0, 4));
                if (conv != s.Kcp!.Conv)
                {
                    // Client restarted on the same NAT port with a new conv: allow quick re-creation after a short grace.
                    if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - s.LastActive > 3000)
                    {
                        RemoveSession(key);
                        s = CreateSession(remote, key, conv);
                        if (s is null) return;
                    }
                    else return;
                }
            }
            s.LastActive = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var rc = s.Kcp!.Input(msg);
            if (rc < 0 && Environment.GetEnvironmentVariable("WUWA_VERBOSE") == "1") Log.Warn($"[udp] input rc={rc} conv={s.Kcp.Conv} from {key}");
            Drain(s);
        }
    }

    private Session? CreateSession(IPEndPoint remote, string key, uint conv)
    {
        var ip = remote.Address.ToString();
        _perIp.TryGetValue(ip, out var cnt);
        if (_sessions.Count >= MaxSessions || cnt >= MaxPerIp)
        {
            SessionsDroppedLimit++;
            return null;
        }
        var kcp = new Kcp(conv, outBuf =>
        {
            PacketsOut++;
            try { _sock?.SendTo(outBuf, remote); } catch { }
        });
        kcp.NoDelay(1, 10, 2, true);
        kcp.SetWndSize(256, 256);
        kcp.SetMtu(1400);
        kcp.SetStream(true);
        var s = new Session
        {
            Key = key, Remote = remote, Kcp = kcp, Parser = new FrameParser(),
            LastActive = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), IsKcp = true,
        };
        _sessions[key] = s;
        _perIp[ip] = cnt + 1;
        SessionsCreated++;
        if (Environment.GetEnvironmentVariable("WUWA_QUIET") != "1")
            Log.Info($"[udp] new session conv={conv} from {key}");
        return s;
    }

    private void RemoveSession(string key)
    {
        if (!_sessions.TryGetValue(key, out var old)) return;
        _sessions.Remove(key);
        var ip = old.Remote?.Address.ToString() ?? "";
        if (_perIp.TryGetValue(ip, out var cnt))
        {
            if (cnt <= 1) _perIp.Remove(ip); else _perIp[ip] = cnt - 1;
        }
    }

    private void Drain(Session s)
    {
        if (s.Kcp is null) return;
        for (; ; )
        {
            var chunk = s.Kcp.Recv();
            if (chunk is null) break;
            var frames = s.Parser.Push(chunk);
            foreach (var f in frames)
            {
                try { _rt.Link!.OnFrame(s, f); }
                catch (Exception e) { Log.Warn($"[udp] onFrame error {e.Message}"); }
            }
        }
    }

    private void Tick()
    {
        lock (_gate)
        {
            if (_sessions.Count == 0) return;
            var now = (uint)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            List<string>? expired = null;
            foreach (var (key, s) in _sessions)
            {
                try
                {
                    s.Kcp!.Update(now);
                    Drain(s);
                }
                catch (Exception e) { Log.Warn($"[kcp] tick error {e.Message}"); }
                if (nowMs - s.LastActive > IdleMs)
                {
                    expired ??= new();
                    expired.Add(key);
                }
            }
            if (expired != null)
            {
                foreach (var k in expired) { SessionsDroppedIdle++; RemoveSession(k); }
            }
        }
    }

    public int SessionCount { get { lock (_gate) return _sessions.Count; } }
    public object Sync => _gate;

    /// <summary>Distinct player ids with at least one authenticated online session.</summary>
    public List<long> OnlinePlayerIds()
    {
        lock (_gate)
        {
            return _sessions.Values.Where(s => s.AccountId != null && s.PlayerId > 0)
                .Select(s => s.PlayerId).Distinct().ToList();
        }
    }

    /// <summary>Pushes a server notification to every online session bound to the player. Never call while holding GameRuntime.Gate.</summary>
    public int PushToPlayer(long playerId, int msgId, JsonObject obj, PbSchema pb)
    {
        byte[] body;
        try { body = pb.Encode(msgId, obj); }
        catch (Exception e) { Log.Warn($"[push] encode {msgId} failed: {e.Message}"); return 0; }
        lock (_gate)
        {
            var n = 0;
            foreach (var s in _sessions.Values)
            {
                if (s.PlayerId != playerId || s.AccountId is null) continue;
                try { s.SendFrame(Wire.TYPE_PUSH, (ushort)msgId, 0, body); n++; }
                catch (Exception e) { Log.Warn($"[push] send {msgId} failed: {e.Message}"); }
            }
            return n;
        }
    }
    public bool HasSession(Session s) { lock (_gate) return _sessions.TryGetValue(s.Key, out var cur) && ReferenceEquals(cur, s); }
}


/// <summary>Deterministic self-test for Session.AcceptSeq; run with WUWA_SELFTEST_SEQ=1.</summary>
public static class SeqWindowSelfTest
{
    public static int Run()
    {
        int pass = 0, fail = 0;
        void Expect(Session s, uint seq, bool want, string name)
        {
            var got = s.AcceptSeq(seq);
            if (got == want) { pass++; Console.WriteLine($"  ok   {name}"); }
            else { fail++; Console.WriteLine($"  FAIL {name} seq={seq} want={want} got={got}"); }
        }
        // first frame, zero, duplicate
        var a = new Session();
        Expect(a, 0, false, "seq 0 rejected");
        Expect(a, 1, true, "first seq 1 accepted");
        Expect(a, 1, false, "duplicate seq 1 rejected");
        Expect(a, 2, true, "seq 2 accepted");
        // 64-frame boundary: max=1064, diff 63 accepted once, diff 64 rejected, duplicate of 63 rejected
        var b = new Session();
        Expect(b, 1000, true, "boundary first seq 1000");
        Expect(b, 1064, true, "forward gap 64 accepted");
        Expect(b, 1001, true, "diff 63 out-of-order accepted");
        Expect(b, 1001, false, "diff 63 duplicate rejected");
        Expect(b, 1000, false, "diff 64 old seq rejected");
        // wrap: Int32Max -> 1, stale pre-wrap values cannot reset/advance window
        var c = new Session();
        Expect(c, 2147483646, true, "pre-wrap first");
        Expect(c, 2147483647, true, "Int32Max accepted");
        Expect(c, 1, true, "wrap to seq 1 accepted");
        Expect(c, 2, true, "post-wrap seq 2 accepted");
        Expect(c, 2147483647, false, "stale pre-wrap max rejected after wrap");
        Expect(c, 1, false, "post-wrap duplicate seq 1 rejected");
        Expect(c, 3, true, "post-wrap seq 3 accepted");
        // forged far-future seq cannot reset window
        var d = new Session();
        Expect(d, 10, true, "jump first");
        Expect(d, 2000010, false, "forward gap > 1,000,000 rejected");
        Expect(d, 11, true, "normal seq 11 after rejected jump");
        Expect(d, 11, false, "duplicate seq 11 rejected");
        // stale pre-wrap seq after wrap cannot jump the window
        var e = new Session();
        Expect(e, 2147483647, true, "wrap first max");
        Expect(e, 1, true, "wrap first 1");
        Expect(e, 900000001, false, "stale high seq after wrap (gap > cap) rejected");
        Console.WriteLine($"[seq-selftest] {pass} 通过 / {fail} 失败");
        return fail == 0 ? 0 : 1;
    }
}
