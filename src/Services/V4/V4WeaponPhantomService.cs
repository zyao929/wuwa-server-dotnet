using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// 4.0 LIVE Weapon (LevelUp, Breach, Resonance, Equip) and Phantom/Echo (List, LevelUp, Equip,
/// Identify, Polish, BatchRefine, Lock/Disuse, Skins, Calabash, EquipGroups) aligned with 3.8 + 4.0 ConfigDBs.
/// Executor: Gemini Neon.
/// </summary>
public static class V4WeaponPhantomService
{
    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // ==================== WEAPON (4.0 db_weapon.db) ====================

        // 18952 WeaponLevelUpRequest -> 16863 WeaponLevelUpResponse + 24142/19931 bag pushes.
        d.Register(18952, ctx =>
        {
            var incId = J.Int(ctx.Req["IncId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["IncId"] = incId }); return; }
            var rawList = ctx.Req["ConsumeList"] as JsonArray;
            if (incId <= 0 || rawList is null || rawList.Count == 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrWeaponConsumeInvalid, ["IncId"] = incId }); return; }

            var gp = V4Data.Gameplay();
            var wConfs = gp["weapons"] as JsonObject ?? new JsonObject();
            var wExpItems = gp["weaponExpItems"] as JsonObject ?? new JsonObject();
            var wLevels = gp["weaponLevels"] as JsonObject ?? new JsonObject();
            var wBreaches = gp["weaponBreach"] as JsonObject ?? new JsonObject();

            var needItems = new Dictionary<int, long>();
            var sacrificeWeapons = new HashSet<int>();
            long rawExp = 0, rawGold = 0;
            foreach (var n in rawList)
            {
                if (n is not JsonObject o) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrWeaponConsumeInvalid }); return; }
                var matIncr = J.Int(o["IncId"]);
                var iid = J.Int(o["ItemId"]);
                var cnt = J.Long(o["Count"], 1);
                if (matIncr > 0)
                {
                    if (matIncr == incId || !sacrificeWeapons.Add(matIncr))
                    { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrWeaponConsumeInvalid }); return; }
                    rawExp += 4000;
                    rawGold += 1600;
                }
                else if (iid > 0 && cnt > 0 && wExpItems[iid.ToString()] is JsonObject ei)
                {
                    needItems[iid] = needItems.GetValueOrDefault(iid) + cnt;
                    rawExp += J.Long(ei["basicExp"]) * cnt;
                    rawGold += J.Long(ei["cost"]) * cnt;
                }
                else
                { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrWeaponConsumeInvalid }); return; }
            }
            if (rawExp <= 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrWeaponConsumeInvalid }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var weapons = S.Weapons(working);
                if (weapons[incId.ToString()] is not JsonObject w)
                    return (false, new WeaponUpResult(V4Data.ErrWeaponConfigNotFound, 1, 0, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));

                var wid = J.Int(w["weaponId"]);
                if (wConfs[wid.ToString()] is not JsonObject wcfg)
                    return (false, new WeaponUpResult(V4Data.ErrWeaponConfigNotFound, 1, 0, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));

                var curLv = Math.Max(1, J.Int(w["level"], 1));
                var curExp = Math.Max(0L, J.Long(w["exp"]));
                var breach = Math.Max(0, J.Int(w["breach"]));
                var brGroup = wBreaches[J.Int(wcfg["breachId"]).ToString()] as JsonObject;
                var cap = brGroup?[breach.ToString()] is JsonObject bt ? J.Int(bt["levelLimit"], 20) : 20;
                if (curLv >= cap)
                    return (false, new WeaponUpResult(V4Data.ErrWeaponBreachLimit, curLv, (int)curExp, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));

                var curve = wLevels[J.Int(wcfg["levelId"]).ToString()] as JsonObject ?? new JsonObject();
                long needToCap = 0;
                for (var lv = curLv + 1; lv <= cap; lv++) needToCap += Math.Max(1L, J.Long(curve[lv.ToString()], lv * 400L));
                needToCap = Math.Max(0L, needToCap - curExp);
                if (needToCap <= 0)
                    return (false, new WeaponUpResult(V4Data.ErrWeaponBreachLimit, curLv, (int)curExp, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));

                foreach (var (iid, cnt) in needItems)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new WeaponUpResult(V4Data.ErrItemNotEnough, curLv, (int)curExp, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));
                foreach (var sid in sacrificeWeapons)
                {
                    if (weapons[sid.ToString()] is not JsonObject sw || J.Int(sw["roleId"]) != 0 || J.Int(sw["funcValue"]) != 0)
                        return (false, new WeaponUpResult(V4Data.ErrCannotDestroyWeaponForm, curLv, (int)curExp, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));
                }

                var effExp = Math.Min(rawExp, needToCap);
                var overExp = rawExp - effExp;
                var goldCost = (effExp * 400 + 999) / 1000;
                if (goldCost > 0 && S.BagCount(working, 2) < goldCost)
                    return (false, new WeaponUpResult(V4Data.ErrItemNotEnough, curLv, (int)curExp, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in needItems) { S.BagSpend(working, iid, cnt); affected.Add(iid); }
                if (goldCost > 0) { S.BagSpend(working, 2, goldCost); affected.Add(2); }
                var removedWeapons = new JsonArray();
                foreach (var sid in sacrificeWeapons) { weapons.Remove(sid.ToString()); removedWeapons.Add(sid); }

                var newLv = curLv;
                long newExp;
                if (effExp >= needToCap) { newLv = cap; newExp = 0; }
                else
                {
                    newExp = curExp + effExp;
                    while (newLv < cap)
                    {
                        var req = Math.Max(1L, J.Long(curve[(newLv + 1).ToString()], (newLv + 1) * 400L));
                        if (newExp < req) break;
                        newExp -= req; newLv++;
                    }
                }

                // Exact capacity-safe overflow refund for weapon EXP items (43020004..43020001).
                var refundMap = new JsonObject();
                long rem = overExp;
                foreach (var (iid, be) in new[] { (43020004, 20000L), (43020003, 8000L), (43020002, 3000L), (43020001, 1000L) })
                {
                    var want = rem / be;
                    if (want <= 0) continue;
                    var room = Math.Max(0L, 999999999L - S.BagCount(working, iid));
                    var add = Math.Min(want, room);
                    if (add <= 0) continue;
                    if (!V4Data.TryAddBagExact(working, iid, add))
                        return (false, new WeaponUpResult(V4Data.ErrPkgCapacityNotEnough, curLv, (int)curExp, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));
                    refundMap[iid.ToString()] = (int)add;
                    rem -= add * be;
                    affected.Add(iid);
                }
                if (rem >= 1000)
                    return (false, new WeaponUpResult(V4Data.ErrPkgCapacityNotEnough, curLv, (int)curExp, new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray()));

                w["level"] = newLv;
                w["exp"] = newExp;
                V4EnergyLivenessGiftService.RecordLivenessProgress(working, V4EnergyLivenessGiftService.TaskUpgradeWeapon, 1);
                var (upd, remIds) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new WeaponUpResult(V4Data.OK, newLv, (int)newExp, refundMap, upd, remIds, removedWeapons));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrWeaponConsumeInvalid), ["IncId"] = incId, ["ItemMap"] = new JsonObject() }); return; }

            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = V4Data.OK, ["IncId"] = incId, ["WeaponLevel"] = res.Level, ["WeaponExp"] = res.Exp, ["ItemMap"] = res.RefundMap
            });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (res.RemovedWeapons.Count > 0)
                ctx.Push(19768, new JsonObject { ["WeaponItemIncrIdList"] = res.RemovedWeapons });
            if (ctx.OwnPlayer() is JsonObject liveP)
            {
                var eqRole = J.Long(S.Weapons(liveP)[incId.ToString()]?["roleId"]);
                if (eqRole > 0) ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, eqRole));
                ctx.Push(28216, V4EnergyLivenessGiftService.BuildLivenessUpdateNotify(liveP));
            }
        });

        // 25896 WeaponBreachRequest -> 23056 WeaponBreachResponse
        d.Register(25896, ctx =>
        {
            var incId = J.Int(ctx.Req["IncId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["IncId"] = incId }); return; }
            var gp = V4Data.Gameplay();
            var wConfs = gp["weapons"] as JsonObject ?? new JsonObject();
            var wBreaches = gp["weaponBreach"] as JsonObject ?? new JsonObject();

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.Weapons(working)[incId.ToString()] is not JsonObject w)
                    return (false, new WeaponBreachRes(V4Data.ErrWeaponConfigNotFound, 0, new JsonArray(), new JsonArray()));
                var wid = J.Int(w["weaponId"]);
                var wcfg = wConfs[wid.ToString()] as JsonObject;
                if (wcfg is null) return (false, new WeaponBreachRes(V4Data.ErrWeaponConfigNotFound, 0, new JsonArray(), new JsonArray()));
                var curBr = J.Int(w["breach"]);
                var curLv = J.Int(w["level"], 1);
                var brGroup = wBreaches[J.Int(wcfg["breachId"]).ToString()] as JsonObject;
                var curTier = brGroup?[curBr.ToString()] as JsonObject;
                var nextTier = brGroup?[(curBr + 1).ToString()] as JsonObject;
                if (curTier is null || nextTier is null)
                    return (false, new WeaponBreachRes(V4Data.ErrWeaponBreachLimit, curBr, new JsonArray(), new JsonArray()));
                if (curLv < J.Int(curTier["levelLimit"], 20))
                    return (false, new WeaponBreachRes(V4Data.ErrItemInvalidParams, curBr, new JsonArray(), new JsonArray()));

                var need = new Dictionary<int, long>();
                if (nextTier["consume"] is JsonArray cons)
                    foreach (var n in cons)
                        if (n is JsonArray pair && pair.Count >= 2 && J.Int(pair[0]) > 0 && J.Long(pair[1]) > 0)
                            need[J.Int(pair[0])] = need.GetValueOrDefault(J.Int(pair[0])) + J.Long(pair[1]);
                var gold = J.Long(nextTier["gold"]);
                if (gold > 0) need[2] = need.GetValueOrDefault(2) + gold;

                foreach (var (iid, cnt) in need)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new WeaponBreachRes(V4Data.ErrItemNotEnough, curBr, new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in need) { S.BagSpend(working, iid, cnt); affected.Add(iid); }
                var nextBr = curBr + 1;
                w["breach"] = nextBr;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new WeaponBreachRes(V4Data.OK, nextBr, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["IncId"] = incId, ["WeaponBreach"] = res?.Breach ?? 0 }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["IncId"] = incId, ["WeaponBreach"] = res.Breach });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (ctx.OwnPlayer() is JsonObject liveP2)
            {
                var eqRole = J.Long(S.Weapons(liveP2)[incId.ToString()]?["roleId"]);
                if (eqRole > 0) ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP2, eqRole));
            }
        });

        // 27855 WeaponResonUpRequest -> 17455 WeaponResonUpResponse (requires duplicate weapon(s) or consume item + gold).
        d.Register(27855, ctx =>
        {
            var incId = J.Int(ctx.Req["IncId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["IncId"] = incId }); return; }
            var consumeIds = new HashSet<int>();
            if (ctx.Req["ConsumeList"] is JsonArray cl)
                foreach (var n in cl) { var id = J.Int(n); if (id > 0) consumeIds.Add(id); }
            var consumeItems = new Dictionary<int, long>();
            if (ctx.Req["ConsumeItemList"] is JsonArray cil)
                foreach (var n in cil)
                    if (n is JsonObject o && J.Int(o["ItemId"]) > 0 && J.Long(o["Count"], 1) > 0)
                        consumeItems[J.Int(o["ItemId"])] = consumeItems.GetValueOrDefault(J.Int(o["ItemId"])) + J.Long(o["Count"], 1);
            if (consumeIds.Count == 0 && consumeItems.Count == 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrWeaponConsumeInvalid, ["IncId"] = incId }); return; }

            var gp = V4Data.Gameplay();
            var wConfs = gp["weapons"] as JsonObject ?? new JsonObject();
            var wResons = gp["weaponReson"] as JsonObject ?? new JsonObject();

            var preRefineRole = ctx.OwnPlayer() is JsonObject preRP ? J.Long(S.Weapons(preRP)[incId.ToString()]?["roleId"]) : 0L;
            var preRefineEff = (preRefineRole > 0 && ctx.OwnPlayer() is JsonObject preRP2)
                ? V4CombatBuffPassiveService.ComputeRoleActiveEffects(preRP2, preRefineRole)
                : null;

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var weapons = S.Weapons(working);
                if (weapons[incId.ToString()] is not JsonObject w)
                    return (false, new WeaponResonRes(V4Data.ErrWeaponConfigNotFound, 1, new JsonArray(), new JsonArray(), new JsonArray()));
                var wid = J.Int(w["weaponId"]);
                var wcfg = wConfs[wid.ToString()] as JsonObject;
                var cur = Math.Max(1, J.Int(w["refine"], 1));
                var limit = wcfg != null ? Math.Max(5, J.Int(wcfg["resonLimit"], 5)) : 5;
                var steps = consumeIds.Count + (int)consumeItems.Values.Sum();
                if (cur >= limit || cur + steps > limit)
                    return (false, new WeaponResonRes(V4Data.ErrWeaponBreachLimit, cur, new JsonArray(), new JsonArray(), new JsonArray()));

                foreach (var sid in consumeIds)
                {
                    if (sid == incId || weapons[sid.ToString()] is not JsonObject sw || J.Int(sw["weaponId"]) != wid || J.Int(sw["roleId"]) != 0 || J.Int(sw["funcValue"]) != 0)
                        return (false, new WeaponResonRes(V4Data.ErrWeaponConsumeInvalid, cur, new JsonArray(), new JsonArray(), new JsonArray()));
                }
                foreach (var (iid, cnt) in consumeItems)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new WeaponResonRes(V4Data.ErrItemNotEnough, cur, new JsonArray(), new JsonArray(), new JsonArray()));

                var rGroup = wcfg != null ? wResons[J.Int(wcfg["resonId"]).ToString()] as JsonObject : null;
                long gold = 0;
                for (var lv = cur + 1; lv <= cur + steps; lv++)
                    gold += J.Long(rGroup?[lv.ToString()]?["gold"], 10000);
                if (gold > 0 && S.BagCount(working, 2) < gold)
                    return (false, new WeaponResonRes(V4Data.ErrItemNotEnough, cur, new JsonArray(), new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                if (gold > 0) { S.BagSpend(working, 2, gold); affected.Add(2); }
                foreach (var (iid, cnt) in consumeItems) { S.BagSpend(working, iid, cnt); affected.Add(iid); }
                var removedW = new JsonArray();
                foreach (var sid in consumeIds) { weapons.Remove(sid.ToString()); removedW.Add(sid); }
                var next = cur + steps;
                w["refine"] = next;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new WeaponResonRes(V4Data.OK, next, upd, rem, removedW));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrWeaponConsumeInvalid), ["IncId"] = incId, ["ReaonLevel"] = res?.Refine ?? 1 }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["IncId"] = incId, ["ReaonLevel"] = res.Refine });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (res.RemovedWeapons.Count > 0) ctx.Push(19768, new JsonObject { ["WeaponItemIncrIdList"] = res.RemovedWeapons });
            if (preRefineRole > 0 && preRefineEff is not null && ctx.OwnPlayer() is JsonObject liveRP)
            {
                ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveRP, preRefineRole));
                V4CombatBuffPassiveService.EmitRoleEffectDelta(ctx, liveRP, preRefineRole, preRefineEff);
            }
        });

        // 24059 EquipTakeOnRequest -> 20376 EquipTakeOnResponse (equips weapon Pos=0 or weapon skin Pos=1 to owned role).
        d.Register(24059, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["DataList"] = new JsonArray() }); return; }
            var single = ctx.Req["Data"] as JsonObject;
            if (single is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["DataList"] = new JsonArray() }); return; }
            var dataList = new JsonArray { single.DeepClone() };
            var preEquipEffs = new Dictionary<long, V4CombatBuffPassiveService.RoleActiveEffects>();
            if (ctx.OwnPlayer() is JsonObject preEP)
            {
                var targetRid = J.Long(single["RoleID"]);
                if (targetRid > 0) preEquipEffs[targetRid] = V4CombatBuffPassiveService.ComputeRoleActiveEffects(preEP, targetRid);
                var eqInc = J.Int(single["EquipIncID"]);
                var prevHolder = J.Long(S.Weapons(preEP)[eqInc.ToString()]?["roleId"]);
                if (prevHolder > 0 && !preEquipEffs.ContainsKey(prevHolder))
                    preEquipEffs[prevHolder] = V4CombatBuffPassiveService.ComputeRoleActiveEffects(preEP, prevHolder);
            }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var weapons = S.Weapons(working);
                var outList = new JsonArray();
                foreach (var n in dataList)
                {
                    if (n is not JsonObject entry) return (false, new EquipRes(V4Data.ErrItemInvalidParams, new JsonArray()));
                    var rid = J.Int(entry["RoleID"]);
                    var pos = J.Int(entry["Pos"]); // 0=Weapon, 1=WeaponSkin
                    var equipIncId = J.Int(entry["EquipIncID"]);
                    var role = S.Role(working, rid);
                    if (role is null) return (false, new EquipRes(V4Data.ErrRoleNotActive, new JsonArray()));

                    if (pos == 0)
                    {
                        if (weapons[equipIncId.ToString()] is not JsonObject targetW)
                            return (false, new EquipRes(V4Data.ErrWeaponConfigNotFound, new JsonArray()));
                        var prevHolder = J.Int(targetW["roleId"]);
                        JsonObject? curRoleW = null;
                        foreach (var (_, wn) in weapons)
                            if (wn is JsonObject wo && J.Int(wo["roleId"]) == rid && J.Int(wo["incrId"]) != equipIncId)
                                curRoleW = wo;
                        if (curRoleW != null)
                        {
                            curRoleW["roleId"] = prevHolder;
                            if (prevHolder > 0)
                                outList.Add(new JsonObject { ["RoleID"] = prevHolder, ["Pos"] = 0, ["EquipIncID"] = J.Int(curRoleW["incrId"]) });
                        }
                        targetW["roleId"] = rid;
                        outList.Add(new JsonObject { ["RoleID"] = rid, ["Pos"] = 0, ["EquipIncID"] = equipIncId });
                    }
                    else if (pos == 1)
                    {
                        if (equipIncId != 0 && S.BagCount(working, equipIncId) <= 0)
                            return (false, new EquipRes(V4Data.ErrItemNotEnough, new JsonArray()));
                        role["weaponSkinId"] = equipIncId;
                        outList.Add(new JsonObject { ["RoleID"] = rid, ["Pos"] = 1, ["EquipIncID"] = equipIncId });
                    }
                    else return (false, new EquipRes(V4Data.ErrItemInvalidParams, new JsonArray()));
                }
                return (true, new EquipRes(V4Data.OK, outList));
            }, out var res);

            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams)),
                ["DataList"] = res?.List ?? new JsonArray(),
            });
            if (outcome == PlayerMutateOutcome.Committed && res is not null && ctx.OwnPlayer() is JsonObject liveP)
            {
                foreach (var affectedRid in res.List.OfType<JsonObject>().Select(x => J.Long(x["RoleID"])).Where(x => x > 0).Distinct())
                {
                    ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, affectedRid));
                    if (preEquipEffs.TryGetValue(affectedRid, out var beforeEff))
                        V4CombatBuffPassiveService.EmitRoleEffectDelta(ctx, liveP, affectedRid, beforeEff);
                }
            }
        });

        // ==================== PHANTOM / ECHO (4.0 db_phantom.db) ====================

        static JsonArray BuildPhantomEquipInfos(JsonObject p)
        {
            var byRole = new Dictionary<int, int[]>();
            foreach (var n in V4Data.EnsureArr(p, "phantoms"))
            {
                if (n is not JsonObject ph) continue;
                var rid = J.Int(ph["roleId"]);
                var pos = J.Int(ph["pos"]); // 1..5
                if (rid <= 0 || pos < 1 || pos > 5) continue;
                if (!byRole.TryGetValue(rid, out var slots)) { slots = new int[5]; byRole[rid] = slots; }
                slots[pos - 1] = J.Int(ph["incrId"]);
            }
            var arr = new JsonArray();
            foreach (var (rid, slots) in byRole)
            {
                var ids = new JsonArray();
                foreach (var id in slots) ids.Add(id);
                arr.Add(new JsonObject { ["RoleId"] = rid, ["PhantomItemIncrId"] = ids });
            }
            return arr;
        }

        // 15670 PhantomItemRequest -> 20277 PhantomItemResponse
        d.Register(15670, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["PhantomItemList"] = new JsonArray() }); return; }
            var list = new JsonArray();
            foreach (var n in V4Data.EnsureArr(p, "phantoms"))
                if (n is JsonObject ph) list.Add(V4Data.MakePhantomWire(ph));
            ctx.Respond(new JsonObject
            {
                ["PhantomItemList"] = list,
                ["EquipInfo"] = BuildPhantomEquipInfos(p),
                ["UnlockSkins"] = V4Data.EnsureArr(p, "phantomSkins").DeepClone(),
                ["TotalCost"] = 12,
                ["DirectRefineWeekTimes"] = J.Int(p["phantomDirectRefineWeek"]),
            });
        });

        // 23167 PhantomLevelUpRequest -> 21902 PhantomLevelUpResponse + 18567 PhantomItemUpdateNotify
        d.Register(23167, ctx =>
        {
            var incId = J.Int(ctx.Req["IncId"]);
            var rawList = ctx.Req["ConsumeList"] as JsonArray;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (incId <= 0 || rawList is null || rawList.Count == 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var gp = V4Data.Gameplay();
            var expItems = gp["phantomExpItems"] as JsonObject ?? new JsonObject();
            var lvCurves = gp["phantomLevelExp"] as JsonObject ?? new JsonObject();
            var needItems = new Dictionary<int, long>();
            long rawExp = 0;
            foreach (var n in rawList)
            {
                if (n is not JsonObject o) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
                var iid = J.Int(o["ItemId"]);
                var cnt = J.Long(o["Count"], 1);
                if (iid > 0 && cnt > 0 && expItems[iid.ToString()] is JsonObject ei)
                {
                    needItems[iid] = needItems.GetValueOrDefault(iid) + cnt;
                    rawExp += J.Long(ei["exp"]) * cnt;
                }
                else { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var ph = V4Data.EnsureArr(working, "phantoms").OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                if (ph is null) return (false, new PhantomUpRes(V4Data.ErrItemNotEnough, null, new JsonObject(), new JsonArray(), new JsonArray()));
                var curLv = J.Int(ph["level"], 0);
                var curExp = J.Long(ph["exp"], 0);
                const int maxLv = 25;
                if (curLv >= maxLv) return (false, new PhantomUpRes(V4Data.ErrRoleLevelMax, null, new JsonObject(), new JsonArray(), new JsonArray()));

                foreach (var (iid, cnt) in needItems)
                    if (S.BagCount(working, iid) < cnt)
                        return (false, new PhantomUpRes(V4Data.ErrItemNotEnough, null, new JsonObject(), new JsonArray(), new JsonArray()));

                var curve = lvCurves["4"] as JsonObject ?? new JsonObject();
                long needToMax = 0;
                for (var lv = curLv + 1; lv <= maxLv; lv++) needToMax += Math.Max(400L, J.Long(curve[lv.ToString()], lv * 400L));
                needToMax = Math.Max(0L, needToMax - curExp);
                var eff = Math.Min(rawExp, needToMax);
                var over = rawExp - eff;

                var affected = new SortedSet<int>();
                foreach (var (iid, cnt) in needItems) { S.BagSpend(working, iid, cnt); affected.Add(iid); }

                var newLv = curLv;
                long newExp = curExp + eff;
                if (eff >= needToMax) { newLv = maxLv; newExp = 0; }
                else
                {
                    while (newLv < maxLv)
                    {
                        var req = Math.Max(400L, J.Long(curve[(newLv + 1).ToString()], (newLv + 1) * 400L));
                        if (newExp < req) break;
                        newExp -= req; newLv++;
                    }
                }
                ph["level"] = newLv;
                ph["exp"] = newExp;

                var refundMap = new JsonObject();
                long rem = over;
                foreach (var (iid, be) in new[] { (36000004, 5000L), (36000003, 2000L), (36000002, 1000L), (36000001, 500L) })
                {
                    var want = rem / be;
                    if (want <= 0) continue;
                    if (!V4Data.TryAddBagExact(working, iid, want))
                        return (false, new PhantomUpRes(V4Data.ErrPkgCapacityNotEnough, null, new JsonObject(), new JsonArray(), new JsonArray()));
                    refundMap[iid.ToString()] = (int)want;
                    rem -= want * be;
                    affected.Add(iid);
                }
                V4EnergyLivenessGiftService.RecordLivenessProgress(working, V4EnergyLivenessGiftService.TaskUpgradePhantom, 1);
                var (upd, remIds) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new PhantomUpRes(V4Data.OK, V4Data.MakePhantomWire(ph), refundMap, upd, remIds));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["ItemMap"] = new JsonObject() }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["UpdateInfo"] = res.Wire!.DeepClone(), ["ItemMap"] = res.RefundMap });
            ctx.Push(18567, new JsonObject { ["UpdateInfo"] = res.Wire! });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (ctx.OwnPlayer() is JsonObject liveP)
            {
                var eqPh = V4Data.EnsureArr(liveP, "phantoms").OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                var eqRid = eqPh != null ? J.Long(eqPh["roleId"]) : 0L;
                if (eqRid > 0) ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, eqRid));
                ctx.Push(28216, V4EnergyLivenessGiftService.BuildLivenessUpdateNotify(liveP));
            }
        });

        // 17720 PhantomPutOnRequest -> 26875 PhantomPutOnResponse + 27692 PhantomEquipInfoNotify + 27346 PbRolePropsNotify
        d.Register(17720, ctx =>
        {
            var roleId = J.Int(ctx.Req["RoleId"]);
            var pos = J.Int(ctx.Req["Pos"]); // 0..4 or 1..5 normalized to 1..5
            var incId = J.Int(ctx.Req["IncId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var normPos = pos == 0 ? 1 : pos;
            if (normPos < 1 || normPos > 5) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var prePhEffs = new Dictionary<long, V4CombatBuffPassiveService.RoleActiveEffects>();
            if (ctx.OwnPlayer() is JsonObject prePhP)
            {
                if (roleId > 0) prePhEffs[roleId] = V4CombatBuffPassiveService.ComputeRoleActiveEffects(prePhP, roleId);
                if (incId > 0)
                {
                    var prevPh = V4Data.EnsureArr(prePhP, "phantoms").OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                    var prevHolder = prevPh != null ? J.Long(prevPh["roleId"]) : 0L;
                    if (prevHolder > 0 && !prePhEffs.ContainsKey(prevHolder))
                        prePhEffs[prevHolder] = V4CombatBuffPassiveService.ComputeRoleActiveEffects(prePhP, prevHolder);
                }
            }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.Role(working, roleId) is null) return (false, new EquipRes(V4Data.ErrRoleNotActive, new JsonArray()));
                var list = V4Data.EnsureArr(working, "phantoms").OfType<JsonObject>().ToList();
                // Clear current occupant of (roleId, normPos)
                foreach (var ph in list)
                    if (J.Int(ph["roleId"]) == roleId && J.Int(ph["pos"]) == normPos) { ph["roleId"] = 0; ph["pos"] = 0; }
                if (incId > 0)
                {
                    var target = list.FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                    if (target is null) return (false, new EquipRes(V4Data.ErrItemNotEnough, new JsonArray()));
                    target["roleId"] = roleId;
                    target["pos"] = normPos;
                }
                return (true, new EquipRes(V4Data.OK, BuildPhantomEquipInfos(working)));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["EquipInfoList"] = res.List.DeepClone() });
            ctx.Push(27692, new JsonObject { ["EquipInfo"] = res.List });
            if (ctx.OwnPlayer() is JsonObject liveP)
            {
                foreach (var (affectedRid, beforeEff) in prePhEffs)
                {
                    ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, affectedRid));
                    V4CombatBuffPassiveService.EmitRoleEffectDelta(ctx, liveP, affectedRid, beforeEff);
                }
            }
        });

        // 23345 PhantomIdentifyRequest -> 20256 PhantomIdentifyResponse (rolls sub-props from 4.0 phantomSubProps).
        d.Register(23345, ctx =>
        {
            var incId = J.Int(ctx.Req["IncrId"]);
            var count = Math.Clamp(J.Int(ctx.Req["Count"], 1), 1, 5);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var subPool = V4Data.Gameplay()["phantomSubProps"] as JsonArray ?? new JsonArray();

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var ph = V4Data.EnsureArr(working, "phantoms").OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                if (ph is null) return (false, new PhantomSingleRes(V4Data.ErrItemNotEnough, null, new JsonArray(), new JsonArray()));
                var unlockedSlots = Math.Min(5, J.Int(ph["level"]) / 5);
                var subs = V4Data.EnsureArr(ph, "subProps");
                var toAdd = Math.Min(count, Math.Max(0, unlockedSlots - subs.Count));
                if (toAdd <= 0) return (false, new PhantomSingleRes(V4Data.ErrItemInvalidParams, null, new JsonArray(), new JsonArray()));

                const int tunerId = 50003;
                long tunerCost = toAdd * 10L;
                if (S.BagCount(working, tunerId) < tunerCost)
                    return (false, new PhantomSingleRes(V4Data.ErrItemNotEnough, null, new JsonArray(), new JsonArray()));
                S.BagSpend(working, tunerId, tunerCost);

                var existingPropIds = subs.OfType<JsonObject>().Select(x => J.Int(x["propId"])).ToHashSet();
                for (var i = 0; i < toAdd; i++)
                {
                    var pick = subPool.OfType<JsonObject>().FirstOrDefault(x => !existingPropIds.Contains(J.Int(x["propId"])))
                               ?? new JsonObject { ["propId"] = 7 + i, ["val"] = 600 };
                    var pid = J.Int(pick["propId"], 7 + i);
                    existingPropIds.Add(pid);
                    subs.Add(new JsonObject { ["propId"] = pid, ["val"] = J.Int(pick["val"], 600) });
                }
                V4EnergyLivenessGiftService.RecordLivenessProgress(working, V4EnergyLivenessGiftService.TaskTunePhantom, 1);
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { tunerId });
                return (true, new PhantomSingleRes(V4Data.OK, V4Data.MakePhantomWire(ph), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["UpdateInfo"] = res.Wire! });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (ctx.OwnPlayer() is JsonObject liveP)
            {
                var eqPh = V4Data.EnsureArr(liveP, "phantoms").OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                var eqRid = eqPh != null ? J.Long(eqPh["roleId"]) : 0L;
                if (eqRid > 0) ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, eqRid));
                ctx.Push(28216, V4EnergyLivenessGiftService.BuildLivenessUpdateNotify(liveP));
            }
        });

        // 29975 PhantomPolishRequest -> 19231 PhantomPolishResponse (server-side fixed cost, re-rolls main prop).
        d.Register(29975, ctx =>
        {
            var incId = J.Int(ctx.Req["IncrId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var costItem = J.Int(V4Data.PhantomCosts()["mainPolishItem"], 50003);
            var costNum = J.Long(V4Data.PhantomCosts()["mainPolishCost"], 200);

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var ph = V4Data.EnsureArr(working, "phantoms").OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                if (ph is null) return (false, new PhantomSingleRes(V4Data.ErrItemNotEnough, null, new JsonArray(), new JsonArray()));
                if (S.BagCount(working, costItem) < costNum)
                    return (false, new PhantomSingleRes(V4Data.ErrItemNotEnough, null, new JsonArray(), new JsonArray()));
                S.BagSpend(working, costItem, costNum);
                var mps = V4Data.EnsureArr(ph, "mainProps");
                if (mps.Count == 0) mps.Add(new JsonObject { ["propId"] = 7, ["val"] = 1800 });
                else if (mps[0] is JsonObject m0) m0["propId"] = J.Int(m0["propId"]) == 7 ? 2 : 7;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { costItem });
                return (true, new PhantomSingleRes(V4Data.OK, V4Data.MakePhantomWire(ph), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["UpdateInfo"] = res.Wire! });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (ctx.OwnPlayer() is JsonObject liveP)
            {
                var eqPh = V4Data.EnsureArr(liveP, "phantoms").OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                var eqRid = eqPh != null ? J.Long(eqPh["roleId"]) : 0L;
                if (eqRid > 0) ctx.Push(27346, V4RoleStatCalculator.BuildRolePropsNotify(liveP, eqRid));
            }
        });

        // 27681 PhantomBatchRefiningRequest -> 25267 PhantomBatchRefiningResponse (5-for-1 refine).
        d.Register(27681, ctx =>
        {
            var entries = ctx.Req["StackEntries"] as JsonArray;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (entries is null || entries.Count < 5) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var ids = entries.OfType<JsonObject>().Select(x => J.Int(x["IncrId"])).Where(x => x > 0).Distinct().ToList();
            if (ids.Count < 5 || ids.Count % 5 != 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var arr = V4Data.EnsureArr(working, "phantoms");
                var toRemove = new List<JsonObject>();
                foreach (var id in ids)
                {
                    var ph = arr.OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == id);
                    if (ph is null || J.Int(ph["roleId"]) != 0 || J.Int(ph["funcValue"]) != 0)
                        return (false, new RefineRes(V4Data.ErrCannotDestroyPhantom, new JsonArray(), new JsonArray()));
                    toRemove.Add(ph);
                }
                var basePhantomId = J.Int(toRemove[0]["phantomId"], 60000110);
                foreach (var ph in toRemove) arr.Remove(ph);
                var grants = new JsonArray();
                var addedWires = new JsonArray();
                var outCnt = ids.Count / 5;
                for (var i = 0; i < outCnt; i++)
                {
                    var nid = V4Data.NewPhantomIncrId(working);
                    var nph = new JsonObject
                    {
                        ["incrId"] = nid, ["phantomId"] = basePhantomId, ["level"] = 0, ["exp"] = 0, ["roleId"] = 0, ["pos"] = 0,
                        ["funcValue"] = 0, ["fetterGroupId"] = 1, ["stackCount"] = 1, ["addTime"] = S.NowMs() / 1000,
                        ["mainProps"] = new JsonArray { new JsonObject { ["propId"] = 7, ["val"] = 1800 } },
                        ["subProps"] = new JsonArray(),
                    };
                    arr.Add(nph);
                    grants.Add(new JsonObject { ["Id"] = basePhantomId, ["Count"] = 1, ["IncrId"] = nid });
                    addedWires.Add(V4Data.MakePhantomWire(nph));
                }
                return (true, new RefineRes(V4Data.OK, grants, addedWires));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["Items"] = res.Grants });
            ctx.Push(19009, new JsonObject { ["Reason"] = 1, ["PhantomItemList"] = res.AddedWires });
            var remIds = new JsonArray();
            foreach (var id in ids) remIds.Add(id);
            ctx.Push(23961, new JsonObject { ["PhantomItemIncrIdList"] = remIds });
        });

        // 22129 PhantomBatchOperRequest -> 24903 PhantomBatchOperResponse (Lock=0, Disuse=1, Reset=2)
        d.Register(22129, ctx =>
        {
            var rawIds = ctx.Req["IncrId"] as JsonArray;
            var oper = J.Int(ctx.Req["Oper"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount }); return; }
            if (rawIds is null || rawIds.Count == 0) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemInvalidParams }); return; }
            var idSet = rawIds.Select(x => J.Int(x)).Where(x => x > 0).ToHashSet();

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var hits = 0;
                foreach (var ph in V4Data.EnsureArr(working, "phantoms").OfType<JsonObject>())
                {
                    if (!idSet.Contains(J.Int(ph["incrId"]))) continue;
                    ph["funcValue"] = oper == 0 ? 1 : (oper == 1 ? 2 : 0);
                    hits++;
                }
                return (hits > 0, hits > 0 ? V4Data.OK : V4Data.ErrItemNotEnough);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : code) });
        });

        // 19644 PhantomSkinChangeRequest, 19709 LoadCalabashSkinInfoRequest, 16591 CalabashSkinTakeOnRequest, 28625 CalabashMsgRequest
        d.Register(19644, ctx =>
        {
            var incId = J.Int(ctx.Req["IncrId"]);
            var skinId = J.Int(ctx.Req["SkinId"]);
            var changeDefault = J.Bool(ctx.Req["ChangeDefault"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var ph = V4Data.EnsureArr(working, "phantoms").OfType<JsonObject>().FirstOrDefault(x => J.Int(x["incrId"]) == incId);
                if (ph is null) return (false, V4Data.ErrItemNotEnough);
                if (!changeDefault && skinId != 0 && S.BagCount(working, skinId) <= 0) return (false, V4Data.ErrItemNotEnough);
                ph["skinId"] = changeDefault ? 0 : skinId;
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : code });
        });
        d.Register(19709, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["SkinItemIds"] = V4Data.EnsureArr(p, "calabashSkins").DeepClone(), ["EquipSkinId"] = J.Int(p["calabashSkinId"]) });
        });
        d.Register(16591, ctx =>
        {
            var skinId = J.Int(ctx.Req["SkinId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (skinId != 0 && !V4Data.EnsureArr(working, "calabashSkins").Any(x => J.Int(x) == skinId) && S.BagCount(working, skinId) <= 0)
                    return (false, V4Data.ErrItemNotEnough);
                working["calabashSkinId"] = skinId;
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : code, ["SkinId"] = skinId });
        });
        d.Register(28625, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK });
        });

        // PhantomEquipGroup CRUD (17188/29614/24551/23423/19499)
        static JsonArray BuildGroupsWire(JsonObject p, int roleId)
        {
            var outArr = new JsonArray();
            var groups = V4Data.EnsureArr(V4Data.EnsureObj(p, "phantomGroups"), roleId.ToString());
            foreach (var g in groups.OfType<JsonObject>())
            {
                var ids = new JsonArray();
                foreach (var n in V4Data.EnsureArr(g, "ids")) ids.Add(J.Int(n));
                outArr.Add(new JsonObject { ["Name"] = J.Str(g["name"]), ["IncId"] = ids });
            }
            return outArr;
        }
        d.Register(17188, ctx =>
        {
            var p = ctx.OwnPlayer();
            var rid = J.Int(ctx.Req["RoleId"]);
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["PhantomEquipGroupInfos"] = BuildGroupsWire(p, rid) });
        });
        d.Register(29614, ctx =>
        {
            var rid = J.Int(ctx.Req["RoleId"]);
            var name = J.Str(ctx.Req["Name"]).Trim();
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (string.IsNullOrEmpty(name)) name = "Preset";
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.Role(working, rid) is null) return (false, new EquipRes(V4Data.ErrRoleNotActive, new JsonArray()));
                var groups = V4Data.EnsureArr(V4Data.EnsureObj(working, "phantomGroups"), rid.ToString());
                if (groups.Count >= 5) return (false, new EquipRes(V4Data.ErrItemInvalidParams, new JsonArray()));
                groups.Add(new JsonObject { ["name"] = name, ["ids"] = new JsonArray { 0, 0, 0, 0, 0 } });
                return (true, new EquipRes(V4Data.OK, BuildGroupsWire(working, rid)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams), ["PhantomEquipGroupInfos"] = res?.List ?? new JsonArray() });
        });
        d.Register(24551, ctx =>
        {
            var rid = J.Int(ctx.Req["RoleId"]);
            var idx = J.Int(ctx.Req["Index"]);
            var ids = ctx.Req["PhantomIncrIds"] as JsonArray ?? new JsonArray();
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var groups = V4Data.EnsureArr(V4Data.EnsureObj(working, "phantomGroups"), rid.ToString());
                if (idx < 0 || idx >= groups.Count || groups[idx] is not JsonObject g)
                    return (false, new EquipRes(V4Data.ErrItemInvalidParams, new JsonArray()));
                var copy = new JsonArray();
                foreach (var n in ids) copy.Add(J.Int(n));
                g["ids"] = copy;
                return (true, new EquipRes(V4Data.OK, BuildGroupsWire(working, rid)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams), ["PhantomEquipGroupInfos"] = res?.List ?? new JsonArray() });
        });
        d.Register(23423, ctx =>
        {
            var rid = J.Int(ctx.Req["RoleId"]);
            var idx = J.Int(ctx.Req["Index"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var groups = V4Data.EnsureArr(V4Data.EnsureObj(working, "phantomGroups"), rid.ToString());
                if (idx < 0 || idx >= groups.Count) return (false, new EquipRes(V4Data.ErrItemInvalidParams, new JsonArray()));
                groups.RemoveAt(idx);
                return (true, new EquipRes(V4Data.OK, BuildGroupsWire(working, rid)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams), ["PhantomEquipGroupInfos"] = res?.List ?? new JsonArray() });
        });
        d.Register(19499, ctx =>
        {
            var rid = J.Int(ctx.Req["RoleId"]);
            var idx = J.Int(ctx.Req["Index"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var groups = V4Data.EnsureArr(V4Data.EnsureObj(working, "phantomGroups"), rid.ToString());
                if (idx < 0 || idx >= groups.Count || groups[idx] is not JsonObject g)
                    return (false, new EquipRes(V4Data.ErrItemInvalidParams, new JsonArray()));
                var list = V4Data.EnsureArr(working, "phantoms").OfType<JsonObject>().ToList();
                foreach (var ph in list) if (J.Int(ph["roleId"]) == rid) { ph["roleId"] = 0; ph["pos"] = 0; }
                var gIds = V4Data.EnsureArr(g, "ids");
                for (var i = 0; i < Math.Min(5, gIds.Count); i++)
                {
                    var pid = J.Int(gIds[i]);
                    if (pid <= 0) continue;
                    var ph = list.FirstOrDefault(x => J.Int(x["incrId"]) == pid);
                    if (ph != null) { ph["roleId"] = rid; ph["pos"] = i + 1; }
                }
                return (true, new EquipRes(V4Data.OK, BuildPhantomEquipInfos(working)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams), ["EquipInfoList"] = res?.List ?? new JsonArray() });
        });
    }

    sealed record WeaponUpResult(int Code, int Level, int Exp, JsonObject RefundMap, JsonArray Updated, JsonArray Removed, JsonArray RemovedWeapons);
    sealed record WeaponBreachRes(int Code, int Breach, JsonArray Updated, JsonArray Removed);
    sealed record WeaponResonRes(int Code, int Refine, JsonArray Updated, JsonArray Removed, JsonArray RemovedWeapons);
    sealed record EquipRes(int Code, JsonArray List);
    sealed record PhantomUpRes(int Code, JsonObject? Wire, JsonObject RefundMap, JsonArray Updated, JsonArray Removed);
    sealed record PhantomSingleRes(int Code, JsonObject? Wire, JsonArray Updated, JsonArray Removed);
    sealed record RefineRes(int Code, JsonArray Grants, JsonArray AddedWires);
}
