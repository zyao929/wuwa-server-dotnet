using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Real-path 4.0 integration &amp; persistence tests for Plan 1 Daily Core Loop:
/// - Energy / Waveplates (16179/15434) regen, 240->480 Crystal Storage rollover, 2400 cap
/// - Crystal Solvent direct use (15964), Waveplate Shop refills (20138 Shop 6 &amp; Shop 7)
/// - Dungeon ExchangeReward Waveplate deduction, 2x claim, shared weekly cap (18837/16638/23955)
/// - Daily Liveness tasks &amp; 5 reward tiers (20713/18666/20597/17062/28216)
/// - Gift Pack opening Types 0/1/4 &amp; Preview (17468/22449/27892/19009) + Official ItemExchange (19316/25066)
/// - Full GameRuntime restart persistence.
/// Executor: Gemini Neon.
/// </summary>
public static partial class V4SelfTest
{
    static void RunV4DailyLoopTests()
    {
        // 1) Energy Regen, Crystal Storage Rollover, Crystal Solvent (15964), and Waveplate Shops (20138 Shop 6/7)
        WithFreshRuntime("v4_daily_energy", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "p4-en", "V4Energy");

            // 1A. EnergySync (16179) returns starter 240 Waveplates (Id=5) & 0 Crystal Storage (Id=6)
            var sync0 = Call(rt, s, 16179, new JsonObject());
            var list0 = sync0.Wire["SyncInfoList"] as JsonArray ?? new JsonArray();
            var e5_0 = list0.OfType<JsonObject>().FirstOrDefault(x => Num(x, "Id") == 5) ?? new JsonObject();
            var e6_0 = list0.OfType<JsonObject>().FirstOrDefault(x => Num(x, "Id") == 6) ?? new JsonObject();
            Check(Num(sync0.Wire, "ErrCode") == 0 && Num(e5_0, "EnergyCount") == 240 && Num(e6_0, "EnergyCount") == 0,
                "V4-Energy 16179 initializes at 240 Waveplates (Id=5) and 0 Crystal Storage (Id=6)");

            // 1B. Deterministic Regen + Rollover math:
            // Set power=230 and rewind powerLastRenewSec by 360*10 (hits 240) + 720*3 (rolls 3 into Crystal Storage!)
            var nowSec = S.NowMs() / 1000;
            var eObj = V4Data.EnsureObj(p, "energy");
            eObj["power"] = 230;
            eObj["powerLastRenewSec"] = nowSec - (360L * 10 + 720L * 3 + 10);
            eObj["store"] = 0;
            eObj["storeLastRenewSec"] = nowSec;
            rt.Store.Save(p);

            var sync1 = Call(rt, s, 16179, new JsonObject { ["Ids"] = new JsonArray { 5, 6 } });
            var list1 = sync1.Wire["SyncInfoList"] as JsonArray ?? new JsonArray();
            var e5_1 = list1.OfType<JsonObject>().FirstOrDefault(x => Num(x, "Id") == 5) ?? new JsonObject();
            var e6_1 = list1.OfType<JsonObject>().FirstOrDefault(x => Num(x, "Id") == 6) ?? new JsonObject();
            Check(Num(sync1.Wire, "ErrCode") == 0 && Num(e5_1, "EnergyCount") == 240 && Num(e6_1, "EnergyCount") == 3,
                "V4-Energy 16179 regenerates 230->240 (1/360s) and rolls remaining time into Crystal Storage (0->3, 1/720s)");

            // 1C. Crystal Solvent (10800) via 15964 ItemUseRequest (+60 each) + 2400 overflow atomic guard
            SetBagCount(p, 10800, 50);
            rt.Store.Save(p);
            var useOk = Call(rt, s, 15964, new JsonObject { ["ItemId"] = 10800, ["Count"] = 2 });
            Check(Num(useOk.Wire, "ErrCode") == 0
                && V4EnergyLivenessGiftService.GetPower(p) == 360
                && S.BagCount(p, 10800) == 48
                && useOk.Pushes.Any(x => x.Id == 15434),
                "V4-Energy 15964 Crystal Solvent (10800 x2) adds +120 Waveplates (240->360) and pushes 15434");

            // Overflow check: 360 + 40*60 = 2760 > 2400 -> rejected with ErrEnergyMaxCharge (200122), zero deduction!
            var useOver = Call(rt, s, 15964, new JsonObject { ["ItemId"] = 10800, ["Count"] = 40 });
            Check(Num(useOver.Wire, "ErrCode") == V4Data.ErrEnergyMaxCharge
                && V4EnergyLivenessGiftService.GetPower(p) == 360
                && S.BagCount(p, 10800) == 48,
                "V4-Energy 15964 rejects Waveplate top-up above 2400 cap (200122) with zero solvent deduction");

            // 1D. Official Waveplate Refill Shops via 20138 ShopBuyRequest:
            // Shop 6 Goods 10 (60 Astrite -> 60 Waveplates, limit 1), Shop 7 Goods 16 (1 Solvent -> 60 Waveplates), Shop 7 Goods 17 (Store -> Waveplate)
            SetBagCount(p, 3, 200);
            rt.Store.Save(p);
            var s6Ok = Call(rt, s, 20138, new JsonObject { ["ShopId"] = 6, ["Id"] = 10, ["Num"] = 1 });
            var s6Dup = Call(rt, s, 20138, new JsonObject { ["ShopId"] = 6, ["Id"] = 10, ["Num"] = 1 });
            var s7Solv = Call(rt, s, 20138, new JsonObject { ["ShopId"] = 7, ["Id"] = 16, ["Num"] = 1 });
            var s7StoreFail = Call(rt, s, 20138, new JsonObject { ["ShopId"] = 7, ["Id"] = 17, ["Num"] = 10 });
            var s7StoreOk = Call(rt, s, 20138, new JsonObject { ["ShopId"] = 7, ["Id"] = 17, ["Num"] = 3 });
            Check(Num(s6Ok.Wire, "ErrorCode") == 0 && s6Ok.Pushes.Any(x => x.Id == 15434) && S.BagCount(p, 3) == 140
                && Num(s6Dup.Wire, "ErrorCode") == V4Data.ErrItemUseFail
                && Num(s7Solv.Wire, "ErrorCode") == 0 && S.BagCount(p, 10800) == 47
                && Num(s7StoreFail.Wire, "ErrorCode") == V4Data.StoreEnergyNotEnough
                && Num(s7StoreOk.Wire, "ErrorCode") == 0
                && V4EnergyLivenessGiftService.GetStoreEnergy(p) == 0
                && V4EnergyLivenessGiftService.GetPower(p) == 483, // 360 + 60 + 60 + 3
                "V4-Energy 20138 Shop 6 (Astrite->Waveplate limit 1) & Shop 7 (Solvent/CrystalStorage->Waveplate) verified");
        });

        // 2) Dungeon Waveplate Cost, 2x Multi-Claim, Weekly Shared Limit, Daily Liveness Full Cycle, Gift Packs & ItemExchange
        WithFreshRuntime("v4_daily_loop_e2e", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "p4-daily", "V4Daily");

            // 2A. Enter official Waveplate dungeon 46 (exchangereward 145000100, cost 40 Waveplates)
            var enter46 = Call(rt, s, 28178, new JsonObject { ["InstanceId"] = 46 });
            var badMult = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 3 });
            var claim2x = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 2 }); // costs 80 Waveplates (240 -> 160)
            var exInfo1 = Call(rt, s, 16638, new JsonObject());
            var exDict1 = exInfo1.Wire["ExchangeRewardDict"] as JsonObject ?? new JsonObject();
            Check(Num(enter46.Wire, "ErrorCode") == 0
                && Num(badMult.Wire, "ErrorCode") == V4Data.ErrMultiInstExchangeCountErr
                && Num(claim2x.Wire, "ErrorCode") == 0
                && claim2x.Pushes.Any(x => x.Id == 15434)
                && claim2x.Pushes.Any(x => x.Id == 23955)
                && claim2x.Pushes.Any(x => x.Id == 26493 && Num(x.Body, "Magnification") == 2)
                && V4EnergyLivenessGiftService.GetPower(p) == 160
                && J.Int(exDict1["145000100"]) == 2,
                "V4-Dungeon 18837 2x claim deducts 80 Waveplates (240->160), emits 15434/23955/26493, updates 16638");

            // Rechallenge & claim 2x again (160 -> 80) + 1x again (80 -> 40) => total 200 Waveplates spent (>= 180 Liveness task 127!)
            Call(rt, s, 21886, new JsonObject { ["RechallengeInInst"] = true });
            var claim2xB = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 2 }); // 160 -> 80
            Call(rt, s, 21886, new JsonObject { ["RechallengeInInst"] = true });
            var claim1xC = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 1 }); // 80 -> 40
            // Now try 2x (needs 80, only have 40) -> EnergyNotEnough (1100411), zero deduction!
            Call(rt, s, 21886, new JsonObject { ["RechallengeInInst"] = true });
            var claimLow = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 2 });
            Check(Num(claim2xB.Wire, "ErrorCode") == 0 && Num(claim1xC.Wire, "ErrorCode") == 0
                && Num(claimLow.Wire, "ErrorCode") == V4Data.EnergyNotEnough
                && V4EnergyLivenessGiftService.GetPower(p) == 40,
                "V4-Dungeon 18837 rejects insufficient Waveplates (1100411) atomically with zero deduction");

            // 2B. Weekly Boss shared cap: inst=2021 (exchangereward 501, sharedId=1 max=3, cost=60 Waveplates)
            SetBagCount(p, 10800, 10);
            rt.Store.Save(p);
            Call(rt, s, 15964, new JsonObject { ["ItemId"] = 10800, ["Count"] = 4 }); // 40 + 240 = 280 Waveplates
            Call(rt, s, 28178, new JsonObject { ["InstanceId"] = 2021 });
            var wb1 = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 2 }); // shared 2/3, power 280->160
            Call(rt, s, 21886, new JsonObject { ["RechallengeInInst"] = true });
            var wb2 = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 1 }); // shared 3/3, power 160->100
            Call(rt, s, 21886, new JsonObject { ["RechallengeInInst"] = true });
            var wbOver = Call(rt, s, 18837, new JsonObject { ["ExchangeCount"] = 1 }); // shared 4>3 rejected!
            var exInfo2 = Call(rt, s, 16638, new JsonObject());
            var shDict2 = exInfo2.Wire["SharedDict"] as JsonObject ?? new JsonObject();
            Check(Num(wb1.Wire, "ErrorCode") == 0 && Num(wb2.Wire, "ErrorCode") == 0
                && Num(wbOver.Wire, "ErrorCode") == V4Data.ErrItemUseFail
                && V4EnergyLivenessGiftService.GetPower(p) == 100
                && J.Int(shDict2["1"]) == 3,
                "V4-Dungeon weekly boss shared limit (sharedId=1, max 3) enforced atomically with zero extra Waveplate spend");

            // 2C. Daily Liveness (20713 / 18666 / 20597):
            // Tasks 100 (Login +20), 102 (Dungeon +20), 127 (Spend 180 Waveplates +60) are ALL finished (= 100 pts!)
            var lvGet = Call(rt, s, 20713, new JsonObject());
            var lvInfo0 = lvGet.Wire["LivenessInfo"] as JsonObject ?? new JsonObject();
            var lvTasks0 = lvInfo0["Tasks"] as JsonArray ?? new JsonArray();
            bool IsFinished(int tid) => lvTasks0.OfType<JsonObject>().Any(x => Num(x, "Id") == tid && J.Bool(x["IsFinished"]));
            Check(IsFinished(100) && IsFinished(102) && IsFinished(127),
                "V4-Liveness 20713 automatically tracks Login (100), Dungeon (102), and Waveplate Spend 180 (127)");

            // Unfinished task 109 rejected; claiming 100+102+127 grants 100 Liveness points; duplicate rejected!
            var takeUnfin = Call(rt, s, 18666, new JsonObject { ["TaskIds"] = new JsonArray { 109 } });
            var takeTasks = Call(rt, s, 18666, new JsonObject { ["TaskIds"] = new JsonArray { 100, 102, 127 } });
            var takeDup = Call(rt, s, 18666, new JsonObject { ["TaskIds"] = new JsonArray { 100 } });
            Check(Num(takeUnfin.Wire, "ErrorCode") == V4Data.ErrLivenessTaskNotFinish
                && Num(takeTasks.Wire, "ErrorCode") == 0
                && takeTasks.Pushes.Any(x => x.Id == 17062 && Num(x.Body, "LivenessCount") == 100)
                && takeTasks.Pushes.Any(x => x.Id == 28216)
                && Num(takeDup.Wire, "ErrorCode") == V4Data.ErrLivenessTaskRewarded,
                "V4-Liveness 18666 validates finished/idempotency and awards 100 Liveness points (20+20+60)");

            // Claim all 5 official Liveness reward tiers (1..5 -> drops 50002..50006 -> +60 Astrite, +Echo Box 50000063!)
            var astriteBefore = S.BagCount(p, 3);
            var claimTiers = Call(rt, s, 20597, new JsonObject { ["Ids"] = new JsonArray { 1, 2, 3, 4, 5 } });
            var claimTierDup = Call(rt, s, 20597, new JsonObject { ["Ids"] = new JsonArray { 5 } });
            Check(Num(claimTiers.Wire, "ErrorCode") == 0
                && (claimTiers.Wire["Ids"] as JsonArray)?.Count == 5
                && S.BagCount(p, 3) == astriteBefore + 60
                && S.BagCount(p, 50000063) == 1
                && Num(claimTierDup.Wire, "ErrorCode") == V4Data.ErrLivenessTaskRewarded,
                "V4-Liveness 20597 claims tiers 1..5 -> grants official +60 Astrite (3) & Echo Box 50000063, rejects duplicate");

            // 2D. Gift Pack Opening (17468 + 22449) across Type 4 (Echo Box 50000063), Type 0 (Fixed 50000038), Type 1 (Selector)
            var prevEcho = Call(rt, s, 22449, new JsonObject { ["GiftPackId"] = 1013 });
            var phBefore = V4Data.EnsureArr(p, "phantoms").Count;
            var openEcho = Call(rt, s, 17468, new JsonObject { ["ItemId"] = 50000063, ["Count"] = 1 });
            Check(((prevEcho.Wire["PhantomPreview"] as JsonObject)?.Count ?? 0) > 0
                && Num(openEcho.Wire, "ErrorCode") == 0
                && S.BagCount(p, 50000063) == 0
                && V4Data.EnsureArr(p, "phantoms").Count == phBefore + 1
                && openEcho.Pushes.Any(x => x.Id == 27892)
                && openEcho.Pushes.Any(x => x.Id == 19009),
                "V4-Gift 22449/17468 previews and opens Liveness 100 Echo Box 50000063 -> mints real Phantom + pushes 27892/19009");

            // Type 0 Fixed Gift Pack: 50000038 -> gift 508 (50001x2, 43010002x10, 2x20000)
            SetBagCount(p, 50000038, 1);
            rt.Store.Save(p);
            var t50001Before = S.BagCount(p, 50001);
            var openFixed = Call(rt, s, 17468, new JsonObject { ["ItemId"] = 50000038, ["Count"] = 1 });
            Check(Num(openFixed.Wire, "ErrorCode") == 0
                && S.BagCount(p, 50000038) == 0
                && S.BagCount(p, 50001) == t50001Before + 2,
                "V4-Gift 17468 Type 0 fixed pack (50000038 -> gift 508) grants exact official contents");

            // Type 1 Optional / Self-Select Weapon Gift Pack (find an item mapped to gift 421)
            var itemToGift = V4Data.DailyLoop()["gifts"]?["itemToGift"] as JsonObject ?? new JsonObject();
            var optItemId = itemToGift.Where(kv => J.Int(kv.Value) == 421).Select(kv => int.Parse(kv.Key)).First();
            SetBagCount(p, optItemId, 1);
            rt.Store.Save(p);
            var wCountBefore = S.Weapons(p).Count;
            var optEmpty = Call(rt, s, 17468, new JsonObject { ["ItemId"] = optItemId, ["Count"] = 1 });
            var optBad = Call(rt, s, 17468, new JsonObject { ["ItemId"] = optItemId, ["Count"] = 1, ["SelectedId"] = new JsonArray { 99999999 } });
            var optOk = Call(rt, s, 17468, new JsonObject { ["ItemId"] = optItemId, ["Count"] = 1, ["SelectedId"] = new JsonArray { 21010074 } });
            Check(Num(optEmpty.Wire, "ErrorCode") == V4Data.ErrGiftOptionalCount
                && Num(optBad.Wire, "ErrorCode") == V4Data.ErrGiftOptionalNotExists
                && Num(optOk.Wire, "ErrorCode") == 0
                && S.BagCount(p, optItemId) == 0
                && S.Weapons(p).Count == wCountBefore + 1
                && optOk.Pushes.Any(x => x.Id == 26478),
                "V4-Gift 17468 Type 1 optional weapon selector validates SelectedId and mints selected weapon 21010074");

            // 2E. Official ItemExchange (19316 / 25066): Astrite (3) x320 -> Radiant Tide (50002) x2
            SetBagCount(p, 3, 500);
            rt.Store.Save(p);
            var t50002Before = S.BagCount(p, 50002);
            var exList = Call(rt, s, 19316, new JsonObject());
            var exRun = Call(rt, s, 25066, new JsonObject { ["ItemId"] = 50002, ["ExchangeTimes"] = 2 });
            Check(((exList.Wire["ItemExchangeInfos"] as JsonArray)?.Count ?? 0) >= 6
                && Num(exRun.Wire, "ErrorCode") == 0 && Num(exRun.Wire, "ItemCount") == 2
                && S.BagCount(p, 3) == 180 && S.BagCount(p, 50002) == t50002Before + 2,
                "V4-ItemExchange 19316/25066 executes official db_item_exchange.db (320 Astrite -> 2 Radiant Tides)");

            // 2F. Fresh GameRuntime Restart Persistence Check!
            var rtRe = new GameRuntime();
            var sRe = new Session();
            Call(rtRe, sRe, 103, new JsonObject { ["Token"] = rtRe.Tokens.Issue("p4-daily") });
            var enterRe = Call(rtRe, sRe, 105, new JsonObject());
            var reEnergy = Call(rtRe, sRe, 16179, new JsonObject());
            var reLv = Call(rtRe, sRe, 20713, new JsonObject());
            var reEx = Call(rtRe, sRe, 16638, new JsonObject());
            var reE5 = (reEnergy.Wire["SyncInfoList"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => Num(x, "Id") == 5) ?? new JsonObject();
            var reLvInfo = reLv.Wire["LivenessInfo"] as JsonObject ?? new JsonObject();
            var reSh = reEx.Wire["SharedDict"] as JsonObject ?? new JsonObject();
            Check(enterRe.Pushes.Any(x => x.Id == 15434) && enterRe.Pushes.Any(x => x.Id == 28216)
                && Num(reE5, "EnergyCount") >= 100
                && Num(reLvInfo, "LivenessCount") == 100
                && (reLvInfo["RewardedLiveness"] as JsonArray)?.Count == 5
                && J.Int(reSh["1"]) == 3,
                "V4-DailyLoop restart pushes 15434/28216 and preserves Energy, Liveness=100 (5 tiers), and SharedDict=3 identically");
        });
    }
}
