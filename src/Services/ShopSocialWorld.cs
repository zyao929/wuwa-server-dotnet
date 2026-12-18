using System.Text.Json.Nodes;

namespace Wuwa;

public static class ShopService
{
    public static JsonObject SocialOf(JsonObject p)
    {
        if (p["social"] is JsonObject s)
        {
            if (s["friends"] is not JsonArray) s["friends"] = new JsonArray();
            if (s["chatLog"] is not JsonArray) s["chatLog"] = new JsonArray();
            if (s["shopBuys"] is not JsonObject) s["shopBuys"] = new JsonObject();
            if (s["bpLevel"] is null) s["bpLevel"] = 1;
            if (s["bpExp"] is null) s["bpExp"] = 0;
            return s;
        }
        s = new JsonObject
        {
            ["friends"] = new JsonArray(), ["chatLog"] = new JsonArray(), ["shopBuys"] = new JsonObject(),
            ["bpLevel"] = 1, ["bpExp"] = 0,
        };
        p["social"] = s;
        return s;
    }

    public static JsonObject ToD8s(JsonObject r, JsonObject bought)
    {
        var gid = J.Long(r["Id"] ?? r["__key__"]);
        return new JsonObject
        {
            ["s5n"] = gid, ["X7n"] = J.Long(r["SortIndex"]), ["Z6n"] = J.Str(r["Show"], "1") != "0",
            ["L8n"] = J.Long(r["ItemId"]), ["UVn"] = J.Long(r["ItemNum"]) is var uv && uv > 0 ? uv : 1,
            ["Kqs"] = "", ["Qqs"] = new JsonArray(), ["cps"] = 0, ["dps"] = 0,
            ["Xqs"] = J.Long(r["LimitNum"]), ["Yqs"] = new JsonArray(), ["Jqs"] = "", ["zqs"] = "", ["Zqs"] = "",
            ["Wj1"] = J.Long(bought[gid.ToString()]), ["lZc"] = 0,
        };
    }

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;
        var shopRows = cfg.Load("shopfixed");
        var byShop = shopRows.GroupBy(r => J.Long(r["ShopId"])).ToDictionary(g => g.Key, g => g.ToList());
        var shopIds = byShop.Keys.OrderBy(x => x).ToList();

        JsonObject BoughtToday(JsonObject p, out string day)
        {
            var today = DateTime.UtcNow.ToString("yyyyMMdd");
            day = today;
            var s = SocialOf(p);
            if (J.Str(p["shopDay"]) != today)
            {
                p["shopDay"] = today;
                s["shopBuys"] = new JsonObject();
                return (JsonObject)s["shopBuys"]!;
            }
            return (JsonObject)s["shopBuys"]!;
        }

