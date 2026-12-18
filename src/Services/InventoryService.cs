using System.Text.Json.Nodes;

namespace Wuwa;

public static class InventoryService
{
    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;

        JsonObject Snapshot(JsonObject p)
        {
            var arr = new JsonArray();
            var items = p["items"] as JsonObject ?? new JsonObject();
            foreach (var (k, v) in items)
            {
                if (!long.TryParse(k, out var id) || id == 0) continue;
                var rec = v as JsonObject;
                var count = rec != null ? J.Long(rec["count"]) : J.Long(v);
                if (count <= 0) continue;
                arr.Add(new JsonObject
                {
                    ["s5n"] = id, ["m9n"] = count,
                    ["b9n"] = rec != null ? J.Long(rec["uniqId"]) : 0,
                    ["Xws"] = rec != null ? J.Long(rec["endTime"]) : 0,
                });
            }
            return new JsonObject { ["Dws"] = arr };
        }

        // 17423 inventory list
        d.Register(17423, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Dws"] = new JsonArray() }); return; }
            var list = new JsonArray();
            foreach (var it in (JsonArray)Snapshot(p)["Dws"]!)
            {
                if (it is not JsonObject o) continue;
                list.Add(new JsonObject { ["s5n"] = J.Long(o["s5n"]), ["m9n"] = J.Long(o["m9n"]), ["Xws"] = J.Long(o["Xws"]) });
            }
            ctx.Respond(new JsonObject { ["Dws"] = list });
        });

        // 22706 inventory list (another view)
        d.Register(22706, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Zws"] = new JsonArray(), ["eIp"] = new JsonArray() }); return; }
            var list = new JsonArray();
            foreach (var it in (JsonArray)Snapshot(p)["Dws"]!)
            {
                if (it is not JsonObject o) continue;
                list.Add(new JsonObject { ["L8n"] = J.Long(o["s5n"]), ["m9n"] = J.Long(o["m9n"]), ["b9n"] = J.Long(o["b9n"]) });
            }
            ctx.Respond(new JsonObject { ["Zws"] = list, ["eIp"] = new JsonArray() });
        });

        // 25405 bag gift contents (preview only)
        d.Register(25405, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["OUs"] = new JsonArray() }); return; }
            var list = new JsonArray();
            var n = 0;
            foreach (var it in (JsonArray)Snapshot(p)["Dws"]!)
            {
                if (it is not JsonObject o || n++ >= 30) break;
                list.Add(new JsonObject { ["s5n"] = J.Long(o["s5n"]), ["m9n"] = J.Long(o["m9n"]), ["b9n"] = J.Long(o["b9n"]) });
            }
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["OUs"] = list });
        });

        // 16256 exchange list
        d.Register(16256, ctx =>
        {
            var rows = cfg.Load("itemexchangecontent");
            var arr = new JsonArray();
            foreach (var r in rows)
            {
                arr.Add(new JsonObject
                {
                    ["L8n"] = J.Long(r["ItemId"]), ["_9n"] = J.Long(r["Times"]), ["u9n"] = J.Long(r["GainCount"]),
                    ["Exs"] = 0, ["yxs"] = 0,
                });
            }
            ctx.Respond(new JsonObject { ["Ixs"] = arr });
        });

        // 16929 exchange execute: cost data is absent from the official tables, so exchange is disabled
        // unless an explicit cost file is provided by the operator (data/exchange_costs.json).
        d.Register(16929, ctx =>
        {
            var p = ctx.OwnPlayer();
            var itemId = J.Long(ctx.Req["L8n"]);
            var times = J.Long(ctx.Req["n9n"]);
            if (times == 0) times = J.Long(ctx.Req["m9n"]);
            if (times == 0) times = 1;
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["L8n"] = itemId, ["n9n"] = 0 }); return; }
            if (times <= 0 || times > 999) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["L8n"] = itemId, ["n9n"] = 0 }); return; }
            var rule = cfg.Load("itemexchangecontent").FirstOrDefault(r => J.Long(r["ItemId"]) == itemId);
            if (rule is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["L8n"] = itemId, ["n9n"] = 0 }); return; }
            var maxTimes = J.Long(rule["Times"]);
            if (maxTimes <= 0) maxTimes = 1;
            if (times > maxTimes) { ctx.Respond(new JsonObject { ["Q4n"] = 3, ["L8n"] = itemId, ["n9n"] = 0 }); return; }
            // Exchange requires an explicit operator-supplied cost; with no cost rule it is refused.
            var costs = LoadExchangeCosts();
            if (costs is null || !costs.TryGetPropertyValue(itemId.ToString(), out var cn) || cn is not JsonObject cost)
            {
                ctx.Respond(new JsonObject { ["Q4n"] = 2, ["L8n"] = itemId, ["n9n"] = 0 });
                return;
            }
            var costItem = J.Long(cost["itemId"]);
            var costEach = J.Long(cost["count"]);
            var totalCost = costEach * times;
            if (costItem <= 0 || costEach <= 0 || S.BagCount(p, costItem) < totalCost)
            {
                ctx.Respond(new JsonObject { ["Q4n"] = 3, ["L8n"] = itemId, ["n9n"] = 0 });
                return;
            }
            S.BagSpend(p, costItem, totalCost);
            var gain = Math.Max(1, J.Long(rule["GainCount"])) * times;
            S.BagAdd(p, itemId, gain, cfg);
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["L8n"] = itemId, ["n9n"] = gain });
        });

        // 15211 use item: strictly positive count, capped by owned amount
        d.Register(15211, ctx =>
        {
            var p = ctx.OwnPlayer();
            var itemId = J.Long(ctx.Req["L8n"]);
            var need = J.Long(ctx.Req["m9n"]);
            if (need == 0) need = 1;
            if (p is null || itemId <= 0) { ctx.Respond(new JsonObject { ["G9n"] = 1 }); return; }
            if (need <= 0 || need > 1000000) { ctx.Respond(new JsonObject { ["G9n"] = 1 }); return; }
            var have = S.BagCount(p, itemId);
            if (have < need) { ctx.Respond(new JsonObject { ["G9n"] = 2 }); return; }
            S.BagSpend(p, itemId, need);
            var remain = S.BagCount(p, itemId);
            var items = S.Items(p);
            var rec = items[itemId.ToString()] as JsonObject;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["G9n"] = 0 });
            ctx.Push(27265, new JsonObject
            {
                ["Dws"] = new JsonArray { new JsonObject { ["s5n"] = itemId, ["m9n"] = remain, ["Xws"] = rec != null ? J.Long(rec["endTime"]) : 0 } },
                ["Aws"] = true,
            });
        });

        // 26576 destroy preview
        d.Register(26576, ctx =>
        {
            var list = ctx.Req["O9n"] as JsonArray ?? new JsonArray();
            long total = 0;
            if (list.Count <= 100)
            {
                foreach (var it in list)
                {
                    if (it is not JsonObject o) continue;
                    var n = J.Long(o["m9n"]);
                    if (n > 0) total += n;
                }
            }
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["_vs"] = new JsonObject(), ["Pbs"] = Math.Min(total, int.MaxValue), ["Ubs"] = false });
        });

        // 17570 destroy: validates input and only deletes owned item entries
        d.Register(17570, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["G9n"] = 1 }); return; }
            var list = ctx.Req["O9n"] as JsonArray ?? new JsonArray();
            if (list.Count > 100) { ctx.Respond(new JsonObject { ["G9n"] = 1 }); return; }
            var items = S.Items(p);
            var removed = 0;
            foreach (var it in list)
            {
                if (it is not JsonObject o) continue;
                var id = J.Long(o["L8n"]);
                var cnt = J.Long(o["m9n"]);
                if (id <= 0) continue;
                var have = S.BagCount(p, id);
                if (have <= 0) continue;
                // Destroying a stack requires asking for at least the whole stack (old API semantics).
                if (cnt > 0 && cnt < have) continue;
                items.Remove(id.ToString());
                removed++;
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["G9n"] = 0 });
        });

        // 28901 weapons list
        d.Register(28901, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Uws"] = new JsonArray() }); return; }
            var arr = new JsonArray();
            var weaponConf = cfg.Load("weaponconf");
            var weaponLv = cfg.Load("weaponlevel");
            foreach (var (_, wn) in S.Weapons(p))
            {
                if (wn is not JsonObject w) continue;
                var wid = w["weaponId"] ?? w["itemId"] ?? 0;
                JsonObject? conf = weaponConf.FirstOrDefault(r => J.Long(r["ItemId"]) == J.Long(wid));
                var level = J.Long(w["level"], 1);
                JsonObject? lvRow = conf != null
                    ? weaponLv.FirstOrDefault(r => J.Long(r["LevelId"]) == J.Long(conf["LevelId"]) && J.Long(r["Level"]) == level)
                    : null;
                arr.Add(new JsonObject
                {
                    ["s5n"] = level, ["b9n"] = J.Long(w["exp"]), ["Vws"] = J.Long(w["breach"]),
                    ["Cjn"] = conf != null ? J.Long(conf["QualityId"]) : 0,
                    ["gjn"] = conf != null ? J.Long(conf["ResonLevelLimit"]) : 0,
                    ["ujn"] = conf != null ? J.Long(conf["WeaponType"]) : 0,
                    ["fjn"] = lvRow != null ? J.Long(lvRow["Exp"]) : 0,
                    ["Q6n"] = J.Long(wid),
                });
            }
            ctx.Respond(new JsonObject { ["Uws"] = arr });
        });

        // 24954 phantoms list
        d.Register(24954, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["kws"] = 0, ["Ows"] = new JsonArray(), ["Nws"] = new JsonArray(), ["qws"] = new JsonArray(), ["Gws"] = new JsonArray(), ["gyg"] = 0 }); return; }
            var list = S.Phantoms(p);
            var outList = new JsonArray();
            foreach (var pn in list)
            {
                if (pn is not JsonObject ph) continue;
                var itemId = J.Long(ph["itemId"] ?? ph["phantomId"]);
                outList.Add(new JsonObject { ["Q6n"] = itemId, ["bws"] = new JsonArray(), ["Bws"] = new JsonArray() });
            }
            ctx.Respond(new JsonObject { ["kws"] = list.Count, ["Ows"] = outList, ["gyg"] = 0, ["Nws"] = new JsonArray(), ["qws"] = new JsonArray(), ["Gws"] = new JsonArray() });
        });

        // 17597 bag state
        d.Register(17597, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["zws"] = false, ["ZEp"] = false }); return; }
            var st = p["bagState"] as JsonObject ?? (JsonObject)(p["bagState"] = new JsonObject { ["zws"] = false, ["ZEp"] = false });
            ctx.Respond(new JsonObject { ["zws"] = J.Bool(st["zws"]), ["ZEp"] = J.Bool(st["ZEp"]) });
        });

        // 21324 item deliver status (no client-controlled grant)
        d.Register(21324, ctx => ctx.Respond(new JsonObject { ["BEs"] = 0 }));

        // 15779 / 26395 action acknowledgements
        foreach (var id in new[] { 15779, 26395 })
        {
            d.Register(id, ctx =>
            {
                if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["G9n"] = 1 }); return; }
                ctx.Respond(new JsonObject { ["G9n"] = 0 });
            });
        }

        // 29332 role gift: no gift/reward table exists; grant is retired to stop arbitrary item injection.
        d.Register(29332, ctx =>
        {
            ctx.Respond(new JsonObject { ["Q4n"] = 1 });
        });
    }

    private static readonly object CostGate = new();
    private static JsonObject? _exchangeCosts;
    private static bool _exchangeLoaded;

    private static JsonObject? LoadExchangeCosts()
    {
        lock (CostGate)
        {
            if (_exchangeLoaded) return _exchangeCosts;
            _exchangeLoaded = true;
            var f = Path.Combine(Paths.DataDir, "exchange_costs.json");
            if (!File.Exists(f)) return _exchangeCosts = null;
            try
            {
                var parsed = J.ReadObjFile(f);
                return _exchangeCosts = parsed["rules"] as JsonObject ?? parsed;
            }
            catch (Exception e) { Log.Warn($"exchange_costs.json invalid: {e.Message}"); return _exchangeCosts = null; }
        }
    }
}
