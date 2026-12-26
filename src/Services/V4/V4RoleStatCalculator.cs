using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Official 4.0 LIVE Resonator stat aggregation engine backed strictly by official ConfigDBs:
/// - db_property.db (baseproperty, rolepropertygrowth, weaponpropertygrowth)
/// - db_role.db (roleinfo propertyId / skillTreeGroupId links)
/// - db_weapon.db (weaponconf FirstProp/SecondProp + curves)
/// - db_skillTree.db (skilltree NodeType=4 stat bonus nodes)
/// - db_phantom.db (equipped Echo main/sub props + distinct-species 2pc/5pc Sonata fetter bonuses)
/// Zero fabricated numbers or placeholder linear formulas.
/// Executor: Gemini Neon.
/// </summary>
public static class V4RoleStatCalculator
{
    public sealed record RoleStatBreakdown(
        JsonArray BaseProp,
        JsonArray AddProp,
        JsonArray PhantomBaseProp,
        JsonArray PhantomAddProp,
        Dictionary<int, int> BaseMap,
        Dictionary<int, int> AddMap);

    public static RoleStatBreakdown Compute(JsonObject player, long roleId)
    {
        var cfg = V4Data.RoleStatsSkills();
        var roleLinks = cfg["roleLinks"] as JsonObject ?? new JsonObject();
        var basePropsTbl = cfg["baseProperties"] as JsonObject ?? new JsonObject();
        var roleGrowth = cfg["roleGrowth"] as JsonObject ?? new JsonObject();
        var wepStats = cfg["weaponStats"] as JsonObject ?? new JsonObject();
        var wepGrowth = cfg["weaponGrowth"] as JsonObject ?? new JsonObject();
        var wepResonBuffs = cfg["weaponResonBuffs"] as JsonObject ?? new JsonObject();
        var skillTrees = cfg["skillTrees"] as JsonObject ?? new JsonObject();
        var resChains = cfg["resonantChains"] as JsonObject ?? new JsonObject();
        var fetterGroups = cfg["phantomFetterGroups"] as JsonObject ?? new JsonObject();
        var fetters = cfg["phantomFetters"] as JsonObject ?? new JsonObject();
        var fetterBuffs = cfg["phantomFetterBuffs"] as JsonObject ?? new JsonObject();

        var role = S.Role(player, roleId);
        var level = Math.Clamp(role != null ? J.Int(role["level"], 1) : 1, 1, 90);
        var breach = Math.Clamp(role != null ? J.Int(role["breach"], 0) : 0, 0, 6);

        var rLink = roleLinks[roleId.ToString()] as JsonObject;
        var propId = J.Int(rLink?["propertyId"], (int)Math.Clamp(roleId, 0, int.MaxValue));
        var baseRow = basePropsTbl[propId.ToString()] as JsonObject;

        var baseMap = new Dictionary<int, int>();
        var addMap = new Dictionary<int, int>();
        var pctMods = new Dictionary<int, double>();

        var phantomBaseMap = new Dictionary<int, int>();
        var phantomAddMap = new Dictionary<int, int>();
        var phantomPctMods = new Dictionary<int, double>();

        // 1. Character base properties scaled by official rolepropertygrowth (LifeMaxRatio, AtkRatio, DefRatio / 10000).
        if (baseRow is not null)
        {
            var gArr = roleGrowth[$"{level}:{breach}"] as JsonArray
                       ?? roleGrowth[$"{level}:0"] as JsonArray
                       ?? roleGrowth["1:0"] as JsonArray;
            long lifeRatio = gArr is { Count: >= 3 } ? J.Long(gArr[0], 10000) : 10000L;
            long atkRatio = gArr is { Count: >= 3 } ? J.Long(gArr[1], 10000) : 10000L;
            long defRatio = gArr is { Count: >= 3 } ? J.Long(gArr[2], 10000) : 10000L;

            foreach (var (k, v) in baseRow)
            {
                if (!int.TryParse(k, out var attrId) || attrId <= 0) continue;
                var raw = J.Long(v);
                if (raw == 0) continue;
                var scaled = attrId switch
                {
                    2 => (int)((raw * lifeRatio) / 10000L),
                    7 => (int)((raw * atkRatio) / 10000L),
                    10 => (int)((raw * defRatio) / 10000L),
                    _ => (int)raw,
                };
                baseMap[attrId] = scaled;
            }
        }

        // 2. Equipped Weapon: FirstProp (Base ATK) adds to BaseProp; SecondProp adds to AddProp or pctMods;
        // plus any unconditional static WeaponReson buff modifiers from db_weapon.db + db_buff.db.
        var eqWeapon = S.Weapons(player).Select(kv => kv.Value).OfType<JsonObject>()
            .FirstOrDefault(w => J.Long(w["roleId"]) == roleId);
        if (eqWeapon is not null)
        {
            var wid = J.Int(eqWeapon["weaponId"]);
            var wLv = Math.Clamp(J.Int(eqWeapon["level"], 1), 1, 90);
            var wBr = Math.Clamp(J.Int(eqWeapon["breach"], 0), 0, 6);
            var wRef = Math.Clamp(J.Int(eqWeapon["refine"], 1), 1, 5);
            if (wepStats[wid.ToString()] is JsonObject ws)
            {
                if (ws["firstProp"] is JsonArray fp && fp.Count >= 3)
                {
                    var pid = J.Int(fp[0]);
                    var val = J.Num(fp[1]);
                    var c1 = J.Int(ws["firstCurve"], 1);
                    var mult = J.Long(wepGrowth[$"{c1}:{wLv}:{wBr}"] ?? wepGrowth[$"{c1}:{wLv}:0"], 10000L);
                    var scaled = (int)Math.Round(val * mult / 10000.0, MidpointRounding.AwayFromZero);
                    if (pid > 0 && scaled != 0)
                        baseMap[pid] = baseMap.GetValueOrDefault(pid) + scaled;
                }
                if (ws["secondProp"] is JsonArray sp && sp.Count >= 3)
                {
                    var pid = J.Int(sp[0]);
                    var val = J.Num(sp[1]);
                    var isRatio = J.Int(sp[2]) != 0;
                    var c2 = J.Int(ws["secondCurve"], 2);
                    var mult = J.Long(wepGrowth[$"{c2}:{wLv}:{wBr}"] ?? wepGrowth[$"{c2}:{wLv}:0"], 10000L);
                    var scaled = val * mult / 10000.0;
                    ApplyPropEntry(pid, scaled, isRatio, addMap, pctMods);
                }
                var resonId = J.Int(ws["resonId"], wid);
                if (wepResonBuffs[resonId.ToString()]?[wRef.ToString()]?["staticStats"] is JsonArray wStatic)
                    ApplyStaticBuffStats(wStatic, addMap, pctMods);
            }
        }

        // 3. Activated SkillTree Stat Bonus Nodes (NodeType == 4 in db_skillTree.db).
        if (role?["skillNodes"] is JsonObject activeNodes)
        {
            var treeGroup = J.Int(rLink?["skillTreeGroupId"], (int)Math.Clamp(roleId, 0, int.MaxValue));
            foreach (var (nk, nv) in activeNodes)
            {
                if (!J.Bool(nv)) continue;
                if (skillTrees[nk] is not JsonObject node) continue;
                if (J.Int(node["nodeGroup"]) != treeGroup || J.Int(node["nodeType"]) != 4) continue;
                if (node["props"] is not JsonArray propsArr) continue;
                foreach (var entry in propsArr.OfType<JsonArray>())
                {
                    if (entry.Count < 3) continue;
                    ApplyPropEntry(J.Int(entry[0]), J.Num(entry[1]), J.Int(entry[2]) != 0, addMap, pctMods);
                }
            }
        }

        // 3b. Unlocked Resonant Chain unconditional permanent static stat buffs (db_resonate_chain.db + db_buff.db).
        if (role is not null)
        {
            var unlockedChain = Math.Clamp(J.Int(role["chain"], 0), 0, 6);
            if (unlockedChain > 0)
            {
                var chainGroupId = J.Int(rLink?["resonantChainGroupId"], (int)Math.Clamp(roleId, 0, int.MaxValue));
                if (resChains[chainGroupId.ToString()] is JsonObject chainGroup)
                {
                    for (int step = 1; step <= unlockedChain; step++)
                    {
                        if (chainGroup[step.ToString()]?["staticStats"] is JsonArray rcStatic)
                            ApplyStaticBuffStats(rcStatic, addMap, pctMods);
                    }
                }
            }
        }

        // 4. Equipped Phantoms / Echoes (mainProps, subProps, and distinct-species 2pc/5pc Sonata Fetter set bonuses).
        var equippedPhantoms = V4Data.EnsureArr(player, "phantoms").OfType<JsonObject>()
            .Where(ph => J.Long(ph["roleId"]) == roleId && J.Int(ph["pos"]) is >= 1 and <= 5)
            .ToList();

        var speciesByFetterGroup = new Dictionary<int, HashSet<int>>();
        foreach (var ph in equippedPhantoms)
        {
            var phId = J.Int(ph["phantomId"]);
            var fgId = J.Int(ph["fetterGroupId"]);
            if (fgId > 0 && phId > 0)
            {
                if (!speciesByFetterGroup.TryGetValue(fgId, out var set))
                    speciesByFetterGroup[fgId] = set = new HashSet<int>();
                set.Add(phId);
            }

            if (ph["mainProps"] is JsonArray mp)
            {
                foreach (var o in mp.OfType<JsonObject>())
                    ApplyPhantomProp(J.Int(o["propId"]), J.Int(o["val"]), addMap, pctMods, phantomAddMap, phantomPctMods);
            }
            if (ph["subProps"] is JsonArray sp)
            {
                foreach (var o in sp.OfType<JsonObject>())
                    ApplyPhantomProp(J.Int(o["propId"]), J.Int(o["val"]), addMap, pctMods, phantomAddMap, phantomPctMods);
            }
        }

        // Sonata 2pc/5pc Fetter set bonuses (db_phantom.db :: phantomfettergroup + phantomfetter).
        foreach (var (fgId, species) in speciesByFetterGroup)
        {
            if (fetterGroups[fgId.ToString()] is not JsonArray pairs) continue;
            foreach (var pair in pairs.OfType<JsonArray>())
            {
                if (pair.Count < 2) continue;
                var needCount = J.Int(pair[0]);
                var fetterId = J.Int(pair[1]);
                if (needCount <= 0 || species.Count < needCount) continue;
                if (fetters[fetterId.ToString()] is JsonArray fProps)
                {
                    foreach (var fp in fProps.OfType<JsonArray>())
                    {
                        if (fp.Count < 3) continue;
                        var pid = J.Int(fp[0]);
                        var val = J.Num(fp[1]);
                        var isRatio = J.Int(fp[2]) != 0;
                        ApplyPropEntry(pid, val, isRatio, addMap, pctMods);
                        ApplyPropEntry(pid, val, isRatio, phantomAddMap, phantomPctMods);
                    }
                }
                if (fetterBuffs[fetterId.ToString()]?["staticStats"] is JsonArray fbStatic)
                {
                    ApplyStaticBuffStats(fbStatic, addMap, pctMods);
                    ApplyStaticBuffStats(fbStatic, phantomAddMap, phantomPctMods);
                }
            }
        }

        // 5. Convert percentage modifiers (HP%, ATK%, DEF% -> baseAttr * ratio) into flat AddProp bonuses.
        foreach (var (baseAttrId, ratio) in pctMods)
        {
            var baseVal = baseMap.GetValueOrDefault(baseAttrId);
            if (baseVal <= 0 || Math.Abs(ratio) < 1e-9) continue;
            var bonus = (int)Math.Round(baseVal * ratio, MidpointRounding.AwayFromZero);
            if (bonus != 0)
                addMap[baseAttrId] = addMap.GetValueOrDefault(baseAttrId) + bonus;
        }
        foreach (var (baseAttrId, ratio) in phantomPctMods)
        {
            var baseVal = baseMap.GetValueOrDefault(baseAttrId);
            if (baseVal <= 0 || Math.Abs(ratio) < 1e-9) continue;
            var bonus = (int)Math.Round(baseVal * ratio, MidpointRounding.AwayFromZero);
            if (bonus != 0)
                phantomAddMap[baseAttrId] = phantomAddMap.GetValueOrDefault(baseAttrId) + bonus;
        }

        return new RoleStatBreakdown(
            ToArrayIntInt(baseMap),
            ToArrayIntInt(addMap),
            ToArrayIntInt(phantomBaseMap),
            ToArrayIntInt(phantomAddMap),
            baseMap,
            addMap);
    }

