using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Wuwa;

public sealed class LoginRateLimiter
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (int N, long Reset)> _map = new();
    private readonly int _limit;
    public LoginRateLimiter(int perMinute) => _limit = perMinute;

    public bool Limited(string ip)
    {
        if (_limit <= 0) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_gate)
        {
            if (!_map.TryGetValue(ip, out var rec) || now >= rec.Reset)
            {
                _map[ip] = (1, now + 60000);
                if (_map.Count > 10000) { foreach (var k in _map.Where(kv => kv.Value.Reset <= now).Select(kv => kv.Key).ToList()) _map.Remove(k); }
                return false;
            }
            rec.N++;
            _map[ip] = rec;
            return rec.N > _limit;
        }
    }
}

public static class LoginHttpServer
{
    private static readonly byte[] IndexKey = Convert.FromHexString("b7e004bb9486769cf4eada26a276a32cc6aef402609b24ef561cfd56d19fd7ed");
    private static readonly byte[] IndexIv = Convert.FromHexString("7e9adce65056003401eed8a6d11d89c5");
    private static JsonObject? _officialIndex;
    private static readonly object HttpGate = new();
    private static readonly object LoginNonceGate = new();
    private static readonly Dictionary<string, long> LoginNonces = new();

    private static string HostBase(GameRuntime rt) => $"http://{rt.Host}:{rt.HttpPort}";

    private static byte[] AesCbc(bool encrypt, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = IndexKey; aes.IV = IndexIv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
        using var t = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor();
        return t.TransformFinalBlock(data, 0, data.Length);
    }

    private static JsonObject? LoadOfficialIndex()
    {
        if (_officialIndex != null) return _officialIndex;
        var f = Path.Combine(Paths.DataDir, "cdn_cache", "index_official.b64");
        if (!File.Exists(f)) return null;
        try
        {
            var b64 = File.ReadAllText(f).Trim();
            var plain = AesCbc(false, Convert.FromBase64String(b64));
            _officialIndex = JsonNode.Parse(Encoding.UTF8.GetString(plain)) as JsonObject;
        }
        catch (Exception e) { Log.Warn($"[cdn] official index decrypt failed: {e.Message}"); }
        return _officialIndex;
    }

