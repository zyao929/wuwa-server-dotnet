using System.Text.Json.Nodes;

namespace Wuwa;

public static class GachaService
{
    private const double RATE_5_BASE = 0.008;
    private const double RATE_4 = 0.060;
    private const int PITY_5 = 80, PITY_4 = 10;
    private const double UP_CHANCE = 0.5;
    private const int NOVICE_TOTAL = 50;
    private const string PROB_TEXT =
        "5星角色唤取基础概率0.8%，含保底综合概率1.8%，至少80次必定获得5星角色；" +
        "4星角色/武器唤取基础概率6.0%，至少10次必定获得4星以上；" +
        "3星武器唤取概率93.2%；当唤取获得5星角色时，有50%概率为限定UP角色，若非UP则下次必为UP。";

    private sealed record PoolDef(long Id, string Name, bool Weapon, long[] UpIds, long[] FourStarIds);
    private static readonly PoolDef[] Pools38 =
    {
        new(100088, "盛放于昨日梦土的花朵", false, new long[] { 1512 }, new long[] { 1602, 1204, 1202 }),
        new(100089, "符文烁醒之刻", false, new long[] { 1412 }, new long[] { 1602, 1204, 1202 }),
        new(100090, "倦客不知身近远", false, new long[] { 1411 }, new long[] { 1602, 1204, 1202 }),
        new(100091, "安魂", true, new long[] { 21030076 }, new long[] { 21030044, 21050024, 21040064 }),
        new(100092, "昭日译注", true, new long[] { 21040066 }, new long[] { 21030044, 21050024, 21040064 }),
        new(100093, "裁竹", true, new long[] { 21020066 }, new long[] { 21030044, 21050024, 21040064 }),
        new(100094, "牵翎祈万声", false, new long[] { 1610 }, Array.Empty<long>()),
        new(100095, "斟雨祝荷风", false, new long[] { 1110 }, Array.Empty<long>()),
        new(100096, "雪色所映千般未来", false, new long[] { 1108 }, Array.Empty<long>()),
        new(100085, "武器活动唤取·下期一", true, new long[] { 21020106 }, Array.Empty<long>()),
        new(100086, "武器活动唤取·下期二", true, new long[] { 21050116 }, Array.Empty<long>()),
        new(100087, "武器活动唤取·下期三", true, new long[] { 21020096 }, Array.Empty<long>()),
    };
    private static readonly Dictionary<long, PoolDef> PoolDefs = Pools38.ToDictionary(p => p.Id);

