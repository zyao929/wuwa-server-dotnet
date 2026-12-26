using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Real-path 4.0 integration &amp; persistence tests covering 3.8 feature parity
/// (Role breakthrough/skill/chain, Inventory, Weapon, Phantom, Gacha, Shop, Mail, World/Dungeon/Social/Quest)
/// and 4.0 NEW Mecha (隧铠) &amp; Motor/Vehicle (科考摩托/通用载具) systems.
/// Executor: Gemini Neon.
/// </summary>
public static partial class V4SelfTest
{
    static void RunV4ParityAndVehicleTests()
    {
        // 1) Role Growth (REAL 4.0 Breakthrough 19795, LevelUpView 23782, Chain 15231, Skill 21741) + Inventory (Lock/Decompose/Exchange/Gift)
        WithFreshRuntime("v4_parity_role_inv", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "p4-role", "V4RoleTest");
            // Preview Lv1 -> Lv3 with 1x43010001
            var prev = Call(rt, s, 23782, new JsonObject { ["RoleId"] = 1402, ["ItemList"] = new JsonArray { new JsonObject { ["Key"] = 43010001, ["Value"] = 1 } } });
            Check(Num(prev.Wire, "Code") == 0 && Num(prev.Wire, "Level") == 3 && Num(prev.Wire, "Exp") == 200 && Num(prev.Wire, "AddExp") == 1000,
                "V4-Role 23782 RoleLevelUpViewRequest previews Lv1->Lv3(200) accurately");

            // Breakthrough rejected below Lv20
            var brEarly = Call(rt, s, 19795, new JsonObject { ["RoleId"] = 1402 });
            Check(Num(brEarly.Wire, "Code") == V4Data.ErrItemInvalidParams && J.Int(S.Role(p, 1402)!["breach"]) == 0,
                "V4-Role 19795 rejects breakthrough before reaching Lv20 cap");

            // Level 1402 to Lv20 via real 22518 (need 33300 EXP -> 2x43010004 = 40000 EXP, credits 11655)
            SetBagCount(p, 43010004, 5);
            SetBagCount(p, 2, 50000);
            rt.Store.Save(p);
            var up20 = Call(rt, s, 22518, RoleUpReq(1402, (43010004, 2)));
            Check(Num(up20.Wire, "Code") == 0 && Num(up20.Wire, "Level") == 20, "V4-Role reached Lv20 gate via 22518");

            // Breakthrough rejected without official 4.0 material 41100031 x4
            var brNoMat = Call(rt, s, 19795, new JsonObject { ["RoleId"] = 1402 });
            Check(Num(brNoMat.Wire, "Code") == V4Data.ErrItemNotEnough && J.Int(S.Role(p, 1402)!["breach"]) == 0,
                "V4-Role 19795 rejects breakthrough without official 41100031x4");

            // Grant official 4.0 breach mat 41100031 x4 -> Breakthrough succeeds, unlocks Lv40, emits 27346 PbRolePropsNotify!
            SetBagCount(p, 41100031, 4);
            rt.Store.Save(p);
            var creditsBeforeBr = S.BagCount(p, 2);
            var brOk = Call(rt, s, 19795, new JsonObject { ["RoleId"] = 1402 });
            Check(Num(brOk.Wire, "Code") == 0 && Num(brOk.Wire, "Breakthrough") == 1
                && brOk.Pushes.Any(x => x.Id == 27346)
                && S.BagCount(p, 41100031) == 0 && S.BagCount(p, 2) == creditsBeforeBr - 5000
                && J.Int(S.Role(J.ReadObjFile(savePath), 1402)!["breach"]) == 1,
                "V4-Role 19795 real 4.0 breakthrough consumes 41100031x4+5000 credits, sets breach=1, pushes 27346");

            // Now 22518 levels past Lv20 -> Lv21+ WITHOUT any direct save edit!
            var upPast20 = Call(rt, s, 22518, RoleUpReq(1402, (43010004, 1)));
            Check(Num(upPast20.Wire, "Code") == 0 && Num(upPast20.Wire, "Level") > 20,
                "V4-Role real breakthrough unlocks 22518 leveling beyond Lv20");

            // Resonance chain (15231) using official 4.0 Waveband 10001402 x1 & Skill level-up (21741) using official 1000101 + Breach 2
            SetBagCount(p, 10001402, 1);
            S.Role(p, 1402)!["breach"] = 2; // official db_condition 500005 requires Breach >= 2 for Skill Lv2..3
            SetBagCount(p, 43020011, 10);
            SetBagCount(p, 41100031, 10);
            SetBagCount(p, 2, 50000);
            rt.Store.Save(p);
            var chOk = Call(rt, s, 15231, new JsonObject { ["RoleId"] = 1402 });
            Check(Num(chOk.Wire, "ErrCode") == 0 && Num(chOk.Wire, "ResonantChainGroupIndex") == 1 && S.BagCount(p, 10001402) == 0,
                "V4-Role 15231 unlocks resonance chain 0->1 consuming official Waveband 10001402 x1");
            var skOk = Call(rt, s, 21741, new JsonObject { ["RoleId"] = 1402, ["SkillId"] = 1000101, ["TargetLevel"] = 3 });
            Check(Num(skOk.Wire, "ErrorCode") == 0 && J.Int(S.Role(J.ReadObjFile(savePath), 1402)!["skills"]?["1000101"]) == 3
                && S.BagCount(p, 43020011) == 5 && S.BagCount(p, 41100031) == 5,
                "V4-Role 21741 upgrades official skill 1000101 Lv1->Lv3 consuming exact official materials and persists to disk");

            // Inventory: Lock weapon (15008), Decompose preview/exec (17218/28360), Gift reject (17468)
            var wIncr = int.Parse(S.Weapons(p).First().Key);
            var lk = Call(rt, s, 15008, new JsonObject { ["IncrId"] = wIncr, ["Oper"] = 0 });
            Check(Num(lk.Wire, "ErrCode") == 0 && J.Int(S.Weapons(p)[wIncr.ToString()]!["funcValue"]) == 1,
                "V4-Inv 15008 locks owned weapon instance");
            Call(rt, s, 15008, new JsonObject { ["IncrId"] = wIncr, ["Oper"] = 1 }); // unlock
            SetBagCount(p, 41100011, 5);
            rt.Store.Save(p);
            var dp = Call(rt, s, 17218, new JsonObject { ["ItemList"] = new JsonArray { new JsonObject { ["ItemId"] = 41100011, ["Count"] = 2 } } });
            var dd = Call(rt, s, 28360, new JsonObject { ["ItemList"] = new JsonArray { new JsonObject { ["ItemId"] = 41100011, ["Count"] = 2 } } });
            var gf = Call(rt, s, 17468, new JsonObject { ["ItemId"] = 41100011, ["Count"] = 1 });
            Check(Num(dp.Wire, "ErrorCode") == 0 && Num(dd.Wire, "ErrorCode") == 0 && S.BagCount(p, 41100011) == 3 && Num(gf.Wire, "ErrorCode") == V4Data.ErrItemUseFail,
                "V4-Inv 17218/28360 decompose works atomically and 17468 rejects unverified gift without deducting");
        });

        // 2) Weapon & Phantom Parity (4.0 db_weapon.db + db_phantom.db)
        WithFreshRuntime("v4_parity_weapon_phantom", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "p4-wp", "V4WepPh");
            var wIncr = int.Parse(S.Weapons(p).First().Key);
            // Add duplicate weapon 21010013 for resonance + weapon EXP potions + credits
            var dupIncr = S.NewWeaponIncrId(p);
            S.Weapons(p)[dupIncr.ToString()] = new JsonObject { ["incrId"] = dupIncr, ["weaponId"] = 21010013, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1 };
            SetBagCount(p, 43020004, 5); // 20000 weapon EXP each
            SetBagCount(p, 2, 100000);
            rt.Store.Save(p);

            // Weapon LevelUp to Lv20 cap with overflow refund into ItemMap!
            var wUp = Call(rt, s, 18952, new JsonObject
            {
                ["IncId"] = wIncr,
                ["ConsumeList"] = new JsonArray { new JsonObject { ["ItemId"] = 43020004, ["Count"] = 3 } },
            });
            Check(Num(wUp.Wire, "ErrorCode") == 0 && Num(wUp.Wire, "WeaponLevel") == 20 && ((wUp.Wire["ItemMap"] as JsonObject)?.Count ?? 0) > 0,
                "V4-Weapon 18952 levels weapon to Lv20 cap with overflow ItemMap refund");

            // Weapon Resonance (27855): reject empty, then succeed with duplicate weapon
            var wResBad = Call(rt, s, 27855, new JsonObject { ["IncId"] = wIncr });
            var wResOk = Call(rt, s, 27855, new JsonObject { ["IncId"] = wIncr, ["ConsumeList"] = new JsonArray { dupIncr } });
            Check(Num(wResBad.Wire, "ErrorCode") == V4Data.ErrWeaponConsumeInvalid
                && Num(wResOk.Wire, "ErrorCode") == 0 && Num(wResOk.Wire, "ReaonLevel") == 2
                && !S.Weapons(p).ContainsKey(dupIncr.ToString()) && wResOk.Pushes.Any(x => x.Id == 19768),
                "V4-Weapon 27855 rejects empty consume, consumes duplicate weapon -> refine Lv2");

            // Weapon Equip (24059)
            var wEq = Call(rt, s, 24059, new JsonObject { ["Data"] = new JsonObject { ["RoleID"] = 1402, ["Pos"] = 0, ["EquipIncID"] = wIncr } });
            Check(Num(wEq.Wire, "ErrorCode") == 0 && J.Int(S.Weapons(p)[wIncr.ToString()]!["roleId"]) == 1402,
                "V4-Weapon 24059 equips weapon onto owned role 1402");

            // Phantom: create 6 phantoms + EXP items, test LevelUp, Identify, PutOn, Polish, Lock, BatchRefine (5->1), EquipGroup CRUD
            var phArr = V4Data.EnsureArr(p, "phantoms");
            var phIds = new List<int>();
            for (var i = 0; i < 6; i++)
            {
                var pid = V4Data.NewPhantomIncrId(p);
                phIds.Add(pid);
                phArr.Add(new JsonObject
                {
                    ["incrId"] = pid, ["phantomId"] = 60000110, ["level"] = 0, ["exp"] = 0, ["roleId"] = 0, ["pos"] = 0,
                    ["funcValue"] = 0, ["fetterGroupId"] = 1, ["stackCount"] = 1, ["addTime"] = S.NowMs() / 1000,
                    ["mainProps"] = new JsonArray { new JsonObject { ["propId"] = 7, ["val"] = 1800 } },
                    ["subProps"] = new JsonArray(),
                });
            }
            SetBagCount(p, 36000004, 10); // 5000 phantom EXP each
            rt.Store.Save(p);

            var phList = Call(rt, s, 15670, new JsonObject());
            Check((phList.Wire["PhantomItemList"] as JsonArray)?.Count == 6, "V4-Phantom 15670 lists 6 phantoms");
            var phUp = Call(rt, s, 23167, new JsonObject
            {
                ["IncId"] = phIds[0],
                ["ConsumeList"] = new JsonArray { new JsonObject { ["ItemId"] = 36000004, ["Count"] = 4 } },
            });
            Check(Num(phUp.Wire, "ErrorCode") == 0 && Num(phUp.Wire["UpdateInfo"] as JsonObject ?? new JsonObject(), "PhantomLevel") >= 5,
                "V4-Phantom 23167 upgrades phantom using official 36000004");
            var phId = Call(rt, s, 23345, new JsonObject { ["IncrId"] = phIds[0], ["Count"] = 1 });
            Check(Num(phId.Wire, "ErrorCode") == 0 && ((phId.Wire["UpdateInfo"]?["PhantomSubProp"] as JsonArray)?.Count ?? 0) == 1,
                "V4-Phantom 23345 identifies sub-prop from 4.0 phantomSubProps");
            var phEq = Call(rt, s, 17720, new JsonObject { ["RoleId"] = 1402, ["Pos"] = 1, ["IncId"] = phIds[0] });
            Check(Num(phEq.Wire, "ErrorCode") == 0 && phEq.Pushes.Any(x => x.Id == 27692),
                "V4-Phantom 17720 equips phantom onto role 1402 pos 1 and pushes 27692");
            var phPol = Call(rt, s, 29975, new JsonObject { ["IncrId"] = phIds[0] });
            Check(Num(phPol.Wire, "ErrorCode") == 0 && S.BagCount(p, 50003) < 1000,
                "V4-Phantom 29975 main-prop polish deducts fixed server cost");
            var phRef = Call(rt, s, 27681, new JsonObject
            {
                ["StackEntries"] = new JsonArray(phIds.Skip(1).Take(5).Select(id => (JsonNode)new JsonObject { ["IncrId"] = id, ["Count"] = 1 }).ToArray()),
            });
            Check(Num(phRef.Wire, "ErrorCode") == 0 && V4Data.EnsureArr(J.ReadObjFile(savePath), "phantoms").Count == 2,
                "V4-Phantom 27681 5-for-1 batch refine consumes 5 and grants 1 (6 -> 2 persisted)");
            var grpAdd = Call(rt, s, 29614, new JsonObject { ["RoleId"] = 1402, ["Name"] = "MainBuild" });
            var grpUse = Call(rt, s, 19499, new JsonObject { ["RoleId"] = 1402, ["Index"] = 0 });
            Check(Num(grpAdd.Wire, "ErrorCode") == 0 && Num(grpUse.Wire, "ErrorCode") == 0,
                "V4-Phantom 29614/19499 PhantomEquipGroup CRUD works atomically");
        });

        // 3) Gacha, Shop, Mail, World/Formation, Dungeon, Social, Quest Parity (4.0)
        WithFreshRuntime("v4_parity_gsm_wdq", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "p4-gsm", "V4GsmWdq");

            // Gacha: info + 10-pull
            var gi = Call(rt, s, 24769, new JsonObject { ["Language"] = 1 });
            var firstGachaId = Num(((gi.Wire["GachaInfos"] as JsonArray)?[0] as JsonObject) ?? new JsonObject(), "Id");
            var gd = Call(rt, s, 15674, new JsonObject { ["GachaId"] = (int)firstGachaId, ["GachaTimes"] = 10 });
            Check(Num(gi.Wire, "ErrorCode") == 0 && firstGachaId > 0
                && Num(gd.Wire, "ErrorCode") == 0 && (gd.Wire["GachaResults"] as JsonArray)?.Count == 10
                && (S.BagCount(p, 50001) == 90 || S.BagCount(p, 50002) == 90),
                "V4-Gacha 24769/15674 10-pull deducts 10 tickets and returns 10 persisted results");

            // Shop: info (45 shops) + buy official item 10101 in shop 101 (price 1500 credits)
            var si = Call(rt, s, 20590, new JsonObject { ["VersionStr"] = "4.0" });
            var creditsBeforeShop = S.BagCount(p, 2);
            var sb = Call(rt, s, 20138, new JsonObject { ["ShopId"] = 101, ["Id"] = 10101, ["Num"] = 2, ["MoneyId"] = 2 });
            Check(Num(si.Wire, "ErrorCode") == 0 && ((si.Wire["ShopList"] as JsonArray)?.Count ?? 0) >= 40
                && Num(sb.Wire, "ErrorCode") == 0 && Num(sb.Wire, "BoughtCount") == 2
                && S.BagCount(p, 41100011) == 2 && S.BagCount(p, 2) == creditsBeforeShop - 3000,
                "V4-Shop 20590/20138 buys 2x41100011 at official 1500 credits each and persists BoughtCount=2");

            // Mail: read -> claim attachment (+20000 credits) -> favorite blocks delete -> unfavorite -> delete
            var mRead = Call(rt, s, 18676, new JsonObject { ["Id"] = "4000001" });
            var mReadDup = Call(rt, s, 18676, new JsonObject { ["Id"] = "4000001" });
            var creditsBeforeMail = S.BagCount(p, 2);
            var mClaim = Call(rt, s, 22282, new JsonObject { ["MailIds"] = new JsonArray { "4000001" } });
            var mClaimDup = Call(rt, s, 22282, new JsonObject { ["MailIds"] = new JsonArray { "4000001" } });
            Call(rt, s, 25889, new JsonObject { ["Id"] = "4000001", ["IsFavorite"] = true });
            var mDelFav = Call(rt, s, 27716, new JsonObject { ["MailIds"] = new JsonArray { "4000001" } });
            Call(rt, s, 25889, new JsonObject { ["Id"] = "4000001", ["IsFavorite"] = false });
            var mDelOk = Call(rt, s, 27716, new JsonObject { ["MailIds"] = new JsonArray { "4000001" } });
            Check(Num(mRead.Wire, "ErrorCode") == 0 && Num(mReadDup.Wire, "ErrorCode") == V4Data.ErrMailAlreadyRead
                && Num(mClaim.Wire, "ErrorCode") == 0 && Num(mClaimDup.Wire, "ErrorCode") == V4Data.ErrMailAttachmentIsGet
                && S.BagCount(p, 2) == creditsBeforeMail + 20000
                && Num(mDelFav.Wire, "ErrorCode") == V4Data.ErrMailFavoriteCannotDelete
                && Num(mDelOk.Wire, "ErrorCode") == 0 && V4Data.EnsureArr(J.ReadObjFile(savePath), "mails").Count == 0,
                "V4-Mail 18676/22282/25889/27716 full lifecycle (read, atomic claim, fav guard, delete) verified");

            // Formation + World + Dungeon + Social
            var fm = Call(rt, s, 24960, new JsonObject());
            var fmUp = Call(rt, s, 18936, new JsonObject { ["Formations"] = new JsonArray { new JsonObject { ["FormationId"] = 1, ["CurRole"] = 1402, ["RoleIds"] = new JsonArray { 1402 }, ["IsCurrent"] = true, ["Name"] = "Alpha" } } });
            var firstDungeonId = int.Parse((V4Data.Gameplay()["dungeons"] as JsonObject)!.First().Key);
            var dEnt = Call(rt, s, 28178, new JsonObject { ["InstanceId"] = firstDungeonId });
            var dRwd = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 1 });
            var dRwd2 = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 1 });
            var dLv = Call(rt, s, 28048, new JsonObject());
            var frSelf = Call(rt, s, 17077, new JsonObject { ["Id"] = (int)J.Long(p["playerId"]) });
            var frAdd = Call(rt, s, 17077, new JsonObject { ["Id"] = 100000999 });
            var frAll = Call(rt, s, 29759, new JsonObject());
            var frDel = Call(rt, s, 21887, new JsonObject { ["Id"] = 100000999 });
            var bp = Call(rt, s, 16178, new JsonObject());
            Check(Num(fm.Wire, "ErrorCode") == 0 && Num(fmUp.Wire, "ErrorCode") == 0
                && Num(dEnt.Wire, "ErrorCode") == 0 && Num(dRwd.Wire, "ErrorCode") == 0 && dRwd.Pushes.Any(x => x.Id == 26493)
                && Num(dRwd2.Wire, "ErrorCode") == V4Data.ErrItemUseFail && Num(dLv.Wire, "ErrorCode") == 0
                && Num(frSelf.Wire, "ErrorCode") == V4Data.ErrCanNotFriendApplySelf
                && Num(frAdd.Wire, "ErrorCode") == 0 && (frAll.Wire["FriendInfoList"] as JsonArray)?.Count == 1
                && Num(frDel.Wire, "ErrorCode") == 0 && Num(bp.Wire, "ErrorCode") == 0,
                "V4-World/Dungeon/Social full cycle (formation, enter/settle/idempotent/leave, friend CRUD, battlepass)");

            // Main Quest chain 139000025 -> 139000026 + give-up
            var qt = Call(rt, s, 28263, new JsonObject());
            var treePush = qt.Pushes.FirstOrDefault(x => x.Id == 20496).Body;
            var t0 = (treePush?["TreeInfos"] as JsonArray)?[0] as JsonObject ?? new JsonObject();
            var tid = Num(t0, "TreeIncId");
            var qSub = Call(rt, s, 18135, new JsonObject { ["TreeIncId"] = tid, ["TreeOwnerId"] = V4WorldDungeonSocialQuestService.MainQuest1, ["NodeId"] = 2 });
            var qGive = Call(rt, s, 23670, new JsonObject { ["QuestId"] = V4WorldDungeonSocialQuestService.MainQuest2 });
            var qStatesDisk = J.ReadObjFile(savePath)["questsV4"]?["states"] as JsonObject ?? new JsonObject();
            Check(Num(qt.Wire, "ErrorCode") == 0 && tid > 0
                && Num(qSub.Wire, "ErrorId") == 0 && J.Int(qStatesDisk["139000025"]) == 3 && J.Int(qStatesDisk["139000026"]) == 4
                && Num(qGive.Wire, "ErrorCode") == 0,
                "V4-Quest 28263/18135/23670 completes 139000025 -> auto-chains 139000026 -> abandon persists identically");
        });

        // 4) NEW 4.0 Mecha (隧铠) & Motor/Vehicle (科考摩托/通用载具) FULL E2E Server Suite + Restart Persistence!
        WithFreshRuntime("v4_new_mecha_motor_vehicle", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "p4-mech", "V4MechaBot");

            // 4A. Mecha Create, GrowthInfo, LevelUp (official MechaExpItemId=80090001), SkillUp (official MechaSkillPointItemId=88), Stunts
            var mCr = Call(rt, s, 17558, new JsonObject { ["IsCreate"] = true, ["IsRecover"] = true });
            var mGr = Call(rt, s, 19955, new JsonObject());
            var mLvNoItem = Call(rt, s, 24906, new JsonObject { ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["TargetLevel"] = 5 });
            Check(Num(mCr.Wire, "ErrorCode") == 0 && Num(mGr.Wire, "ErrorCode") == 0
                && (mGr.Wire["Growths"] as JsonArray)?.Count == 1
                && Num(mLvNoItem.Wire, "ErrorCode") == V4Data.ErrItemNotEnough,
                "V4-Mecha 17558/19955/24906 deploy, growth query, and insufficient 80090001 reject verified");

            // Grant official Mecha EXP item 80090001 x2000 & SkillPoint 88 x20 -> LevelUp 1->5 & SkillUp 0->1
            SetBagCount(p, 80090001, 2000);
            SetBagCount(p, 88, 20);
            rt.Store.Save(p);
            var mLvOk = Call(rt, s, 24906, new JsonObject { ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["TargetLevel"] = 5 });
            var expCost = Num(mLvOk.Wire, "ExpItemCost");
            var spAfterLv = S.BagCount(p, 88);
            var mSkOk = Call(rt, s, 28594, new JsonObject { ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["SkillId"] = 71014001 });
            var mStFree = Call(rt, s, 20078, new JsonObject { ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["SlotIndex"] = 0, ["StuntId"] = 71014001 });
            var mStDynBad = Call(rt, s, 20172, new JsonObject { ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["TypeId"] = 1, ["StuntId"] = 9999999 });
            var mStDynOk = Call(rt, s, 20172, new JsonObject { ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["TypeId"] = 1, ["StuntId"] = 71014001 });
            Check(Num(mLvOk.Wire, "ErrorCode") == 0 && Num(mLvOk.Wire, "Level") == 5 && expCost > 0
                && S.BagCount(p, 80090001) == 2000 - expCost && mLvOk.Pushes.Any(x => x.Id == 25793)
                && spAfterLv >= 20
                && Num(mSkOk.Wire, "ErrorCode") == 0 && Num(mSkOk.Wire, "Level") == 1 && S.BagCount(p, 88) == spAfterLv - 1
                && Num(mStFree.Wire, "ErrorCode") == 0 && Num(mStDynBad.Wire, "ErrorCode") == V4Data.ErrMechaConfig && Num(mStDynOk.Wire, "ErrorCode") == 0,
                "V4-Mecha 24906/28594/20078/20172 level-up (official curve + drop rewards), skill-up (item 88), and stunt equip verified");

            // 4B. Mecha DIY (Info, UseModel, ChangePart, PaintPart, PaintZoneMulti, SaveSuit, Preset CRUD, Official Preset 9001, SwitchDriver, SyncReward)
            var mDiy = Call(rt, s, 19088, new JsonObject());
            var mUse = Call(rt, s, 22049, new JsonObject { ["ModelId"] = V4MechaMotorService.DefaultMechaModelId });
            var mPart = Call(rt, s, 22027, new JsonObject { ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["PartTypeId"] = 1, ["PartId"] = 90710001 });
            var mPaint = Call(rt, s, 22944, new JsonObject
            {
                ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["PartId"] = 90710001,
                ["Paints"] = new JsonArray { new JsonObject { ["PartId"] = 90710001, ["Dye"] = new JsonObject { ["ZoneColors"] = new JsonArray { 90720001, 90720002, 90720003, 90720004 } } } },
            });
            var mZone = Call(rt, s, 20582, new JsonObject
            {
                ["ModelId"] = V4MechaMotorService.DefaultMechaModelId, ["ZoneId"] = 0,
                ["Paints"] = new JsonArray { new JsonObject { ["PartId"] = 90710001, ["ColorId"] = 90720005 } },
            });
            var mPrCr = Call(rt, s, 25693, new JsonObject { ["PresetPlan"] = new JsonObject { ["Name"] = "Crimson", ["ModelId"] = V4MechaMotorService.DefaultMechaModelId } });
            var mPrEd = Call(rt, s, 25496, new JsonObject { ["PresetPlan"] = new JsonObject { ["Id"] = 1, ["Name"] = "CrimsonV2", ["ModelId"] = V4MechaMotorService.DefaultMechaModelId } });
            var mPrAp = Call(rt, s, 18420, new JsonObject { ["OfficialPresetId"] = 9001, ["PlayerPresetId"] = 0 });
            var mDrvBad = Call(rt, s, 21744, new JsonObject { ["EntityId"] = 1001, ["RoleId"] = 9999 });
            var mDrvOk = Call(rt, s, 21744, new JsonObject { ["EntityId"] = 1001, ["RoleId"] = 1402 });
            var firstSyncTaskId = int.Parse((V4Data.MechaMotor()["mecha"]?["syncTasks"] as JsonObject)!.First().Key);
            var mSync = Call(rt, s, 26648, new JsonObject { ["ActivityId"] = 0, ["TaskIds"] = new JsonArray { firstSyncTaskId } });
            var mSyncDup = Call(rt, s, 26648, new JsonObject { ["ActivityId"] = 0, ["TaskIds"] = new JsonArray { firstSyncTaskId } });
            Check(Num(mDiy.Wire, "ErrorCode") == 0 && Num(mUse.Wire, "ErrorCode") == 0 && Num(mPart.Wire, "ErrorCode") == 0
                && Num(mPaint.Wire, "ErrorCode") == 0 && Num(mZone.Wire, "ErrorCode") == 0
                && Num(mPrCr.Wire, "ErrorCode") == 0 && Num(mPrEd.Wire, "ErrorCode") == 0 && Num(mPrAp.Wire, "ErrorCode") == 0
                && Num(mDrvBad.Wire, "ErrorCode") == V4Data.ErrMechaInvalidDriverId
                && Num(mDrvOk.Wire, "ErrorCode") == 0 && mDrvOk.Pushes.Any(x => x.Id == 22800)
                && Num(mSync.Wire, "ErrorCode") == 0 && Num(mSyncDup.Wire, "ErrorCode") == V4Data.ErrItemUseFail,
                "V4-Mecha DIY (parts/paint/presets/official 9001), SwitchDriver (21744+22800), and SyncReward idempotency verified");

            // 4C. Motor (科考摩托) & General Vehicle (通用载具)
            SetBagCount(p, 61, 5); // official MotorExpItemId=61
            rt.Store.Save(p);
            var mtInfo = Call(rt, s, 25016, new JsonObject());
            var mtCr = Call(rt, s, 27261, new JsonObject { ["IsCreate"] = true });
            var mtTech = Call(rt, s, 16662, new JsonObject { ["TechId"] = 101 });
            var mtSw = Call(rt, s, 22573, new JsonObject { ["TreeId"] = 2 });
            var mtRwd = Call(rt, s, 24916, new JsonObject());
            var mtRwdDup = Call(rt, s, 24916, new JsonObject());
            var mtOut = Call(rt, s, 25912, new JsonObject());
            var mtSkBad = Call(rt, s, 27613, new JsonObject { ["SkinId"] = 999999 });
            var mtSkOk = Call(rt, s, 27613, new JsonObject { ["SkinId"] = 3051 });
            var mtPr = Call(rt, s, 19105, new JsonObject { ["Name"] = "Touring", ["Preset"] = new JsonObject { ["SkinEquipped"] = 3051 } });
            var mtSc = Call(rt, s, 19879, new JsonObject { ["SceneId"] = 2 });
            var vEnter = Call(rt, s, 21443, new JsonObject { ["EntityId"] = 5001, ["SeatId"] = 0, ["IsGetOn"] = true });
            var vPass = Call(rt, s, 21049, new JsonObject { ["SeatId"] = 1, ["RoleId"] = 1402 });
            var vShare = Call(rt, s, 16312, new JsonObject { ["IsEnter"] = true, ["RideMode"] = 1 });
            var vFin = Call(rt, s, 26267, new JsonObject { ["EntityId"] = 5001 });
            Check(Num(mtInfo.Wire, "ErrorCode") == 0 && Num(mtCr.Wire, "ErrorCode") == 0
                && Num(mtTech.Wire, "ErrorCode") == 0 && S.BagCount(p, 61) == 4
                && Num(mtSw.Wire, "ErrorCode") == 0 && Num(mtSw.Wire, "TreeInUse") == 2
                && Num(mtRwd.Wire, "ErrorCode") == 0 && Num(mtRwd.Wire, "MotorRewardedLvMax") == 2 && Num(mtRwdDup.Wire, "ErrorCode") == V4Data.ErrItemUseFail
                && Num(mtOut.Wire, "ErrorCode") == 0 && Num(mtSkBad.Wire, "ErrorCode") == V4Data.ErrItemNotEnough && Num(mtSkOk.Wire, "ErrorCode") == 0
                && Num(mtPr.Wire, "ErrorCode") == 0 && Num(mtSc.Wire, "ErrorCode") == 0 && Num(mtSc.Wire, "SceneInUse") == 2
                && Num(vEnter.Wire, "ErrorCode") == 0 && Num(vPass.Wire, "ErrorCode") == 0 && Num(vShare.Wire, "ErrorCode") == 0 && Num(vFin.Wire, "ErrorCode") == 0,
                "V4-Motor/Vehicle full cycle (tech upgrade/item 61, skins 3051, presets, scene, vehicle enter/passenger/sharing/finish) verified");

            // 4D. Fresh GameRuntime Restart Persistence Check for Mecha + Motor!
            var rtRe = new GameRuntime();
            var sRe = new Session();
            Call(rtRe, sRe, 103, new JsonObject { ["Token"] = rtRe.Tokens.Issue("p4-mech") });
            Call(rtRe, sRe, 105, new JsonObject());
            var reMechaGr = Call(rtRe, sRe, 19955, new JsonObject());
            var reMechaDiy = Call(rtRe, sRe, 19088, new JsonObject());
            var reMotor = Call(rtRe, sRe, 25016, new JsonObject());
            var reMotorOut = Call(rtRe, sRe, 25912, new JsonObject());
            var g0 = (reMechaGr.Wire["Growths"] as JsonArray)?[0] as JsonObject ?? new JsonObject();
            var diy = reMechaDiy.Wire["MechaDiy"] as JsonObject ?? new JsonObject();
            var mtW = reMotor.Wire["Motor"] as JsonObject ?? new JsonObject();
            var mtoW = reMotorOut.Wire["MotorOutlook"] as JsonObject ?? new JsonObject();
            Check(Num(g0, "Level") == 5
                && (diy["PresetPlans"] as JsonArray)?.Count == 1
                && Num(mtW, "MotorLevel") == 2 && Num(mtW, "TreeInUse") == 2 && Num(mtW, "MotorRewardedLvMax") == 2
                && Num(mtoW["MotorOutlookEquipped"] as JsonObject ?? new JsonObject(), "SkinEquipped") == 3051
                && Num(mtoW, "SceneInUse") == 2,
                "V4-Mecha+Motor restart preserves exact Mecha Lv5/presets and Motor Lv2/Tree2/Skin3051/Scene2 identically");
        });

        RunV4DailyLoopTests();
        RunV4Plan3GrowthCraftTests();
    }
}