    private static string BuildEncryptedIndex(GameRuntime rt, string urlPath)
    {
        var doc = LoadOfficialIndex();
        if (doc is null) return "";
        var d = doc["default"] as JsonObject ?? doc;
        var baseUrl = HostBase(rt);
        var oldLogin = d["LoginServers"] as JsonArray;
        var oldFirst = oldLogin is { Count: > 0 } ? oldLogin[0] as JsonObject : null;
        var loginId = oldFirst?["id"]?.ToString() ?? "local";
        var loginName = oldFirst?["name"]?.ToString() ?? "鸣潮";
        d["LoginServers"] = new JsonArray
        {
            new JsonObject
            {
                ["LoginUrl"] = new JsonArray(JsonValue.Create(baseUrl)),
                ["PingUrl"] = rt.Host,
                ["id"] = loginId,
                ["ip"] = baseUrl,
                ["name"] = loginName,
            }
        };
        d["CdnUrl"] = new JsonArray { new JsonObject { ["url"] = $"{baseUrl}/prod/client/", ["weight"] = 1 } };
        d["SecondaryUrl"] = new JsonArray();
        d["UdpPort"] = new JsonArray(JsonValue.Create((long)rt.KcpPort));
        d["UdpDelay"] = new JsonObject { ["CN"] = new JsonObject { ["Probe"] = new JsonArray(), ["ProbeInterval"] = 60, ["ProbeOpen"] = false } };
        d["MixUri"] ??= "kbPMKpDKmsKhEOtqa6C87q4MzxVaWQmc";
        d["ResUri"] ??= "kbPMKpDKmsKhEOtqa6C87q4MzxVaWQmc";
        d["ServerTimeUrl"] = new JsonArray(JsonValue.Create($"{baseUrl}/api/ping"));
        d["NoticeUrl"] = baseUrl;
        foreach (var key in new[] { "PackageUpdateDescUrl", "ParallelPackageDescUrl", "PackageUpdateUrl" })
            if (d[key] is JsonObject) d[key] = new JsonObject { ["MainUrl"] = $"{baseUrl}/config.json", ["SubUrl"] = $"{baseUrl}/config.json" };
        if (d["LogReport"] is JsonObject) d["LogReport"] = new JsonObject { ["MainUrl"] = $"{baseUrl}/api/ping", ["SubUrl"] = $"{baseUrl}/api/ping" };
        d["UrlPath"] = urlPath;
        doc["ModifyTime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var text = J.ToJson(doc, true);
        return Convert.ToBase64String(AesCbc(true, Encoding.UTF8.GetBytes(text)));
    }

    private static JsonObject Login(GameRuntime rt, LoginRateLimiter rl, HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "-";
        if (rl.Limited(ip))
        {
            return new JsonObject { ["code"] = 429, ["success"] = false, ["msg"] = "too many login attempts, retry later" };
        }
        var userId = ctx.Request.Query["userId"].FirstOrDefault();
        if (string.IsNullOrEmpty(userId))
            return new JsonObject { ["code"] = 1, ["success"] = false, ["msg"] = "userId required" };
        var userName = ctx.Request.Query["userName"].FirstOrDefault();
        if (string.IsNullOrEmpty(userName)) userName = userId;
        var traceId = ctx.Request.Query["loginTraceId"].FirstOrDefault() ?? "local";
        // Optional trusted-login mode for deployments: HMAC-SHA256(secret, userId|ts). The stock 3.8
        // launcher only submits userId, so this stays opt-in via WUWA_LOGIN_SECRET and is not claimed
        // as official account authentication.
        var loginSecret = Environment.GetEnvironmentVariable("WUWA_LOGIN_SECRET");
        if (!string.IsNullOrEmpty(loginSecret))
        {
            var tsRaw = ctx.Request.Query["ts"].FirstOrDefault() ?? "";
            var nonce = ctx.Request.Query["nonce"].FirstOrDefault() ?? "";
            var sign = ctx.Request.Query["sign"].FirstOrDefault() ?? "";
            if (!long.TryParse(tsRaw, out var ts)) { return new JsonObject { ["code"] = 401, ["success"] = false, ["msg"] = "invalid login ts" }; }
            if (nonce.Length is < 8 or > 64 || !nonce.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'))
                return new JsonObject { ["code"] = 401, ["success"] = false, ["msg"] = "invalid login nonce" };
            if (ts > 100000000000L) ts /= 1000;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (Math.Abs(now - ts) > 300) { return new JsonObject { ["code"] = 401, ["success"] = false, ["msg"] = "login ts expired" }; }
            // Signature binds userId, timestamp and one-time nonce; the nonce is recorded only after
            // the signature verifies, and expired records are pruned. This is a custom optional login
            // credential, not the official 3.8 account protocol.
            var expect = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(loginSecret), Encoding.UTF8.GetBytes(userId + "|" + tsRaw + "|" + nonce))).ToLowerInvariant();
            var got = sign.ToLowerInvariant();
            if (got.Length != expect.Length || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(got), Encoding.ASCII.GetBytes(expect)))
                return new JsonObject { ["code"] = 401, ["success"] = false, ["msg"] = "invalid login signature" };
            lock (LoginNonceGate)
            {
                foreach (var k in LoginNonces.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) LoginNonces.Remove(k);
                var nonceKey = userId + "|" + nonce;
                if (LoginNonces.ContainsKey(nonceKey))
                    return new JsonObject { ["code"] = 401, ["success"] = false, ["msg"] = "login nonce replay" };
                LoginNonces[nonceKey] = now + 300;
            }
        }
        if (userId.Length is < 1 or > 32 || !userId.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'))
        {
            return new JsonObject { ["code"] = 1, ["success"] = false, ["msg"] = "invalid userId" };
        }
        if (userName.Length > 64) userName = userName[..64];
        var token = rt.Tokens.Issue(userId, userName, ip);
        return new JsonObject
        {
            ["code"] = 0, ["success"] = true, ["msg"] = "ok", ["token"] = token,
            ["userData"] = new JsonObject { ["uid"] = userId, ["name"] = userName, ["trace"] = traceId }.ToJsonString(),
            ["userId"] = userId, ["userName"] = userName,
            ["udpHosts"] = new JsonArray { new JsonObject { ["host"] = rt.Host, ["port"] = rt.KcpPort } },
            ["tcpHosts"] = new JsonArray(),
            ["tcpRatio"] = 0, ["gatewayLatencyConfig"] = new JsonObject(),
        };
    }

