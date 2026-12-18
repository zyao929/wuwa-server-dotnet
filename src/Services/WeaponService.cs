using System.Text.Json.Nodes;

namespace Wuwa;

public static class WeaponService
{
    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;
        var confs = cfg.Load("weaponconf");
        var levels = cfg.Load("weaponlevel");
        var expItems = cfg.Load("weaponexpitem");
        var breachRows = cfg.Load("weaponbreach");
        var resonRows = cfg.Load("weaponreson");

        JsonObject? Conf(long weaponId) => confs.FirstOrDefault(r => J.Long(r["ItemId"] ?? r["__key__"]) == weaponId);
        long ExpOf(long itemId) => J.Long(expItems.FirstOrDefault(r => J.Long(r["Id"] ?? r["__key__"]) == itemId)?["BasicExp"]);

        (JsonObject w, string key)? FindWeapon(JsonObject p, long incrId)
        {
            if (incrId <= 0) return null;
            var ws = S.Weapons(p);
            if (ws[incrId.ToString()] is JsonObject w0) return (w0, incrId.ToString());
            foreach (var (k, v) in ws)
            {
                if (v is JsonObject w && (J.Long(w["incrId"]) == incrId || J.Long(k) == incrId)) return (w, k);
            }
            return null;
        }

        (int maxLv, long nextExp) LevelExp(long levelId, long level)
        {
            var rows = levels.Where(r => J.Long(r["LevelId"]) == levelId)
                .Select(r => (lv: J.Long(r["Level"]), exp: J.Long(r["Exp"]))).Where(x => x.lv > 0).OrderBy(x => x.lv).ToList();
            var maxLv = rows.Count > 0 ? (int)rows[^1].lv : 90;
            var next = rows.FirstOrDefault(x => x.lv == level + 1);
            return (maxLv, next.lv == 0 ? 0 : next.exp);
        }

        (JsonObject? row, List<JsonObject> rows) NextBreach(long breachId, long cur)
        {
            var rows = breachRows.Where(r => J.Long(r["BreachId"]) == breachId).OrderBy(r => J.Long(r["Level"])).ToList();
            var row = rows.FirstOrDefault(r => J.Long(r["Level"]) == cur);
            return (row, rows);
        }