    private static readonly long Phase1Start = new DateTimeOffset(2026, 11, 12, 5, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
    private static readonly long Phase1End = new DateTimeOffset(2026, 12, 3, 9, 59, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
    private static readonly long Phase2Start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
    private static readonly long Phase2End = new DateTimeOffset(2026, 12, 21, 11, 59, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

    /// <summary>True for gachaviewinfo types that are weapon banners (3,5,6,8,10,12,14).</summary>
    private static bool IsWeaponType(int type) => type is 3 or 5 or 6 or 8 or 10 or 12 or 14;

    private static double FiveStarRate(int n, bool novice)
    {
        if (novice)
        {
            if (n >= NOVICE_TOTAL) return 1;
            if (n < 41) return RATE_5_BASE;
            return Math.Min(1, RATE_5_BASE + 0.06 * (n - 41 + 1));
        }
        if (n >= 79) return 1;
        if (n < 66) return RATE_5_BASE;
        if (n <= 70) return RATE_5_BASE + 0.04 * (n - 66 + 1);
        var p1 = RATE_5_BASE + 0.04 * (70 - 66 + 1);
        if (n <= 75) return p1 + 0.08 * (n - 70);
        var p2 = p1 + 0.08 * (75 - 70);
        return Math.Min(1, p2 + 0.10 * (n - 75));
    }

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;

        List<long> PoolIds()
        {
            var ids = new List<long>();
            var seen = new HashSet<long>();
            foreach (var r in cfg.Load("gachaviewinfo"))
            {
                var id = J.Long(r["Id"]);
                var t = J.Int(r["Type"]);
                if (id > 0 && (t == 1 || t == 4 || t == 5) && seen.Add(id)) ids.Add(id);
            }
            foreach (var def in Pools38) if (seen.Add(def.Id)) ids.Add(def.Id);
            return ids;
        }

        int ViewType(long poolId)
        {
            var view = cfg.ById("gachaviewinfo", poolId);
            return view != null ? J.Int(view["Type"]) : 0;
        }
        string PoolKind(long poolId)
        {
            var t = ViewType(poolId);
            if (t == 1) return "novice";
            if (t == 4 || t == 5) return "standard";
            if (t == 2 || t == 3) return "limited";
            return PoolDefs.ContainsKey(poolId) ? "limited" : "standard";
        }
        bool WeaponPool(long poolId)
        {
            if (PoolDefs.TryGetValue(poolId, out var def)) return def.Weapon;
            return IsWeaponType(ViewType(poolId));
        }
        (long Id, int CostItem) CostOf(long poolId) => (WeaponPool(poolId) ? 50002 : 50001, 1);

        var fiveStarRoles = cfg.Load("roleinfo").Where(r => J.Long(r["QualityId"]) == 5).Select(r => J.Long(r["Id"])).Where(x => x > 0).ToList();
        var fourStarRoles = cfg.Load("roleinfo").Where(r => J.Long(r["QualityId"]) == 4).Select(r => J.Long(r["Id"])).Where(x => x > 0).ToList();
        var weaponRows = cfg.Load("weaponconf");
        var fiveStarWeapons = weaponRows.Where(r => J.Long(r["QualityId"]) == 5).Select(r => J.Long(r["ItemId"])).Where(x => x > 0).ToList();
        var fourStarWeapons = weaponRows.Where(r => J.Long(r["QualityId"]) == 4).Select(r => J.Long(r["ItemId"])).Where(x => x > 0).ToList();
        var threeStarWeapons = weaponRows.Where(r => J.Long(r["QualityId"]) == 3).Select(r => J.Long(r["ItemId"])).Where(x => x > 0).ToList();
        var threeStarItems = cfg.Load("iteminfo").Where(r => J.Long(r["QualityId"]) == 3).Select(r => J.Long(r["Id"])).Where(x => x > 0).ToList();

        long Pick(List<long> list, long fallback) => list.Count > 0 ? list[Random.Shared.Next(list.Count)] : fallback;

        JsonObject RollOne(JsonObject p, long poolId)
        {
            var st = S.GachaPoolState(p, poolId);
            var root = S.GachaRoot(p);
            st["pity5"] = J.Long(st["pity5"]) + 1;
            st["pity4"] = J.Long(st["pity4"]) + 1;
            st["total"] = J.Long(st["total"]) + 1;
            root["total"] = J.Long(root["total"]) + 1;
            var today = DateTime.UtcNow.ToString("yyyyMMdd");
            if (J.Str(st["day"]) != today) { st["day"] = today; st["today"] = 0; }
            st["today"] = J.Long(st["today"]) + 1;

            long quality = 3, itemId = 0;
            var kind = PoolKind(poolId);
            var isNovice = kind == "novice";
            // BUG FIX: the old server incremented pity5 and then evaluated fiveStarRate(pity5 + 1), forcing 5★ one pull early.
            var n5 = (int)J.Long(st["pity5"]);
            var hardPity = isNovice ? NOVICE_TOTAL : PITY_5;
            var rate = FiveStarRate(n5, isNovice);
            if (n5 >= hardPity || Random.Shared.NextDouble() < rate)
            {
                quality = 5;
                st["pity5"] = 0;
                var def = PoolDefs.GetValueOrDefault(poolId);
                var isWeapon = WeaponPool(poolId);
                var upIds = def?.UpIds ?? Array.Empty<long>();
                if (isWeapon)
                {
                    itemId = upIds.Length > 0 ? upIds[Random.Shared.Next(upIds.Length)] : Pick(fiveStarWeapons, 21010016);
                    st["guaranteed"] = false;
                    AddHistory(root, poolId, itemId, 5, true, true);
                }
                else
                {
                    var isUp = J.Bool(st["guaranteed"]) || Random.Shared.NextDouble() < UP_CHANCE;
                    st["guaranteed"] = !isUp;
                    itemId = isUp && upIds.Length > 0 ? upIds[Random.Shared.Next(upIds.Length)] : Pick(fiveStarRoles, 1503);
                    AddHistory(root, poolId, itemId, 5, isUp, false);
                }
            }
            else if (J.Long(st["pity4"]) >= PITY_4 || Random.Shared.NextDouble() < RATE_4)
            {
                quality = 4;
                st["pity4"] = 0;
                var isWeapon = WeaponPool(poolId);
                var def = PoolDefs.GetValueOrDefault(poolId);
                var list4 = isWeapon ? fourStarWeapons : fourStarRoles;
                itemId = Pick(list4, isWeapon ? 21010024 : 1402);
                AddHistory(root, poolId, itemId, 4, false, isWeapon);
            }
            else
            {
                quality = 3;
                var isWeapon = WeaponPool(poolId);
                var list3 = isWeapon ? threeStarWeapons : threeStarItems;
                itemId = Pick(list3, isWeapon ? 21010014 : 1);
            }
            var hist = root["history"] as JsonArray ?? new JsonArray();
            while (hist.Count > 500) hist.RemoveAt(0);
            return new JsonObject { ["L8n"] = itemId, ["n9n"] = 1, ["quality"] = quality };
        }

        void AddHistory(JsonObject root, long poolId, long itemId, long quality, bool up, bool weapon)
        {
            var hist = root["history"] as JsonArray ?? (JsonArray)(root["history"] = new JsonArray());
            hist.Add(new JsonObject
            {
                ["t"] = S.NowMs(), ["poolId"] = poolId, ["itemId"] = itemId, ["quality"] = quality, ["up"] = up, ["weapon"] = weapon,
            });
        }

        void ApplyResults(JsonObject p, List<JsonObject> results)
        {
            var roles = S.Roles(p);
            var weapons = S.Weapons(p);
            var weaponExists = weaponRows.ToDictionary(r => J.Long(r["ItemId"]), r => true);
            foreach (var r in results)
            {
                var itemId = J.Long(r["L8n"]);
                var n = Math.Max(1, J.Long(r["n9n"]));
                if (weaponExists.ContainsKey(itemId))
                {
                    for (var i = 0; i < n; i++)
                    {
                        var incr = S.NewWeaponIncrId(p);
                        weapons[incr.ToString()] = new JsonObject
                        {
                            ["incrId"] = incr, ["weaponId"] = itemId, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1,
                        };
                    }
                    continue;
                }
                var roleInfo = cfg.ById("roleinfo", itemId);
                if (roleInfo != null)
                {
                    for (var i = 0; i < n; i++)
                    {
                        var owned = roles[itemId.ToString()] as JsonObject;
                        if (owned is null)
                        {
                            roles[itemId.ToString()] = S.NewRole(itemId);
                        }
                        else
                        {
                            var chain = J.Long(owned["chain"]);
                            if (chain < 6) owned["chain"] = chain + 1;
                            else S.BagAdd(p, 50003, 20, cfg); // max-chain duplicate compensation
                        }
                    }
                    continue;
                }
                S.BagAdd(p, itemId, n, cfg);
            }
        }

        // 25069 gacha info
        d.Register(25069, ctx =>
        {
            var p = ctx.OwnPlayer();
            var pools = new JsonArray();
            var now = S.NowMs();
            var phase2 = now >= Phase2Start;
            foreach (var pid in PoolIds())
            {
                var st = p != null ? S.GachaPoolState(p, pid) : new JsonObject { ["total"] = 0 };
                var def = PoolDefs.GetValueOrDefault(pid);
                var kind = PoolKind(pid);
                var (costItem, _) = CostOf(pid);
                var halfPhase2 = pid >= 100094 || (pid >= 100085 && pid <= 100087);
                var begin = kind == "limited" ? (halfPhase2 ? Phase2Start : Phase1Start) : 0;
                var end = kind == "limited" ? (halfPhase2 ? Phase2End : Phase1End) : 0;
                pools.Add(new JsonObject
                {
                    ["s5n"] = pid,
                    ["_9n"] = J.Str(st["day"]) == DateTime.UtcNow.ToString("yyyyMMdd") ? J.Long(st["today"]) : 0,
                    ["u9n"] = J.Long(st["total"]),
                    ["L8n"] = costItem,
                    ["WUs"] = new JsonArray(),
                    ["KUs"] = 0,
                    ["QUs"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["s5n"] = pid, ["cps"] = begin, ["dps"] = end, ["tbs"] = "", ["fb_"] = "", ["Cb_"] = 0,
                            ["gb_"] = "", ["pb_"] = new JsonArray(), ["vb_"] = new JsonArray(), ["yb_"] = new JsonArray(), ["Wzd"] = PROB_TEXT,
                        },
                    },
                    ["cps"] = begin, ["dps"] = end, ["XUs"] = 0,
                    ["YUs"] = kind == "novice" ? NOVICE_TOTAL : 0,
                    ["JUs"] = "", ["iIp"] = 0, ["v30"] = new JsonArray(), ["y30"] = false, ["jX0"] = kind == "novice",
                });
            }
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["zUs"] = pools, ["ews"] = "", ["ZUs"] = 0 });
        });

