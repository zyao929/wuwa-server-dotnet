using System.Text.Json.Nodes;

namespace Wuwa;

public static class PhantomService
{
    private static JsonObject? _mainMap;

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;
        var phantomItems = cfg.Load("phantomitem");
        var phantomLevels = cfg.Load("phantomlevel");
        var expItems = cfg.Load("phantomexpitem");
        var mainItems = cfg.Load("phantommainpropitem");
        var subProps = cfg.Load("phantomsubproperty");
        var qualities = cfg.Load("phantomquality");
        var growth = cfg.Load("phantomgrowth");

        JsonObject? Item(long itemId) => phantomItems.FirstOrDefault(r => J.Long(r["ItemId"] ?? r["__key__"]) == itemId);
        long ExpOf(long itemId) => J.Long(expItems.FirstOrDefault(r => J.Long(r["ItemId"] ?? r["__key__"]) == itemId)?["Exp"]);
        JsonObject? Quality(long qualityId) => qualities.FirstOrDefault(r => J.Long(r["Quality"] ?? r["__key__"]) == qualityId);

        (int maxLv, long nextExp) LevelExp(long groupId, long level)
        {
            var rows = phantomLevels.Where(r => J.Long(r["GroupId"]) == groupId)
                .Select(r => (lv: J.Long(r["Level"]), exp: J.Long(r["Exp"]))).Where(x => x.lv > 0).OrderBy(x => x.lv).ToList();
            var maxLv = rows.Count > 0 ? (int)rows[^1].lv : 1;
            var next = rows.FirstOrDefault(x => x.lv == level + 1);
            return (maxLv, next.lv == 0 ? 0 : next.exp);
        }

        long GrowthValue(long growthId, long level)
        {
            var rows = growth.Where(r => J.Long(r["GrowthId"]) == growthId).ToList();
            if (rows.Count == 0) return 10000;
            var hit = rows.FirstOrDefault(r => (r["Level"] is null ? level == 0 : J.Long(r["Level"]) == level));
            return hit != null ? J.Long(hit["Value"], 10000) : 10000;
        }

        List<(long id, long propId, long value, long growthId)> PropPool(long itemId)
        {
            if (_mainMap is null)
            {
                try { _mainMap = J.ReadObjFile(Path.Combine(Paths.DataDir, "phantom_mainprop_real.json")); }
                catch { _mainMap = new JsonObject { ["itemToGroup"] = new JsonObject() }; }
            }
            var list = new List<(long, long, long, long)>();
            var entry = (_mainMap["itemToGroup"] as JsonObject)?[itemId.ToString()] as JsonObject;
            if (entry?["PropItems"] is JsonArray pids)
            {
                foreach (var pn in pids)
                {
                    var pid = J.Long(pn);
                    var r = mainItems.FirstOrDefault(x => J.Long(x["Id"] ?? x["__key__"]) == pid);
                    if (r != null) list.Add((pid, J.Long(r["PropId"]), J.Long(r["StandardProperty"]), J.Long(r["GrowthId"])));
                }
            }
            if (list.Count == 0)
            {
                foreach (var r in mainItems.Take(200))
                    list.Add((J.Long(r["Id"]), J.Long(r["PropId"]), J.Long(r["StandardProperty"]), J.Long(r["GrowthId"])));
            }
            return list;
        }

        JsonObject ToT5s(JsonObject ph)
        {
            var itemId = J.Long(ph["itemId"] ?? ph["phantomId"]);
            var conf = Item(itemId) ?? new JsonObject();
            var lsg = new JsonArray();
            if (ph["viceProps"] is JsonArray vp)
                foreach (var v in vp) if (v is JsonObject vo) lsg.Add(J.Long(vo["Z4n"]));
            return new JsonObject
            {
                ["s5n"] = itemId, ["b9n"] = J.Long(ph["uniqId"]), ["Vws"] = J.Long(ph["level"], 1), ["Hws"] = J.Long(ph["exp"]),
                ["Kws"] = J.Long(conf["Rarity"]), ["Z7n"] = J.Bool(ph["locked"]) ? 1 : 0, ["Bjn"] = J.Bool(ph["discarded"]) ? 1 : 0,
                ["Xtm"] = 0, ["jws"] = null, ["Wws"] = null, ["bNg"] = null, ["LSg"] = lsg,
            };
        }

