using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Wuwa;

public static class Services
{
    public static void RegisterAll(GameRuntime rt)
    {
        if (rt.ProtocolV4) { ProtocolV4Service.Register(rt); return; }
        LoginRoleService.Register(rt);
        RoleService.Register(rt);
        MailService.Register(rt);
        QuestService.Register(rt);
        InventoryService.Register(rt);
        GachaService.Register(rt);
        ShopService.Register(rt);
        WeaponService.Register(rt);
        PhantomService.Register(rt);
        CombatService.Register(rt);
        SocialService.Register(rt);
        WorldService.Register(rt);
    }
}

public static class LoginRoleService
{
    public const int OK = 0;
    public const int ERR_PARAM = 1;
    public const int ERR_INVALID_TOKEN = 7;
    public const int ERR_NAME_LEN = 13;
    public const int ERR_NAME_TAKEN = 14;
    public const int ERR_ACCOUNT = 26;
    public const int ERR_CREATE_CHAR = 28;
    public const int ERR_ENTER_GAME = 32;

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // 111 -> 112 ProtoKey handshake
        d.Register(111, ctx =>
        {
            var key = RandomNumberGenerator.GetBytes(32);
            var h5n = rt.EncryptType;
            ctx.Respond(new JsonObject { ["Cvs"] = OK, ["h5n"] = h5n, ["Z4n"] = Convert.ToBase64String(key) });
            if (h5n == 2) ctx.Session.Cipher = new SessionCipher(key);
        });

        // 103 -> 104 Login: token is mandatory; role is looked up strictly by the token's account.
        d.Register(103, ctx =>
        {
            var req = ctx.Req;
            var token = FirstNonEmpty(J.Str(req["X9n"]), J.Str(req["a7n"]), J.Str(req["Y9n"]));
            string? accountId = null;
            var rec = rt.Tokens.Resolve(token);
            if (rec != null) accountId = rec.UserId;
            else if (rt.DevMode && !string.IsNullOrEmpty(rt.DevToken) && token == rt.DevToken) accountId = rt.DevToken;
            if (string.IsNullOrEmpty(accountId))
            {
                ctx.Session.AccountId = null;
                ctx.Session.PlayerId = 0;
                ctx.Session.InGame = false;
                ctx.Respond(new JsonObject
                {
                    ["Cvs"] = ERR_INVALID_TOKEN, ["p7n"] = "", ["Rws"] = S.NowMs(), ["f7n"] = "PC",
                    ["K9n"] = 0, ["Q9n"] = 0, ["Oxs"] = 0, ["kxs"] = 0,
                });
                return;
            }
            ctx.Session.AccountId = accountId;
            var playerId = rt.Store.FindByAccount(accountId);
            ctx.Session.PlayerId = playerId ?? 0;
            ctx.Session.InGame = false;
            var p = playerId is null ? null : rt.Store.Get(playerId.Value);
            ctx.Respond(new JsonObject
            {
                ["Cvs"] = OK,
                ["p7n"] = p != null ? J.Long(p["playerId"]).ToString() : "",
                ["Rws"] = S.NowMs(), ["f7n"] = "PC", ["K9n"] = 0, ["Q9n"] = 0, ["Oxs"] = 0, ["kxs"] = 0,
            });
            if (p != null) Log.Info($"[103] login account={accountId} -> player {p["playerId"]}");
        });