    public static async Task RunAsync(GameRuntime rt, CancellationToken ct)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(o =>
        {
            o.Limits.MaxRequestBodySize = 64 * 1024;
            o.Limits.MaxConcurrentConnections = 512;
            o.AddServerHeader = false;
        });
        var bindIp = IPAddress.TryParse(rt.HttpBind, out var parsed) ? parsed : IPAddress.Loopback;
        var httpsPort = rt.HttpsPort;
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(bindIp, rt.HttpPort);
            if (rt.HttpsEnabled)
            {
                var pfx = Path.Combine(Paths.DataDir, "cert", "login.pfx");
                var passFile = Path.Combine(Paths.DataDir, "cert", "pass.txt");
                var pass = Environment.GetEnvironmentVariable("WUWA_PFX_PASS");
                if (string.IsNullOrEmpty(pass) && File.Exists(passFile)) pass = File.ReadAllText(passFile).Trim();
                if (!string.IsNullOrEmpty(pass))
                {
                    try
                    {
                        if (httpsPort < 1024 && !CanBind(httpsPort)) httpsPort = 8443;
                        o.Listen(bindIp, httpsPort, l => l.UseHttps(pfx, pass));
                        Log.Info($"[https] listen {bindIp}:{httpsPort}");
                    }
                    catch (Exception e) { Log.Warn($"[https] disabled: {e.Message}"); }
                }
            }
        });
        var app = builder.Build();
        var rl = new LoginRateLimiter(rt.LoginRpm);
        app.Run(async ctx =>
        {
            var path = ctx.Request.Path.Value ?? "/";
            var method = ctx.Request.Method;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            if (path == "/admin/mail/send")
            {
                await HandleAdminSend(rt, ctx);
                return;
            }
            if (method != "GET")
            {
                ctx.Response.StatusCode = 405;
                await WriteJson(ctx, new JsonObject { ["code"] = 405, ["msg"] = "method not allowed" });
                return;
            }
            if (path == "/api/ping")
            {
                await WriteJson(ctx, new JsonObject { ["code"] = 0, ["msg"] = "ok", ["data"] = new JsonObject { ["time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() } });
                return;
            }
            if (path == "/api/login" || path == "/api/CopyUserLogin")
            {
                var o = Login(rt, rl, ctx);
                ctx.Response.StatusCode = J.Int(o["code"]) == 429 ? 429 : 200;
                await WriteJson(ctx, o);
                return;
            }
            if (path == "/health")
            {
                await WriteJson(ctx, new JsonObject { ["code"] = 0, ["msg"] = "ok", ["sessions"] = rt.Kcp?.SessionCount ?? 0, ["players"] = rt.Store.AllIds.Count });
                return;
            }
            if (path == "/api/getResourcePackageInfo")
            {
                await WriteJson(ctx, new JsonObject { ["code"] = 0, ["success"] = true, ["msg"] = "ok", ["data"] = new JsonObject { ["packages"] = new JsonArray() } });
                return;
            }
            if (path == "/config.json" || (path.EndsWith("/Android/config.json") && path.Count(c => c == '/') == 3))
            {
                var baseUrl = HostBase(rt);
                await WriteJson(ctx, new JsonObject
                {
                    ["PackageVersion"] = "3.8.0", ["ChangeList"] = 9371049,
                    ["ResVersions"] = new JsonObject { ["launcher"] = "3.8.4", ["resource"] = "3.8.0", ["zh"] = "3.8.0", ["en"] = "3.8.0" },
                    ["CdnUrl"] = baseUrl,
                    ["LoginServers"] = new JsonArray { new JsonObject { ["LoginUrl"] = baseUrl, ["Name"] = "local" } },
                });
                return;
            }
            // /prod/client/{UrlPath}/index.json or /{UrlPath}/index.json
            var idxPath = path.StartsWith("/prod/client/", StringComparison.Ordinal) ? path["/prod/client/".Length..] : path.TrimStart('/');
            var parts = idxPath.Split('/');
            if (parts.Length == 2 && parts[1] == "index.json" && parts[0].Length is >= 8 and <= 64 && parts[0].All(char.IsLetterOrDigit))
            {
                string b64;
                lock (HttpGate) b64 = BuildEncryptedIndex(rt, parts[0]);
                if (b64.Length > 0)
                {
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    await ctx.Response.WriteAsync(b64);
                    return;
                }
                var baseUrl = HostBase(rt);
                await WriteJson(ctx, new JsonObject
                {
                    ["LoginServers"] = new JsonArray { new JsonObject { ["LoginUrl"] = new JsonArray(JsonValue.Create(baseUrl)), ["PingUrl"] = rt.Host, ["ip"] = baseUrl, ["name"] = "鸣潮" } },
                    ["LoginUrl"] = baseUrl, ["UdpPort"] = new JsonArray(JsonValue.Create((long)rt.KcpPort)),
                    ["ResUri"] = $"{baseUrl}/prod/client/", ["MixUri"] = $"{baseUrl}/prod/client/",
                    ["CdnUrl"] = new JsonArray { new JsonObject { ["url"] = $"{baseUrl}/prod/client/", ["weight"] = 1 } },
                    ["UrlPath"] = parts[0], ["PackageVersion"] = "3.8.0", ["ChangeList"] = 9371049,
                });
                return;
            }
            ctx.Response.StatusCode = 404;
            await WriteJson(ctx, new JsonObject { ["code"] = 404, ["msg"] = $"no route {path}" });
        });
        app.Lifetime.ApplicationStopping.Register(() => rt.Stop());
        Log.Info($"[http] listen {rt.HttpBind}:{rt.HttpPort}（/api/ping, /api/login, /health, CDN index）");
        await app.RunAsync(ct);
    }

    private static async Task HandleAdminSend(GameRuntime rt, HttpContext ctx)
    {
        var token = Environment.GetEnvironmentVariable("WUWA_ADMIN_TOKEN");
        if (string.IsNullOrEmpty(token))
        {
            ctx.Response.StatusCode = 404;
            await WriteJson(ctx, new JsonObject { ["code"] = 404, ["msg"] = "admin endpoint disabled" });
            return;
        }
        if (ctx.Request.Method != "POST")
        {
            ctx.Response.StatusCode = 405;
            await WriteJson(ctx, new JsonObject { ["code"] = 405, ["msg"] = "method not allowed" });
            return;
        }
        var given = ctx.Request.Headers["X-Admin-Token"].FirstOrDefault() ?? "";
        if (!MailService.ConstantTimeEquals(given, token))
        {
            ctx.Response.StatusCode = 403;
            await WriteJson(ctx, new JsonObject { ["code"] = 403, ["msg"] = "forbidden" });
            return;
        }
        string bodyText;
        using (var sr = new StreamReader(ctx.Request.Body, System.Text.Encoding.UTF8))
            bodyText = await sr.ReadToEndAsync();
        JsonObject? req;
        try { req = JsonNode.Parse(bodyText) as JsonObject; }
        catch { req = null; }
        if (req is null)
        {
            ctx.Response.StatusCode = 400;
            await WriteJson(ctx, new JsonObject { ["code"] = 1, ["msg"] = "invalid json body" });
            return;
        }
        var playerId = J.Long(req["playerId"]);
        if (playerId <= 0)
        {
            ctx.Response.StatusCode = 400;
            await WriteJson(ctx, new JsonObject { ["code"] = 1, ["msg"] = "playerId required" });
            return;
        }
        JsonObject spec;
        var tplKey = J.Str(req["template"]);
        if (tplKey.Length > 0)
        {
            var tpl = MailService.GetTemplate(tplKey);
            if (tpl is null)
            {
                ctx.Response.StatusCode = 404;
                await WriteJson(ctx, new JsonObject { ["code"] = 404, ["msg"] = $"mail template not found: {tplKey}" });
                return;
            }
            spec = (JsonObject)tpl.DeepClone();
            foreach (var key in new[] { "configId", "level", "title", "content", "sender", "attachments", "expireSeconds", "interval" })
                if (req[key] is { } v) spec[key] = v.DeepClone();
        }
        else
        {
            spec = (JsonObject)req.DeepClone();
            spec.Remove("playerId");
            spec.Remove("template");
            spec.Remove("push");
            spec.Remove("reason");
        }
        JsonObject? mail = null;
        int err = 0;
        var playerFound = false;
        var saved = true;
        lock (rt.Gate)
        {
            var p = rt.Store.Get(playerId);
            if (p is not null)
            {
                playerFound = true;
                mail = MailService.Send(p, spec, out err);
                if (mail is not null) saved = rt.Store.Save(p);
            }
        }
        if (mail is not null && !saved)
        {
            ctx.Response.StatusCode = 500;
            await WriteJson(ctx, new JsonObject { ["code"] = 500, ["msg"] = "save failed", ["playerId"] = playerId });
            return;
        }
        if (!playerFound)
        {
            ctx.Response.StatusCode = 404;
            await WriteJson(ctx, new JsonObject { ["code"] = 404, ["msg"] = "player not found" });
            return;
        }
        if (mail is null)
        {
            await WriteJson(ctx, new JsonObject { ["code"] = err, ["msg"] = "send mail failed", ["playerId"] = playerId });
            return;
        }
        var reason = J.Int(req["reason"], MailService.ADD_REASON_PUBLIC);
        var push = J.Bool(req["push"], true);
        var pushed = 0;
        if (push && rt.Kcp != null) pushed = MailService.PushNewMail(rt, playerId, mail, reason);
        await WriteJson(ctx, new JsonObject
        {
            ["code"] = 0, ["msg"] = "ok", ["playerId"] = playerId, ["mailId"] = J.Str(mail["id"]),
            ["mail"] = MailService.ToL5s(mail), ["pushed"] = pushed,
        });
    }

    private static async Task WriteJson(HttpContext ctx, JsonObject o)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsync(J.ToJson(o));
    }

    private static bool CanBind(int port)
    {
        try
        {
            using var l = new System.Net.Sockets.TcpListener(IPAddress.Any, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }
    }
}