        JsonObject Costs()
        {
            var f = Path.Combine(Paths.DataDir, "phantom_costs.json");
            if (File.Exists(f))
            {
                try { return J.ReadObjFile(f); } catch (Exception e) { Log.Warn($"phantom_costs.json: {e.Message}"); }
            }
            return new JsonObject
            {
                ["mainPolish"] = new JsonObject { ["itemId"] = 50003, ["count"] = 200 },
                ["vicePolish"] = new JsonObject { ["itemId"] = 50003, ["count"] = 100 },
                ["batchPolish"] = new JsonObject { ["itemId"] = 50003, ["count"] = 200 },
            };
        }
        (long itemId, long count) Cost(string key)
        {
            var c = Costs()[key] as JsonObject;
            var id = c != null ? J.Long(c["itemId"]) : 0;
            var n = c != null ? J.Long(c["count"]) : 0;
            return id > 0 && n > 0 ? (id, n) : (50003, 200);
        }

        // 25666 upgrade: consumes every requested material, validates ownership, updates the exp curve per level.
        d.Register(25666, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var uniqId = J.Long(ctx.Req["w5n"]);
            var ph = S.FindPhantom(p, uniqId);
            if (ph is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            var mats = ctx.Req["tHn"] as JsonArray ?? new JsonArray();
            var entries = new List<(long iid, long n)>();
            foreach (var mn in mats)
            {
                if (mn is not JsonObject m) continue;
                var iid = J.Long(m["L8n"] ?? m["itemId"]);
                var n = J.Long(m["m9n"] ?? m["count"]);
                if (n == 0) n = 1;
                entries.Add((iid, n));
            }
            if (entries.Count == 0)
            {
                var wxu = J.Long(ctx.Req["wxu"]);
                if (wxu <= 0) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
                entries.Add((wxu, 1));
            }
            var need = new Dictionary<long, long>();
            long gain = 0;
            foreach (var (iid, n) in entries)
            {
                if (n <= 0 || iid <= 0) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
                var per = ExpOf(iid);
                if (per <= 0) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
                need[iid] = need.GetValueOrDefault(iid) + n;
                gain += per * n;
            }
            foreach (var (iid, n) in need)
            {
                if (S.BagCount(p, iid) < n) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            }
            foreach (var (iid, n) in need) S.BagSpend(p, iid, n);
            var itemId = J.Long(ph["itemId"] ?? ph["phantomId"]);
            var conf = Item(itemId);
            var groupId = conf != null ? J.Long(conf["LevelUpGroupId"]) : 0;
            var (tableMax, _) = LevelExp(groupId, J.Long(ph["level"], 1));
            var maxLv = tableMax;
            if (conf != null)
            {
                var q = Quality(J.Long(conf["QualityId"]));
                if (q != null)
                {
                    var lim = J.Long(q["LevelLimit"]);
                    if (lim > 0 && lim < maxLv) maxLv = (int)Math.Min(lim, tableMax);
                }
            }
            var lv = J.Long(ph["level"], 1);
            var exp = J.Long(ph["exp"]) + gain;
            while (lv < maxLv)
            {
                var (_, nextExp) = LevelExp(groupId, lv);
                if (nextExp <= 0 || exp < nextExp) break;
                exp -= nextExp; lv++;
            }
            if (lv >= maxLv) exp = 0;
            ph["level"] = lv; ph["exp"] = exp;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["_vs"] = new JsonObject(), ["xPs"] = ToT5s(ph), ["_tS"] = new JsonObject() });
        });

        // 25608 equip phantom to owned role (pos 1..5)
        d.Register(25608, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var uniqId = J.Long(ctx.Req["w5n"]);
            var roleId = J.Long(ctx.Req["Q6n"]);
            var pos = J.Long(ctx.Req["l8n"]);
            var ph = S.FindPhantom(p, uniqId);
            if (ph is null || S.Role(p, roleId) is null || pos < 1 || pos > 5) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            if (J.Bool(ph["discarded"])) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            foreach (var other in S.Phantoms(p))
            {
                if (other is not JsonObject o || ReferenceEquals(o, ph)) continue;
                if (o["equipped"] is JsonObject eq && J.Long(eq["roleId"]) == roleId && J.Long(eq["pos"]) == pos) o["equipped"] = null;
            }
            ph["equipped"] = new JsonObject { ["roleId"] = roleId, ["pos"] = pos };
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        // 25130 auto equip (owned role only)
        d.Register(25130, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var roleId = J.Long(ctx.Req["Q6n"]);
            if (S.Role(p, roleId) is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            var list = S.Phantoms(p).OfType<JsonObject>().ToList();
            foreach (var o in list)
                if (o["equipped"] is JsonObject eq && J.Long(eq["roleId"]) == roleId) o["equipped"] = null;
            var candidates = list.Where(o => !J.Bool(o["discarded"]) && o["equipped"] is null)
                .OrderByDescending(o => J.Long((Item(J.Long(o["itemId"])) ?? new JsonObject())["Rarity"]))
                .ThenByDescending(o => J.Long(o["level"], 1)).ToList();
            var idx = 0;
            for (var pos = 1; pos <= 5 && idx < candidates.Count; pos++)
            {
                candidates[idx]["equipped"] = new JsonObject { ["roleId"] = roleId, ["pos"] = pos };
                idx++;
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        // 25622 main-prop polish: server-side fixed cost, client cannot waive or pick the cost item
        d.Register(25622, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var uniqId = J.Long(ctx.Req["b9n"]);
            var ph = S.FindPhantom(p, uniqId);
            if (ph is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            if (J.Bool(ph["discarded"])) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            var (costItem, costN) = Cost("mainPolish");
            if (S.BagCount(p, costItem) < costN) { ctx.Respond(new JsonObject { ["Q4n"] = 3 }); return; }
            S.BagSpend(p, costItem, costN);
            var pool = PropPool(J.Long(ph["itemId"]));
            var pick = pool.Count > 0 ? pool[Random.Shared.Next(pool.Count)] : (0, 0, 0, 0);
            var val = (long)Math.Floor(pick.value * GrowthValue(pick.growthId, J.Long(ph["level"], 1)) / 10000.0);
            ph["mainProp"] = new JsonObject { ["Z4n"] = pick.propId, ["e5n"] = val };
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["_tS"] = new JsonObject(), ["ctS"] = new JsonObject(), ["xPs"] = ToT5s(ph) });
        });

        // 27747 refine: each phantom is consumed at most once, requested count cannot inflate stacks
        d.Register(27747, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var entries = ctx.Req["dtS"] as JsonArray ?? new JsonArray();
            if (entries.Count > 200) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var consumed = 0;
            var seen = new HashSet<long>();
            foreach (var en in entries)
            {
                if (en is not JsonObject e) continue;
                var uniqId = J.Long(e["incrId"] ?? e["b9n"] ?? e["IncId"]);
                if (uniqId <= 0 || !seen.Add(uniqId)) continue;
                var ph = S.FindPhantom(p, uniqId);
                if (ph is null || J.Bool(ph["discarded"]) || ph["equipped"] is JsonObject) continue;
                ph["discarded"] = true;
                consumed++;
            }
            var refine = p["refine"] as JsonObject ?? (JsonObject)(p["refine"] = new JsonObject { ["stacks"] = 0 });
            refine["stacks"] = J.Long(refine["stacks"]) + consumed;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["bMs"] = new JsonArray(), ["GBs"] = new JsonArray(), ["OBs"] = new JsonArray() });
        });

        // 26204 identify
        d.Register(26204, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var uniqId = J.Long(ctx.Req["b9n"]);
            var count = J.Long(ctx.Req["m9n"]);
            if (count == 0) count = 1;
            if (count <= 0 || count > 999) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var ph = S.FindPhantom(p, uniqId);
            if (ph is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            var conf = Item(J.Long(ph["itemId"]));
            var q = conf != null ? Quality(J.Long(conf["QualityId"])) : null;
            var coin = q != null ? J.Long(q["IdentifyCoin"]) : 0;
            var need = coin * count;
            if (need > 0)
            {
                if (S.BagCount(p, 50003) < need) { ctx.Respond(new JsonObject { ["Q4n"] = 3 }); return; }
                S.BagSpend(p, 50003, need);
            }
            ph["identified"] = true;
            ph["identifyCount"] = J.Long(ph["identifyCount"]) + count;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["xPs"] = ToT5s(ph) });
        });

        // 21223 vice polish: server-side fixed cost, 1-based lock indices
        d.Register(21223, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var uniqId = J.Long(ctx.Req["b9n"]);
            var ph = S.FindPhantom(p, uniqId);
            if (ph is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            var locked = new HashSet<int>();
            if (ctx.Req["LSg"] is JsonArray lsa)
                foreach (var x in lsa) { var v = (int)J.Long(x); if (v >= 1 && v <= 5) locked.Add(v); }
            var (costItem, costN) = Cost("vicePolish");
            if (S.BagCount(p, costItem) < costN) { ctx.Respond(new JsonObject { ["Q4n"] = 3 }); return; }
            S.BagSpend(p, costItem, costN);
            if (ph["viceProps"] is not JsonArray vps) ph["viceProps"] = vps = new JsonArray();
            while (vps.Count < 5) vps.Add(new JsonObject { ["Z4n"] = 0, ["e5n"] = 0 });
            for (var i = 0; i < 5; i++)
            {
                if (locked.Contains(i + 1)) continue;
                var pick = subProps.Count > 0 ? subProps[Random.Shared.Next(subProps.Count)] : null;
                vps[i] = new JsonObject { ["Z4n"] = pick != null ? J.Long(pick["PropId"]) : 0, ["e5n"] = pick != null ? J.Long(pick["SubStandardProperty"]) : 0 };
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["Wws"] = new JsonArray() });
        });

        // 17121 batch main-prop polish: server-side fixed cost per phantom
        d.Register(17121, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var entries = ctx.Req["dtS"] as JsonArray ?? new JsonArray();
            if (entries.Count > 100) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var targets = new List<JsonObject>();
            var seen = new HashSet<long>();
            foreach (var en in entries)
            {
                if (en is not JsonObject e) continue;
                var uniqId = J.Long(e["incrId"] ?? e["b9n"] ?? e["IncId"]);
                if (uniqId <= 0 || !seen.Add(uniqId)) continue;
                var ph = S.FindPhantom(p, uniqId);
                if (ph == null || J.Bool(ph["discarded"])) continue;
                targets.Add(ph);
            }
            var (costItem, costEach) = Cost("batchPolish");
            var total = costEach * targets.Count;
            if (targets.Count > 0 && S.BagCount(p, costItem) < total) { ctx.Respond(new JsonObject { ["Q4n"] = 3 }); return; }
            if (targets.Count > 0) S.BagSpend(p, costItem, total);
            foreach (var ph in targets)
            {
                var pool = PropPool(J.Long(ph["itemId"]));
                var pick = pool.Count > 0 ? pool[Random.Shared.Next(pool.Count)] : (0, 0, 0, 0);
                var val = (long)Math.Floor(pick.value * GrowthValue(pick.growthId, J.Long(ph["level"], 1)) / 10000.0);
                ph["mainProp"] = new JsonObject { ["Z4n"] = pick.propId, ["e5n"] = val };
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["utS"] = new JsonArray(), ["ctS"] = new JsonArray(), ["RSg"] = new JsonArray() });
        });

        // 17463 calabash absorb
        d.Register(17463, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["F6n"] = new JsonArray() }); return; }
            var ids = ctx.Req["F6n"] as JsonArray ?? new JsonArray();
            var list = S.Phantoms(p);
            var remain = new JsonArray();
            long gained = 0;
            var cal = p["calabash"] as JsonObject ?? (JsonObject)(p["calabash"] = new JsonObject { ["level"] = 1, ["exp"] = 0, ["refined"] = new JsonObject(), ["skins"] = new JsonObject() });
            var calRewards = cfg.Load("calabashdevelopreward");
            var calLevels = cfg.Load("calabashlevel");
            var removed = new List<JsonObject>();
            foreach (var idn in ids)
            {
                var id = J.Long(idn);
                var ph = S.FindPhantom(p, id);
                if (ph is null || J.Bool(ph["discarded"]) || ph["equipped"] is JsonObject) { remain.Add(id); continue; }
                var conf = Item(J.Long(ph["itemId"]));
                var monsterId = conf != null ? J.Long(conf["MonsterId"]) : 0;
                var row = calRewards.FirstOrDefault(r => J.Long(r["MonsterId"]) == monsterId);
                gained += row != null ? J.Long(row["AllExp"]) : J.Long(conf?["Rarity"]) * 10;
                removed.Add(ph);
            }
            foreach (var ph in removed)
            {
                for (var i = list.Count - 1; i >= 0; i--) if (ReferenceEquals(list[i], ph)) { list.RemoveAt(i); break; }
            }
            var lv = J.Long(cal["level"], 1);
            var exp = J.Long(cal["exp"]) + gained;
            for (var guard = 0; guard < 100; guard++)
            {
                var row = calLevels.FirstOrDefault(r => J.Long(r["Level"]) == lv);
                var need = row != null ? J.Long(row["LevelUpExp"]) : 0;
                if (need <= 0 || exp < need) break;
                exp -= need; lv++;
            }
            cal["level"] = lv; cal["exp"] = exp;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["F6n"] = remain });
        });

        // 27203 batch refine: once per phantom per call, no client-controlled count
        d.Register(27203, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            var list = ctx.Req["dtS"] as JsonArray ?? new JsonArray();
            if (list.Count > 200) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var cal = p["calabash"] as JsonObject ?? (JsonObject)(p["calabash"] = new JsonObject { ["level"] = 1, ["exp"] = 0, ["refined"] = new JsonObject(), ["skins"] = new JsonObject() });
            var refined = cal["refined"] as JsonObject ?? (JsonObject)(cal["refined"] = new JsonObject());
            var done = 0; var failed = 0;
            var seen = new HashSet<long>();
            foreach (var itn in list)
            {
                if (itn is not JsonObject it) continue;
                var incrId = J.Long(it["b9n"]);
                if (incrId <= 0 || !seen.Add(incrId)) { failed++; continue; }
                var ph = S.FindPhantom(p, incrId);
                if (ph is null || J.Bool(ph["discarded"]) || ph["equipped"] is JsonObject) { failed++; continue; }
                var cur = J.Long(refined[incrId.ToString()]);
                if (cur >= 5) { failed++; continue; }
                refined[incrId.ToString()] = cur + 1;
                done++;
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = (list.Count == 0 || done > 0) ? 0 : 2 });
        });

        bool OwnsSkin(JsonObject p, long skinId)
        {
            if (skinId <= 0) return false;
            if (S.BagCount(p, skinId) > 0) return true;
            var owned = p["phantomSkins"] as JsonObject;
            return owned != null && J.Bool(owned[skinId.ToString()]);
        }

        // 22400 phantom skin equip (ownership enforced)
        d.Register(22400, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
            var skinId = J.Long(ctx.Req["Z7n"]);
            var incrId = J.Long(ctx.Req["b9n"]);
            var changeDefault = J.Bool(ctx.Req["iHn"]);
            var row = cfg.Load("phantomcustomizeitem").FirstOrDefault(r => J.Long(r["ItemId"]) == skinId);
            if (skinId <= 0 || row is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            if (!OwnsSkin(p, skinId)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            if (incrId != 0)
            {
                var ph = S.FindPhantom(p, incrId);
                if (ph is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2 }); return; }
                if (J.Long(row["PhantomId"]) != 0 && J.Long(ph["itemId"]) != J.Long(row["PhantomId"])) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
                ph["skinId"] = skinId;
            }
            if (changeDefault) p["phantomDefaultSkin"] = skinId;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        // 27489 calabash skin equip (ownership enforced)
        d.Register(27489, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Z7n"] = 0, ["Q4n"] = 2 }); return; }
            var skinId = J.Long(ctx.Req["Z7n"]);
            if (!cfg.Load("calabashskin").Any(r => J.Long(r["Id"] ?? r["__key__"]) == skinId)) { ctx.Respond(new JsonObject { ["Z7n"] = 0, ["Q4n"] = 1 }); return; }
            if (!OwnsSkin(p, skinId)) { ctx.Respond(new JsonObject { ["Z7n"] = 0, ["Q4n"] = 1 }); return; }
            var cal = p["calabash"] as JsonObject ?? (JsonObject)(p["calabash"] = new JsonObject { ["level"] = 1, ["exp"] = 0, ["refined"] = new JsonObject(), ["skins"] = new JsonObject() });
            cal["skinOn"] = skinId;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Z7n"] = skinId, ["Q4n"] = 0 });
        });

        // 20817 calabash skin list: only owned skins are reported
        d.Register(20817, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["fUd"] = new JsonArray(), ["mUd"] = 0 }); return; }
            var cal = p["calabash"] as JsonObject ?? (JsonObject)(p["calabash"] = new JsonObject { ["level"] = 1, ["exp"] = 0, ["refined"] = new JsonObject(), ["skins"] = new JsonObject() });
            var ids = new JsonArray();
            foreach (var r in cfg.Load("calabashskin"))
            {
                var id = J.Long(r["Id"] ?? r["__key__"]);
                if (OwnsSkin(p, id)) ids.Add(id);
            }
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["fUd"] = ids, ["mUd"] = J.Long(cal["skinOn"]) });
        });

        // 24025 phantom manage config
        d.Register(24025, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Uxu"] = new JsonArray(), ["xxu"] = new JsonArray() }); return; }
            var dis = new JsonArray(); var lck = new JsonArray();
            var i = 0;
            foreach (var pn in S.Phantoms(p))
            {
                if (pn is not JsonObject ph) { i++; continue; }
                var q = new JsonObject
                {
                    ["c5n"] = J.Long(ph["uniqId"]) is var uid && uid != 0 ? uid : 10000 + i,
                    ["qjn"] = J.Bool(ph["locked"]), ["H8n"] = J.Str((Item(J.Long(ph["itemId"])) ?? new JsonObject())["Name"]),
                    ["Dxu"] = new JsonArray(),
                };
                if (J.Bool(ph["discarded"])) dis.Add(q.DeepClone());
                if (J.Bool(ph["locked"])) lck.Add(q);
                i++;
            }
            ctx.Respond(new JsonObject { ["Uxu"] = dis, ["xxu"] = lck });
        });

        // 20767 lock/discard: supports unlock (3) and clear-discard (4) as well
        d.Register(20767, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["OBs"] = new JsonArray(), ["GBs"] = new JsonArray(), ["bMs"] = new JsonArray() }); return; }
            var phId = J.Long(ctx.Req["b9n"]);
            var op = J.Long(ctx.Req["q9n"]);
            if (op == 0) op = 1;
            var ph = S.FindPhantom(p, phId);
            if (ph is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["OBs"] = new JsonArray(), ["GBs"] = new JsonArray(), ["bMs"] = new JsonArray() }); return; }
            if (op == 1) ph["locked"] = true;
            else if (op == 2) ph["discarded"] = true;
            else if (op == 3) ph["locked"] = false;
            else if (op == 4) ph["discarded"] = false;
            else { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["OBs"] = new JsonArray(), ["GBs"] = new JsonArray(), ["bMs"] = new JsonArray() }); return; }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["OBs"] = new JsonArray(), ["GBs"] = new JsonArray(), ["bMs"] = new JsonArray() });
        });

        // 21039 batch lock: responds with the actual applied ids
        d.Register(21039, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["B6n"] = new JsonArray() }); return; }
            var zu = ctx.Req["eZu"] as JsonArray ?? new JsonArray();
            if (zu.Count > 500) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["B6n"] = new JsonArray() }); return; }
            var applied = new JsonArray();
            foreach (var zn in zu)
            {
                if (zn is not JsonObject z) continue;
                var id = J.Long((z["Axu"] as JsonObject)?["c5n"] ?? z["c5n"]);
                if (id <= 0) continue;
                var ph = S.FindPhantom(p, id);
                if (ph is null) continue;
                ph["locked"] = true;
                applied.Add(id);
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["B6n"] = applied });
        });

        // 27251 phantom manage config update
        d.Register(27251, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var pxu = J.Long(ctx.Req["Pxu"]);
            var axu = ctx.Req["Axu"] as JsonObject ?? new JsonObject();
            var cfgObj = p["phantomConfig"] as JsonObject ?? (JsonObject)(p["phantomConfig"] = new JsonObject());
            cfgObj["group"] = pxu;
            var c5n = J.Long(axu["c5n"]);
            if (c5n != 0 && S.FindPhantom(p, c5n) != null)
            {
                var byId = cfgObj["byId"] as JsonObject ?? (JsonObject)(cfgObj["byId"] = new JsonObject());
                byId[c5n.ToString()] = new JsonObject { ["qjn"] = J.Bool(axu["qjn"]) };
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["Axu"] = axu.DeepClone() });
        });

        // 29403 gift preview: only shows the player's own phantom ids
        d.Register(29403, ctx =>
        {
            var p = ctx.OwnPlayer();
            var ab = new JsonObject();
            if (p != null)
            {
                var i = 0;
                foreach (var pn in S.Phantoms(p))
                {
                    if (pn is not JsonObject ph) { i++; continue; }
                    var itemId = J.Long(ph["itemId"]);
                    if (itemId <= 0) { i++; continue; }
                    ab[itemId.ToString()] = new JsonObject
                    {
                        ["c5n"] = J.Long(ph["uniqId"]) is var uid && uid != 0 ? uid : 10000 + i,
                        ["qjn"] = J.Bool(ph["locked"]), ["H8n"] = J.Str((Item(itemId) ?? new JsonObject())["Name"]),
                        ["Dxu"] = new JsonArray(),
                    };
                    i++;
                }
            }
            ctx.Respond(new JsonObject { ["Ab_"] = ab });
        });
    }
}
