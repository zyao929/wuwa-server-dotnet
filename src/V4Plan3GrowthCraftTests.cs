using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Real-path 4.0 integration &amp; persistence tests for Plan 3:
/// - Official Role/Weapon/SkillTree/Phantom+Sonata stat aggregation (16206 RolePropRequest, 27346 PbRolePropsNotify)
/// - Official Skill LevelUp (19397/21741/18473), SkillTree Node Activation (21550/19963), ResonantChain (15231)
/// - Official Synthesis (21698/20649/19177/26306/20103), MaterialReplace (25946/20436),
///   Weapon Forge (24509/27010/29192), and Cook/ProcessedFood (20107/23335/24427)
/// - Full GameRuntime restart persistence.
/// Executor: Gemini Neon.
/// </summary>
public static partial class V4SelfTest
{
    static int PropVal(JsonArray? arr, int key)
    {
        if (arr is null) return 0;
        foreach (var o in arr.OfType<JsonObject>())
            if (Num(o, "Key") == key) return (int)Num(o, "Value");
        return 0;
    }

    static void RunV4Plan3GrowthCraftTests()
    {
        // 1) Official Stat Aggregation (Role + Weapon + SkillTree Stat Nodes + Phantoms + Distinct-Species Sonata 2pc)
        WithFreshRuntime("v4_plan3_stats_skills", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "p4-st", "V4Stats");

            // 1A. Starter Yangyang (1402) Lv1/Br0 exact official db_property.db base stats
            var rp0 = Call(rt, s, 16206, new JsonObject { ["RoleIds"] = new JsonArray { 1402 } });
            var rpi0 = (rp0.Wire["RoleProps"] as JsonArray)?[0] as JsonObject ?? new JsonObject();
            var bp0 = rpi0["BaseProp"] as JsonArray;
            Check(Num(rp0.Wire, "Error") == 0
                && PropVal(bp0, 2) == 816 && PropVal(bp0, 7) == 20 && PropVal(bp0, 10) == 90
                && PropVal(bp0, 8) == 500 && PropVal(bp0, 9) == 15000,
                "V4-Stats 16206 Yangyang (1402) Lv1/Br0 matches exact official db_property.db (HP=816, ATK=20, DEF=90, Crit=500, CDmg=15000)");

            // 1B. Set Yangyang to Lv90/Br6 + add 5* Broadblade 21010015 (Lv90/Br6) and equip via 24059
            var r1402 = S.Role(p, 1402)!;
            r1402["level"] = 90;
            r1402["breach"] = 6;
            var w5Incr = S.NewWeaponIncrId(p);
            S.Weapons(p)[w5Incr.ToString()] = new JsonObject
            {
                ["incrId"] = w5Incr, ["weaponId"] = 21010015, ["level"] = 90, ["exp"] = 0, ["breach"] = 6, ["refine"] = 1, ["funcValue"] = 0
            };
            rt.Store.Save(p);

            // Check bare Lv90/Br6 first (official: HP=10200, ATK=250, DEF=1099)
            var rp90 = Call(rt, s, 16206, new JsonObject { ["RoleIds"] = new JsonArray { 1402 } });
            var bp90 = ((rp90.Wire["RoleProps"] as JsonArray)?[0] as JsonObject)?["BaseProp"] as JsonArray;
            Check(PropVal(bp90, 2) == 10200 && PropVal(bp90, 7) == 250 && PropVal(bp90, 10) == 1099,
                "V4-Stats Yangyang Lv90/Br6 matches exact official rolepropertygrowth (HP=10200, ATK=250, DEF=1099)");

            // Equip 5* weapon 21010015 (Lv90/Br6: FirstProp ATK=588, SecondProp ATK%=36.45%) -> pushes 27346!
            var eqW = Call(rt, s, 24059, new JsonObject { ["Data"] = new JsonObject { ["RoleID"] = 1402, ["Pos"] = 0, ["EquipIncID"] = w5Incr } });
            var pushW = eqW.Pushes.FirstOrDefault(x => x.Id == 27346);
            var bpW = pushW.Body?["BaseProp"] as JsonArray;
            var apW = pushW.Body?["AddProp"] as JsonArray;
            // Base ATK = 250 + 588 = 838; Add ATK from 36.45% ATK% = Round(838 * 0.3645) = 305
            Check(Num(eqW.Wire, "ErrorCode") == 0 && pushW.Id == 27346
                && PropVal(bpW, 7) == 838 && PropVal(apW, 7) == 305,
                "V4-Stats 24059 equip 21010015 Lv90/Br6 computes exact Base ATK=838 (250+588) & Bonus ATK=305 (36.45%) and pushes 27346");

            // 1C. ResonantChain (15231) rejects without official Waveband 10001402 (even with 50003x1000), succeeds with 10001402x1
            var rcFail = Call(rt, s, 15231, new JsonObject { ["RoleId"] = 1402 });
            SetBagCount(p, 10001402, 1);
            rt.Store.Save(p);
            var rcOk = Call(rt, s, 15231, new JsonObject { ["RoleId"] = 1402 });
            Check(Num(rcFail.Wire, "ErrCode") == V4Data.ErrItemNotEnough
                && Num(rcOk.Wire, "ErrCode") == 0 && Num(rcOk.Wire, "ResonantChainGroupIndex") == 1
                && S.BagCount(p, 10001402) == 0,
                "V4-Chain 15231 enforces official db_resonate_chain.db Waveband 10001402 x1");

            // 1D. Skill LevelUp View (18473), Single Upgrade (19397), and Breach gate (db_condition 500005 = Breach >= 2)
            S.Role(p, 1402)!["breach"] = 1; // below Breach 2 -> must reject Lv1->2!
            SetBagCount(p, 43020011, 20);
            SetBagCount(p, 41100031, 20);
            SetBagCount(p, 2, 500000);
            rt.Store.Save(p);
            var skGate = Call(rt, s, 19397, new JsonObject { ["RoleId"] = 1402, ["SkillId"] = 1000101 });
            S.Role(p, 1402)!["breach"] = 6;
            rt.Store.Save(p);
            var skView = Call(rt, s, 18473, new JsonObject { ["RoleId"] = 1402, ["SkillId"] = 1000101 });
            var skUp1 = Call(rt, s, 19397, new JsonObject { ["RoleId"] = 1402, ["SkillId"] = 1000101 });
            Check(Num(skGate.Wire, "Code") == V4Data.ErrRoleSkillLevel
                && Num(skView.Wire, "Code") == 0 && (skView.Wire["CostList"] as JsonArray)?.Count == 3
                && Num(skUp1.Wire, "Code") == 0
                && skUp1.Pushes.Any(x => x.Id == 20474)
                && S.BagCount(p, 43020011) == 18 && S.BagCount(p, 41100031) == 18 && S.BagCount(p, 2) == 498500,
                "V4-Skill 18473/19397 enforces official Breach>=2 (500005) and exact db_skill.db costs (43020011x2, 41100031x2, 1500 credits)");

            // 1E. SkillTree Node Activation (21550):
            // Node 157 (parent=NodeIndex 9 = id 153) rejected before parent 153 active;
            // Activate 153 (+1.80% Aero DMG=180) & 154 (+1.80% ATK%), then 157 (+4.20% Aero DMG=420 -> total 600)!
            SetBagCount(p, 43020013, 10); SetBagCount(p, 41100033, 10);
            SetBagCount(p, 43020014, 10); SetBagCount(p, 41100034, 10); SetBagCount(p, 41400114, 5);
            rt.Store.Save(p);
            var n157Early = Call(rt, s, 21550, new JsonObject { ["RoleId"] = 1402, ["SkillNodeId"] = 157 });
            var n153Ok = Call(rt, s, 21550, new JsonObject { ["RoleId"] = 1402, ["SkillNodeId"] = 153 });
            var n154Ok = Call(rt, s, 21550, new JsonObject { ["RoleId"] = 1402, ["SkillNodeId"] = 154 });
            var n157Ok = Call(rt, s, 21550, new JsonObject { ["RoleId"] = 1402, ["SkillNodeId"] = 157 });
            var n153Dup = Call(rt, s, 21550, new JsonObject { ["RoleId"] = 1402, ["SkillNodeId"] = 153 });
            var push157 = n157Ok.Pushes.FirstOrDefault(x => x.Id == 27346);
            var ap157 = push157.Body?["AddProp"] as JsonArray;
            // Aero DMG (25) = 180 + 420 = 600; ATK% = 36.45% + 1.80% = 38.25% -> Round(838 * 0.3825) = 321
            Check(Num(n157Early.Wire, "Code") == V4Data.ErrRolSkillNodeTypeUlock
                && Num(n153Ok.Wire, "Code") == 0 && n153Ok.Pushes.Any(x => x.Id == 19963)
                && Num(n154Ok.Wire, "Code") == 0 && Num(n157Ok.Wire, "Code") == 0
                && Num(n153Dup.Wire, "Code") == V4Data.ErrRolSkillNodeTypeActive
                && PropVal(ap157, 25) == 600 && PropVal(ap157, 7) == 321,
                "V4-SkillTree 21550 enforces parent chain/idempotency/official mats and applies exact stat bonuses (+600 Aero, +1.8% ATK -> 321)");

            // 1F. Phantom + Sonata 2pc Distinct-Species Rule (fetterGroupId=1 Freezing Frost -> +1000 Glacio DMG PropId=22)
            var phArr = V4Data.EnsureArr(p, "phantoms");
            var ph1Id = V4Data.NewPhantomIncrId(p);
            var ph2DupSpecies = V4Data.NewPhantomIncrId(p);
            var ph3DiffSpecies = V4Data.NewPhantomIncrId(p);
            phArr.Add(new JsonObject { ["incrId"] = ph1Id, ["phantomId"] = 6000039, ["level"] = 25, ["fetterGroupId"] = 1, ["mainProps"] = new JsonArray { new JsonObject { ["propId"] = 8, ["val"] = 2200 } }, ["subProps"] = new JsonArray() });
            phArr.Add(new JsonObject { ["incrId"] = ph2DupSpecies, ["phantomId"] = 6000039, ["level"] = 25, ["fetterGroupId"] = 1, ["mainProps"] = new JsonArray { new JsonObject { ["propId"] = 7, ["val"] = 100 } }, ["subProps"] = new JsonArray() });
            phArr.Add(new JsonObject { ["incrId"] = ph3DiffSpecies, ["phantomId"] = 6000040, ["level"] = 25, ["fetterGroupId"] = 1, ["mainProps"] = new JsonArray { new JsonObject { ["propId"] = 7, ["val"] = 100 } }, ["subProps"] = new JsonArray() });
            rt.Store.Save(p);

            Call(rt, s, 17720, new JsonObject { ["RoleId"] = 1402, ["Pos"] = 1, ["IncId"] = ph1Id });
            var putDup = Call(rt, s, 17720, new JsonObject { ["RoleId"] = 1402, ["Pos"] = 2, ["IncId"] = ph2DupSpecies });
            var apDup = putDup.Pushes.FirstOrDefault(x => x.Id == 27346).Body?["AddProp"] as JsonArray;
            var putDiff = Call(rt, s, 17720, new JsonObject { ["RoleId"] = 1402, ["Pos"] = 2, ["IncId"] = ph3DiffSpecies });
            var apDiff = putDiff.Pushes.FirstOrDefault(x => x.Id == 27346).Body?["AddProp"] as JsonArray;
            // Same species -> Glacio DMG (22) == 0; distinct species -> 2pc Freezing Frost activates Glacio DMG (22) == 1000, Crit (8) == 2200, ATK == 321 + 100 = 421!
            Check(PropVal(apDup, 22) == 0
                && PropVal(apDiff, 22) == 1000 && PropVal(apDiff, 8) == 2200 && PropVal(apDiff, 7) == 421,
                "V4-Sonata enforces distinct Echo species for 2pc Freezing Frost (+1000 Glacio DMG) and aggregates Crit/ATK into 27346");
        });

        // 2) Official Synthesis, MaterialReplace, Forge, Cook + Restart Persistence
        WithFreshRuntime("v4_plan3_craft", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "p4-cr", "V4Craft");

            // 2A. Synthesis: info, locked formula 4 unlock (80052010), ascension synth 23 (43020053x3 -> 43020054), batch synth, proficiency level reward
            var syInfo = Call(rt, s, 21698, new JsonObject());
            var syLocked = Call(rt, s, 19177, new JsonObject { ["Id"] = 4, ["RoleId"] = 1402, ["Count"] = 1 });
            SetBagCount(p, 80052010, 1);
            SetBagCount(p, 43020053, 12);
            SetBagCount(p, 43020052, 6);
            rt.Store.Save(p);
            var syUnl = Call(rt, s, 20649, new JsonObject { ["Id"] = 4 });
            var syUnlDup = Call(rt, s, 20649, new JsonObject { ["Id"] = 4 });
            var syExec = Call(rt, s, 19177, new JsonObject { ["Id"] = 23, ["RoleId"] = 1402, ["Count"] = 2 }); // 43020053 x6 -> 43020054 x2
            var syBatch = Call(rt, s, 26306, new JsonObject
            {
                ["BatchItems"] = new JsonArray
                {
                    new JsonObject { ["Id"] = 23, ["Count"] = 1 }, // 43020053 x3 -> 43020054 x1
                    new JsonObject { ["Id"] = 24, ["Count"] = 1 }, // 43020052 x3 -> 43020053 x1
                }
            });
            Check(Num(syInfo.Wire, "Code") == 0
                && Num(syLocked.Wire, "Code") == V4Data.ErrSynthesisLocked
                && Num(syUnl.Wire, "Code") == 0 && S.BagCount(p, 80052010) == 0
                && Num(syUnlDup.Wire, "Code") == V4Data.ErrSynthesisUnlocked
                && Num(syExec.Wire, "Code") == 0 && S.BagCount(p, 43020054) == 3
                && Num(syBatch.Wire, "Code") == 0 && S.BagCount(p, 43020053) == 4 && S.BagCount(p, 43020052) == 3,
                "V4-Synthesis 21698/20649/19177/26306 enforces locked unlock, official 3->1 mats, and atomic batch synthesis");

            // 2B. MaterialReplace (25946 / 20436): official group 410001 (41100011 <-> 41100021, 2:1)
            SetBagCount(p, 41100011, 10);
            rt.Store.Save(p);
            var mrCross = Call(rt, s, 25946, new JsonObject { ["ConsumeItemId"] = 41100011, ["ConsumeItemNum"] = 2, ["TargetReplaceItemId"] = 41100031 });
            var mrOdd = Call(rt, s, 25946, new JsonObject { ["ConsumeItemId"] = 41100011, ["ConsumeItemNum"] = 3, ["TargetReplaceItemId"] = 41100021 });
            var mrOk = Call(rt, s, 25946, new JsonObject { ["ConsumeItemId"] = 41100011, ["ConsumeItemNum"] = 4, ["TargetReplaceItemId"] = 41100021 });
            var mrBatch = Call(rt, s, 20436, new JsonObject
            {
                ["ReplaceItems"] = new JsonArray
                {
                    new JsonObject { ["TargetReplaceItemId"] = 41100021, ["TargetNum"] = 2, ["ConsumeItems"] = new JsonObject { ["41100011"] = 4 } }
                }
            });
            Check(Num(mrCross.Wire, "Code") == V4Data.MaterialReplaceNoSameGroup
                && Num(mrOdd.Wire, "Code") == V4Data.MaterialReplaceErrConsumeNum
                && Num(mrOk.Wire, "Code") == 0 && Num(mrBatch.Wire, "Code") == 0
                && S.BagCount(p, 41100011) == 2 && S.BagCount(p, 41100021) == 4,
                "V4-MaterialReplace 25946/20436 enforces official group/ratio (2:1) and atomic single/batch conversion");

            // 2C. Weapon Forge (24509 / 29192): official blueprint 201 -> 4* Broadblade 21010034 (42500010x150, 42500070x2, 2x150000)
            var fgInfo = Call(rt, s, 24509, new JsonObject());
            var fgNoMat = Call(rt, s, 29192, new JsonObject { ["Id"] = 201, ["RoleId"] = 1402, ["Count"] = 1 });
            SetBagCount(p, 42500010, 150);
            SetBagCount(p, 42500070, 2);
            SetBagCount(p, 2, 200000);
            rt.Store.Save(p);
            var wBefore = S.Weapons(p).Count;
            var fgOk = Call(rt, s, 29192, new JsonObject { ["Id"] = 201, ["RoleId"] = 1402, ["Count"] = 1 });
            Check(Num(fgInfo.Wire, "Code") == 0
                && Num(fgNoMat.Wire, "Code") == V4Data.ErrItemNotEnough
                && Num(fgOk.Wire, "Code") == 0 && fgOk.Pushes.Any(x => x.Id == 26478)
                && S.Weapons(p).Count == wBefore + 1
                && S.BagCount(p, 42500010) == 0 && S.BagCount(p, 42500070) == 0 && S.BagCount(p, 2) == 50000,
                "V4-Forge 24509/29192 deducts exact db_forge.db materials and mints real Weapon 21010034 + 26478 push");

            // 2D. Cook (20107 / 23335 / 24427): unlock locked formula 10001 (80010001), cook 2x -> 80000001 x2 + proficiency 20, plus processed 30000
            var ckInfo = Call(rt, s, 20107, new JsonObject());
            var ckLocked = Call(rt, s, 24427, new JsonObject { ["Id"] = 10001, ["RoleId"] = 1402, ["CookCount"] = 1 });
            SetBagCount(p, 80010001, 1);
            SetBagCount(p, 80050000, 4);
            SetBagCount(p, 80050001, 4);
            SetBagCount(p, 80050002, 2);
            SetBagCount(p, 80050008, 1);
            SetBagCount(p, 42400010, 1);
            rt.Store.Save(p);
            var ckUnl = Call(rt, s, 23335, new JsonObject { ["CookFormulaId"] = 10001 });
            var ckOk = Call(rt, s, 24427, new JsonObject { ["Id"] = 10001, ["RoleId"] = 1402, ["CookCount"] = 2 });
            var ckProc = Call(rt, s, 24427, new JsonObject { ["Id"] = 30000, ["RoleId"] = 1402, ["CookCount"] = 1 });
            Check(Num(ckInfo.Wire, "Code") == 0
                && Num(ckLocked.Wire, "Code") == V4Data.ErrCookingFormulaNotFound
                && Num(ckUnl.Wire, "Code") == 0 && S.BagCount(p, 80010001) == 0
                && Num(ckOk.Wire, "Code") == 0 && S.BagCount(p, 80000001) == 2
                && ckOk.Pushes.Any(x => x.Id == 16979 && Num(x.Body["CookingInfo"] as JsonObject ?? new JsonObject(), "TotalProficiencys") == 20)
                && Num(ckProc.Wire, "Code") == 0 && S.BagCount(p, 80020000) == 1,
                "V4-Cook 20107/23335/24427 unlocks recipe, cooks exact official dishes + proficiency, and processes 30000");

            // 2E. Fresh GameRuntime Restart Persistence Check!
            var rtRe = new GameRuntime();
            var sRe = new Session();
            Call(rtRe, sRe, 103, new JsonObject { ["Token"] = rtRe.Tokens.Issue("p4-cr") });
            Call(rtRe, sRe, 105, new JsonObject());
            var reSy = Call(rtRe, sRe, 21698, new JsonObject());
            var reCk = Call(rtRe, sRe, 20107, new JsonObject());
            var reWeps = Call(rtRe, sRe, 25867, new JsonObject());
            var reSyUnlocked4 = (reSy.Wire["SynthesisInfoList"] as JsonArray)?.OfType<JsonObject>().Any(x => Num(x, "Id") == 4) == true;
            var reCkProf = Num(reCk.Wire["CookingInfo"] as JsonObject ?? new JsonObject(), "TotalProficiencys");
            var reHas21010034 = (reWeps.Wire["WeaponItemList"] as JsonArray)?.OfType<JsonObject>().Any(x => Num(x, "Id") == 21010034) == true;
            Check(reSyUnlocked4 && reCkProf == 20 && reHas21010034,
                "V4-Craft restart preserves unlocked formula 4, Cook proficiency=20, and forged Weapon 21010034 identically");
        });
    }
}
