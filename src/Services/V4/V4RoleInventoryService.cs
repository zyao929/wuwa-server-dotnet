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
                V4EnergyLivenessGiftService.RecordLivenessProgress(working, V4EnergyLivenessGiftService.TaskUpgradeRole, 1);
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new BreachResult(V4Data.OK, nextBr, curLv, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { Fail(outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), res?.Breach ?? 0); return; }

            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["RoleId"] = (int)roleId, ["Breakthrough"] = res.Breach });
            if (ctx.OwnPlayer() is JsonObject liveP)
            {
                ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, roleId));
                ctx.Push(28216, V4EnergyLivenessGiftService.BuildLivenessUpdateNotify(liveP));
            }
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

        // 16206 RolePropRequest -> 21978 RolePropResponse (returns official aggregated BaseProp, AddProp, PhantomProp).
        d.Register(16206, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Error"] = V4Data.NoAccount, ["RoleProps"] = new JsonArray() }); return; }
            var reqIds = (ctx.Req["RoleIds"] as JsonArray)?.Select(x => J.Long(x)).Where(x => x > 0).Distinct().ToList() ?? new List<long>();
            if (reqIds.Count == 0)
                reqIds = S.Roles(p).Select(kv => long.TryParse(kv.Key, out var id) ? id : 0L).Where(x => x > 0).ToList();
            var propsArr = new JsonArray();
            foreach (var rid in reqIds)
            {
                if (S.Role(p, rid) is null) continue;
                propsArr.Add(V4RoleStatCalculator.BuildRolePropInfo(p, rid));
            }
            ctx.Respond(new JsonObject { ["Error"] = V4Data.OK, ["RoleProps"] = propsArr });
        });

        // 15231 ResonantChainUnlockRequest -> 28622 ResonantChainUnlockResponse
        // Backed strictly by official 4.0 db_resonate_chain.db :: resonantchain (consumes official Waveband 1000xxxx x1).
        d.Register(15231, ctx =>
        {
            var roleId = J.Long(ctx.Req["RoleId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount, ["RoleId"] = (int)roleId }); return; }
            if (roleId <= 0 || roleId > int.MaxValue) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemInvalidParams }); return; }

            var cfg = V4Data.RoleStatsSkills();
            var rLink = cfg["roleLinks"]?[roleId.ToString()] as JsonObject;
            var chainGroupId = J.Int(rLink?["resonantChainGroupId"], (int)roleId);
            var chainGroup = cfg["resonantChains"]?[chainGroupId.ToString()] as JsonObject;
            if (chainGroup is null)
            { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrRoleConfigNotRight, ["RoleId"] = (int)roleId }); return; }

            var beforeEff = ctx.OwnPlayer() is JsonObject preP
                ? V4CombatBuffPassiveService.ComputeRoleActiveEffects(preP, roleId)
                : new V4CombatBuffPassiveService.RoleActiveEffects(new List<long>(), new List<long>());

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var role = S.Role(working, roleId);
                if (role is null) return (false, new ChainResult(V4Data.ErrRoleNotActive, 0, new JsonArray(), new JsonArray()));
                var cur = J.Int(role["chain"], 0);
                var next = cur + 1;
                if (cur >= 6 || chainGroup[next.ToString()] is not JsonObject stepCfg)
                    return (false, new ChainResult(V4Data.ErrRoleLevelMax, cur, new JsonArray(), new JsonArray()));

                var need = new Dictionary<int, long>();
                if (stepCfg["consume"] is JsonArray cons)
                {
                    foreach (var pair in cons.OfType<JsonArray>())
                    {
                        if (pair.Count < 2) continue;
                        var iid = J.Int(pair[0]);
                        var cnt = J.Long(pair[1]);
                        if (iid > 0 && cnt > 0) need[iid] = need.GetValueOrDefault(iid) + cnt;
                    }
                }
                if (need.Count == 0)
                    return (false, new ChainResult(V4Data.ErrRoleConfigNotRight, cur, new JsonArray(), new JsonArray()));
                foreach (var (iid, cnt) in need)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new ChainResult(V4Data.ErrItemNotEnough, cur, new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in need) { S.BagSpend(working, iid, cnt); affected.Add(iid); }
                role["chain"] = next;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new ChainResult(V4Data.OK, next, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["RoleId"] = (int)roleId, ["ResonantChainGroupIndex"] = res?.Chain ?? 0 }); return; }

            ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.OK, ["RoleId"] = (int)roleId, ["ResonantChainGroupIndex"] = res.Chain });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (ctx.OwnPlayer() is JsonObject liveP)
            {
                ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, roleId));
                V4CombatBuffPassiveService.EmitRoleEffectDelta(ctx, liveP, roleId, beforeEff);
            }
        });

        // Shared official 4.0 skill level-up validator & cost calculator (db_skill.db + db_condition.db).
        static (int Code, int DstLv, Dictionary<int, long> Costs) PlanSkillUpgrade(JsonObject role, long roleId, int skillId, int requestedTargetLv)
        {
            var cfg = V4Data.RoleStatsSkills();
            var rLink = cfg["roleLinks"]?[roleId.ToString()] as JsonObject;
            var expectedSkillGroup = J.Int(rLink?["skillGroupId"], (int)Math.Clamp(roleId, 0, int.MaxValue));
            if (cfg["skills"]?[skillId.ToString()] is not JsonObject skCfg)
                return (V4Data.ErrConfSkillNotExist, 0, new Dictionary<int, long>());
            if (J.Int(skCfg["groupId"]) != expectedSkillGroup)
                return (V4Data.ErrRoleGetSkillByIdFailed, 0, new Dictionary<int, long>());

            var maxLv = Math.Max(1, J.Int(skCfg["maxLevel"], 10));
            var lvGroupId = J.Int(skCfg["levelGroupId"]);
            var lvTable = cfg["skillLevels"]?[lvGroupId.ToString()] as JsonObject;
            var breachConds = cfg["skillBreachConds"] as JsonObject ?? new JsonObject();

            var skills = V4Data.EnsureObj(role, "skills");
            var curLv = Math.Max(1, J.Int(skills[skillId.ToString()], 1));
            var dstLv = requestedTargetLv > 0 ? Math.Min(maxLv, requestedTargetLv) : curLv + 1;
            if (curLv >= maxLv || dstLv > maxLv || dstLv <= curLv)
                return (V4Data.ErrRoleLevelMax, curLv, new Dictionary<int, long>());

            var breach = J.Int(role["breach"], 0);
            var costs = new Dictionary<int, long>();
            for (var lv = curLv + 1; lv <= dstLv; lv++)
            {
                if (lvTable?[lv.ToString()] is not JsonObject lvCfg)
                    return (V4Data.ErrConfSkillNotExist, curLv, new Dictionary<int, long>());
                var condId = J.Int(lvCfg["condId"]);
                if (condId > 0 && breachConds[condId.ToString()] is not null)
                {
                    var minBreach = J.Int(breachConds[condId.ToString()]);
                    if (breach < minBreach)
                        return (V4Data.ErrRoleSkillLevel, curLv, new Dictionary<int, long>());
                }
                if (lvCfg["consume"] is JsonArray cons)
                {
                    foreach (var pair in cons.OfType<JsonArray>())
                    {
                        if (pair.Count < 2) continue;
                        var iid = J.Int(pair[0]);
                        var cnt = J.Long(pair[1]);
                        if (iid > 0 && cnt > 0) costs[iid] = costs.GetValueOrDefault(iid) + cnt;
                    }
                }
            }
            if (costs.Count == 0)
                return (V4Data.ErrConfSkillNotExist, curLv, new Dictionary<int, long>());
            return (V4Data.OK, dstLv, costs);
        }

        // 19397 PbUpLevelSkillRequest -> 27981 PbUpLevelSkillResponse + 20474 PbRoleSkillLevelNotify (official single-level skill upgrade).
        d.Register(19397, ctx =>
        {
            var roleId = J.Long(ctx.Req["RoleId"]);
            var skillId = J.Int(ctx.Req["SkillId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["RoleId"] = (int)roleId }); return; }
            if (roleId <= 0 || skillId <= 0) { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrConfSkillNotExist, ["RoleId"] = (int)roleId }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var role = S.Role(working, roleId);
                if (role is null) return (false, new SkillSingleRes(V4Data.ErrRoleNotActive, 0, new JsonArray(), new JsonArray()));
                var (code, dstLv, costs) = PlanSkillUpgrade(role, roleId, skillId, 0);
                if (code != V4Data.OK) return (false, new SkillSingleRes(code, dstLv, new JsonArray(), new JsonArray()));

                foreach (var (iid, cnt) in costs)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new SkillSingleRes(V4Data.ErrItemNotEnough, dstLv, new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in costs) { S.BagSpend(working, iid, cnt); affected.Add(iid); }
                V4Data.EnsureObj(role, "skills")[skillId.ToString()] = dstLv;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new SkillSingleRes(V4Data.OK, dstLv, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["RoleId"] = (int)roleId }); return; }

            var skWire = new JsonObject { ["Key"] = skillId, ["Value"] = res.Level };
            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["RoleId"] = (int)roleId, ["SkillInfo"] = skWire.DeepClone() });
            ctx.Push(20474, new JsonObject { ["RoleId"] = (int)roleId, ["SkillInfo"] = skWire });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 21741 RoleSkillQuickLevelUpRequest -> 23241 RoleSkillQuickLevelUpResponse + 20474 PbRoleSkillLevelNotify (official multi-level skill upgrade).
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
                if (role is null) return (false, new SkillResult(V4Data.ErrRoleNotActive, 0, null, new JsonArray(), new JsonArray()));
                var (code, dstLv, costs) = PlanSkillUpgrade(role, roleId, skillId, targetLv);
                if (code != V4Data.OK) return (false, new SkillResult(code, dstLv, null, new JsonArray(), new JsonArray()));

                foreach (var (iid, cnt) in costs)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new SkillResult(V4Data.ErrItemNotEnough, dstLv, null, new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in costs) { S.BagSpend(working, iid, cnt); affected.Add(iid); }
                V4Data.EnsureObj(role, "skills")[skillId.ToString()] = dstLv;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new SkillResult(V4Data.OK, dstLv, V4Data.MakeRoleWire(working, roleId, role), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["RoleInfo"] = res.RoleWire! });
            ctx.Push(20474, new JsonObject { ["RoleId"] = (int)roleId, ["SkillInfo"] = new JsonObject { ["Key"] = skillId, ["Value"] = res.Level } });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 18473 RoleSkillLevelUpViewRequest -> 19547 RoleSkillLevelUpViewResponse (official next-level material cost preview).
        d.Register(18473, ctx =>
        {
            var p = ctx.OwnPlayer();
            var roleId = J.Long(ctx.Req["RoleId"]);
            var skillId = J.Int(ctx.Req["SkillId"]);
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["CostList"] = new JsonArray() }); return; }
            var role = S.Role(p, roleId);
            if (role is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrRoleNotActive, ["CostList"] = new JsonArray() }); return; }
            var (code, _, costs) = PlanSkillUpgrade(role, roleId, skillId, 0);
            var costArr = new JsonArray();
            foreach (var (iid, cnt) in costs.OrderBy(kv => kv.Key))
                costArr.Add(new JsonObject { ["Key"] = iid, ["Value"] = (int)Math.Min(cnt, int.MaxValue) });
            ctx.Respond(new JsonObject { ["Code"] = code, ["CostList"] = costArr, ["SkillEffectList"] = new JsonArray() });
        });

        // 21550 RoleActivateSkillRequest -> 15009 RoleActivateSkillResponse + 19963 RoleSkillNodeNotify + 27346 PbRolePropsNotify.
        // Backed strictly by official 4.0 db_skillTree.db :: skilltree (parents, RoleBreach condition, consume materials, NodeType=4 stat bonuses).
        d.Register(21550, ctx =>
        {
            var roleId = J.Long(ctx.Req["RoleId"]);
            var nodeId = J.Int(ctx.Req["SkillNodeId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount, ["RoleId"] = (int)roleId }); return; }
            if (roleId <= 0 || nodeId <= 0) { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrRolSkillNodeType, ["RoleId"] = (int)roleId }); return; }

            var cfg = V4Data.RoleStatsSkills();
            var rLink = cfg["roleLinks"]?[roleId.ToString()] as JsonObject;
            var expectedTreeGroup = J.Int(rLink?["skillTreeGroupId"], (int)roleId);
            var trees = cfg["skillTrees"] as JsonObject ?? new JsonObject();
            var breachConds = cfg["skillBreachConds"] as JsonObject ?? new JsonObject();

            if (trees[nodeId.ToString()] is not JsonObject nodeCfg || J.Int(nodeCfg["nodeGroup"]) != expectedTreeGroup)
            { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrRolSkillNodeType, ["RoleId"] = (int)roleId }); return; }

            // Build NodeIndex -> Node lookup within this role's skillTree group to verify parent prerequisites.
            var byNodeIndex = new Dictionary<int, JsonObject>();
            foreach (var (_, v) in trees)
                if (v is JsonObject n && J.Int(n["nodeGroup"]) == expectedTreeGroup)
                    byNodeIndex[J.Int(n["nodeIndex"])] = n;

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var role = S.Role(working, roleId);
                if (role is null) return (false, new NodeActRes(V4Data.ErrRoleNotActive, 0, new JsonArray(), new JsonArray(), new JsonArray()));

                var activeNodes = V4Data.EnsureObj(role, "skillNodes");
                bool IsNodeActive(JsonObject n)
                {
                    var nid = J.Int(n["id"]);
                    var ntype = J.Int(n["nodeType"]);
                    var parents = n["parents"] as JsonArray;
                    if ((ntype is 1 or 2) && (parents is null || parents.Count == 0)) return true;
                    return J.Bool(activeNodes[nid.ToString()]);
                }

                if (IsNodeActive(nodeCfg))
                    return (false, new NodeActRes(V4Data.ErrRolSkillNodeTypeActive, 0, new JsonArray(), new JsonArray(), new JsonArray()));

                if (nodeCfg["parents"] is JsonArray reqParents)
                {
                    foreach (var pNode in reqParents)
                    {
                        var pIdx = J.Int(pNode);
                        if (pIdx > 0 && byNodeIndex.TryGetValue(pIdx, out var parentCfg) && !IsNodeActive(parentCfg))
                            return (false, new NodeActRes(V4Data.ErrRolSkillNodeTypeUlock, 0, new JsonArray(), new JsonArray(), new JsonArray()));
                    }
                }

                var unlockCond = J.Int(nodeCfg["unlockCond"]);
                if (unlockCond > 0 && breachConds[unlockCond.ToString()] is not null)
                {
                    var minBreach = J.Int(breachConds[unlockCond.ToString()]);
                    if (J.Int(role["breach"], 0) < minBreach)
                        return (false, new NodeActRes(V4Data.ErrRolSkillNodeTypeUlock, 0, new JsonArray(), new JsonArray(), new JsonArray()));
                }

                var need = new Dictionary<int, long>();
                if (nodeCfg["consume"] is JsonArray cons)
                {
                    foreach (var pair in cons.OfType<JsonArray>())
                    {
                        if (pair.Count < 2) continue;
                        var iid = J.Int(pair[0]);
                        var cnt = J.Long(pair[1]);
                        if (iid > 0 && cnt > 0) need[iid] = need.GetValueOrDefault(iid) + cnt;
                    }
                }
                foreach (var (iid, cnt) in need)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new NodeActRes(V4Data.ErrItemNotEnough, 0, new JsonArray(), new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in need) { S.BagSpend(working, iid, cnt); affected.Add(iid); }
                activeNodes[nodeId.ToString()] = true;
                var skillId = J.Int(nodeCfg["skillId"]);
                if (skillId > 0) V4Data.EnsureObj(role, "skills")[skillId.ToString()] = Math.Max(1, J.Int(V4Data.EnsureObj(role, "skills")[skillId.ToString()], 1));
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new NodeActRes(V4Data.OK, skillId, V4Data.BuildSkillNodeStateWire(roleId, role), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["Code"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrRolSkillNodeType), ["RoleId"] = (int)roleId }); return; }

            ctx.Respond(new JsonObject
            {
                ["Code"] = V4Data.OK,
                ["RoleId"] = (int)roleId,
                ["SkillInfo"] = new JsonObject { ["Key"] = res.SkillId, ["Value"] = 1 },
            });
            ctx.Push(19963, new JsonObject { ["RoleId"] = (int)roleId, ["SkillNodeState"] = res.NodesWire });
            if (ctx.OwnPlayer() is JsonObject liveP)
                ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, roleId));
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 25314 RoleSkillViewRequest -> 28376 RoleSkillViewResponse
        d.Register(25314, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.NoAccount }); return; }
            var roleId = J.Long(ctx.Req["RoleId"]);
            var skillId = J.Int(ctx.Req["SkillId"]);
            var role = S.Role(p, roleId);
            if (role is null) { ctx.Respond(new JsonObject { ["Code"] = V4Data.ErrRoleNotActive }); return; }
            var (code, _, _) = PlanSkillUpgrade(role, roleId, skillId, 0);
            ctx.Respond(new JsonObject { ["Code"] = V4Data.OK, ["SkillEffectList"] = new JsonArray(), ["PreSkillEffectList"] = new JsonArray(), ["IsConditionFinish"] = code == V4Data.OK });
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

        // 19316/25066 (ItemExchange) and 17468/22449 (ItemGiftUse/GiftPackPreview) are registered by V4EnergyLivenessGiftService.
    }

    sealed record BreachResult(int Code, int Breach, int Level, JsonArray Updated, JsonArray Removed);
    sealed record ChainResult(int Code, int Chain, JsonArray Updated, JsonArray Removed);
    sealed record SkillSingleRes(int Code, int Level, JsonArray Updated, JsonArray Removed);
    sealed record SkillResult(int Code, int Level, JsonObject? RoleWire, JsonArray Updated, JsonArray Removed);
    sealed record NodeActRes(int Code, int SkillId, JsonArray NodesWire, JsonArray Updated, JsonArray Removed);
    sealed record BagOpResult(int Code, JsonArray Updated, JsonArray Removed);
}
