using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Mail system implemented against the 3.8 client contract (MailController.js / MailModel.js / Protocol.js):
///   20227 read -> 23666 Fss, 15409 pick attachments -> 26747 _Dss, 20816 favorite -> 17919 Tsy,
///   23960 delete -> 22089 jss; push 20632 (mail list), 21273 (new mail), 29079 (delete notify).
/// Status bits (L5s.Y4n): bit0 = read/scanned, bit1 = attachments taken, bit2 = favorite.
/// </summary>
public static class MailService
{
    public const int OK = 0;
    public const int ERR_NOT_EXIST = 400004;
    public const int ERR_ALREADY_READ = 400005;
    public const int ERR_NO_MAIL_CAN_GET = 400006;
    public const int ERR_NO_ATTACHMENT = 400007;
    public const int ERR_ATTACHMENT_ALREADY_GET = 400008;
    public const int ERR_ATTACHMENT_NOT_GET = 400009;
    public const int ERR_MAIL_NOT_READ = 400010;
    public const int ERR_NO_MAIL_CAN_DELETE = 400011;
    public const int ERR_ITEM_BAG_FULL = 400012;
    public const int ERR_FUNC_NOT_OPEN = 400013;
    public const int ERR_MAIL_OVER_SIZE = 400014;
    public const int ERR_TAKE_LIMIT = 400015;
    public const int ERR_ATTACHMENT_INVALID_COUNT = 400016;
    public const int ERR_ATTACHMENT_ITEM_NO_CONF = 400017;
    public const int ERR_MAIL_NO_CONF = 400018;
    public const int ERR_OUT_OF_DATE = 10000; // MailController.js maps 10000 -> MailOutOfDate
    public const long STATE_READ = 1, STATE_TAKEN = 2, STATE_FAVORITE = 4;
    public const int ADD_REASON_PUBLIC = 2;           // R5s.Proto_Public
    public const int ADD_REASON_OFFLINE_EVENT = 3;    // R5s.Proto_OfflineEventAdd
    public const int DELETE_REASON_OVERTIME = 0;      // I5s.Proto_OverTime
    public const int DELETE_REASON_OVER_SIZE = 1;     // I5s.Proto_OverSize
    public const int DELETE_REASON_OFFLINE_EVENT = 2; // I5s.Proto_OfflineEvent
    public const int DELETE_REASON_PUBLIC_CANCELLED = 3; // I5s.Proto_PublicCancelled
    public const int DELETE_REASON_PLAYER_DELETE = 4; // I5s.Proto_PlayerDelete

    private sealed class Limits
    {
        public int MailSize = 100;
        public int FavoriteSize = 100;
        public int TakeLimit = 100;
        public int MaxAttachments = 20;
        public int MaxTitleLength = 128;
        public int MaxContentLength = 8192;
    }

    private static Limits? _limits;
    private static JsonObject? _templates;
    private static readonly object CfgGate = new();

    private static string DataFile(string name) => Path.Combine(Paths.DataDir, name);

    private static Limits GetLimits()
    {
        lock (CfgGate)
        {
            if (_limits != null) return _limits;
            var l = new Limits();
            var f = DataFile("mail_config.json");
            if (File.Exists(f))
            {
                try
                {
                    var o = J.ReadObjFile(f);
                    l.MailSize = J.Int(o["mailSize"], l.MailSize);
                    l.FavoriteSize = J.Int(o["favoriteSize"], l.FavoriteSize);
                    l.TakeLimit = J.Int(o["takeLimit"], l.TakeLimit);
                    l.MaxAttachments = J.Int(o["maxAttachments"], l.MaxAttachments);
                    l.MaxTitleLength = J.Int(o["maxTitleLength"], l.MaxTitleLength);
                    l.MaxContentLength = J.Int(o["maxContentLength"], l.MaxContentLength);
                }
                catch (Exception e) { Log.Warn($"mail_config.json: {e.Message}"); }
            }
            l.MailSize = Math.Clamp(l.MailSize, 1, 1000);
            l.FavoriteSize = Math.Clamp(l.FavoriteSize, 0, l.MailSize);
            l.TakeLimit = Math.Clamp(l.TakeLimit, 1, 1000);
            l.MaxAttachments = Math.Clamp(l.MaxAttachments, 0, 50);
            return _limits = l;
        }
    }