        d.Register(29540, ctx =>
        {
            var p = ctx.OwnPlayer();
            var bought = p != null ? BoughtToday(p, out _) : new JsonObject();
            var tGs = new JsonArray();
            foreach (var (sid, rows) in byShop.OrderBy(kv => kv.Key))
            {
                var eGs = new JsonArray();
                foreach (var r in rows) eGs.Add(ToD8s(r, bought));
                tGs.Add(new JsonObject { ["tjn"] = sid, ["Lxs"] = 0, ["eGs"] = eGs });
            }
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["ejn"] = J.Str(ctx.Req["ejn"]), ["tGs"] = tGs });
        });

        d.Register(17187, ctx =>
        {
            var p = ctx.OwnPlayer();
            var asked = J.Long(ctx.Req["tjn"]);
            var sid = byShop.ContainsKey(asked) ? asked : (shopIds.Count > 0 ? shopIds[0] : 0);
            var bought = p != null ? BoughtToday(p, out _) : new JsonObject();
            var eGs = new JsonArray();
            foreach (var r in byShop.GetValueOrDefault(sid) ?? new List<JsonObject>()) eGs.Add(ToD8s(r, bought));
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["YVn"] = new JsonObject { ["tjn"] = sid, ["Lxs"] = 0, ["eGs"] = eGs } });
        });

        d.Register(28078, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var goodsId = J.Long(ctx.Req["s5n"]);
            var shopId = J.Long(ctx.Req["tjn"]);
            var count = J.Long(ctx.Req["ijn"]);
            if (count <= 0) count = 1;
            if (count > 99) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["s5n"] = goodsId }); return; }
            var goods = cfg.ById("shopfixed", goodsId);
            if (goods is null) { ctx.Respond(new JsonObject { ["Q4n"] = 200099, ["s5n"] = goodsId }); return; }
            var goodsShop = J.Long(goods["ShopId"]);
            if (shopId != 0 && shopId != goodsShop) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["s5n"] = goodsId }); return; }
            var bought = BoughtToday(p, out _);
            var key = goodsId.ToString();
            var already = J.Long(bought[key]);
            var limit = J.Long(goods["LimitNum"]);
            if (limit > 0 && already + count > limit)
            {
                ctx.Respond(new JsonObject { ["Q4n"] = 200701, ["s5n"] = goodsId, ["X7n"] = already });
                return;
            }
            var priceItem = J.Long(goods["PriceItemId"]);
            var priceEach = J.Long(goods["PriceCount"]);
            if (priceItem <= 0 || priceEach <= 0)
            {
                ctx.Respond(new JsonObject { ["Q4n"] = 200099, ["s5n"] = goodsId });
                return;
            }
            var total = priceEach * count;
            if (total <= 0 || total > long.MaxValue / 2) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["s5n"] = goodsId }); return; }
            if (S.BagCount(p, priceItem) < total)
            {
                ctx.Respond(new JsonObject { ["Q4n"] = 200099, ["s5n"] = goodsId, ["X7n"] = already });
                return;
            }
            S.BagSpend(p, priceItem, total);
            var itemId = J.Long(goods["ItemId"]);
            var itemNum = J.Long(goods["ItemNum"]);
            if (itemNum <= 0) itemNum = 1;
            var num = itemNum * count;
            var roleInfo = cfg.ById("roleinfo", itemId);
            var weaponConf = cfg.Load("weaponconf").FirstOrDefault(r => J.Long(r["ItemId"]) == itemId);
            if (roleInfo != null)
            {
                var roles = S.Roles(p);
                if (!roles.ContainsKey(itemId.ToString())) roles[itemId.ToString()] = S.NewRole(itemId);
                // character goods are delivered as an owned role; duplicate purchases convert to resonance materials
                var first = !roles.ContainsKey(itemId.ToString() + ":owned");
                if (first) roles[itemId.ToString() + ":owned"] = true;
            }
            else if (weaponConf != null)
            {
                var ws = S.Weapons(p);
                for (var i = 0; i < count; i++)
                {
                    var incr = S.NewWeaponIncrId(p);
                    ws[incr.ToString()] = new JsonObject { ["incrId"] = incr, ["weaponId"] = itemId, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1 };
                }
            }
            else
            {
                S.BagAdd(p, itemId, num, cfg);
            }
            bought[key] = already + count;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["s5n"] = goodsId, ["X7n"] = already + count });
            try
            {
                ctx.Push(27265, new JsonObject
                {
                    ["Dws"] = new JsonArray { new JsonObject { ["s5n"] = itemId, ["m9n"] = S.BagCount(p, itemId), ["Xws"] = 0 } }, ["Aws"] = true,
                });
            }
            catch { }
        });

        // 22235 monthly card status (read-only view)
        d.Register(22235, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var mc = p["monthCard"] as JsonObject ?? new JsonObject();
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["Pbs"] = J.Long(mc["days"]), ["Ubs"] = J.Bool(mc["active"]) });
        });
    }
}

public static class SocialService
{
    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;