    static void ApplyPropEntry(int propId, double val, bool isRatio, Dictionary<int, int> addMap, Dictionary<int, double> pctMods)
    {
        if (propId <= 0 || Math.Abs(val) < 1e-9) return;
        if (propId >= 10000)
        {
            // Percentage of base attribute (e.g. 10002=HP%, 10007=ATK%, 10010=DEF%).
            // In weaponconf/skilltree, IsRatio=true stores fractional float (e.g. 0.081 = 8.1%);
            // otherwise values > 1 are in 10000-basis (e.g. 1000 = 10.0%).
            var baseId = propId - 10000;
            var ratio = isRatio ? val : (val > 2.0 ? val / 10000.0 : val);
            pctMods[baseId] = pctMods.GetValueOrDefault(baseId) + ratio;
        }
        else
        {
            var flat = isRatio && val < 2.0
                ? (int)Math.Round(val * 10000.0, MidpointRounding.AwayFromZero)
                : (int)Math.Round(val, MidpointRounding.AwayFromZero);
            if (flat != 0)
                addMap[propId] = addMap.GetValueOrDefault(propId) + flat;
        }
    }

    static void ApplyStaticBuffStats(JsonArray stats, Dictionary<int, int> addMap, Dictionary<int, double> pctMods)
    {
        foreach (var entry in stats.OfType<JsonArray>())
        {
            if (entry.Count < 3) continue;
            var attrId = J.Int(entry[0]);
            var calcPolicy = J.Int(entry[1]);
            var val = J.Int(entry[2]);
            if (attrId <= 0 || val == 0) continue;
            if (calcPolicy == 1)
                pctMods[attrId] = pctMods.GetValueOrDefault(attrId) + (val / 10000.0);
            else
                addMap[attrId] = addMap.GetValueOrDefault(attrId) + val;
        }
    }

