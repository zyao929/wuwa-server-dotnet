using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Official 4.0 LIVE Crafting Systems backed strictly by verified PC 4.0 ConfigDBs:
/// - Synthesis &amp; MaterialReplace (db_compose.db: 187 formulas, 5 proficiency levels, 152 replaceable materials, exchangeparam)
/// - Weapon Forge (db_forge.db: 16 craftable weapon blueprints)
/// - Cooking &amp; Food Processing (db_cook.db: 111 recipes, 5 proficiency levels, 5 processed foods, 57 character specialties)
/// Zero fabricated costs or outputs.
/// Executor: Gemini Neon.
/// </summary>
public static class V4CraftService
{
    static JsonObject SynthCfg() => V4Data.Craft()["synthesis"] as JsonObject ?? new JsonObject();
    static JsonObject ForgeCfg() => V4Data.Craft()["forge"] as JsonObject ?? new JsonObject();
    static JsonObject CookCfg() => V4Data.Craft()["cook"] as JsonObject ?? new JsonObject();

    static List<(int ItemId, long Count)> ReadConsume(JsonObject formula, long mult = 1)
    {
        var list = new List<(int, long)>();
        if (formula["consume"] is not JsonArray arr) return list;
        foreach (var pair in arr.OfType<JsonArray>())
        {
            if (pair.Count < 2) continue;
            var iid = J.Int(pair[0]);
            var cnt = J.Long(pair[1]) * mult;
            if (iid > 0 && cnt > 0) list.Add((iid, cnt));
        }
        return list;
    }

    static int ComputeLevelFromProficiency(JsonArray levels, int totalProf)
    {
        var lv = 1;
        foreach (var o in levels.OfType<JsonObject>())
        {
            var id = J.Int(o["id"], 1);
            var req = J.Int(o["completeness"], 0);
            if (totalProf >= req && id > lv) lv = id;
        }
        return lv;
    }

    static bool IsFormulaUnlocked(JsonObject unlockedMap, JsonObject formula)
    {
        var fid = J.Int(formula["id"]).ToString();
        if (J.Bool(unlockedMap[fid])) return true;
        return J.Bool(formula["unlock"]);
    }

    static JsonObject BuildOneSynthInfo(int fid, JsonObject state) => new()
    {
        ["Id"] = fid,
        ["Count"] = J.Int(state["count"]),
        ["LastRoleId"] = J.Int(state["lastRoleId"]),
        ["LimitCount"] = J.Int(state["limitCount"]),
        ["LimitSynthesisCount"] = J.Int(state["limitCount"]),
        ["LimitBeginTime"] = 0L,
        ["LimitEndTime"] = 0L,
    };

    static JsonObject BuildOneForgeInfo(int fid, JsonObject state) => new()
    {
        ["Id"] = fid,
        ["LastRoleId"] = J.Int(state["lastRoleId"]),
        ["LimitCount"] = 0,
        ["LimitForgeCount"] = 0,
        ["LimitBeginTime"] = 0L,
        ["LimitEndTime"] = 0L,
    };

    static JsonObject BuildOneFoodInfo(int fid, JsonObject state) => new()
    {
        ["Id"] = fid,
        ["CookCount"] = J.Int(state["count"]),
        ["LastRoleId"] = J.Int(state["lastRoleId"]),
        ["LimitCount"] = 0,
        ["LimitCookCount"] = 0,
        ["LimitBeginTime"] = 0L,
        ["LimitEndTime"] = 0L,
    };

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // ==================== SYNTHESIS (db_compose.db) ====================