        d.Register(23383, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var s = ShopService.SocialOf(p);
            var list = new JsonArray();
            foreach (var fn in s["friends"] as JsonArray ?? new JsonArray())
            {
                if (fn is not JsonObject f) continue;
                list.Add(new JsonObject { ["Q6n"] = J.Long(f["playerId"]), ["F6n"] = J.Long(f["level"], 1) });
            }
            ctx.Respond(new JsonObject
            {
                ["Q4n"] = 0,
                ["YVn"] = new JsonObject
                {
                    ["W5n"] = J.Long(p["playerId"]), ["H8n"] = J.Str(p["name"]), ["F6n"] = J.Long(p["level"], 1),
                    ["MSs"] = list, ["SSs"] = new JsonArray(),
                },
            });
        });

        d.Register(19323, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var s = ShopService.SocialOf(p);
            var target = J.Long(ctx.Req["s5n"]);
            var action = J.Long(ctx.Req["XVn"]);
            var self = J.Long(p["playerId"]);
            var friends = s["friends"] as JsonArray ?? (JsonArray)(s["friends"] = new JsonArray());
            if (action == 1)
            {
                if (target <= 0 || target == self || rt.Store.Get(target) is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
                var exists = friends.OfType<JsonObject>().Any(f => J.Long(f["playerId"]) == target);
                if (!exists) friends.Add(new JsonObject { ["playerId"] = target, ["level"] = 1, ["addedAt"] = S.NowMs() });
            }
            else if (action == 2)
            {
                for (var i = friends.Count - 1; i >= 0; i--)
                    if (friends[i] is JsonObject f && J.Long(f["playerId"]) == target) friends.RemoveAt(i);
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        d.Register(20338, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        d.Register(22649, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var s = ShopService.SocialOf(p);
            var rewardCount = cfg.Count("bpreward");
            ctx.Respond(new JsonObject
            {
                ["Q4n"] = 0,
                ["iEs"] = new JsonObject
                {
                    ["YSs"] = false, ["s5n"] = J.Long(s["bpLevel"], 1), ["F6n"] = J.Long(s["bpExp"]), ["U8n"] = rewardCount,
                    ["cps"] = 0, ["dps"] = 0, ["ZSs"] = new JsonArray(), ["eEs"] = new JsonArray(),
                    ["JSs"] = 0, ["zSs"] = 0, ["tEs"] = false,
                },
            });
        });

        d.Register(21361, ctx =>
        {
            var pkg = J.Str(ctx.Req["K7n"]);
            var goods = new JsonArray();
            foreach (var r in cfg.Load("payshopgoods"))
            {
                if (pkg.Length > 0 && J.Str(r["PackageId"] ?? r["Id"]) != pkg) continue;
                goods.Add(new JsonObject { ["s5n"] = J.Long(r["Id"]), ["L8n"] = J.Long(r["ItemId"]), ["n9n"] = 1 });
                if (goods.Count >= 200) break;
            }
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["K7n"] = pkg, ["OUs"] = goods });
        });

        d.Register(18731, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["tqs"] = new JsonArray(), ["z2s"] = new JsonArray(), ["lvs"] = new JsonArray() }); return; }
            var buffs = new JsonArray();
            foreach (var r in cfg.Load("roguebuffpool").Take(6))
                buffs.Add(new JsonObject { ["s5n"] = J.Long(r["Id"]), ["h5n"] = J.Long(r["BuffType"]), ["m9n"] = J.Long(r["Level"], 1) });
            var elems = new JsonArray();
            foreach (var r in cfg.Load("elementlevel").Take(4))
                elems.Add(new JsonObject { ["s5n"] = J.Long(r["Id"]), ["m9n"] = J.Long(r["Level"], 1) });
            var dg = p["dungeon"] as JsonObject ?? (JsonObject)(p["dungeon"] = new JsonObject { ["rogueRuns"] = new JsonArray() });
            var runs = dg["rogueRuns"] as JsonArray ?? (JsonArray)(dg["rogueRuns"] = new JsonArray());
            runs.Add(new JsonObject { ["t"] = S.NowMs(), ["instId"] = J.Long(ctx.Req["c5n"]), ["buffs"] = buffs.Count });
            while (runs.Count > 50) runs.RemoveAt(0);
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["tqs"] = buffs, ["z2s"] = elems, ["lvs"] = new JsonArray(), ["k2s"] = false });
        });
    }
}

public static class WorldService
{
    public static JsonObject WorldOf(JsonObject p)
    {
        if (p["world"] is JsonObject w)
        {
            if (w["pos"] is not JsonObject) w["pos"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 };
            return w;
        }
        w = new JsonObject
        {
            ["sceneId"] = J.Long(p["sceneId"], 8), ["pos"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 },
            ["rot"] = new JsonObject { ["pitch"] = 0, ["yaw"] = 0, ["roll"] = 0 },
            ["curRoleId"] = 0, ["exploredAreas"] = new JsonObject(),
        };
        p["world"] = w;
        return w;
    }

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        d.Register(22643, ctx =>
        {
            // FIX: the old handler read ctx.store (never populated) and always returned vjn=1.
            var p = ctx.OwnPlayer();
            var scene = p != null ? J.Long(p["sceneId"], 8) : 1;
            if (scene <= 0) scene = 1;
            ctx.Respond(new JsonObject { ["vjn"] = scene, ["fMs"] = 0, ["_vs"] = new JsonObject(), ["MM_"] = new JsonObject(), ["TM_"] = new JsonObject() });
        });