        // 21264 pool detail
        d.Register(21264, ctx =>
        {
            var poolId = J.Long(ctx.Req["o9n"]);
            ctx.Respond(new JsonObject { ["fMs"] = new JsonObject { ["Q4n"] = 0, ["lvs"] = new JsonArray() }, ["HTa"] = S.NowMs() });
        });

        // 29160 switch pool (validated, persisted for UI state only)
        d.Register(29160, ctx =>
        {
            var p = ctx.OwnPlayer();
            var poolId = J.Long(ctx.Req["o9n"]);
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            if (poolId != 0 && !PoolIds().Contains(poolId)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            if (poolId != 0) { p["lastPoolId"] = poolId; rt.Store.Save(p); }
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        // 19232 gacha draw
        d.Register(19232, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["tws"] = new JsonArray() }); return; }
            var allowed = PoolIds();
            var poolId = J.Long(ctx.Req["t9n"]);
            if (poolId == 0) poolId = J.Long(ctx.Req["s5n"]);
            if (poolId == 0) poolId = allowed.Count > 0 ? allowed[0] : 0;
            if (!allowed.Contains(poolId)) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["tws"] = new JsonArray() }); return; }
            var times = J.Long(ctx.Req["i9n"]);
            if (times == 0) times = J.Long(ctx.Req["ijn"]);
            if (times == 0) times = 1; // protocol field absent: default single pull (same as the original server)
            if (times != 1 && times != 10) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["tws"] = new JsonArray() }); return; }
            var kind = PoolKind(poolId);
            // Limited banners are only open inside their published window; standard/novice remain open.
            var now = S.NowMs();
            if (kind == "limited")
            {
                var halfPhase2 = poolId >= 100094 || (poolId >= 100085 && poolId <= 100087);
                var begin = halfPhase2 ? Phase2Start : Phase1Start;
                var end = halfPhase2 ? Phase2End : Phase1End;
                if (now < begin || now >= end)
                {
                    ctx.Respond(new JsonObject { ["Q4n"] = 40, ["tws"] = new JsonArray() });
                    return;
                }
            }
            var (costItem, per) = CostOf(poolId);
            var need = per * times;
            if (S.BagCount(p, costItem) < need)
            {
                ctx.Respond(new JsonObject { ["Q4n"] = 41, ["tws"] = new JsonArray() });
                return;
            }
            if (kind == "novice")
            {
                var stN = S.GachaPoolState(p, poolId);
                var left = NOVICE_TOTAL - J.Long(stN["total"]);
                if (left <= 0) { ctx.Respond(new JsonObject { ["Q4n"] = 40, ["tws"] = new JsonArray() }); return; }
                if (need > left) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["tws"] = new JsonArray() }); return; }
            }
            S.BagSpend(p, costItem, need);
            var results = new List<JsonObject>();
            for (var i = 0; i < times; i++) results.Add(RollOne(p, poolId));
            ApplyResults(p, results);
            rt.Store.Save(p);
            var e9 = new JsonArray();
            foreach (var r in results) e9.Add(new JsonObject { ["L8n"] = J.Long(r["L8n"]), ["n9n"] = J.Long(r["n9n"]) });
            var b6 = new JsonObject
            {
                ["e9n"] = results.Count > 0 ? new JsonObject { ["L8n"] = J.Long(results[0]["L8n"]), ["n9n"] = 1 } : null,
                ["a9n"] = e9, ["h9n"] = new JsonArray(),
            };
            var tws = new JsonArray { b6 };
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["tws"] = tws });
            ctx.Push(20485, new JsonObject { ["tws"] = tws.DeepClone() });
        });
    }
}