        // 21698 SynthesisInfoRequest -> 27603 SynthesisInfoResponse
        d.Register(21698, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var sc = SynthCfg();
            var formulas = sc["formulas"] as JsonObject ?? new JsonObject();
            var levels = sc["levels"] as JsonArray ?? new JsonArray();

            var st = V4Data.EnsureObj(p, "synthesis");
            var unlocked = V4Data.EnsureObj(st, "unlocked");
            var rec = V4Data.EnsureObj(st, "records");
            var totalProf = J.Int(st["proficiency"]);
            var curLv = ComputeLevelFromProficiency(levels, totalProf);

            var infoList = new JsonArray();
            var configs = new JsonArray();
            foreach (var (k, v) in formulas)
            {
                if (!int.TryParse(k, out var fid) || v is not JsonObject f) continue;
                configs.Add(new JsonObject { ["Id"] = fid, ["LimitBeginTime"] = 0L, ["LimitEndTime"] = 0L });
                if (!IsFormulaUnlocked(unlocked, f)) continue;
                infoList.Add(BuildOneSynthInfo(fid, rec[k] as JsonObject ?? new JsonObject()));
            }
            ctx.Respond(new JsonObject
            {
                ["Code"] = V4Data.OK,
                ["SynthesisInfoList"] = infoList,
                ["LevelInfo"] = new JsonObject { ["Level"] = curLv, ["TotalProficiency"] = totalProf },
                ["LimitRefreshTime"] = 0L,
                ["SynthesisConfigs"] = configs,
            });
        });

        // 20649 SynthesisFormulaUnlockRequest -> 29383 SynthesisFormulaUnlockResponse + 29315 SynthesisInfoUpdateNotify
        d.Register(20649, ctx =>
        {
            var fid = J.Int(ctx.Req["Id"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["Id"] = fid }); return; }
            var formulas = SynthCfg()["formulas"] as JsonObject ?? new JsonObject();
            if (formulas[fid.ToString()] is not JsonObject f)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisConfigNotFound, ["Id"] = fid }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var st = V4Data.EnsureObj(working, "synthesis");
                var unlocked = V4Data.EnsureObj(st, "unlocked");
                if (IsFormulaUnlocked(unlocked, f))
                    return (false, new UnlockRes(V4Data.ErrSynthesisUnlocked, new JsonArray(), new JsonArray()));
                var formulaItemId = J.Int(f["formulaItemId"]);
                if (formulaItemId <= 0)
                    return (false, new UnlockRes(V4Data.ErrSynthesisCannotUnlock, new JsonArray(), new JsonArray()));
                if (S.BagCount(working, formulaItemId) < 1)
                    return (false, new UnlockRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray()));
                S.BagSpend(working, formulaItemId, 1);
                unlocked[fid.ToString()] = true;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { formulaItemId });
                return (true, new UnlockRes(V4Data.OK, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrSynthesisCannotUnlock), ["Id"] = fid }); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["Id"] = fid });
            ctx.Push(29315, new JsonObject { ["SynthesisInfoList"] = new JsonArray { BuildOneSynthInfo(fid, new JsonObject()) }, ["HideSynthesisIdList"] = new JsonArray() });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 19177 SynthesisItemRequest -> 15578 SynthesisItemResponse + 29315 + 18762 + bag pushes
        d.Register(19177, ctx =>
        {
            var fid = J.Int(ctx.Req["Id"]);
            var roleId = J.Int(ctx.Req["RoleId"]);
            var count = J.Int(ctx.Req["Count"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["Id"] = fid }); return; }
            if (fid <= 0 || count <= 0 || count > 999)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisCountLimit, ["Id"] = fid }); return; }

            var sc = SynthCfg();
            var formulas = sc["formulas"] as JsonObject ?? new JsonObject();
            var levels = sc["levels"] as JsonArray ?? new JsonArray();
            if (formulas[fid.ToString()] is not JsonObject f)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisConfigNotFound, ["Id"] = fid }); return; }

            var outItemId = J.Int(f["itemId"]);
            var consume = ReadConsume(f, count);
            if (outItemId <= 0 || consume.Count == 0)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisConfigNotFound, ["Id"] = fid }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var st = V4Data.EnsureObj(working, "synthesis");
                var unlocked = V4Data.EnsureObj(st, "unlocked");
                if (!IsFormulaUnlocked(unlocked, f))
                    return (false, new SynthRes(V4Data.ErrSynthesisLocked, new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));

                var rec = V4Data.EnsureObj(st, "records");
                var r = V4Data.EnsureObj(rec, fid.ToString());
                var permLim = J.Int(f["permanentLimit"]);
                var limCnt = J.Int(f["limitCount"]);
                var usedLim = J.Int(r["limitCount"]);
                if (permLim > 0 && usedLim + count > permLim)
                    return (false, new SynthRes(V4Data.ErrSynthesisLimitCount, new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));
                if (limCnt > 0 && usedLim + count > limCnt)
                    return (false, new SynthRes(V4Data.ErrSynthesisLimitCount, new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));

                foreach (var (cid, ccnt) in consume)
                    if (S.BagCount(working, cid) < ccnt)
                        return (false, new SynthRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int> { outItemId };
                foreach (var (cid, ccnt) in consume) { S.BagSpend(working, cid, ccnt); affected.Add(cid); }
                if (!V4Data.TryAddBagExact(working, outItemId, count))
                    return (false, new SynthRes(V4Data.ErrPkgCapacityNotEnough, new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));

                var prevCnt = J.Int(r["count"]);
                var nextCnt = prevCnt + count;
                r["count"] = nextCnt;
                r["limitCount"] = usedLim + count;
                if (roleId > 0) r["lastRoleId"] = roleId;

                var profEach = J.Int(f["proficiency"]);
                var maxProfCnt = J.Int(f["maxProficiencyCount"]);
                var gainProfCnt = maxProfCnt > 0 ? Math.Max(0, Math.Min(nextCnt, maxProfCnt) - Math.Min(prevCnt, maxProfCnt)) : 0;
                var totalProf = J.Int(st["proficiency"]) + gainProfCnt * profEach;
                st["proficiency"] = totalProf;
                var curLv = ComputeLevelFromProficiency(levels, totalProf);
                st["level"] = curLv;

                var itemsWire = new JsonArray { new JsonObject { ["ItemId"] = outItemId, ["ItemNum"] = count } };
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new SynthRes(
                    V4Data.OK,
                    itemsWire,
                    BuildOneSynthInfo(fid, r),
                    new JsonObject { ["Level"] = curLv, ["TotalProficiency"] = totalProf },
                    upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrSynthesisConfigNotFound), ["Id"] = fid, ["RoleId"] = roleId }); return; }

            ctx.Respond(new JsonObject
            {
                ["Code"] = V4Data.OK,
                ["Id"] = fid,
                ["RoleId"] = roleId,
                ["ItemInfos"] = res.ItemsWire,
                ["ExtraItemInfos"] = new JsonArray(),
                ["ActiveSkillType"] = 0,
            });
            ctx.Push(29315, new JsonObject { ["SynthesisInfoList"] = new JsonArray { res.InfoWire }, ["HideSynthesisIdList"] = new JsonArray() });
            ctx.Push(18762, new JsonObject { ["LevelInfo"] = res.LevelWire });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 26306 BatchSynthesisItemRequest -> 24787 BatchSynthesisItemResponse
        d.Register(26306, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["Items"] = new JsonObject() }); return; }
            var batch = ctx.Req["BatchItems"] as JsonArray;
            if (batch is null || batch.Count == 0)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisBatchItemCntNotMatch, ["Items"] = new JsonObject() }); return; }

            var formulas = SynthCfg()["formulas"] as JsonObject ?? new JsonObject();
            var plan = new List<(int Fid, int Count, int OutItem, List<(int Id, long Cnt)> Consume)>();
            var seenFids = new HashSet<int>();
            foreach (var b in batch.OfType<JsonObject>())
            {
                var fid = J.Int(b["Id"]);
                var cnt = J.Int(b["Count"]);
                if (fid <= 0 || cnt <= 0 || cnt > 999)
                { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisCountLimit, ["Items"] = new JsonObject() }); return; }
                if (!seenFids.Add(fid))
                { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisBatchItemReapeat, ["Items"] = new JsonObject() }); return; }
                if (formulas[fid.ToString()] is not JsonObject f)
                { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisConfigNotFound, ["Items"] = new JsonObject() }); return; }
                var outId = J.Int(f["itemId"]);
                var cons = ReadConsume(f, cnt);
                if (outId <= 0 || cons.Count == 0)
                { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrSynthesisBatchItemNotSupport, ["Items"] = new JsonObject() }); return; }
                plan.Add((fid, cnt, outId, cons));
            }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var st = V4Data.EnsureObj(working, "synthesis");
                var unlocked = V4Data.EnsureObj(st, "unlocked");
                var affected = new SortedSet<int>();
                var gainedMap = new Dictionary<int, long>();

                foreach (var (fid, cnt, outId, cons) in plan)
                {
                    var f = (JsonObject)formulas[fid.ToString()]!;
                    if (!IsFormulaUnlocked(unlocked, f))
                        return (false, new BatchSynthRes(V4Data.ErrSynthesisLocked, new JsonObject(), new JsonArray(), new JsonArray()));
                    foreach (var (cid, ccnt) in cons)
                        if (S.BagCount(working, cid) < ccnt)
                            return (false, new BatchSynthRes(V4Data.ErrItemNotEnough, new JsonObject(), new JsonArray(), new JsonArray()));
                    foreach (var (cid, ccnt) in cons) { S.BagSpend(working, cid, ccnt); affected.Add(cid); }
                    if (!V4Data.TryAddBagExact(working, outId, cnt))
                        return (false, new BatchSynthRes(V4Data.ErrPkgCapacityNotEnough, new JsonObject(), new JsonArray(), new JsonArray()));
                    affected.Add(outId);
                    gainedMap[outId] = gainedMap.GetValueOrDefault(outId) + cnt;
                }

                var itemsMap = new JsonObject();
                foreach (var (iid, g) in gainedMap) itemsMap[iid.ToString()] = (int)Math.Min(g, int.MaxValue);
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new BatchSynthRes(V4Data.OK, itemsMap, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrSynthesisConfigNotFound), ["Items"] = new JsonObject() }); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["Items"] = res.ItemsMap });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 20103 SynthesisLevelRewardRequest -> 16846 SynthesisLevelRewardResponse (idempotent claim of official 91001..91004).
        d.Register(20103, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var levels = SynthCfg()["levels"] as JsonArray ?? new JsonArray();

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var st = V4Data.EnsureObj(working, "synthesis");
                var totalProf = J.Int(st["proficiency"]);
                var curLv = ComputeLevelFromProficiency(levels, totalProf);
                var claimed = V4Data.EnsureArr(st, "claimedLevels");
                var claimedSet = claimed.Select(x => J.Int(x)).ToHashSet();

                var affected = new SortedSet<int>();
                var any = false;
                foreach (var lvCfg in levels.OfType<JsonObject>())
                {
                    var lid = J.Int(lvCfg["id"]);
                    var dropId = J.Int(lvCfg["dropId"]);
                    if (lid <= curLv && dropId > 0 && !claimedSet.Contains(lid))
                    {
                        V4Data.GrantDropPackage(working, dropId, affected);
                        claimed.Add(lid);
                        claimedSet.Add(lid);
                        any = true;
                    }
                }
                if (!any)
                    return (false, new SynthLvRewardRes(V4Data.ErrSynthesisLevelLimit, new JsonObject { ["Level"] = curLv, ["TotalProficiency"] = totalProf }, new JsonArray(), new JsonArray()));
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new SynthLvRewardRes(V4Data.OK, new JsonObject { ["Level"] = curLv, ["TotalProficiency"] = totalProf }, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrSynthesisLevelLimit), ["LevelInfo"] = res?.LevelWire ?? new JsonObject() }); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["LevelInfo"] = res.LevelWire });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // ==================== MATERIAL REPLACE (db_compose.db :: materialreplace + exchangeparam) ====================

        static (int Code, int Gain) ValidateReplace(int consumeId, int consumeNum, int targetId)
        {
            var sc = SynthCfg();
            var mr = sc["materialReplace"] as JsonObject ?? new JsonObject();
            var ep = sc["exchangeParams"] as JsonObject ?? new JsonObject();
            if (mr[consumeId.ToString()] is not JsonObject cDef) return (V4Data.MaterialReplaceNoConsumeConfig, 0);
            if (mr[targetId.ToString()] is not JsonObject tDef) return (V4Data.MaterialReplaceNoTargetConfig, 0);
            if (consumeId == targetId || J.Int(cDef["groupId"]) != J.Int(tDef["groupId"]))
                return (V4Data.MaterialReplaceNoSameGroup, 0);

            var paramId = J.Int(cDef["exchangeParamId"], 1);
            if (ep[paramId.ToString()] is not JsonObject pCfg)
                return (V4Data.MaterialReplaceNoExchangeParamConfig, 0);
            if (J.Bool(pCfg["isSingleDirection"]))
            {
                var fixedTarget = J.Int(pCfg["targetItemId"]);
                if (fixedTarget > 0 && targetId != fixedTarget)
                    return (V4Data.MaterialReplaceTargetMismatch, 0);
            }
            var ratio = Math.Max(1, J.Int(pCfg["consumeRatio"], 2));
            if (consumeNum <= 0 || consumeNum % ratio != 0)
                return (V4Data.MaterialReplaceErrConsumeNum, 0);
            return (V4Data.OK, consumeNum / ratio);
        }

        // 25946 MaterialReplaceRequest -> 19580 MaterialReplaceResponse
        d.Register(25946, ctx =>
        {
            var consumeId = J.Int(ctx.Req["ConsumeItemId"]);
            var consumeNum = J.Int(ctx.Req["ConsumeItemNum"]);
            var targetId = J.Int(ctx.Req["TargetReplaceItemId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }

            var (vCode, gain) = ValidateReplace(consumeId, consumeNum, targetId);
            if (vCode != V4Data.OK) { ctx.Respond(new JsonObject { ["Code"] = vCode }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.BagCount(working, consumeId) < consumeNum)
                    return (false, new UnlockRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray()));
                S.BagSpend(working, consumeId, consumeNum);
                if (!V4Data.TryAddBagExact(working, targetId, gain))
                    return (false, new UnlockRes(V4Data.ErrPkgCapacityNotEnough, new JsonArray(), new JsonArray()));
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { consumeId, targetId });
                return (true, new UnlockRes(V4Data.OK, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.MaterialReplaceErrConsumeNum) }); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 20436 BatchMaterialReplaceRequest -> 25369 BatchMaterialReplaceResponse
        d.Register(20436, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var items = ctx.Req["ReplaceItems"] as JsonArray;
            if (items is null || items.Count == 0)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.MaterialReplaceErrConsumeNum }); return; }

            var steps = new List<(int ConsumeId, int ConsumeNum, int TargetId, int Gain)>();
            foreach (var ri in items.OfType<JsonObject>())
            {
                var targetId = J.Int(ri["TargetReplaceItemId"]);
                if (ri["ConsumeItems"] is not JsonObject cmap || cmap.Count == 0)
                { ctx.Respond(new JsonObject { ["Code"] = V4Data.MaterialReplaceErrConsumeNum }); return; }
                foreach (var (ck, cv) in cmap)
                {
                    if (!int.TryParse(ck, out var cid)) { ctx.Respond(new JsonObject { ["Code"] = V4Data.MaterialReplaceNoConsumeConfig }); return; }
                    var cnum = J.Int(cv);
                    var (vc, gain) = ValidateReplace(cid, cnum, targetId);
                    if (vc != V4Data.OK) { ctx.Respond(new JsonObject { ["Code"] = vc }); return; }
                    steps.Add((cid, cnum, targetId, gain));
                }
            }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var need = new Dictionary<int, long>();
                foreach (var s in steps) need[s.ConsumeId] = need.GetValueOrDefault(s.ConsumeId) + s.ConsumeNum;
                foreach (var (cid, cnum) in need)
                    if (S.BagCount(working, cid) < cnum)
                        return (false, new UnlockRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (cid, cnum) in need) { S.BagSpend(working, cid, cnum); affected.Add(cid); }
                foreach (var s in steps)
                {
                    if (!V4Data.TryAddBagExact(working, s.TargetId, s.Gain))
                        return (false, new UnlockRes(V4Data.ErrPkgCapacityNotEnough, new JsonArray(), new JsonArray()));
                    affected.Add(s.TargetId);
                }
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new UnlockRes(V4Data.OK, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.MaterialReplaceErrConsumeNum) }); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // ==================== FORGE (db_forge.db) ====================

        // 24509 ForgeInfoRequest -> 16936 ForgeInfoResponse
        d.Register(24509, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var formulas = ForgeCfg()["formulas"] as JsonObject ?? new JsonObject();
            var st = V4Data.EnsureObj(p, "forge");
            var unlocked = V4Data.EnsureObj(st, "unlocked");
            var rec = V4Data.EnsureObj(st, "records");

            var infos = new JsonArray();
            var configs = new JsonArray();
            foreach (var (k, v) in formulas)
            {
                if (!int.TryParse(k, out var fid) || v is not JsonObject f) continue;
                configs.Add(new JsonObject { ["Id"] = fid, ["LimitBeginTime"] = 0L, ["LimitEndTime"] = 0L });
                if (!IsFormulaUnlocked(unlocked, f)) continue;
                infos.Add(BuildOneForgeInfo(fid, rec[k] as JsonObject ?? new JsonObject()));
            }
            ctx.Respond(new JsonObject
            {
                ["Code"] = V4Data.OK,
                ["ForgeInfoList"] = infos,
                ["ForgeConfigs"] = configs,
                ["LimitRefreshTime"] = 0L,
            });
        });

        // 27010 ForgeFormulaUnlockRequest -> 25426 ForgeFormulaUnlockResponse + 28473
        d.Register(27010, ctx =>
        {
            var fid = J.Int(ctx.Req["Id"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["Id"] = fid }); return; }
            var formulas = ForgeCfg()["formulas"] as JsonObject ?? new JsonObject();
            if (formulas[fid.ToString()] is not JsonObject f)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrForgeConfigNotFound, ["Id"] = fid }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var st = V4Data.EnsureObj(working, "forge");
                var unlocked = V4Data.EnsureObj(st, "unlocked");
                if (IsFormulaUnlocked(unlocked, f))
                    return (false, new UnlockRes(V4Data.ErrForgeUnlocked, new JsonArray(), new JsonArray()));
                var formulaItemId = J.Int(f["formulaItemId"]);
                if (formulaItemId <= 0 || S.BagCount(working, formulaItemId) < 1)
                    return (false, new UnlockRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray()));
                S.BagSpend(working, formulaItemId, 1);
                unlocked[fid.ToString()] = true;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { formulaItemId });
                return (true, new UnlockRes(V4Data.OK, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrForgeConfigNotFound), ["Id"] = fid }); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["Id"] = fid });
            ctx.Push(28473, new JsonObject { ["ForgeInfoList"] = new JsonArray { BuildOneForgeInfo(fid, new JsonObject()) } });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 29192 ForgeItemRequest -> 28144 ForgeItemResponse + 28473 + 26478 (mints real Weapon instances for weapon blueprints).
        d.Register(29192, ctx =>
        {
            var fid = J.Int(ctx.Req["Id"]);
            var roleId = J.Int(ctx.Req["RoleId"]);
            var count = J.Int(ctx.Req["Count"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["Id"] = fid }); return; }
            if (fid <= 0 || count <= 0 || count > 99)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrForgeCountLimit, ["Id"] = fid }); return; }

            var formulas = ForgeCfg()["formulas"] as JsonObject ?? new JsonObject();
            if (formulas[fid.ToString()] is not JsonObject f)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrForgeConfigNotFound, ["Id"] = fid }); return; }

            var outItemId = J.Int(f["itemId"]);
            var consume = ReadConsume(f, count);
            if (outItemId <= 0 || consume.Count == 0)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrForgeConfigNotFound, ["Id"] = fid }); return; }

            var weaponConfs = V4Data.Gameplay()["weapons"] as JsonObject ?? new JsonObject();
            var isWeapon = weaponConfs.ContainsKey(outItemId.ToString());

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var st = V4Data.EnsureObj(working, "forge");
                var unlocked = V4Data.EnsureObj(st, "unlocked");
                if (!IsFormulaUnlocked(unlocked, f))
                    return (false, new ForgeRes(V4Data.ErrForgeLocked, new JsonArray(), new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));

                foreach (var (cid, ccnt) in consume)
                    if (S.BagCount(working, cid) < ccnt)
                        return (false, new ForgeRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (cid, ccnt) in consume) { S.BagSpend(working, cid, ccnt); affected.Add(cid); }

                var addedWeapons = new JsonArray();
                if (isWeapon)
                {
                    var weapons = S.Weapons(working);
                    for (var i = 0; i < count; i++)
                    {
                        var incr = S.NewWeaponIncrId(working);
                        var w = new JsonObject { ["incrId"] = incr, ["weaponId"] = outItemId, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1, ["funcValue"] = 0 };
                        weapons[incr.ToString()] = w;
                        addedWeapons.Add(V4Data.MakeWeaponWire(w));
                    }
                }
                else
                {
                    if (!V4Data.TryAddBagExact(working, outItemId, count))
                        return (false, new ForgeRes(V4Data.ErrPkgCapacityNotEnough, new JsonArray(), new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));
                    affected.Add(outItemId);
                }

                var rec = V4Data.EnsureObj(st, "records");
                var r = V4Data.EnsureObj(rec, fid.ToString());
                if (roleId > 0) r["lastRoleId"] = roleId;

                var itemsWire = new JsonArray { new JsonObject { ["ItemId"] = outItemId, ["ItemNum"] = count } };
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new ForgeRes(V4Data.OK, itemsWire, BuildOneForgeInfo(fid, r), addedWeapons, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrForgeConfigNotFound), ["Id"] = fid, ["RoleId"] = roleId }); return; }

            ctx.Respond(new JsonObject
            {
                ["Code"] = V4Data.OK,
                ["Id"] = fid,
                ["RoleId"] = roleId,
                ["ItemInfos"] = res.ItemsWire,
                ["ExtraItemInfos"] = new JsonArray(),
                ["ActiveSkillType"] = 0,
            });
            ctx.Push(28473, new JsonObject { ["ForgeInfoList"] = new JsonArray { res.InfoWire } });
            if (res.AddedWeapons.Count > 0)
                ctx.Push(26478, new JsonObject { ["AddFromRole"] = false, ["WeaponItemList"] = res.AddedWeapons, ["Reason"] = 1 });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // ==================== COOK (db_cook.db) ====================

        // 20107 CookingDataRequest -> 29974 CookingDataResponse
        d.Register(20107, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var cc = CookCfg();
            var formulas = cc["formulas"] as JsonObject ?? new JsonObject();
            var processed = cc["processed"] as JsonObject ?? new JsonObject();
            var levels = cc["levels"] as JsonArray ?? new JsonArray();

            var st = V4Data.EnsureObj(p, "cook");
            var unlocked = V4Data.EnsureObj(st, "unlocked");
            var rec = V4Data.EnsureObj(st, "records");
            var totalProf = J.Int(st["proficiency"]);
            var curLv = ComputeLevelFromProficiency(levels, totalProf);

            var foodInfos = new JsonArray();
            var configs = new JsonArray();
            foreach (var (k, v) in formulas)
            {
                if (!int.TryParse(k, out var fid) || v is not JsonObject f) continue;
                configs.Add(new JsonObject { ["Id"] = fid, ["LimitBeginTime"] = 0L, ["LimitEndTime"] = 0L });
                if (!IsFormulaUnlocked(unlocked, f)) continue;
                foodInfos.Add(BuildOneFoodInfo(fid, rec[k] as JsonObject ?? new JsonObject()));
            }
            var procInfos = new JsonArray();
            foreach (var (k, v) in processed)
            {
                if (!int.TryParse(k, out var pid) || v is not JsonObject pf) continue;
                procInfos.Add(new JsonObject
                {
                    ["Id"] = pid,
                    ["LockState"] = !IsFormulaUnlocked(unlocked, pf),
                    ["Interations"] = new JsonArray(),
                    ["UnlockParams"] = new JsonArray(),
                });
            }

            ctx.Respond(new JsonObject
            {
                ["Code"] = V4Data.OK,
                ["FoodFormulaInfos"] = foodInfos,
                ["ProcessedFoodFormulaInfos"] = procInfos,
                ["FormulaConfigs"] = configs,
                ["CookingInfo"] = new JsonObject { ["CookingLevel"] = curLv, ["TotalProficiencys"] = totalProf },
                ["LimitRefreshTime"] = 0L,
            });
        });

        // 23335 CookFormulaRequest -> 26821 CookFormulaResponse + 16449 CookingFormulaUpdateNotify (unlocks recipe via FormulaItemId).
        d.Register(23335, ctx =>
        {
            var fid = J.Int(ctx.Req["CookFormulaId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["CookFormulaId"] = fid }); return; }
            var formulas = CookCfg()["formulas"] as JsonObject ?? new JsonObject();
            if (formulas[fid.ToString()] is not JsonObject f)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrCookingFormulaNotFound, ["CookFormulaId"] = fid }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var st = V4Data.EnsureObj(working, "cook");
                var unlocked = V4Data.EnsureObj(st, "unlocked");
                if (IsFormulaUnlocked(unlocked, f))
                    return (false, new UnlockRes(V4Data.ErrCookFormulaUnlocked, new JsonArray(), new JsonArray()));
                var formulaItemId = J.Int(f["formulaItemId"]);
                if (formulaItemId <= 0 || S.BagCount(working, formulaItemId) < 1)
                    return (false, new UnlockRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray()));
                S.BagSpend(working, formulaItemId, 1);
                unlocked[fid.ToString()] = true;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { formulaItemId });
                return (true, new UnlockRes(V4Data.OK, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrCookingFormulaNotFound), ["CookFormulaId"] = fid }); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["CookFormulaId"] = fid });
            ctx.Push(16449, new JsonObject { ["FoodFormulaInfos"] = new JsonArray { BuildOneFoodInfo(fid, new JsonObject()) }, ["ProcessedFoodFormulaInfos"] = new JsonArray() });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 24427 CookFoodRequest -> 21982 CookFoodResponse + 16449 + 16979 + bag pushes (handles cookformula & cookprocessed + specialcook).
        d.Register(24427, ctx =>
        {
            var fid = J.Int(ctx.Req["Id"]);
            var roleId = J.Int(ctx.Req["RoleId"]);
            var count = J.Int(ctx.Req["CookCount"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["Id"] = fid }); return; }
            if (fid <= 0 || count <= 0 || count > 99)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrCookingCount, ["Id"] = fid }); return; }

            var cc = CookCfg();
            var formulas = cc["formulas"] as JsonObject ?? new JsonObject();
            var processed = cc["processed"] as JsonObject ?? new JsonObject();
            var special = cc["specialCook"] as JsonObject ?? new JsonObject();
            var levels = cc["levels"] as JsonArray ?? new JsonArray();

            var isProcessed = false;
            var f = formulas[fid.ToString()] as JsonObject;
            if (f is null)
            {
                f = processed[fid.ToString()] as JsonObject;
                isProcessed = f is not null;
            }
            if (f is null)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrCookingFormulaNotFound, ["Id"] = fid }); return; }

            var outItemId = isProcessed ? J.Int(f["finalItemId"]) : J.Int(f["foodItemId"]);
            var consume = ReadConsume(f, count);
            if (outItemId <= 0 || consume.Count == 0)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrCookingFormulaNotFound, ["Id"] = fid }); return; }

            var specDef = !isProcessed && roleId > 0 ? special[$"{roleId}:{fid}"] as JsonObject : null;
            var specItemId = J.Int(specDef?["itemId"]);
            var specProb = Math.Clamp(J.Int(specDef?["probability"]), 0, 100);

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var st = V4Data.EnsureObj(working, "cook");
                var unlocked = V4Data.EnsureObj(st, "unlocked");
                if (!IsFormulaUnlocked(unlocked, f))
                    return (false, new CookRes(V4Data.ErrCookingFormulaNotFound, new JsonArray(), new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));

                foreach (var (cid, ccnt) in consume)
                    if (S.BagCount(working, cid) < ccnt)
                        return (false, new CookRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (cid, ccnt) in consume) { S.BagSpend(working, cid, ccnt); affected.Add(cid); }

                var normalCnt = 0;
                var specialCnt = 0;
                for (var i = 0; i < count; i++)
                {
                    if (specItemId > 0 && specProb > 0 && Random.Shared.Next(100) < specProb) specialCnt++;
                    else normalCnt++;
                }

                var itemsWire = new JsonArray();
                if (normalCnt > 0)
                {
                    if (!V4Data.TryAddBagExact(working, outItemId, normalCnt))
                        return (false, new CookRes(V4Data.ErrPkgCapacityNotEnough, new JsonArray(), new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));
                    affected.Add(outItemId);
                    itemsWire.Add(new JsonObject { ["ItemId"] = outItemId, ["ItemNum"] = normalCnt });
                }
                if (specialCnt > 0)
                {
                    if (!V4Data.TryAddBagExact(working, specItemId, specialCnt))
                        return (false, new CookRes(V4Data.ErrPkgCapacityNotEnough, new JsonArray(), new JsonArray(), new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray()));
                    affected.Add(specItemId);
                    itemsWire.Add(new JsonObject { ["ItemId"] = specItemId, ["ItemNum"] = specialCnt });
                }

                var rec = V4Data.EnsureObj(st, "records");
                var r = V4Data.EnsureObj(rec, fid.ToString());
                var prevCnt = J.Int(r["count"]);
                var nextCnt = prevCnt + count;
                r["count"] = nextCnt;
                if (roleId > 0) r["lastRoleId"] = roleId;

                var totalProf = J.Int(st["proficiency"]);
                if (!isProcessed)
                {
                    var profEach = J.Int(f["proficiency"]);
                    var maxProfCnt = J.Int(f["maxProficiencyCount"]);
                    var gainProfCnt = maxProfCnt > 0 ? Math.Max(0, Math.Min(nextCnt, maxProfCnt) - Math.Min(prevCnt, maxProfCnt)) : 0;
                    totalProf += gainProfCnt * profEach;
                    st["proficiency"] = totalProf;
                }
                var curLv = ComputeLevelFromProficiency(levels, totalProf);
                st["level"] = curLv;

                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new CookRes(
                    V4Data.OK,
                    itemsWire,
                    new JsonArray(),
                    BuildOneFoodInfo(fid, r),
                    new JsonObject { ["CookingLevel"] = curLv, ["TotalProficiencys"] = totalProf },
                    upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrCookingFormulaNotFound), ["Id"] = fid, ["RoleId"] = roleId }); return; }

            ctx.Respond(new JsonObject
            {
                ["Code"] = V4Data.OK,
                ["Id"] = fid,
                ["RoleId"] = roleId,
                ["ItemInfos"] = res.ItemsWire,
                ["ExtraItemInfos"] = res.ExtraWire,
                ["ActiveSkillType"] = 0,
            });
            if (!isProcessed)
                ctx.Push(16449, new JsonObject { ["FoodFormulaInfos"] = new JsonArray { res.FoodWire }, ["ProcessedFoodFormulaInfos"] = new JsonArray() });
            ctx.Push(16979, new JsonObject { ["CookingInfo"] = res.CookInfoWire });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });
    }

    sealed record UnlockRes(int Code, JsonArray Updated, JsonArray Removed);
    sealed record SynthRes(int Code, JsonArray ItemsWire, JsonObject InfoWire, JsonObject LevelWire, JsonArray Updated, JsonArray Removed);
    sealed record BatchSynthRes(int Code, JsonObject ItemsMap, JsonArray Updated, JsonArray Removed);
    sealed record SynthLvRewardRes(int Code, JsonObject LevelWire, JsonArray Updated, JsonArray Removed);
    sealed record ForgeRes(int Code, JsonArray ItemsWire, JsonObject InfoWire, JsonArray AddedWeapons, JsonArray Updated, JsonArray Removed);
    sealed record CookRes(int Code, JsonArray ItemsWire, JsonArray ExtraWire, JsonObject FoodWire, JsonObject CookInfoWire, JsonArray Updated, JsonArray Removed);
}