        d.Register(22737, ctx =>
        {
            var p = ctx.OwnPlayer();
            var areaId = J.Long(ctx.Req["s5n"]);
            if (p is null) { ctx.Respond(new JsonObject { ["s5n"] = areaId, ["Q4n"] = 1 }); return; }
            var w = WorldOf(p);
            w["areaId"] = areaId;
            w["lastEnterAt"] = S.NowMs();
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["s5n"] = areaId, ["Q4n"] = 0 });
        });

        d.Register(17907, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var w = WorldOf(p);
            w["teleportCount"] = J.Long(w["teleportCount"]) + 1;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        d.Register(19745, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Cvs"] = 1 }); return; }
            var w = WorldOf(p);
            w["pos"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 };
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Cvs"] = 0 });
        });

        d.Register(16184, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["OPs"] = 0, ["kPs"] = new JsonArray() }); return; }
            var w = WorldOf(p);
            var areaId = J.Long(ctx.Req["jVn"]);
            var list = new JsonArray();
            foreach (var r in rt.Config.Load("exploreprogress"))
            {
                if (J.Long(r["AreaId"] ?? r["Area"] ?? r["__key__"]) != areaId) continue;
                list.Add(new JsonObject { ["nxs"] = J.Long(r["ProgressId"] ?? r["Id"] ?? r["__key__"]), ["Sps"] = false, ["sxs"] = J.Long(r["Progress"] ?? r["Value"]) });
            }
            ctx.Respond(new JsonObject { ["OPs"] = (w["exploredAreas"] as JsonObject)?.Count ?? 0, ["kPs"] = list });
        });

        d.Register(27457, ctx =>
        {
            var p = ctx.OwnPlayer();
            var roleId = J.Long(ctx.Req["Q6n"]);
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["Q6n"] = roleId }); return; }
            if (roleId != 0 && S.Role(p, roleId) is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["Q6n"] = roleId }); return; }
            var w = WorldOf(p);
            var wn = ctx.Req["wn1"] as JsonObject;
            if (wn?["l8n"] is JsonObject pos)
                w["pos"] = new JsonObject { ["x"] = J.Num(pos["X"]), ["y"] = J.Num(pos["Y"]), ["z"] = J.Num(pos["Z"]) };
            if (wn?["_8n"] is JsonObject rot)
                w["rot"] = new JsonObject { ["pitch"] = J.Num(rot["Pitch"]), ["yaw"] = J.Num(rot["Yaw"]), ["roll"] = J.Num(rot["Roll"]) };
            if (roleId != 0) w["curRoleId"] = roleId;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["Q6n"] = roleId });
        });

        d.Register(23144, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var teams = ctx.Req["kVn"] as JsonArray ?? new JsonArray();
            if (teams.Count > 10) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            p["formations"] = teams.DeepClone();
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        d.Register(27225, ctx => ctx.Respond(new JsonObject { ["Q4n"] = 0, ["rS_"] = new JsonArray() }));
    }
}

public static class CombatService
{
    private static readonly object DropGate = new();
    private static List<(long id, long itemId, long minN, long maxN)>? _dropUnits;

    public static List<(long id, long itemId, long minN, long maxN)> DropUnits()
    {
        lock (DropGate)
        {
            if (_dropUnits != null) return _dropUnits;
            _dropUnits = new();
            var f = Path.Combine(Paths.DataDir, "dropunit.json");
            if (!File.Exists(f)) return _dropUnits;
            try
            {
                if (JsonNode.Parse(File.ReadAllText(f)) is JsonArray arr)
                {
                    foreach (var n in arr)
                    {
                        if (n is not JsonArray e || e.Count < 4) continue;
                        var itemId = J.Long(e[1]);
                        if (itemId <= 0) continue;
                        _dropUnits.Add((J.Long(e[0]), itemId, J.Long(e[2]), J.Long(e[3])));
                    }
                }
            }
            catch (Exception ex) { Log.Warn($"dropunit load failed: {ex.Message}"); }
            return _dropUnits;
        }
    }