        // 19242 weapon level up
        d.Register(19242, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["_vs"] = new JsonObject(), ["gjn"] = 0, ["Cjn"] = 0, ["w5n"] = 0 }); return; }
            var incrId = J.Long(ctx.Req["w5n"]);
            var found = FindWeapon(p, incrId);
            if (found is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["_vs"] = new JsonObject(), ["gjn"] = 0, ["Cjn"] = 0, ["w5n"] = incrId }); return; }
            var (w, _) = found.Value;
            var conf = Conf(J.Long(w["weaponId"]));
            if (conf is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["_vs"] = new JsonObject(), ["gjn"] = 0, ["Cjn"] = 0, ["w5n"] = incrId }); return; }
            var levelId = J.Long(conf["LevelId"]);
            var (maxLv, _) = LevelExp(levelId, J.Long(w["level"], 1));
            var (brRow, brRows) = NextBreach(J.Long(conf["BreachId"]), J.Long(w["breach"]));
            long cap;
            if (brRows.Count > 0)
            {
                var capRow = J.Long(w["breach"]) > 0
                    ? brRows.FirstOrDefault(r => J.Long(r["Level"]) == J.Long(w["breach"]))
                    : brRows[0];
                cap = capRow != null ? J.Long(capRow["LevelLimit"]) : maxLv;
            }
            else cap = maxLv;
            var mats = ctx.Req["tHn"] as JsonArray ?? new JsonArray();
            var need = new Dictionary<long, long>();
            long gain = 0;
            foreach (var mn in mats)
            {
                if (mn is not JsonObject m) continue;
                var cnt = J.Long(m["m9n"]);
                if (cnt == 0) cnt = 1;
                if (cnt < 0) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["_vs"] = new JsonObject(), ["gjn"] = 0, ["Cjn"] = 0, ["w5n"] = incrId }); return; }
                var iid = J.Long(m["L8n"]);
                var per = ExpOf(iid);
                if (per <= 0 || cnt == 0) continue;
                need[iid] = need.GetValueOrDefault(iid) + cnt;
                gain += per * cnt;
            }
            foreach (var (iid, cnt) in need)
            {
                if (S.BagCount(p, iid) < cnt) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["_vs"] = new JsonObject(), ["gjn"] = 0, ["Cjn"] = 0, ["w5n"] = incrId }); return; }
            }
            foreach (var (iid, cnt) in need) S.BagSpend(p, iid, cnt);
            var lv = J.Long(w["level"], 1);
            var exp = J.Long(w["exp"]) + gain;
            while (lv < cap)
            {
                var (_, nextExp) = LevelExp(levelId, lv);
                if (nextExp <= 0 || exp < nextExp) break;
                exp -= nextExp; lv++;
            }
            if (lv >= cap) exp = 0;
            w["level"] = lv; w["exp"] = exp;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["_vs"] = new JsonObject(), ["gjn"] = lv, ["Cjn"] = exp, ["w5n"] = incrId });
        });

        // 16833 weapon breach
        d.Register(16833, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1, ["w5n"] = 0, ["ujn"] = 0 }); return; }
            var incrId = J.Long(ctx.Req["w5n"]);
            var found = FindWeapon(p, incrId);
            if (found is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["w5n"] = incrId, ["ujn"] = 0 }); return; }
            var (w, _) = found.Value;
            var conf = Conf(J.Long(w["weaponId"]));
            if (conf is null) { ctx.Respond(new JsonObject { ["Q4n"] = 2, ["w5n"] = incrId, ["ujn"] = 0 }); return; }
            var cur = J.Long(w["breach"]);
            var (row, _) = NextBreach(J.Long(conf["BreachId"]), cur);
            if (row is null) { ctx.Respond(new JsonObject { ["Q4n"] = 3, ["w5n"] = incrId, ["ujn"] = cur }); return; }
            var limit = J.Long(row["LevelLimit"]);
            if (J.Long(w["level"], 1) < limit) { ctx.Respond(new JsonObject { ["Q4n"] = 4, ["w5n"] = incrId, ["ujn"] = cur }); return; }
            var gold = J.Long(row["GoldConsume"]);
            if (gold < 0 || S.BagCount(p, 2) < gold) { ctx.Respond(new JsonObject { ["Q4n"] = 5, ["w5n"] = incrId, ["ujn"] = cur }); return; }
            S.BagSpend(p, 2, gold);
            w["breach"] = cur + 1;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Q4n"] = 0, ["w5n"] = incrId, ["ujn"] = cur + 1 });
        });

        // 17476 resonance: materials are mandatory (the old server waived the cost when the array was empty)
        d.Register(17476, ctx =>
        {
            var p = ctx.OwnPlayer();
            var incrId = J.Long(ctx.Req["w5n"]);
            if (p is null) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = 0, ["Q4n"] = 2 }); return; }
            var found = FindWeapon(p, incrId);
            if (found is null) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = 0, ["Q4n"] = 2 }); return; }
            var (w, _) = found.Value;
            var conf = Conf(J.Long(w["weaponId"]));
            if (conf is null) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = 0, ["Q4n"] = 2 }); return; }
            var resonId = J.Long(conf["ResonId"]);
            var rows = resonRows.Where(r => J.Long(r["ResonId"]) == resonId)
                .Select(r => (level: J.Long(r["Level"]), consume: J.Long(r["Consume"]), gold: J.Long(r["GoldConsume"])))
                .OrderBy(x => x.level).ToList();
            var cur = J.Long(w["reson"] ?? w["refine"], 1);
            if (cur <= 0) cur = 1;
            if (rows.Count == 0) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = cur, ["Q4n"] = 3 }); return; }
            var limit = J.Long(conf["ResonLevelLimit"]);
            if (limit <= 0) limit = rows[^1].level;
            var next = rows.FirstOrDefault(r => r.level == cur + 1);
            if (next.level == 0 || cur >= limit) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = cur, ["Q4n"] = 3 }); return; }
            var entries = new List<(long itemId, long n)>();
            if (ctx.Req["cjn"] is JsonArray cjn)
            {
                foreach (var itn in cjn)
                {
                    if (itn is not JsonObject it) continue;
                    var iid = J.Long(it["L8n"]);
                    var n = J.Long(it["m9n"]);
                    if (n == 0) n = next.consume;
                    if (n > 0) entries.Add((iid, n));
                }
            }
            else if (ctx.Req["tHn"] is JsonArray thn)
            {
                foreach (var idn in thn)
                {
                    var iid = J.Long(idn);
                    if (iid > 0) entries.Add((iid, next.consume));
                }
            }
            if (entries.Count == 0 || next.consume <= 0)
            {
                ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = cur, ["Q4n"] = 4 });
                return;
            }
            var need = new Dictionary<long, long>();
            foreach (var (iid, n) in entries)
            {
                if (iid <= 0 || n <= 0) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = cur, ["Q4n"] = 4 }); return; }
                need[iid] = need.GetValueOrDefault(iid) + n;
            }
            long total = need.Values.Sum();
            if (total < next.consume) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = cur, ["Q4n"] = 4 }); return; }
            foreach (var (iid, n) in need)
            {
                if (S.BagCount(p, iid) < n) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = cur, ["Q4n"] = 4 }); return; }
            }
            foreach (var (iid, n) in need) S.BagSpend(p, iid, n);
            if (next.gold > 0)
            {
                if (S.BagCount(p, 2) < next.gold) { ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = cur, ["Q4n"] = 4 }); return; }
                S.BagSpend(p, 2, next.gold);
            }
            w["reson"] = cur + 1; w["refine"] = cur + 1;
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["w5n"] = incrId, ["hOs"] = cur + 1, ["Q4n"] = 0 });
        });

        // 21385 weapon equip: role must be owned, slot 1..5, a weapon instance can only be on one role
        d.Register(21385, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 2 }); return; }
            var data = ctx.Req["R5n"] as JsonObject ?? new JsonObject();
            var roleId = J.Long(data["mjn"]);
            var incrId = J.Long(data["l8n"]);
            var slot = J.Long(data["djn"]);
            if (slot == 0) slot = 1;
            if (roleId <= 0 || incrId <= 0 || slot < 1 || slot > 5) { ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 1 }); return; }
            if (S.Role(p, roleId) is null) { ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 2 }); return; }
            if (FindWeapon(p, incrId) is null) { ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 2 }); return; }
            var rw = p["roleWeapons"] as JsonObject ?? (JsonObject)(p["roleWeapons"] = new JsonObject());
            foreach (var (rid, boxN) in rw)
            {
                if (boxN is not JsonObject box) continue;
                foreach (var (s, wid) in box.ToList())
                {
                    if (J.Long(wid) == incrId) box.Remove(s);
                }
            }
            var myBox = rw[roleId.ToString()] as JsonObject ?? (JsonObject)(rw[roleId.ToString()] = new JsonObject());
            myBox[slot.ToString()] = incrId;
            var list = new JsonArray();
            foreach (var (rid, boxN) in rw)
            {
                if (boxN is not JsonObject box) continue;
                foreach (var (s, wid) in box) list.Add(new JsonObject { ["mjn"] = J.Long(rid), ["l8n"] = J.Long(wid), ["djn"] = J.Long(s) });
            }
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Gxs"] = list, ["Q4n"] = 0 });
        });

        // 28824 weapon skin list
        d.Register(28824, ctx =>
        {
            var rows = cfg.Load("weaponskin");
            var list = new JsonArray();
            foreach (var r in rows) list.Add(new JsonObject { ["mjn"] = J.Long(r["Id"] ?? r["__key__"]), ["Zsl"] = J.Long(r["ModelId"]) });
            ctx.Respond(new JsonObject { ["qxs"] = list, ["Q4n"] = 0 });
        });

        bool OwnsSkin(JsonObject p, long skinId)
        {
            if (S.BagCount(p, skinId) > 0) return true;
            var owned = p["weaponSkins"] as JsonObject;
            return owned != null && J.Bool(owned[skinId.ToString()]);
        }

        // 16426 equip weapon skin (requires ownership)
        d.Register(16426, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 2 }); return; }
            var data = ctx.Req["R5n"] as JsonObject ?? new JsonObject();
            var skinId = J.Long(data["mjn"]);
            var incrId = J.Long(data["l8n"]);
            var exists = cfg.Load("weaponskin").Any(r => J.Long(r["Id"] ?? r["__key__"]) == skinId);
            if (!exists) { ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 1 }); return; }
            if (!OwnsSkin(p, skinId)) { ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 1 }); return; }
            if (FindWeapon(p, incrId) is null) { ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 2 }); return; }
            p["weaponSkin"] = new JsonObject { ["incrId"] = incrId, ["skinId"] = skinId };
            rt.Store.Save(p);
            ctx.Respond(new JsonObject { ["Gxs"] = new JsonArray(), ["Q4n"] = 0 });
        });

        d.Register(25017, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var skinId = J.Long(ctx.Req["Z7n"] ?? ctx.Req["N6n"]);
            if (!OwnsSkin(p, skinId)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = 0 });
        });

        d.Register(18527, ctx => ctx.Respond(new JsonObject { ["Q4n"] = 0 }));
    }
}