        // 101 -> 102 Create character
        d.Register(101, ctx =>
        {
            var req = ctx.Req;
            var name = J.Str(req["H8n"]).Trim();
            var sex = J.Int(req["v7n"]);
            if (name.Length < 2 || name.Length > 12)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = ERR_NAME_LEN, ["sbs"] = new JsonArray() });
                return;
            }
            var accountId = ctx.Session.AccountId;
            if (string.IsNullOrEmpty(accountId))
            {
                ctx.Respond(new JsonObject { ["Cvs"] = ERR_ACCOUNT, ["sbs"] = new JsonArray() });
                return;
            }
            if (rt.Store.NameExists(name))
            {
                ctx.Respond(new JsonObject { ["Cvs"] = ERR_NAME_TAKEN, ["sbs"] = new JsonArray() });
                return;
            }
            if (!rt.DevMode && rt.Store.FindByAccount(accountId) != null)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = ERR_CREATE_CHAR, ["sbs"] = new JsonArray() });
                return;
            }
            var p = rt.Store.Create(accountId, name, sex);
            if (p is null)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = ERR_NAME_TAKEN, ["sbs"] = new JsonArray() });
                return;
            }
            var roles = S.Roles(p);
            if (!roles.ContainsKey("1402"))
            {
                var starter = S.NewRole(1402);
                roles["1402"] = starter;
            }
            S.BagAdd(p, 50001, 100, rt.Config);
            S.BagAdd(p, 50002, 100, rt.Config);
            S.BagAdd(p, 50003, 1000, rt.Config);
            S.BagAdd(p, 2, 20000, rt.Config);
            var ws = S.Weapons(p);
            if (ws.Count == 0)
            {
                var incr = S.NewWeaponIncrId(p);
                ws[incr.ToString()] = new JsonObject
                {
                    ["incrId"] = incr, ["weaponId"] = 21010013, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1,
                };
            }
            MailService.SendAutoTemplates(p);
            p["lastLoginAt"] = S.NowMs();
            rt.Store.Save(p);
            ctx.Session.PlayerId = J.Long(p["playerId"]);
            ctx.Session.InGame = false;
            ctx.Respond(new JsonObject
            {
                ["Cvs"] = OK, ["H8n"] = name, ["W5n"] = J.Long(p["playerId"]), ["aws"] = 1, ["sbs"] = new JsonArray(),
            });
            Log.Info($"[101] created account={accountId} player={p["playerId"]} name={name}");
        });

        // 105 -> 106 Enter game: only the session-bound, account-owned player is accepted.
        d.Register(105, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = ERR_ENTER_GAME, ["Gxs"] = new JsonArray() });
                return;
            }
            p["lastLoginAt"] = S.NowMs();
            ctx.Session.InGame = true;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject
            {
                ["Cvs"] = OK, ["K9n"] = 0, ["Q9n"] = J.Long(p["sceneId"], 8), ["Oxs"] = J.Long(p["worldLevel"], 1), ["Gxs"] = new JsonArray(),
            });
            EnterWorld(rt, ctx, p);
        });

        // 107 -> 108 Reconnect: must match the already authenticated player; no arbitrary W5n.
        d.Register(107, ctx =>
        {
            var reqId = J.Long(ctx.Req["W5n"]);
            var p = ctx.OwnPlayer();
            if (p is null || (reqId != 0 && reqId != ctx.Session.PlayerId))
            {
                ctx.Respond(new JsonObject { ["Q4n"] = ERR_ACCOUNT, ["Uxs"] = new JsonArray() });
                return;
            }
            ctx.Session.InGame = true;
            ctx.Respond(new JsonObject
            {
                ["Q4n"] = OK, ["Nxs"] = J.Long(p["sceneId"], 8), ["Rws"] = S.NowMs(), ["Fxs"] = false, ["Uxs"] = new JsonArray(),
            });
            // reconnect: resync the mailbox and quest trees exactly like a fresh enter-world
            try { ctx.Push(20632, MailService.BuildMailList(p)); } catch (Exception e) { Log.Warn($"[107] mail resync failed: {e.Message}"); }
            try
            {
                var qp = QuestService.BuildSnapshot(rt.Config, p);
                rt.Store.Save(p);
                foreach (var pi in qp) ctx.Push(pi.Id, pi.Body);
            }
            catch (Exception e) { Log.Warn($"[107] quest resync failed: {e.Message}"); }
        });

        // heartbeat: no response is expected
        d.Register(1650, _ => { });
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var v in values) if (!string.IsNullOrEmpty(v)) return v;
        return "";
    }

    private static void Schedule(GameRuntime rt, Session s, int ms, Action action)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(ms);
                var kcp = rt.Kcp;
                if (kcp != null)
                {
                    lock (kcp.Sync)
                    {
                        if (!kcp.HasSession(s)) return;
                        action();
                    }
                }
            }
            catch (Exception e) { Log.Warn($"[enter] push error: {e.Message}"); }
        });
    }

    public static void EnterWorld(GameRuntime rt, Ctx ctx, JsonObject p)
    {
        var s = ctx.Session;
        var pid = J.Long(p["playerId"]);
        void Push(int id, JsonObject obj)
        {
            byte[] body;
            try { body = rt.Pb.Encode(id, obj); }
            catch (Exception e) { Log.Warn($"[enter] encode push {id} failed: {e.Message}"); return; }
            s.SendFrame(Wire.TYPE_PUSH, (ushort)id, 0, body);
        }
        JsonArray PlayerAttrs()
        {
            return new JsonArray
            {
                new JsonObject { ["Z4n"] = 1, ["HSs"] = 0, ["jSs"] = J.Long(p["level"], 1) },
                new JsonObject { ["Z4n"] = 11, ["HSs"] = 0, ["jSs"] = J.Long(p["worldLevel"], 1) },
                new JsonObject { ["Z4n"] = 10, ["HSs"] = 0, ["jSs"] = J.Long(p["worldLevel"], 1) },
                new JsonObject { ["Z4n"] = 9, ["HSs"] = 0, ["jSs"] = J.Long(p["sex"]) },
                new JsonObject { ["Z4n"] = 7, ["HSs"] = 1, ["j8n"] = J.Str(p["name"]) },
            };
        }
        var roles = S.Roles(p);
        Schedule(rt, s, 80, () =>
        {
            var list = new JsonArray();
            foreach (var (rid, rn) in roles)
            {
                var r = rn as JsonObject ?? new JsonObject();
                list.Add(new JsonObject
                {
                    ["Q6n"] = J.Long(rid), ["H8n"] = J.Str(r["name"]), ["U8n"] = J.Long(r["level"], 1),
                    ["F6n"] = J.Long(r["exp"]), ["txs"] = 0, ["aws"] = 0,
                });
            }
            Push(23798, new JsonObject { ["Y7n"] = list });
        });
        Schedule(rt, s, 120, () =>
        {
            var show = new JsonArray();
            foreach (var (rid, rn) in roles)
            {
                var r = rn as JsonObject ?? new JsonObject();
                show.Add(new JsonObject { ["Q6n"] = J.Long(rid), ["F6n"] = J.Long(r["exp"]) });
            }
            Push(21993, new JsonObject { ["s5n"] = pid, ["GSs"] = PlayerAttrs(), ["MSs"] = show });
        });
        Schedule(rt, s, 160, () => Push(17685, new JsonObject { ["GSs"] = PlayerAttrs() }));
        Schedule(rt, s, 200, () =>
        {
            foreach (var (rid, rn) in roles)
            {
                var r = rn as JsonObject ?? new JsonObject();
                try { Push(17579, S.RoleAttrUpdate(rt.Config, J.Long(rid), J.Long(r["level"], 1), J.Long(r["breach"]))); }
                catch (Exception e) { Log.Warn($"[enter] role attr {rid}: {e.Message}"); }
            }
        });
        Schedule(rt, s, 240, () => Push(17290, new JsonObject { ["s5n"] = 0 }));
        Schedule(rt, s, 260, () =>
        {
            try
            {
                var cur = rt.Store.Get(pid);
                if (cur is null) return;
                List<QuestService.PushItem> qp;
                lock (rt.Gate)
                {
                    qp = QuestService.BuildSnapshot(rt.Config, cur);
                    if (qp.Count > 0) rt.Store.Save(cur);
                }
                foreach (var pi in qp) Push(pi.Id, pi.Body);
            }
            catch (Exception e) { Log.Warn($"[enter] quest snapshot failed: {e.Message}"); }
        });
        Schedule(rt, s, 280, () => Push(20632, MailService.BuildMailList(p)));
        Schedule(rt, s, 320, () =>
        {
            var instId = J.Long(p["sceneId"], 8);
            if (instId <= 0) instId = 1;
            var inst = rt.Config.ById("instancedungeon", instId);
            var mapId = inst != null ? J.Long(inst["MapConfigId"]) : 0;
            var map = mapId != 0 ? rt.Config.ById("akimapsource", mapId) : null;
            var path = map != null ? J.Str(map["MapPath"]) : "";
            var bkn = path.Length > 0 ? path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "AkiWorld_WP" : "AkiWorld_WP";
            Push(20597, new JsonObject
            {
                ["_D_Rs"] = new JsonObject { ["BKn"] = bkn, ["d5n"] = instId, ["nIs"] = pid, ["E7n"] = mapId, ["dps"] = 0 },
                ["HRs"] = 0,
            });
        });
        Schedule(rt, s, 2820, () => Push(28489, new JsonObject { ["WDs"] = new JsonArray(), ["jDs"] = new JsonArray() }));
    }
}

