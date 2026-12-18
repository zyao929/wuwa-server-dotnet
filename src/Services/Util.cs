using System.Text.Json.Nodes;

namespace Wuwa;

public static class S
{
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static JsonObject Items(JsonObject p)
    {
        if (p["items"] is JsonObject o) return o;
        o = new JsonObject();
        p["items"] = o;
        return o;
    }

    public static long BagCount(JsonObject p, long itemId)
    {
        var items = p["items"] as JsonObject;
        if (items is null) return 0;
        if (!items.TryGetPropertyValue(itemId.ToString(), out var v) || v is null) return 0;
        if (v is JsonObject o) return J.Long(o["count"]);
        return J.Long(v);
    }

    public static long BagSpend(JsonObject p, long itemId, long n)
    {
        if (n <= 0) return 0;
        var items = Items(p);
        var key = itemId.ToString();
        if (!items.TryGetPropertyValue(key, out var v) || v is null) return 0;
        var have = v is JsonObject o ? J.Long(o["count"]) : J.Long(v);
        var spent = Math.Min(have, n);
        var left = have - spent;
        if (left <= 0) items.Remove(key);
        else if (v is JsonObject o2) o2["count"] = left;
        else items[key] = left;
        return spent;
    }

    public static void BagAdd(JsonObject p, long itemId, long n, GameConfig cfg)
    {
        if (n <= 0 || itemId <= 0) return;
        var items = Items(p);
        var key = itemId.ToString();
        var stack = 0L;
        var info = cfg.ById("iteminfo", itemId);
        if (info != null) stack = J.Long(info["MaxStackableNum"]);
        if (stack <= 0) stack = 999999;
        if (items.TryGetPropertyValue(key, out var v) && v is not null)
        {
            var cur = v is JsonObject o ? J.Long(o["count"]) : J.Long(v);
            var nv = Math.Min(stack, cur + n);
            if (v is JsonObject o2) o2["count"] = nv;
            else items[key] = new JsonObject { ["count"] = nv, ["uniqId"] = Random.Shared.Next(100000, 999999), ["endTime"] = 0 };
        }
        else
        {
            items[key] = new JsonObject { ["count"] = Math.Min(stack, n), ["uniqId"] = Random.Shared.Next(100000, 999999), ["endTime"] = 0 };
        }
    }

    public static JsonObject Roles(JsonObject p)
    {
        if (p["roles"] is JsonObject o) return o;
        o = new JsonObject(); p["roles"] = o; return o;
    }

    public static JsonObject? Role(JsonObject p, long roleId) => Roles(p)[roleId.ToString()] as JsonObject;

    public static JsonObject NewRole(long roleId, long level = 1)
    {
        return new JsonObject
        {
            ["roleId"] = roleId, ["level"] = level, ["exp"] = 0, ["breach"] = 0, ["chain"] = 0,
            ["skillTree"] = new JsonObject(), ["skills"] = new JsonObject(), ["favor"] = new JsonObject(),
        };
    }

    public static JsonObject Weapons(JsonObject p)
    {
        if (p["weapons"] is JsonObject o) return o;
        o = new JsonObject(); p["weapons"] = o; return o;
    }

    public static long NewWeaponIncrId(JsonObject p)
    {
        var ws = Weapons(p);
        for (var i = 0; i < 1000; i++)
        {
            var id = 900000000 + Random.Shared.Next(0, 90000000);
            if (!ws.ContainsKey(id.ToString())) return id;
        }
        return 900000000 + ws.Count + 1;
    }

    public static JsonArray Phantoms(JsonObject p)
    {
        if (p["phantoms"] is JsonArray a) return a;
        a = new JsonArray(); p["phantoms"] = a; return a;
    }

    public static JsonObject? FindPhantom(JsonObject p, long uniqId)
    {
        var list = Phantoms(p);
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] is not JsonObject ph) continue;
            var id = J.Long(ph["uniqId"]);
            if (id == 0) id = 10000 + i;
            if (id == uniqId) return ph;
        }
        return null;
    }

    public static JsonObject GachaRoot(JsonObject p)
    {
        if (p["gacha"] is JsonObject g)
        {
            if (g["byPool"] is not JsonObject) g["byPool"] = new JsonObject();
            if (g["history"] is not JsonArray) g["history"] = new JsonArray();
            return g;
        }
        g = new JsonObject
        {
            ["pity5"] = 0, ["pity4"] = 0, ["guaranteed"] = false, ["total"] = 0,
            ["history"] = new JsonArray(), ["byPool"] = new JsonObject(),
        };
        p["gacha"] = g;
        return g;
    }

    public static JsonObject GachaPoolState(JsonObject p, long poolId)
    {
        var g = GachaRoot(p);
        var byPool = (JsonObject)g["byPool"]!;
        var key = poolId.ToString();
        if (byPool[key] is JsonObject st) return st;
        st = new JsonObject { ["pity5"] = 0, ["pity4"] = 0, ["guaranteed"] = false, ["total"] = 0 };
        byPool[key] = st;
        return st;
    }

    // ---------------- role attributes (official formula) ----------------

    public static JsonObject? GrowthRow(GameConfig cfg, long level, long breach)
    {
        var rows = cfg.Load("rolepropertygrowth");
        JsonObject? fallback = null;
        foreach (var r in rows)
        {
            var lv = r["Level"] is null ? -1 : J.Long(r["Level"]);
            if (lv != level) continue;
            var b = r["BreachLevel"] is null ? 0 : J.Long(r["BreachLevel"]);
            if (b == breach) return r;
            fallback ??= r;
        }
        return fallback ?? (rows.Count > 0 ? rows[0] : null);
    }

    public static JsonArray RoleAttrPairs(GameConfig cfg, long roleId, long level, long breach)
    {
        var arr = new JsonArray();
        var info = cfg.ById("roleinfo", roleId);
        var propId = info?["PropertyId"] is { } pv ? J.Long(pv) : roleId;
        var baseRow = cfg.ById("baseproperty", propId) ?? new JsonObject();
        var growth = GrowthRow(cfg, level, breach) ?? new JsonObject();
        long Mul(string baseKey, string ratioKey)
        {
            var bv = J.Num(baseRow[baseKey]);
            var rv = growth[ratioKey] is null ? 10000 : J.Num(growth[ratioKey]);
            return (long)Math.Round(bv * rv / 10000);
        }
        long Base(string key, long def) => baseRow[key] is null ? def : J.Long(baseRow[key]);
        void Add(long id, long val) => arr.Add(new JsonObject { ["Z4n"] = id, ["e5n"] = val });
        Add(1, level);
        Add(3, Mul("LifeMax", "LifeMaxRatio"));
        Add(7, Mul("Atk", "AtkRatio"));
        Add(10, Mul("Def", "DefRatio"));
        Add(8, Base("Crit", 500));
        Add(9, Base("CritDamage", 15000));
        if (baseRow["EnergyEfficiency"] is not null) Add(11, Base("EnergyEfficiency", 0));
        return arr;
    }

    public static JsonObject RoleAttrUpdate(GameConfig cfg, long roleId, long level, long breach)
    {
        return new JsonObject { ["Q6n"] = roleId, ["bws"] = RoleAttrPairs(cfg, roleId, level, breach), ["Bws"] = new JsonArray() };
    }
}