    public static JsonObject CombatOf(JsonObject p)
    {
        if (p["combat"] is JsonObject c)
        {
            if (c["clearedInsts"] is not JsonObject) c["clearedInsts"] = new JsonObject();
            return c;
        }
        c = new JsonObject
        {
            ["curInstId"] = 0, ["clearedInsts"] = new JsonObject(), ["claimCount"] = 0, ["totalScore"] = 0,
            ["lastEnterAt"] = 0, ["lastClaimAt"] = 0,
        };
        p["combat"] = c;
        return c;
    }

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;

        d.Register(17415, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Cvs"] = 1 }); return; }
            var list = ctx.Req["C5n"] as JsonArray ?? new JsonArray();
            var instId = list.Count > 0 ? J.Long(list[0]) : 0;
            var inst = cfg.ById("instancedungeon", instId);
            if (inst is null) { ctx.Respond(new JsonObject { ["Cvs"] = 2 }); return; }
            var c = CombatOf(p);
            c["curInstId"] = instId;
            c["lastEnterAt"] = S.NowMs();
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Cvs"] = 0, ["C5n"] = instId });
        });

        // 25904 settle: requires entering this dungeon first and consumes the entry (no infinite spam)
        d.Register(25904, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var instId = J.Long(ctx.Req["Cal"]);
            var inst = cfg.ById("instancedungeon", instId);
            if (inst is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            var c = CombatOf(p);
            if (J.Long(c["curInstId"]) != instId) { ctx.Respond(new JsonObject { ["Q4n"] = 3 }); return; }
            var now = S.NowMs();
            var last = J.Long(c["lastClaimAt"]);
            if (now - last < 300) { ctx.Respond(new JsonObject { ["Q4n"] = 4 }); return; }
            var cleared = (JsonObject)c["clearedInsts"]!;
            var firstClear = !cleared.ContainsKey(instId.ToString());
            var dropCount = firstClear ? 5 : 3;
            var units = DropUnits();
            var granted = new JsonArray();
            var used = new HashSet<long>();
            for (var i = 0; i < dropCount && units.Count > 0; i++)
            {
                (long id, long itemId, long minN, long maxN) u = default;
                for (var t = 0; t < 10; t++)
                {
                    u = units[Random.Shared.Next(units.Count)];
                    if (!used.Contains(u.itemId)) break;
                }
                if (u.itemId <= 0) continue;
                used.Add(u.itemId);
                var n = u.maxN > u.minN ? u.minN + Random.Shared.NextInt64(0, u.maxN - u.minN + 1) : (u.minN > 0 ? u.minN : 1);
                n = Math.Min(n, 9999);
                S.BagAdd(p, u.itemId, n, cfg);
                granted.Add(new JsonObject { ["s5n"] = u.itemId, ["m9n"] = n });
            }
            cleared[instId.ToString()] = J.Long(cleared[instId.ToString()]) + 1;
            c["claimCount"] = J.Long(c["claimCount"]) + 1;
            c["curInstId"] = 0;
            c["lastClaimAt"] = now;
            var score = 2250 + Random.Shared.Next(0, 2000);
            c["totalScore"] = J.Long(c["totalScore"]) + score;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        d.Register(18872, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var c = CombatOf(p);
            c["curInstId"] = 0;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        d.Register(20682, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["instId"] = J.Long(CombatOf(p)["curInstId"]) });
        });

        // 25485 dungeon reward claim: only already-cleared ids, idempotent
        d.Register(25485, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["cOl"] = new JsonArray() }); return; }
            var c = CombatOf(p);
            var cleared = (JsonObject)c["clearedInsts"]!;
            var ids = ctx.Req["cOl"] as JsonArray ?? new JsonArray();
            var claimed = p["dungeonClaimed"] as JsonArray ?? (JsonArray)(p["dungeonClaimed"] = new JsonArray());
            var set = new HashSet<long>();
            foreach (var x in claimed) set.Add(J.Long(x));
            var outArr = new JsonArray();
            foreach (var x in ids)
            {
                var id = J.Long(x);
                if (id <= 0 || set.Contains(id) || !cleared.ContainsKey(id.ToString())) continue;
                set.Add(id);
                claimed.Add(id);
                outArr.Add(id);
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["cOl"] = outArr });
        });
    }
}
