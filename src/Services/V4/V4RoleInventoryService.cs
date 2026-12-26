using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// 4.0 LIVE Role Growth (Breakthrough, Skill, Resonance Chain, Level-Up Preview, Skins/Favor)
/// and Inventory (Lock, Decompose, Exchange, Gift) handlers aligned with 3.8 + 4.0 ConfigDBs.
/// Executor: Gemini Neon.
/// </summary>
public static class V4RoleInventoryService
{
    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // 19795 PbOverRoleRequest -> 18578 PbOverRoleResponse + 27346 PbRolePropsNotify + 24142/19931 bag pushes.
        // Real 4.0 Role Breakthrough backed by db_role_level.db :: rolebreach consume costs & level caps.
        d.Register(19795, ctx =>
        {
            var roleId = J.Long(ctx.Req["RoleId"]);
            void Fail(int code, int br = 0) =>
                ctx.Respond(new JsonObject { ["Code"] = code, ["RoleId"] = (int)Math.Clamp(roleId, 0, int.MaxValue), ["Breakthrough"] = br });

            if (ctx.OwnPlayer() is null) { Fail(V4Data.NoAccount); return; }
            if (roleId <= 0 || roleId > int.MaxValue) { Fail(V4Data.ErrItemInvalidParams); return; }

            var growth = V4Data.RoleGrowth();
            var gp = V4Data.Gameplay();
            var rolesCfg = growth["roles"] as JsonObject;
            var breachTable = gp["roleBreach"] as JsonObject;
            if (rolesCfg is null || breachTable is null) { Fail(V4Data.ErrRoleConfigNotRight); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var role = S.Role(working, roleId);
                if (role is null) return (false, new BreachResult(V4Data.ErrRoleNotActive, 0, 1, new JsonArray(), new JsonArray()));

                var curLv = J.Int(role["level"], 1);
                var curBr = J.Int(role["breach"], 0);
                if (rolesCfg[roleId.ToString()] is not JsonObject rcfg)
                    return (false, new BreachResult(V4Data.ErrRoleNoConfig, curBr, curLv, new JsonArray(), new JsonArray()));

                var breachId = J.Long(rcfg["breachId"]).ToString();
                if (breachTable[breachId] is not JsonObject brGroup)
                    return (false, new BreachResult(V4Data.ErrRoleConfigNotRight, curBr, curLv, new JsonArray(), new JsonArray()));

                var curTier = brGroup[curBr.ToString()] as JsonObject;
                var nextTier = brGroup[(curBr + 1).ToString()] as JsonObject;
                if (curTier is null || nextTier is null)
                    return (false, new BreachResult(V4Data.ErrRoleLevelMax, curBr, curLv, new JsonArray(), new JsonArray()));

                var reqLv = J.Int(curTier["maxLevel"], 20);
                if (curLv < reqLv)
                    return (false, new BreachResult(V4Data.ErrItemInvalidParams, curBr, curLv, new JsonArray(), new JsonArray()));

                var need = new Dictionary<int, long>();
                if (nextTier["consume"] is JsonArray cons)
                {
                    foreach (var n in cons)
                    {
                        if (n is not JsonArray pair || pair.Count < 2) continue;
                        var iid = J.Int(pair[0]);
                        var cnt = J.Long(pair[1]);
                        if (iid > 0 && cnt > 0) need[iid] = need.GetValueOrDefault(iid) + cnt;
                    }
                }
                foreach (var (iid, cnt) in need)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new BreachResult(V4Data.ErrItemNotEnough, curBr, curLv, new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in need)
                {
                    S.BagSpend(working, iid, cnt);
                    affected.Add(iid);
                }

                var nextBr = curBr + 1;
                role["breach"] = nextBr;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new BreachResult(V4Data.OK, nextBr, curLv, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { Fail(outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), res?.Breach ?? 0); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["RoleId"] = (int)roleId, ["Breakthrough"] = res.Breach });
            ctx.Push(27346, new JsonObject { ["RoleId"] = (int)roleId, ["BaseProp"] = V4Data.ComputeRoleProps(roleId, res.Level, res.Breach), ["AddProp"] = new JsonArray() });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 23782 RoleLevelUpViewRequest -> 25230 RoleLevelUpViewResponse (read-only 4.0 EXP & refund preview).
        d.Register(23782, ctx =>
        {
            var p = ctx.OwnPlayer();
            var roleId = J.Long(ctx.Req["RoleId"]);
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var role = S.Role(p, roleId);
            if (role is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrRoleNotActive }); return; }

            var growth = V4Data.RoleGrowth();
            var expCfg = growth["roleExpItems"] as JsonObject ?? new JsonObject();
            var rolesCfg = growth["roles"] as JsonObject ?? new JsonObject();
            var curves = growth["levelCurves"] as JsonObject ?? new JsonObject();
            var caps = growth["breachCaps"] as JsonObject ?? new JsonObject();
            if (rolesCfg[roleId.ToString()] is not JsonObject rcfg)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrRoleNoConfig }); return; }

            var curLv = Math.Max(1L, J.Long(role["level"], 1));
            var curExp = Math.Max(0L, J.Long(role["exp"]));
            var breach = Math.Max(0L, J.Long(role["breach"]));
            var curve = curves[J.Long(rcfg["levelConsumeId"]).ToString()] as JsonObject ?? new JsonObject();
            var cap = Math.Min(J.Long(rcfg["maxLevel"], 90), J.Long(caps[J.Long(rcfg["breachId"]).ToString()]?[breach.ToString()], 20));

            long rawGain = 0;
            var itemList = new JsonArray();
            if (ctx.Req["ItemList"] is JsonArray raw)
            {
                foreach (var n in raw)
                {
                    if (n is not JsonObject o) continue;
                    var iid = J.Int(o["Key"]);
                    var cnt = J.Long(o["Value"]);
                    var be = J.Long(expCfg[iid.ToString()]?["basicExp"]);
                    if (iid <= 0 || cnt <= 0 || be <= 0) continue;
                    rawGain += cnt * be;
                    itemList.Add(new JsonObject { ["Key"] = iid, ["Value"] = (int)cnt });
                }
            }
            long needToCap = 0;
            for (var lv = curLv + 1; lv <= cap; lv++) needToCap += Math.Max(0L, J.Long(curve[lv.ToString()]));
            needToCap = Math.Max(0L, needToCap - curExp);
            var eff = Math.Min(rawGain, needToCap);
            var over = rawGain - eff;
            var newLv = curLv;
            var newExp = curExp + eff;
            if (eff >= needToCap && needToCap > 0) { newLv = cap; newExp = 0; }
            else
            {
                while (newLv < cap)
                {
                    var req = J.Long(curve[(newLv + 1).ToString()]);
                    if (req <= 0 || newExp < req) break;
                    newExp -= req; newLv++;
                }
            }
            var credits = (eff * J.Long(growth["expConversionCount"], 350) + 999) / 1000;
            var overflowList = new JsonArray();
            long rem = over;
            foreach (var (id, be) in new[] { (43010004, 20000L), (43010003, 8000L), (43010002, 3000L), (43010001, 1000L) })
            {
                var c = rem / be;
                if (c > 0) { overflowList.Add(new JsonObject { ["Key"] = id, ["Value"] = (int)c }); rem -= c * be; }
            }
            ctx.Respond(new JsonObject
            {
                ["Code"] = V4Data.OK,
                ["AddExp"] = (int)eff,
                ["Level"] = (int)newLv,
                ["Exp"] = (int)newExp,
                ["ItemList"] = itemList,
                ["OverflowList"] = overflowList,
                ["CostList"] = credits > 0 ? new JsonArray { new JsonObject { ["Key"] = 2, ["Value"] = (int)credits } } : new JsonArray(),
            });
        });

        // 15231 ResonantChainUnlockRequest -> 28622 ResonantChainUnlockResponse (max 6, atomic).
        d.Register(15231, ctx =>
        {
            var roleId = J.Long(ctx.Req["RoleId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount, ["RoleId"] = (int)roleId }); return; }
            if (roleId <= 0 || roleId > int.MaxValue) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var role = S.Role(working, roleId);
                if (role is null) return (false, new ChainResult(V4Data.ErrRoleNotActive, 0, new JsonArray(), new JsonArray()));
                var cur = J.Int(role["chain"], 0);
                if (cur >= 6) return (false, new ChainResult(V4Data.ErrRoleLevelMax, cur, new JsonArray(), new JsonArray()));
                // Matches 3.8 prototype cost: 100 Afterglow Coral / 50003 per chain step (or 1 role waveband if owned).
                const int costItem = 50003;
                const long costNum = 100;
                if (S.BagCount(working, costItem) < costNum)
                    return (false, new ChainResult(V4Data.ErrItemNotEnough, cur, new JsonArray(), new JsonArray()));
                S.BagSpend(working, costItem, costNum);
                var next = cur + 1;
                role["chain"] = next;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { costItem });
                return (true, new ChainResult(V4Data.OK, next, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["RoleId"] = (int)roleId, ["ResonantChainGroupIndex"] = res?.Chain ?? 0 }); return; }

            ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.OK, ["RoleId"] = (int)roleId, ["ResonantChainGroupIndex"] = res.Chain });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 21741 RoleSkillQuickLevelUpRequest -> 23241 RoleSkillQuickLevelUpResponse (atomic skill upgrade).
        d.Register(21741, ctx =>
        {
            var roleId = J.Long(ctx.Req["RoleId"]);
            var skillId = J.Int(ctx.Req["SkillId"]);
            var targetLv = J.Int(ctx.Req["TargetLevel"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (roleId <= 0 || skillId <= 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrConfSkillNotExist }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var role = S.Role(working, roleId);
                if (role is null) return (false, new SkillResult(V4Data.ErrRoleNotActive, null, new JsonArray(), new JsonArray()));
                var skills = V4Data.EnsureObj(role, "skills");
                var curLv = Math.Max(1, J.Int(skills[skillId.ToString()], 1));
                var dstLv = targetLv > curLv ? Math.Min(10, targetLv) : curLv + 1;
                if (curLv >= 10 || dstLv > 10 || dstLv <= curLv)
                    return (false, new SkillResult(V4Data.ErrRoleLevelMax, null, new JsonArray(), new JsonArray()));

                long goldCost = 0;
                for (var lv = curLv + 1; lv <= dstLv; lv++) goldCost += lv * 1500L;
                if (S.BagCount(working, 2) < goldCost)
                    return (false, new SkillResult(V4Data.ErrItemNotEnough, null, new JsonArray(), new JsonArray()));

                S.BagSpend(working, 2, goldCost);
                skills[skillId.ToString()] = dstLv;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { 2 });
                return (true, new SkillResult(V4Data.OK, V4Data.MakeRoleWire(working, roleId, role), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["RoleInfo"] = res.RoleWire! });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 25314 RoleSkillViewRequest -> 28376 RoleSkillViewResponse
        d.Register(25314, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var role = S.Role(p, J.Long(ctx.Req["RoleId"]));
            if (role is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrRoleNotActive }); return; }
            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["SkillEffectList"] = new JsonArray(), ["PreSkillEffectList"] = new JsonArray(), ["IsConditionFinish"] = true });
        });

        // 15873 RoleFavorListRequest, 19809 RoleSkinRequest, 15511 RoleSkinChangeRequest
        d.Register(15873, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK });
        });
        d.Register(19809, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK });
        });
        d.Register(15511, ctx =>
        {
            var roleId = J.Long(ctx.Req["RoleId"]);
            var skinId = J.Int(ctx.Req["SkinId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var role = S.Role(working, roleId);
                if (role is null) return (false, V4Data.ErrRoleNotActive);
                if (skinId != 0 && S.BagCount(working, skinId) <= 0) return (false, V4Data.ErrItemNotEnough);
                role["skinId"] = skinId;
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : code) });
        });

        // === INVENTORY ALIGNMENT ===

        // 15008 ItemLockRequest -> 21764 ItemLockResponse (locks/unlocks owned weapon or phantom instance).
        d.Register(15008, ctx =>
        {
            var incrId = J.Int(ctx.Req["IncrId"]);
            var oper = J.Int(ctx.Req["Oper"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount }); return; }
            if (incrId <= 0) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemInvalidParams }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.Weapons(working)[incrId.ToString()] is JsonObject w)
                {
                    w["funcValue"] = oper == 0 ? 1 : 0;
                    return (true, V4Data.OK);
                }
                foreach (var n in V4Data.EnsureArr(working, "phantoms"))
                {
                    if (n is JsonObject ph && J.Int(ph["incrId"]) == incrId)
                    {
                        ph["funcValue"] = oper == 0 ? 1 : 0;
                        return (true, V4Data.OK);
                    }
                }
                return (false, V4Data.ErrItemNotEnough);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : code) });
        });

        // 17218 ItemDecomposePreviewRequest -> 16781 ItemDecomposePreviewResponse
        d.Register(17218, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var map = new JsonObject();
            long credits = 0;
            if (ctx.Req["ItemList"] is JsonArray list)
            {
                foreach (var n in list)
                {
                    if (n is not JsonObject o) continue;
                    var iid = J.Int(o["ItemId"]);
                    var cnt = J.Long(o["Count"]);
                    if (iid <= 0 || cnt <= 0 || S.BagCount(p, iid) < cnt)
                    { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemNotEnough, ["ItemMap"] = new JsonObject() }); return; }
                    credits += cnt * 100;
                }
            }
            if (credits > 0) map["2"] = (int)Math.Min(credits, int.MaxValue);
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["ItemMap"] = map });
        });

        // 28360 ItemDecomposeRequest -> 22876 ItemDecomposeResponse (atomic destroy/decompose of owned normal items).
        d.Register(28360, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var rawList = ctx.Req["ItemList"] as JsonArray;
            if (rawList is null || rawList.Count == 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var need = new Dictionary<int, long>();
            foreach (var n in rawList)
            {
                if (n is not JsonObject o) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
                var iid = J.Int(o["ItemId"]);
                var cnt = J.Long(o["Count"]);
                if (iid <= 0 || cnt <= 0 || iid == 2) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
                need[iid] = need.GetValueOrDefault(iid) + cnt;
            }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                foreach (var (iid, cnt) in need)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new BagOpResult(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray()));
                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in need)
                {
                    S.BagSpend(working, iid, cnt);
                    affected.Add(iid);
                }
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new BagOpResult(V4Data.OK, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 19316 ItemExchangeInfoRequest -> 26283 ItemExchangeInfoResponse
        d.Register(19316, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ItemExchangeInfos"] = new JsonArray() }); return; }
            var arr = new JsonArray();
            var rec = V4Data.EnsureObj(p, "exchangeCounts");
            foreach (var (k, v) in V4Data.ExchangeCosts())
            {
                if (!int.TryParse(k, out var iid) || v is not JsonObject o) continue;
                arr.Add(new JsonObject
                {
                    ["ItemId"] = iid,
                    ["TodayTimes"] = J.Int(rec[k]),
                    ["TotalTimes"] = J.Int(rec[k]),
                    ["DailyLimit"] = J.Int(o["dailyLimit"], 99),
                    ["TotalLimit"] = J.Int(o["totalLimit"], 999),
                });
            }
            ctx.Respond(new JsonObject { ["ItemExchangeInfos"] = arr });
        });

        // 25066 ItemExchangeRequest -> 23721 ItemExchangeResponse (disabled unless configured in data/exchange_costs.json, matching 3.8 security policy).
        d.Register(25066, ctx =>
        {
            var itemId = J.Int(ctx.Req["ItemId"]);
            var times = J.Long(ctx.Req["ExchangeTimes"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (itemId <= 0 || times <= 0 || times > 1000) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            if (V4Data.ExchangeCosts()[itemId.ToString()] is not JsonObject costDef)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemUseFail, ["ItemId"] = itemId, ["ItemCount"] = 0 }); return; }

            var costItem = J.Int(costDef["costItem"]);
            var costEach = J.Long(costDef["costCount"]);
            var gainEach = Math.Max(1L, J.Long(costDef["gainCount"], 1));
            if (costItem <= 0 || costEach <= 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemUseFail }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var totalCost = costEach * times;
                var totalGain = gainEach * times;
                if (S.BagCount(working, costItem) < totalCost)
                    return (false, new ExchangeResult(V4Data.ErrItemNotEnough, 0, new JsonArray(), new JsonArray()));
                S.BagSpend(working, costItem, totalCost);
                if (!V4Data.TryAddBagExact(working, itemId, totalGain))
                    return (false, new ExchangeResult(V4Data.ErrPkgCapacityNotEnough, 0, new JsonArray(), new JsonArray()));
                var rec = V4Data.EnsureObj(working, "exchangeCounts");
                rec[itemId.ToString()] = J.Long(rec[itemId.ToString()]) + times;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { costItem, itemId });
                return (true, new ExchangeResult(V4Data.OK, (int)totalGain, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemUseFail), ["ItemId"] = itemId, ["ItemCount"] = 0 }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["ItemId"] = itemId, ["ItemCount"] = res.Gain });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 17468 ItemGiftUseRequest -> 18369 ItemGiftUseResponse (strictly rejects unverified gifts with zero deduction).
        d.Register(17468, ctx =>
        {
            var p = ctx.OwnPlayer();
            var itemId = J.Int(ctx.Req["ItemId"]);
            var count = J.Long(ctx.Req["Count"]);
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["Infos"] = new JsonArray() }); return; }
            if (itemId <= 0 || count <= 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["Infos"] = new JsonArray() }); return; }
            if (S.BagCount(p, itemId) < count) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemNotEnough, ["Infos"] = new JsonArray() }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemUseFail, ["Infos"] = new JsonArray() });
        });
    }

    sealed record BreachResult(int Code, int Breach, int Level, JsonArray Updated, JsonArray Removed);
    sealed record ChainResult(int Code, int Chain, JsonArray Updated, JsonArray Removed);
    sealed record SkillResult(int Code, JsonObject? RoleWire, JsonArray Updated, JsonArray Removed);
    sealed record BagOpResult(int Code, JsonArray Updated, JsonArray Removed);
    sealed record ExchangeResult(int Code, int Gain, JsonArray Updated, JsonArray Removed);
}