public static class RoleService
{
    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;
        InitNames(cfg);

        JsonObject? OwnedRole(Ctx ctx, out JsonObject p, out long roleId)
        {
            roleId = J.Long(ctx.Req["Q6n"]);
            var pp = ctx.OwnPlayer();
            p = pp!;
            if (pp is null) return null;
            return S.Role(pp, roleId);
        }

        long[]? BreachStages(long breachGroup, out long maxLevel)
        {
            maxLevel = 90;
            var rows = cfg.Load("rolebreach").Where(r => J.Long(r["BreachGroupId"]) == breachGroup).ToList();
            if (rows.Count == 0) return null;
            var arr = rows.Select(r => new { Lv = J.Long(r["BreachLevel"]), Max = J.Long(r["MaxLevel"]) }).OrderBy(x => x.Lv).ToList();
            maxLevel = arr[0].Max;
            return arr.Select(x => x.Lv).ToArray();
        }

        long LevelCap(JsonObject role)
        {
            var rows = cfg.Load("rolebreach").Where(r => J.Long(r["BreachGroupId"]) == J.Long(role["breachGroupId"])).ToList();
            if (rows.Count == 0) return cfg.ById("roleinfo", J.Long(role["roleId"])) is { } inf ? J.Long(inf["MaxLevel"], 90) : 90;
            var cur = rows.FirstOrDefault(r => J.Long(r["BreachLevel"]) == J.Long(role["breach"])) ?? rows[0];
            return J.Long(cur["MaxLevel"], 90);
        }