    public static JsonObject Templates()
    {
        lock (CfgGate)
        {
            if (_templates != null) return _templates;
            var f = DataFile("mail_templates.json");
            if (File.Exists(f))
            {
                try { _templates = J.ReadObjFile(f); }
                catch (Exception e) { Log.Warn($"mail_templates.json: {e.Message}"); }
            }
            return _templates ??= new JsonObject();
        }
    }

    public static JsonObject? GetTemplate(string key) => Templates()[key] as JsonObject;

    private static long NowSec() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static long _nextMailId = -1;

    /// <summary>Globally unique numeric mail id (fits int32 for the lbs map).</summary>
    private static string NextMailId()
    {
        lock (CfgGate)
        {
            if (_nextMailId < 0)
            {
                var f = DataFile("mail_next_id.txt");
                long stored = 0;
                if (File.Exists(f)) long.TryParse(File.ReadAllText(f).Trim(), out stored);
                _nextMailId = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1, stored);
            }
            var id = _nextMailId++;
            try
            {
                var f = DataFile("mail_next_id.txt");
                var tmp = f + ".tmp";
                File.WriteAllText(tmp, _nextMailId.ToString());
                File.Move(tmp, f, true);
            }
            catch (Exception e) { Log.Warn($"mail_next_id.txt: {e.Message}"); }
            return id.ToString();
        }
    }

    public static JsonArray Mails(JsonObject p)
    {
        if (p["mails"] is JsonArray a) return a;
        a = new JsonArray();
        p["mails"] = a;
        return a;
    }

    private static JsonObject? Find(JsonObject p, string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (var n in Mails(p)) if (n is JsonObject m && J.Str(m["id"]) == id) return m;
        return null;
    }

    private static bool Expired(JsonObject m, long nowSec)
    {
        var exp = J.Long(m["expiry"]);
        return exp > 0 && nowSec >= exp;
    }

    /// <summary>Finds a mail; removes it and reports expired when past its expiry (official ErrMailOutOfDate).</summary>
    private static JsonObject? Lookup(JsonObject p, string id, out bool expired)
    {
        expired = false;
        var m = Find(p, id);
        if (m == null) return null;
        if (Expired(m, NowSec()))
        {
            expired = true;
            Mails(p).Remove(m);
            return m;
        }
        return m;
    }

    /// <summary>Removes expired mails. Returns the ids removed.</summary>
    public static List<string> PurgeExpired(JsonObject p)
    {
        var removed = new List<string>();
        var arr = Mails(p);
        var now = NowSec();
        for (var i = arr.Count - 1; i >= 0; i--)
        {
            if (arr[i] is JsonObject m && Expired(m, now))
            {
                removed.Add(J.Str(m["id"]));
                arr.RemoveAt(i);
            }
        }
        return removed;
    }

    public static JsonObject ToL5s(JsonObject m)
    {
        var nbs = new JsonArray();
        if (m["attachments"] is JsonArray ats)
            foreach (var an in ats)
                if (an is JsonObject a) nbs.Add(new JsonObject { ["s5n"] = J.Long(a["s5n"]), ["m9n"] = J.Long(a["m9n"]) });
        return new JsonObject
        {
            ["s5n"] = J.Str(m["id"]),
            ["Zxs"] = J.Long(m["time"]),
            ["ebs"] = J.Long(m["readTime"]),
            ["Y4n"] = J.Long(m["state"]),
            ["F6n"] = J.Long(m["level"], 1),
            ["tbs"] = J.Str(m["title"]),
            ["P8n"] = J.Str(m["content"]),
            ["ibs"] = J.Str(m["sender"]),
            ["rbs"] = 0,
            ["obs"] = 0,
            ["nbs"] = nbs,
            ["v9n"] = J.Long(m["configId"]),
            ["jb_"] = J.Long(m["expiry"]),
            ["Rsy"] = J.Bool(m["interval"]),
        };
    }

    /// <summary>20632 mail list payload (expired mails filtered out).</summary>
    public static JsonObject BuildMailList(JsonObject p)
    {
        var arr = new JsonArray();
        var now = NowSec();
        foreach (var n in Mails(p))
            if (n is JsonObject m && !Expired(m, now)) arr.Add(ToL5s(m));
        return new JsonObject { ["sbs"] = arr };
    }

    /// <summary>Validates a mail spec (template merged with overrides). Returns null and error code when invalid.</summary>
    public static JsonObject? BuildSpec(JsonObject spec, out int error)
    {
        var l = GetLimits();
        error = OK;
        var configId = J.Long(spec["configId"], 6);
        var title = J.Str(spec["title"]);
        var content = J.Str(spec["content"]);
        var sender = J.Str(spec["sender"]);
        // Official texts are keyed Mail_<MailId>_Title/_Content/_Sender in multitext.
        if (title.Length == 0) title = MailText(configId, "Title");
        if (content.Length == 0) content = MailText(configId, "Content");
        if (sender.Length == 0) sender = MailText(configId, "Sender");
        if (sender.Length == 0) sender = "《鸣潮》项目组";
        var level = J.Int(spec["level"], 1);
        if (level != 1 && level != 2) level = 1;
        var expireSeconds = J.Long(spec["expireSeconds"], 30L * 24 * 3600);
        var interval = J.Bool(spec["interval"]);
        if (title.Length == 0 || title.Length > l.MaxTitleLength || content.Length > l.MaxContentLength)
        {
            error = 1;
            return null;
        }
        if (configId > 0 && !GameConfigRef!.Load("mail").Any(r => J.Long(r["MailId"]) == configId))
        {
            error = ERR_MAIL_NO_CONF;
            return null;
        }
        var attachments = new JsonArray();
        var ats = spec["attachments"] as JsonArray;
        if (ats != null)
        {
            if (ats.Count > l.MaxAttachments) { error = 1; return null; }
            var merged = new Dictionary<long, long>();
            foreach (var an in ats)
            {
                if (an is not JsonObject a) { error = 1; return null; }
                var itemId = J.Long(a["itemId"] ?? a["s5n"]);
                var count = J.Long(a["count"] ?? a["m9n"]);
                if (itemId <= 0 || count <= 0) { error = ERR_ATTACHMENT_INVALID_COUNT; return null; }
                if (GameConfigRef.ById("iteminfo", itemId) is null) { error = ERR_ATTACHMENT_ITEM_NO_CONF; return null; }
                merged[itemId] = merged.GetValueOrDefault(itemId) + count;
            }
            foreach (var (itemId, count) in merged)
                attachments.Add(new JsonObject { ["s5n"] = itemId, ["m9n"] = count });
        }
        return new JsonObject
        {
            ["configId"] = configId, ["level"] = level, ["title"] = title, ["content"] = content,
            ["sender"] = sender, ["attachments"] = attachments,
            ["expiry"] = expireSeconds > 0 ? NowSec() + expireSeconds : 0, ["interval"] = interval,
        };
    }

    private static GameConfig? GameConfigRef;
    private static Dictionary<string, string>? _mailTexts;

    public static void SetConfig(GameConfig cfg)
    {
        GameConfigRef = cfg;
        _mailTexts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in cfg.Load("multitext"))
        {
            var k = J.Str(r["Id"]);
            if (k.StartsWith("Mail_", StringComparison.Ordinal))
                _mailTexts[k] = J.Str(r["Content"]);
        }
    }

    private static string MailText(long configId, string field)
        => _mailTexts != null && _mailTexts.TryGetValue($"Mail_{configId}_{field}", out var v) ? v : "";

    /// <summary>Creates a new mail for a player (caller holds Gate and saves p). Returns null when mailbox is full.</summary>
    public static JsonObject? Send(JsonObject p, JsonObject spec, out int error)
    {
        error = OK;
        var l = GetLimits();
        var clean = BuildSpec(spec, out error);
        if (clean is null) return null;
        PurgeExpired(p);
        var arr = Mails(p);
        if (arr.Count >= l.MailSize) { error = ERR_MAIL_OVER_SIZE; return null; }
        var id = NextMailId();
        var mail = new JsonObject
        {
            ["id"] = id, ["configId"] = J.Long(clean["configId"]), ["time"] = NowSec(), ["readTime"] = 0,
            ["state"] = 0, ["level"] = J.Long(clean["level"]), ["title"] = J.Str(clean["title"]),
            ["content"] = J.Str(clean["content"]), ["sender"] = J.Str(clean["sender"]),
            ["attachments"] = clean["attachments"]!.DeepClone(), ["expiry"] = J.Long(clean["expiry"]),
            ["interval"] = J.Bool(clean["interval"]),
        };
        arr.Add(mail);
        return mail;
    }

    /// <summary>Sends autoSendOnCreate templates after character creation (caller saves p).</summary>
    public static void SendAutoTemplates(JsonObject p)
    {
        foreach (var (key, vn) in Templates())
        {
            if (vn is not JsonObject tpl || !J.Bool(tpl["autoSendOnCreate"])) continue;
            var mail = Send(p, tpl, out var err);
            if (mail is null) Log.Warn($"[mail] auto template {key} not sent: err={err}");
        }
    }

    public static int PushNewMail(GameRuntime rt, long playerId, JsonObject mail, int reason)
    {
        if (rt.Kcp is null) return 0;
        var payload = new JsonObject { ["hbs"] = ToL5s(mail), ["x9n"] = reason };
        return rt.Kcp.PushToPlayer(playerId, 21273, payload, rt.Pb);
    }

    public static int PushDeleteNotify(GameRuntime rt, long playerId, string id, int reason)
    {
        if (rt.Kcp is null) return 0;
        return rt.Kcp.PushToPlayer(playerId, 29079, new JsonObject { ["x9n"] = reason, ["s5n"] = id }, rt.Pb);
    }

    private static List<string> IdList(JsonNode? node)
    {
        var outList = new List<string>();
        if (node is JsonArray arr)
            foreach (var x in arr)
            {
                var s = J.Str(x);
                if (!string.IsNullOrEmpty(s)) outList.Add(s);
            }
        return outList;
    }

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;
        SetConfig(cfg);

        // 20227 -> 23666: read a mail (first read sets bit0; repeat returns ErrMailAlreadyRead)
        d.Register(20227, ctx =>
        {
            var id = J.Str(ctx.Req["s5n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = ERR_NO_MAIL_CAN_GET, ["s5n"] = id, ["jb_"] = 0, ["Y4n"] = 0, ["ebs"] = 0 }); return; }
            var m = Lookup(p, id, out var isExpired);
            if (m is null || isExpired)
            {
                if (isExpired) rt.Store.Save(p);
                var code = isExpired ? ERR_OUT_OF_DATE : ERR_NOT_EXIST;
                ctx.Respond(new JsonObject { ["Q4n"] = code, ["s5n"] = id, ["jb_"] = 0, ["Y4n"] = 0, ["ebs"] = 0 });
                return;
            }
            var state = J.Long(m["state"]);
            if ((state & STATE_READ) != 0)
            {
                ctx.Respond(new JsonObject
                {
                    ["Q4n"] = ERR_ALREADY_READ, ["s5n"] = id, ["jb_"] = J.Long(m["expiry"]),
                    ["Y4n"] = state, ["ebs"] = J.Long(m["readTime"]),
                });
                return;
            }
            state |= STATE_READ;
            m["state"] = state;
            var rtSec = NowSec();
            if (J.Long(m["readTime"]) <= 0) m["readTime"] = rtSec;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject
            {
                ["Q4n"] = OK, ["s5n"] = id, ["jb_"] = J.Long(m["expiry"]), ["Y4n"] = state, ["ebs"] = J.Long(m["readTime"]),
            });
        });

        // 15409 -> 26747: pick attachments of mail ids (all-or-nothing, requires read, capacity-safe, idempotent)
        d.Register(15409, ctx =>
        {
            var ids = IdList(ctx.Req["I7n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = ERR_NO_MAIL_CAN_GET, ["lbs"] = new JsonObject() }); return; }
            var l = GetLimits();
            if (ids.Count == 0) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["lbs"] = new JsonObject() }); return; }
            if (ids.Count > l.TakeLimit) { ctx.Respond(new JsonObject { ["Q4n"] = ERR_TAKE_LIMIT, ["lbs"] = new JsonObject() }); return; }
            var seen = new HashSet<string>();
            var targets = new List<(string id, JsonObject mail)>();
            var expiredAny = false;
            foreach (var id in ids)
            {
                if (!seen.Add(id)) continue;
                var m = Lookup(p, id, out var isExpired);
                if (m is null || isExpired) { if (isExpired) { expiredAny = true; rt.Store.Save(p); } Fail(p, false, isExpired ? ERR_OUT_OF_DATE : ERR_NOT_EXIST); return; }
                if (m["attachments"] is not JsonArray ats || ats.Count == 0) { Fail(p, false, ERR_NO_ATTACHMENT); return; }
                if ((J.Long(m["state"]) & STATE_READ) == 0) { Fail(p, false, ERR_MAIL_NOT_READ); return; }
                if ((J.Long(m["state"]) & STATE_TAKEN) != 0) { Fail(p, false, ERR_ATTACHMENT_ALREADY_GET); return; }
                foreach (var an in ats)
                {
                    if (an is not JsonObject a) { Fail(p, false, ERR_ATTACHMENT_INVALID_COUNT); return; }
                    var itemId = J.Long(a["s5n"]);
                    var count = J.Long(a["m9n"]);
                    if (itemId <= 0 || count <= 0) { Fail(p, false, ERR_ATTACHMENT_INVALID_COUNT); return; }
                    if (cfg.ById("iteminfo", itemId) is null) { Fail(p, false, ERR_ATTACHMENT_ITEM_NO_CONF); return; }
                }
                targets.Add((id, m));
            }
            // Simulate grants first: every stack must fit MaxStackableNum, otherwise ErrMailItemBagFull (no partial claim).
            var simulate = new Dictionary<long, long>();
            foreach (var (_, m) in targets)
            {
                foreach (var an in (JsonArray)m["attachments"]!)
                {
                    if (an is not JsonObject a) continue;
                    var itemId = J.Long(a["s5n"]);
                    var count = J.Long(a["m9n"]);
                    var info = cfg.ById("iteminfo", itemId);
                    var stack = J.Long(info?["MaxStackableNum"]);
                    if (stack <= 0) stack = 999999;
                    var cur = simulate.ContainsKey(itemId) ? simulate[itemId] : S.BagCount(p, itemId);
                    if (cur + count > stack) { Fail(p, false, ERR_ITEM_BAG_FULL); return; }
                    simulate[itemId] = cur + count;
                }
            }
            var lbs = new JsonObject();
            foreach (var (id, m) in targets)
            {
                foreach (var an in (JsonArray)m["attachments"]!)
                {
                    if (an is not JsonObject a) continue;
                    S.BagAdd(p, J.Long(a["s5n"]), J.Long(a["m9n"]), cfg);
                }
                var state = J.Long(m["state"]) | STATE_TAKEN;
                m["state"] = state;
                lbs[id] = state;
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = OK, ["lbs"] = lbs });

            void Fail(JsonObject pp, bool hadChanges, int code)
            {
                if (hadChanges) rt.Store.Save(pp);
                ctx.Respond(new JsonObject { ["Q4n"] = code, ["lbs"] = new JsonObject() });
            }
        });

        // 20816 -> 17919: favorite toggle
        d.Register(20816, ctx =>
        {
            var id = J.Str(ctx.Req["s5n"]);
            var on = J.Bool(ctx.Req["wsy"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = ERR_NO_MAIL_CAN_GET, ["s5n"] = id, ["jb_"] = 0, ["Y4n"] = 0 }); return; }
            var m = Lookup(p, id, out var isExpired);
            if (m is null || isExpired)
            {
                if (isExpired) rt.Store.Save(p);
                ctx.Respond(new JsonObject { ["Q4n"] = isExpired ? ERR_OUT_OF_DATE : ERR_NOT_EXIST, ["s5n"] = id, ["jb_"] = 0, ["Y4n"] = 0 });
                return;
            }
            var state = J.Long(m["state"]);
            if (on)
            {
                if ((state & STATE_FAVORITE) == 0)
                {
                    var favCount = Mails(p).OfType<JsonObject>().Count(x => (J.Long(x["state"]) & STATE_FAVORITE) != 0);
                    if (favCount >= GetLimits().FavoriteSize)
                    {
                        ctx.Respond(new JsonObject { ["Q4n"] = ERR_MAIL_OVER_SIZE, ["s5n"] = id, ["jb_"] = J.Long(m["expiry"]), ["Y4n"] = state });
                        return;
                    }
                    state |= STATE_FAVORITE;
                    m["state"] = state;
                }
            }
            else if ((state & STATE_FAVORITE) != 0)
            {
                state &= ~STATE_FAVORITE;
                m["state"] = state;
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = OK, ["s5n"] = id, ["jb_"] = J.Long(m["expiry"]), ["Y4n"] = state });
        });

        // 23960 -> 22089: delete mails (read + attachments claimed + not favorite; all-or-nothing)
        d.Register(23960, ctx =>
        {
            var ids = IdList(ctx.Req["I7n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = ERR_NO_MAIL_CAN_GET, ["_bs"] = new JsonArray() }); return; }
            if (ids.Count == 0 || ids.Count > GetLimits().TakeLimit) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["_bs"] = new JsonArray() }); return; }
            var seen = new HashSet<string>();
            var targets = new List<JsonObject>();
            foreach (var id in ids)
            {
                if (!seen.Add(id)) continue;
                var m = Lookup(p, id, out var isExpired);
                if (m is null || isExpired) { if (isExpired) { rt.Store.Save(p); FailDelete(p, false, ERR_OUT_OF_DATE); } else FailDelete(p, false, ERR_NOT_EXIST); return; }
                var state = J.Long(m["state"]);
                if ((state & STATE_FAVORITE) != 0) { FailDelete(p, false, ERR_NO_MAIL_CAN_DELETE); return; }
                if ((state & STATE_READ) == 0) { FailDelete(p, false, ERR_MAIL_NOT_READ); return; }
                if (m["attachments"] is JsonArray ats && ats.Count > 0 && (state & STATE_TAKEN) == 0) { FailDelete(p, false, ERR_ATTACHMENT_NOT_GET); return; }
                targets.Add(m);
            }
            var arr = Mails(p);
            var deletedIds = new JsonArray();
            foreach (var m in targets)
            {
                for (var i = arr.Count - 1; i >= 0; i--) if (ReferenceEquals(arr[i], m)) { arr.RemoveAt(i); break; }
                deletedIds.Add(J.Str(m["id"]));
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = OK, ["_bs"] = deletedIds });

            void FailDelete(JsonObject pp, bool hadChanges, int code)
            {
                if (hadChanges) rt.Store.Save(pp);
                ctx.Respond(new JsonObject { ["Q4n"] = code, ["_bs"] = new JsonArray() });
            }
        });
    }

    public static bool ConstantTimeEquals(string a, string b)
    {
        var ab = System.Text.Encoding.UTF8.GetBytes(a);
        var bb = System.Text.Encoding.UTF8.GetBytes(b);
        return ab.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ab, bb);
    }
}
