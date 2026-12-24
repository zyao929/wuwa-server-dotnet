using System.Text.Json.Nodes;

namespace Wuwa;

public sealed class GameRuntime
{
    public PbSchema Pb { get; }
    public GameConfig Config { get; }
    public PlayerStore Store { get; }
    public TokenStore Tokens { get; } = new();
    public Dispatcher Dispatcher { get; }
    public GameLink Link { get; private set; } = null!;
    public UdpKcpServer? Kcp { get; private set; }
    public object Gate { get; } = new();
    public bool DevMode { get; }
    public bool ProtocolV4 { get; }
    public string? DevToken { get; }
    public int EncryptType { get; }
    public string Host { get; }
    public string HttpBind { get; }
    public string KcpBind { get; }
    public int HttpPort { get; }
    public int HttpsPort { get; }
    public int GatewayPort { get; }
    public int KcpPort { get; }
    public bool HttpsEnabled { get; }
    public bool LegacyPorts { get; }
    public int LoginRpm { get; }

    public GameRuntime()
    {
        DevMode = Environment.GetEnvironmentVariable("WUWA_DEV_MODE") == "1";
        ProtocolV4 = Environment.GetEnvironmentVariable("WUWA_PROTOCOL") == "4.0";
        DevToken = Environment.GetEnvironmentVariable("WUWA_DEV_TOKEN");
        // Secure default: AES handshake in production; plaintext only in dev/test mode or when explicitly set to 0.
        var encEnv = Environment.GetEnvironmentVariable("WUWA_ENCRYPT_TYPE");
        EncryptType = encEnv == "2" ? 2 : encEnv == "0" ? 0 : (DevMode ? 0 : 2);
        Host = Environment.GetEnvironmentVariable("WUWA_HOST") ?? "127.0.0.1";
        HttpBind = Environment.GetEnvironmentVariable("WUWA_HTTP_BIND") ?? "127.0.0.1";
        KcpBind = Environment.GetEnvironmentVariable("WUWA_KCP_BIND") ?? "127.0.0.1";
        HttpPort = ParsePort("WUWA_HTTP_PORT", 5500);
        HttpsPort = ParsePort("WUWA_HTTPS_PORT", 443);
        GatewayPort = ParsePort("WUWA_GW_PORT", 10012);
        KcpPort = ParsePort("WUWA_KCP_PORT", 13100);
        HttpsEnabled = Environment.GetEnvironmentVariable("WUWA_HTTPS") != "0" && File.Exists(Path.Combine(Paths.DataDir, "cert", "login.pfx"));
        LegacyPorts = Environment.GetEnvironmentVariable("WUWA_LEGACY_PORTS") == "1";
        LoginRpm = int.TryParse(Environment.GetEnvironmentVariable("WUWA_LOGIN_RPM"), out var rpm) ? rpm : 30;

        var schemaPath = ProtocolV4 ? Path.Combine(Paths.ProtocolDir, "candidate_4_0", "protocol_schema.json") : Path.Combine(Paths.ProtocolDir, "protocol_schema.json");
        Pb = PbSchema.Load(schemaPath);
        Config = new GameConfig();
        Store = new PlayerStore();
        var netdefPath = ProtocolV4 ? Path.Combine(Paths.DataDir, "candidate_4_0", "netdef.json") : null;
        Dispatcher = new Dispatcher(Pb, Config, netdefPath);
        Log.Info($"[boot] proto {Pb.Messages.Count} messages / config {Config.TableCount} tables / players {Store.AllIds.Count}");
        Dispatcher.InstallSkeletons();
        Services.RegisterAll(this);
        Log.Info($"[boot] handlers registered: {Dispatcher.Handlers.Count}");
    }

    private static int ParsePort(string env, int def) => int.TryParse(Environment.GetEnvironmentVariable(env), out var v) && v > 0 ? v : def;

    private Timer? _mailSweep;

    public void Start()
    {
        Link = new GameLink(Dispatcher, Pb, this);
        Kcp = new UdpKcpServer(this, KcpPort);
        Kcp.Start();
        var sweepMs = long.TryParse(Environment.GetEnvironmentVariable("WUWA_MAIL_SWEEP_MS"), out var ms) && ms >= 100 ? ms : 15000;
        _mailSweep = new Timer(_ => SweepExpiredMails(), null, sweepMs, sweepMs);
        Log.Info($"[boot] mode={(DevMode ? "dev" : "prod")} encryption={(EncryptType == 2 ? "AES-256-ECB" : "plain")} host={Host} http(local)={HttpPort} fetchHost={Host} legacyPorts={LegacyPorts}");
    }

    /// <summary>Periodic mailbox expiry: removes expired mails and notifies online sessions with 29079 (Proto_OverTime).</summary>
    private void SweepExpiredMails()
    {
        try
        {
            var kcp = Kcp;
            if (kcp is null) return;
            var online = kcp.OnlinePlayerIds();
            if (online.Count == 0) return;
            var deleted = new List<(long playerId, string id)>();
            lock (Gate)
            {
                foreach (var pid in online)
                {
                    var p = Store.Get(pid);
                    if (p is null) continue;
                    var removed = MailService.PurgeExpired(p);
                    if (removed.Count == 0) continue;
                    Store.Save(p);
                    foreach (var id in removed) deleted.Add((pid, id));
                }
            }
            foreach (var (pid, id) in deleted)
                MailService.PushDeleteNotify(this, pid, id, MailService.DELETE_REASON_OVERTIME);
        }
        catch (Exception e) { Log.Warn($"[mail] sweep error: {e.Message}"); }
    }

    public void Stop()
    {
        try { _mailSweep?.Dispose(); } catch { }
        try { Kcp?.Stop(); } catch { }
    }
}