        // 29438 character detail
        d.Register(29438, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["J6n"] = new JsonObject() }); return; }
            var roleId = J.Long(ctx.Req["Q6n"]);
            var r = S.Role(p, roleId);
            if (r is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["J6n"] = new JsonObject() }); return; }
            var info = cfg.ById("roleinfo", roleId);
            var name = RoleName(roleId);
            var j6n = new JsonObject
            {
                ["Q6n"] = roleId, ["H8n"] = name, ["F6n"] = J.Long(r["exp"]), ["U8n"] = J.Long(r["level"], 1),
                ["txs"] = J.Long(r["breach"]), ["rxs"] = J.Long(r["chain"]),
                ["lxs"] = 0, ["uxs"] = 0, ["aws"] = 0,
                ["bws"] = S.RoleAttrPairs(cfg, roleId, J.Long(r["level"], 1), J.Long(r["breach"])),
                ["Bws"] = new JsonArray(), ["axs"] = new JsonArray(), ["hxs"] = new JsonArray(),
                ["_xs"] = new JsonArray(), ["dxs"] = new JsonArray(), ["cxs"] = new JsonArray(),
            };
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["J6n"] = j6n });
        });

        // 22437 character list
        d.Register(22437, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["C9p"] = new JsonArray() }); return; }
            var list = new JsonArray();
            foreach (var (rid, rn) in S.Roles(p))
            {
                var r = rn as JsonObject ?? new JsonObject();
                list.Add(new JsonObject { ["Q6n"] = J.Long(rid), ["f9p"] = J.Long(r["level"], 1) });
            }
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["C9p"] = list });
        });

        // 22639 favor/role list
        d.Register(22639, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["G9n"] = 1, ["JPs"] = new JsonArray() }); return; }
            var list = new JsonArray();
            foreach (var (rid, rn) in S.Roles(p))
            {
                var r = rn as JsonObject ?? new JsonObject();
                list.Add(new JsonObject
                {
                    ["Q6n"] = J.Long(rid), ["F6n"] = J.Long(r["exp"]), ["U8n"] = J.Long(r["level"], 1),
                    ["KPs"] = new JsonArray(), ["QPs"] = new JsonArray(), ["XPs"] = new JsonArray(),
                });
            }
            ctx.Respond(new JsonObject { ["G9n"] = 0, ["JPs"] = list });
        });

        // 29283 role attributes
        d.Register(29283, ctx =>
        {
            var p = ctx.OwnPlayer();
            var roleId = J.Long(ctx.Req["C5n"]);
            var r = p is null ? null : S.Role(p, roleId);
            if (p is null || r is null) { ctx.Respond(new JsonObject { ["fMs"] = 1, ["exs"] = new JsonArray() }); return; }
            var pairs = S.RoleAttrPairs(cfg, roleId, J.Long(r["level"], 1), J.Long(r["breach"]));
            ctx.Respond(new JsonObject
            {
                ["fMs"] = 0,
                ["exs"] = new JsonArray { new JsonObject { ["Q6n"] = roleId, ["bws"] = pairs, ["Bws"] = new JsonArray() } },
            });
        });

        // 17152 breach (now costs shell credits; no auto-creation of roles)
        d.Register(17152, ctx =>
        {
            var p = ctx.OwnPlayer();
            var roleId = J.Long(ctx.Req["Q6n"]);
            var role = p is null ? null : S.Role(p, roleId);
            void Fail(int code)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = code, ["Q6n"] = roleId, ["txs"] = role is null ? 0 : J.Long(role["breach"]) });
            }
            if (p is null || role is null) { Fail(1); return; }
            var group = J.Long(role["breachGroupId"]);
            if (group == 0)
            {
                var info = cfg.ById("roleinfo", roleId);
                group = info != null ? J.Long(info["BreachId"]) : 0;
                role["breachGroupId"] = group;
                role["consumeGroupId"] = info != null ? J.Long(info["LevelConsumeId"]) : 0;
            }
            var nextLv = J.Long(role["breach"]) + 1;
            var rows = cfg.Load("rolebreach").Where(r => J.Long(r["BreachGroupId"]) == group).ToList();
            var next = rows.FirstOrDefault(r => J.Long(r["BreachLevel"]) == nextLv);
            if (next is null) { Fail(2); return; }
            var cap = LevelCap(role);
            if (J.Long(role["level"], 1) < cap) { Fail(3); return; }
            var cost = nextLv * 5000L;
            if (S.BagCount(p, 2) < cost) { Fail(5); return; }
            S.BagSpend(p, 2, cost);
            role["breach"] = nextLv;
            rt.Store.Save(p);
            ctx.Push(17579, S.RoleAttrUpdate(cfg, roleId, J.Long(role["level"], 1), nextLv));
            ctx.Respond(new JsonObject { ["Cvs"] = 0, ["Q6n"] = roleId, ["txs"] = nextLv });
        });

        // 25868 skill upgrade: validated skill id, material/credit cost, level-based skill points
        d.Register(25868, ctx =>
        {
            var p = ctx.OwnPlayer();
            var roleId = J.Long(ctx.Req["Q6n"]);
            var skillId = J.Long(ctx.Req["r5n"]);
            var role = p is null ? null : S.Role(p, roleId);
            if (p is null || role is null || skillId <= 0 || skillId > 100000000)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = 1, ["Q6n"] = roleId });
                return;
            }
            var skills = role["skills"] as JsonObject ?? (JsonObject)(role["skills"] = new JsonObject());
            var cur = J.Long(skills[skillId.ToString()]);
            const int MAX_SKILL_LEVEL = 10;
            if (cur >= MAX_SKILL_LEVEL)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = 200701, ["Q6n"] = roleId, ["ixs"] = new JsonObject { ["Z4n"] = skillId, ["e5n"] = cur } });
                return;
            }
            var totalPoints = J.Long(role["level"], 1);
            long used = 0;
            foreach (var (_, v) in skills) used += J.Long(v);
            if (used >= totalPoints)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = 200036, ["Q6n"] = roleId, ["ixs"] = new JsonObject { ["Z4n"] = skillId, ["e5n"] = cur } });
                return;
            }
            var cost = 100L * (cur + 1);
            if (S.BagCount(p, 2) < cost)
            {
                ctx.Respond(new JsonObject { ["Cvs"] = 5, ["Q6n"] = roleId, ["ixs"] = new JsonObject { ["Z4n"] = skillId, ["e5n"] = cur } });
                return;
            }
            S.BagSpend(p, 2, cost);
            skills[skillId.ToString()] = cur + 1;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Cvs"] = 0, ["Q6n"] = roleId, ["ixs"] = new JsonObject { ["Z4n"] = skillId, ["e5n"] = cur + 1 } });
        });

        // 17360 role level-up: owned role only; aggregate duplicate material entries; consume all upfront.
        d.Register(17360, ctx =>
        {
            var p = ctx.OwnPlayer();
            var roleId = J.Long(ctx.Req["Q6n"]);
            var role = p is null ? null : S.Role(p, roleId);
            if (p is null || role is null) { ctx.Respond(new JsonObject { ["Cvs"] = 1, ["Q6n"] = roleId }); return; }
            var mats = ctx.Req["O9n"] as JsonArray ?? new JsonArray();
            var need = new Dictionary<long, long>();
            long gained = 0;
            foreach (var mn in mats)
            {
                if (mn is not JsonObject m) continue;
                var itemId = J.Long(m["Z4n"]);
                var cnt = J.Long(m["e5n"]);
                if (cnt < 0) { ctx.Respond(new JsonObject { ["Cvs"] = 1, ["Q6n"] = roleId }); return; }
                if (itemId <= 0 || cnt == 0) continue;
                if (itemId > int.MaxValue)
                {
                    ctx.Respond(new JsonObject { ["Cvs"] = 200099, ["Q6n"] = roleId });
                    return;
                }
                var expInfo = cfg.ById("roleexpitem", itemId);
                var per = expInfo != null ? J.Long(expInfo["BasicExp"]) : 0;
                if (per <= 0)
                {
                    ctx.Respond(new JsonObject { ["Cvs"] = 200099, ["Q6n"] = roleId });
                    return;
                }
                need[itemId] = need.GetValueOrDefault(itemId) + cnt;
                gained += per * cnt;
            }
            foreach (var (itemId, cnt) in need)
            {
                if (S.BagCount(p, itemId) < cnt)
                {
                    ctx.Respond(new JsonObject { ["Cvs"] = 200099, ["Q6n"] = roleId });
                    return;
                }
            }
            foreach (var (itemId, cnt) in need) S.BagSpend(p, itemId, cnt);

            var info = cfg.ById("roleinfo", roleId);
            var consumeGroup = J.Long(role["consumeGroupId"]);
            if (consumeGroup == 0 && info != null)
            {
                consumeGroup = J.Long(info["LevelConsumeId"]);
                role["consumeGroupId"] = consumeGroup;
                role["breachGroupId"] = J.Long(info["BreachId"]);
                role["roleId"] = roleId;
            }
            var cap = LevelCap(role);
            var lv = J.Long(role["level"], 1);
            var exp = J.Long(role["exp"]) + gained;
            var group = cfg.Load("rolelevelconsume").Where(r => J.Long(r["ConsumeGroupId"]) == consumeGroup)
                .GroupBy(r => J.Long(r["Level"])).ToDictionary(g => g.Key, g => J.Long(g.First()["ExpCount"]));
            while (lv < cap)
            {
                if (!group.TryGetValue(lv + 1, out var reqExp) || reqExp <= 0) break;
                if (exp < reqExp) break;
                exp -= reqExp; lv++;
            }
            role["level"] = lv; role["exp"] = exp;
            rt.Store.Save(p);
            try { ctx.Push(17579, S.RoleAttrUpdate(cfg, roleId, lv, J.Long(role["breach"]))); } catch { }
            ctx.Respond(new JsonObject { ["Cvs"] = 0, ["_vs"] = new JsonObject(), ["Q6n"] = roleId, ["U8n"] = lv, ["F6n"] = exp });
        });

        // 17339 resonance chain: costs 50003, max 6
        d.Register(17339, ctx =>
        {
            var p = ctx.OwnPlayer();
            var roleId = J.Long(ctx.Req["Q6n"]);
            var role = p is null ? null : S.Role(p, roleId);
            if (p is null || role is null) { ctx.Respond(new JsonObject { ["G9n"] = 1, ["Q6n"] = roleId, ["mxs"] = 0 }); return; }
            var chain = J.Long(role["chain"]);
            if (chain >= 6)
            {
                ctx.Respond(new JsonObject { ["G9n"] = 2, ["Q6n"] = roleId, ["mxs"] = chain });
                return;
            }
            var cost = 1000L * (chain + 1);
            if (S.BagCount(p, 50003) < cost)
            {
                ctx.Respond(new JsonObject { ["G9n"] = 2, ["Q6n"] = roleId, ["mxs"] = chain });
                return;
            }
            S.BagSpend(p, 50003, cost);
            chain++;
            role["chain"] = chain;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["G9n"] = 0, ["Q6n"] = roleId, ["mxs"] = chain });
        });
    }

    private static string RoleName(long roleId)
    {
        // Cached lazily; multitext rows are keyed by string Id (RoleInfo_<id>_Name).
        if (_roleNames is null)
        {
            _roleNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in _cfg!.Load("multitext"))
            {
                var k = J.Str(r["Id"]);
                if (k.StartsWith("RoleInfo_", StringComparison.Ordinal) && k.EndsWith("_Name", StringComparison.Ordinal))
                    _roleNames[k[9..^5]] = J.Str(r["Content"]);
            }
        }
        return _roleNames.TryGetValue(roleId.ToString(), out var n) ? n : "";
    }
    private static Dictionary<string, string>? _roleNames;
    private static GameConfig? _cfg;
    public static void InitNames(GameConfig cfg)
    {
        _cfg = cfg;
        _roleNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var start = DateTime.UtcNow;
        foreach (var r in cfg.Load("multitext"))
        {
            var k = J.Str(r["Id"]);
            if (k.StartsWith("RoleInfo_", StringComparison.Ordinal) && k.EndsWith("_Name", StringComparison.Ordinal))
                _roleNames[k[9..^5]] = J.Str(r["Content"]);
        }
        Log.Info($"[role] names preloaded: {_roleNames.Count} in {(DateTime.UtcNow - start).TotalMilliseconds:F0}ms");
    }
}