    static void ApplyPhantomProp(
        int propId,
        int val,
        Dictionary<int, int> addMap,
        Dictionary<int, double> pctMods,
        Dictionary<int, int> phAddMap,
        Dictionary<int, double> phPctMods)
    {
        if (propId <= 0 || val == 0) return;
        if (propId >= 10000)
        {
            var baseId = propId - 10000;
            var ratio = val / 10000.0;
            pctMods[baseId] = pctMods.GetValueOrDefault(baseId) + ratio;
            phPctMods[baseId] = phPctMods.GetValueOrDefault(baseId) + ratio;
        }
        else
        {
            addMap[propId] = addMap.GetValueOrDefault(propId) + val;
            phAddMap[propId] = phAddMap.GetValueOrDefault(propId) + val;
        }
    }

    static JsonArray ToArrayIntInt(Dictionary<int, int> map)
    {
        var arr = new JsonArray();
        foreach (var (k, v) in map.OrderBy(kv => kv.Key))
            if (v != 0)
                arr.Add(new JsonObject { ["Key"] = k, ["Value"] = v });
        return arr;
    }

    public static JsonObject BuildRolePropsNotify(JsonObject player, long roleId)
    {
        var st = Compute(player, roleId);
        return new JsonObject
        {
            ["RoleId"] = (int)Math.Clamp(roleId, 0, int.MaxValue),
            ["BaseProp"] = st.BaseProp,
            ["AddProp"] = st.AddProp,
        };
    }

    public static JsonObject BuildRolePropInfo(JsonObject player, long roleId)
    {
        var st = Compute(player, roleId);
        return new JsonObject
        {
            ["RoleId"] = (int)Math.Clamp(roleId, 0, int.MaxValue),
            ["BaseProp"] = st.BaseProp,
            ["AddProp"] = st.AddProp,
            ["PhantomProp"] = new JsonObject
            {
                ["RoleId"] = (int)Math.Clamp(roleId, 0, int.MaxValue),
                ["BaseProp"] = st.PhantomBaseProp,
                ["AddProp"] = st.PhantomAddProp,
            },
        };
    }
}
