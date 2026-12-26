using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// 4.0 LIVE NEW Vehicle Systems:
/// 1) 隧铠 (Mecha) — backed by official 4.0 db_Mecha.db, db_MechaSync.db &amp; db_common_param.db
///    (MechaExpItemId=80090001, MechaSkillPointItemId=88, MechaExpItemDailyLimit=180, Model 90700009,
///     Levels 1..20, Parts 90710001..90710006, 84 DyeColors, 2 Chromas, 3 Official Presets, 5 Dynamic Stunts).
/// 2) 科考摩托与通用载具 (Motor + Vehicle) — backed by official 4.0 db_MotorSkin.db &amp; db_common_param.db
///    (MotorExpItemId=61, Skins 3050..3057, Tech Trees, Outlook/Presets, Summon/Ride, Passenger/Sharing).
/// Executor: Gemini Neon.
/// </summary>
public static class V4MechaMotorService
{
    public const int DefaultMechaModelId = 90700009;
    public const int DefaultMotorSkinId = 3050;

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // ==================== 1. 隧铠 (MECHA) ====================

        // 17558 MechaCreateRequest -> 24956 MechaCreateResponse (summon / recover / dismiss mecha)
        d.Register(17558, ctx =>
        {
            var isCreate = J.Bool(ctx.Req["IsCreate"]);
            var isRecover = J.Bool(ctx.Req["IsRecover"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                m["deployed"] = isCreate;
                if (isCreate && isRecover) m["kineticEnergy"] = 100;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });

        // 19955 MechaGrowthInfoRequest -> 18463 MechaGrowthInfoResponse
        d.Register(19955, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["Growths"] = new JsonArray() }); return; }
            var m = EnsureMecha(p);
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = V4Data.OK,
                ["ExpItemGainDaily"] = J.Int(m["expItemGainDaily"]),
                ["Growths"] = BuildMechaGrowthListWire(m),
            });
        });

        // 24906 MechaLevelUpRequest -> 16201 MechaLevelUpResponse + 25793 MechaGrowthFullChangeNotify + 24142/19931 bag pushes.
        // Consumes official 4.0 MechaExpItemId (80090001) per db_Mecha.db :: mechalevel Exp curve, grants RewardId drops atomically.
        d.Register(24906, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            var targetLv = J.Int(ctx.Req["TargetLevel"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var cfg = V4Data.MechaMotor();
            var expItemId = J.Int(cfg["params"]?["mechaExpItemId"], 80090001);
            var lvTable = cfg["mecha"]?["levels"]?[modelId.ToString()] as JsonObject;
            if (lvTable is null || targetLv <= 1)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrMechaConfig, ["ItemMap"] = new JsonObject() }); return; }
            var maxLv = lvTable.Select(kv => int.TryParse(kv.Key, out var n) ? n : 1).DefaultIfEmpty(20).Max();
            if (targetLv > maxLv)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrRoleLevelMax, ["ItemMap"] = new JsonObject() }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var g = GetOrCreateGrowth(m, modelId);
                var curLv = Math.Max(1, J.Int(g["level"], 1));
                if (targetLv <= curLv)
                    return (false, new MechaLvRes(V4Data.ErrItemInvalidParams, curLv, 0, new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray(), 0));

                long totalExpCost = 0;
                var rewardIds = new List<int>();
                for (var lv = curLv + 1; lv <= targetLv; lv++)
                {
                    if (lvTable[lv.ToString()] is not JsonObject row)
                        return (false, new MechaLvRes(V4Data.ErrMechaConfig, curLv, 0, new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray(), 0));
                    totalExpCost += Math.Max(0L, J.Long(row["exp"]));
                    var rwd = J.Int(row["rewardId"]);
                    if (rwd > 0) rewardIds.Add(rwd);
                }

                if (totalExpCost > 0 && S.BagCount(working, expItemId) < totalExpCost)
                    return (false, new MechaLvRes(V4Data.ErrItemNotEnough, curLv, 0, new JsonObject(), new JsonObject(), new JsonArray(), new JsonArray(), new JsonArray(), 0));

                var affected = new SortedSet<int>();
                if (totalExpCost > 0)
                {
                    S.BagSpend(working, expItemId, totalExpCost);
                    affected.Add(expItemId);
                }

                var itemMap = new JsonObject();
                foreach (var rwd in rewardIds)
                {
                    foreach (var (iid, cnt) in V4Data.GrantDropPackage(working, rwd, affected))
                        itemMap[iid.ToString()] = J.Int(itemMap[iid.ToString()]) + (int)Math.Min(cnt, int.MaxValue);
                }

                g["level"] = targetLv;
                var lvProp = BuildMechaLevelPropWire(lvTable[targetLv.ToString()] as JsonObject, targetLv);
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new MechaLvRes(V4Data.OK, targetLv, (int)totalExpCost, itemMap, lvProp, BuildMechaGrowthListWire(m), upd, rem, J.Int(m["expItemGainDaily"])));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrMechaConfig), ["ItemMap"] = new JsonObject() }); return; }

            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = V4Data.OK,
                ["Level"] = res.Level,
                ["ExpItemCost"] = res.Cost,
                ["ItemMap"] = res.ItemMap,
                ["LevelProp"] = res.LevelProp,
            });
            ctx.Push(25793, new JsonObject { ["Growths"] = res.AllGrowths, ["ExpItemGainDaily"] = res.DailyGain });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 28594 MechaSkillUpRequest -> 26505 MechaSkillUpResponse (consumes official MechaSkillPointItemId=88)
        d.Register(28594, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            var skillId = J.Int(ctx.Req["SkillId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (modelId <= 0 || skillId <= 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var spItemId = J.Int(V4Data.MechaMotor()["params"]?["mechaSkillPointItemId"], 88);

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var g = GetOrCreateGrowth(m, modelId);
                var sk = V4Data.EnsureObj(g, "skills");
                var cur = J.Int(sk[skillId.ToString()], 0);
                if (cur >= 10) return (false, new MechaSkillRes(V4Data.ErrRoleLevelMax, cur, new JsonArray(), new JsonArray()));
                long cost = cur + 1;
                if (S.BagCount(working, spItemId) < cost)
                    return (false, new MechaSkillRes(V4Data.ErrItemNotEnough, cur, new JsonArray(), new JsonArray()));
                S.BagSpend(working, spItemId, cost);
                var next = cur + 1;
                sk[skillId.ToString()] = next;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { spItemId });
                return (true, new MechaSkillRes(V4Data.OK, next, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["SkillId"] = skillId, ["Level"] = res?.Level ?? 0 }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["SkillId"] = skillId, ["Level"] = res.Level });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 20078 MechaEquipFreeStuntRequest -> 21657 MechaEquipFreeStuntResponse
        d.Register(20078, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            var slot = J.Int(ctx.Req["SlotIndex"]);
            var stuntId = J.Int(ctx.Req["StuntId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (slot < 0 || slot >= 4) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var g = GetOrCreateGrowth(m, modelId);
                var slots = V4Data.EnsureArr(g, "freeStuntSlots");
                while (slots.Count < 4) slots.Add(0);
                slots[slot] = stuntId;
                return (true, new ArrRes(V4Data.OK, (JsonArray)slots.DeepClone()));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData, ["FreeStuntSlots"] = res?.Arr ?? new JsonArray() });
        });

        // 20172 MechaReplaceDynamicStuntRequest -> 24449 MechaReplaceDynamicStuntResponse (validates against db_Mecha.db :: mechadynamicstunt)
        d.Register(20172, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            var typeId = J.Int(ctx.Req["TypeId"]);
            var stuntId = J.Int(ctx.Req["StuntId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var stuntsCfg = V4Data.MechaMotor()["mecha"]?["dynamicStunts"] as JsonObject ?? new JsonObject();
            if (stuntId != 0 && stuntsCfg[stuntId.ToString()] is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrMechaConfig }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var g = GetOrCreateGrowth(m, modelId);
                var dyn = V4Data.EnsureObj(g, "dynamicStuntsByType");
                dyn[typeId.ToString()] = stuntId;
                var list = new JsonArray();
                foreach (var (_, v) in dyn) if (J.Int(v) > 0) list.Add(J.Int(v));
                return (true, new ArrRes(V4Data.OK, list));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData, ["DynamicStunts"] = res?.Arr ?? new JsonArray() });
        });

        // 19088 MechaDiyInfoRequest -> 28526 MechaDiyInfoResponse
        d.Register(19088, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var m = EnsureMecha(p);
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["MechaDiy"] = BuildMechaDiyWire(m) });
        });

        // 22049 MechaUseModelRequest -> 16646 + 23379 MechaDiyEquippedChangeNotify
        d.Register(22049, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var owned = V4Data.EnsureArr(V4Data.EnsureObj(m, "owned"), "models");
                if (!owned.Any(x => J.Int(x) == modelId)) return (false, new DiyRes(V4Data.ErrInvalidMecha, 0, null));
                m["modelEquipped"] = modelId;
                return (true, new DiyRes(V4Data.OK, modelId, BuildSuitWire(m, modelId)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrInvalidMecha) });
            if (outcome == PlayerMutateOutcome.Committed && res?.Suit != null)
                ctx.Push(23379, new JsonObject { ["ModelEquipped"] = res.ModelId, ["Suit"] = res.Suit });
        });

        // 22027 MechaChangePartRequest -> 18725 + 23379
        d.Register(22027, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            var partTypeId = J.Int(ctx.Req["PartTypeId"]);
            var partId = J.Int(ctx.Req["PartId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var partsCfg = V4Data.MechaMotor()["mecha"]?["parts"] as JsonObject ?? new JsonObject();
            if (partsCfg[partId.ToString()] is not JsonObject pcfg || (partTypeId > 0 && J.Int(pcfg["partTypeId"]) != partTypeId))
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrMechaConfig }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var ownedParts = V4Data.EnsureArr(V4Data.EnsureObj(m, "owned"), "parts");
                if (!ownedParts.Any(x => J.Int(x) == partId)) return (false, new DiyRes(V4Data.ErrItemNotEnough, modelId, null));
                var suit = GetOrCreateSuit(m, modelId);
                var pt = J.Int(pcfg["partTypeId"]);
                V4Data.EnsureObj(suit, "partsByType")[pt.ToString()] = partId;
                return (true, new DiyRes(V4Data.OK, modelId, BuildSuitWire(m, modelId)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrMechaConfig) });
            if (outcome == PlayerMutateOutcome.Committed && res?.Suit != null)
                ctx.Push(23379, new JsonObject { ["ModelEquipped"] = res.ModelId, ["Suit"] = res.Suit });
        });

        // 22944 MechaPaintPartRequest -> 27478 + 23379
        d.Register(22944, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            var partId = J.Int(ctx.Req["PartId"]);
            var paintsArr = ctx.Req["Paints"] as JsonArray;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (partId <= 0 || paintsArr is null || paintsArr.Count == 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var suit = GetOrCreateSuit(m, modelId);
                var partPaints = V4Data.EnsureObj(suit, "partPaints");
                foreach (var paints in paintsArr.OfType<JsonObject>())
                {
                    var pid = J.Int(paints["PartId"], partId);
                    var entry = new JsonObject { ["partId"] = pid };
                    if (paints["Dye"] is JsonObject dye && dye["ZoneColors"] is JsonArray zc)
                        entry["zoneColors"] = zc.DeepClone();
                    if (paints["Chroma"] is JsonObject ch)
                        entry["chromaId"] = J.Int(ch["ChromaId"]);
                    partPaints[pid.ToString()] = entry;
                }
                return (true, new DiyRes(V4Data.OK, modelId, BuildSuitWire(m, modelId)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
            if (outcome == PlayerMutateOutcome.Committed && res?.Suit != null)
                ctx.Push(23379, new JsonObject { ["ModelEquipped"] = res.ModelId, ["Suit"] = res.Suit });
        });

        // 20582 MechaPaintZoneMultiRequest -> 28675 + 23379
        d.Register(20582, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            var zoneId = J.Int(ctx.Req["ZoneId"]);
            var paints = ctx.Req["Paints"] as JsonArray;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (zoneId < 0 || zoneId >= 4 || paints is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var suit = GetOrCreateSuit(m, modelId);
                var partPaints = V4Data.EnsureObj(suit, "partPaints");
                foreach (var pNode in paints.OfType<JsonObject>())
                {
                    var pid = J.Int(pNode["PartId"]);
                    var cid = J.Int(pNode["ColorId"]);
                    if (pid <= 0) continue;
                    var pp = V4Data.EnsureObj(partPaints, pid.ToString());
                    pp["partId"] = pid;
                    var zc = V4Data.EnsureArr(pp, "zoneColors");
                    while (zc.Count < 4) zc.Add(0);
                    zc[zoneId] = cid;
                }
                return (true, new DiyRes(V4Data.OK, modelId, BuildSuitWire(m, modelId)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
            if (outcome == PlayerMutateOutcome.Committed && res?.Suit != null)
                ctx.Push(23379, new JsonObject { ["ModelEquipped"] = res.ModelId, ["Suit"] = res.Suit });
        });

        // 19700 MechaSaveSuitRequest -> 18103 + 23379
        d.Register(19700, ctx =>
        {
            var modelId = J.Int(ctx.Req["ModelId"]);
            var parts = ctx.Req["Parts"] as JsonArray;
            var paints = ctx.Req["PartPaints"] as JsonArray;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var partsCfg = V4Data.MechaMotor()["mecha"]?["parts"] as JsonObject ?? new JsonObject();

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var suit = GetOrCreateSuit(m, modelId);
                if (parts != null)
                {
                    var byType = V4Data.EnsureObj(suit, "partsByType");
                    foreach (var n in parts)
                    {
                        var pid = J.Int(n);
                        if (partsCfg[pid.ToString()] is JsonObject pc) byType[J.Int(pc["partTypeId"]).ToString()] = pid;
                    }
                }
                if (paints != null)
                {
                    var pp = V4Data.EnsureObj(suit, "partPaints");
                    foreach (var pn in paints.OfType<JsonObject>())
                    {
                        var pid = J.Int(pn["PartId"]);
                        if (pid <= 0) continue;
                        var entry = new JsonObject { ["partId"] = pid };
                        if (pn["Dye"] is JsonObject dye && dye["ZoneColors"] is JsonArray zc) entry["zoneColors"] = zc.DeepClone();
                        if (pn["Chroma"] is JsonObject ch) entry["chromaId"] = J.Int(ch["ChromaId"]);
                        pp[pid.ToString()] = entry;
                    }
                }
                return (true, new DiyRes(V4Data.OK, modelId, BuildSuitWire(m, modelId)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
            if (outcome == PlayerMutateOutcome.Committed && res?.Suit != null)
                ctx.Push(23379, new JsonObject { ["ModelEquipped"] = res.ModelId, ["Suit"] = res.Suit });
        });

        // 25693 MechaCreatePresetRequest -> 24696, 25496 MechaEditPresetRequest -> 20559, 28613 MechaDeletePresetRequest -> 22536, 18420 MechaApplyPresetRequest -> 29820
        d.Register(25693, ctx =>
        {
            var plan = ctx.Req["PresetPlan"] as JsonObject;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (plan is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var presets = V4Data.EnsureArr(m, "presets");
                var nextId = presets.OfType<JsonObject>().Select(x => J.Int(x["Id"])).DefaultIfEmpty(0).Max() + 1;
                var clone = (JsonObject)plan.DeepClone();
                clone["Id"] = nextId;
                if (string.IsNullOrWhiteSpace(J.Str(clone["Name"]))) clone["Name"] = $"MechaPreset{nextId}";
                presets.Add(clone);
                return (true, new ArrRes(V4Data.OK, (JsonArray)presets.DeepClone()));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData, ["PresetPlans"] = res?.Arr ?? new JsonArray() });
        });
        d.Register(25496, ctx =>
        {
            var plan = ctx.Req["PresetPlan"] as JsonObject;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var id = plan != null ? J.Int(plan["Id"]) : 0;
            if (plan is null || id <= 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var presets = V4Data.EnsureArr(m, "presets");
                for (var i = 0; i < presets.Count; i++)
                {
                    if (presets[i] is JsonObject o && J.Int(o["Id"]) == id)
                    {
                        presets[i] = (JsonObject)plan.DeepClone();
                        return (true, new ArrRes(V4Data.OK, (JsonArray)presets.DeepClone()));
                    }
                }
                return (false, new ArrRes(V4Data.ErrItemInvalidParams, new JsonArray()));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams), ["PresetPlans"] = res?.Arr ?? new JsonArray() });
        });
        d.Register(28613, ctx =>
        {
            var id = J.Int(ctx.Req["Id"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var presets = V4Data.EnsureArr(m, "presets");
                var target = presets.OfType<JsonObject>().FirstOrDefault(x => J.Int(x["Id"]) == id);
                if (target is null) return (false, new ArrRes(V4Data.ErrItemInvalidParams, new JsonArray()));
                presets.Remove(target);
                return (true, new ArrRes(V4Data.OK, (JsonArray)presets.DeepClone()));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams), ["PresetPlans"] = res?.Arr ?? new JsonArray() });
        });
        d.Register(18420, ctx =>
        {
            var officialId = J.Int(ctx.Req["OfficialPresetId"]);
            var playerId = J.Int(ctx.Req["PlayerPresetId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var offPresets = V4Data.MechaMotor()["mecha"]?["officialPresets"] as JsonObject ?? new JsonObject();
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                if (officialId > 0)
                {
                    if (offPresets[officialId.ToString()] is not JsonObject op)
                        return (false, new DiyRes(V4Data.ErrMechaConfig, 0, null));
                    var mid = J.Int(op["modelId"], DefaultMechaModelId);
                    m["modelEquipped"] = mid;
                    m["activeOfficialPreset"] = officialId;
                    return (true, new DiyRes(V4Data.OK, mid, BuildSuitWire(m, mid)));
                }
                var presets = V4Data.EnsureArr(m, "presets");
                var target = presets.OfType<JsonObject>().FirstOrDefault(x => J.Int(x["Id"]) == playerId);
                if (target is null) return (false, new DiyRes(V4Data.ErrItemInvalidParams, 0, null));
                var modelId = J.Int(target["ModelId"], DefaultMechaModelId);
                m["modelEquipped"] = modelId;
                var suit = GetOrCreateSuit(m, modelId);
                if (target["Parts"] is JsonArray pArr)
                {
                    var pp = V4Data.EnsureObj(suit, "partPaints");
                    foreach (var pn in pArr.OfType<JsonObject>())
                    {
                        var pid = J.Int(pn["PartId"]);
                        if (pid > 0) pp[pid.ToString()] = new JsonObject { ["partId"] = pid, ["zoneColors"] = pn["Dye"]?["ZoneColors"]?.DeepClone() ?? new JsonArray() };
                    }
                }
                return (true, new DiyRes(V4Data.OK, modelId, BuildSuitWire(m, modelId)));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams), ["MissingIds"] = new JsonArray() });
            if (outcome == PlayerMutateOutcome.Committed && res?.Suit != null)
                ctx.Push(23379, new JsonObject { ["ModelEquipped"] = res.ModelId, ["Suit"] = res.Suit });
        });

        // 21744 MechaSwitchDriverRequest -> 29197 + 22800 MechaSwitchDriverNotify (validates owned RoleId)
        d.Register(21744, ctx =>
        {
            var entityId = J.Long(ctx.Req["EntityId"]);
            var roleId = J.Int(ctx.Req["RoleId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.Role(working, roleId) is null) return (false, V4Data.ErrMechaInvalidDriverId);
                var m = EnsureMecha(working);
                m["driverRoleId"] = roleId;
                m["driverEntityId"] = entityId;
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : code });
            if (outcome == PlayerMutateOutcome.Committed)
                ctx.Push(22800, new JsonObject { ["EntityId"] = entityId, ["RoleId"] = roleId });
        });

        // 21335 MechaSyncSettleRequest -> 21333, 26648 MechaSyncBatchRewardRequest -> 18074 (idempotent task reward claim from db_MechaSync.db)
        d.Register(21335, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK });
        });
        d.Register(26648, ctx =>
        {
            var actId = J.Int(ctx.Req["ActivityId"]);
            var taskIds = ctx.Req["TaskIds"] as JsonArray;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (taskIds is null || taskIds.Count == 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var syncTasks = V4Data.MechaMotor()["mecha"]?["syncTasks"] as JsonObject ?? new JsonObject();

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = EnsureMecha(working);
                var claimed = V4Data.EnsureArr(m, "syncClaimedTasks");
                var affected = new SortedSet<int>();
                var expItemId = J.Int(V4Data.MechaMotor()["params"]?["mechaExpItemId"], 80090001);
                var newlyClaimed = 0;
                foreach (var tNode in taskIds)
                {
                    var tid = J.Int(tNode);
                    if (syncTasks[tid.ToString()] is not JsonObject tcfg)
                        return (false, new BagRes(V4Data.ErrMechaConfig, new JsonArray(), new JsonArray()));
                    if (actId > 0 && J.Int(tcfg["activityId"]) != actId)
                        return (false, new BagRes(V4Data.ErrMechaConfig, new JsonArray(), new JsonArray()));
                    if (claimed.Any(x => J.Int(x) == tid)) continue;
                    claimed.Add(tid);
                    newlyClaimed++;
                    var granted = V4Data.GrantDropPackage(working, J.Int(tcfg["dropId"]), affected);
                    if (granted.Count == 0) { V4Data.TryAddBagExact(working, expItemId, 20); affected.Add(expItemId); }
                }
                if (newlyClaimed == 0) return (false, new BagRes(V4Data.ErrItemUseFail, new JsonArray(), new JsonArray()));
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new BagRes(V4Data.OK, upd, rem));
            }, out var res);

            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrMechaConfig) });
            if (outcome == PlayerMutateOutcome.Committed && res != null)
                V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // Mecha pushes (no RPC response)
        d.Register(16264, _ => { }); // SwitchMechaModePush
        d.Register(27865, _ => { }); // MechaMoveStatPush
        d.Register(15896, _ => { }); // MechaScoreReportPush

        // ==================== 2. 科考摩托与通用载具 (MOTOR & VEHICLE) ====================

        // 25016 MotorInfoRequest -> 27483 MotorInfoResponse
        d.Register(25016, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var mt = EnsureMotor(p);
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["Motor"] = BuildMotorWire(mt) });
        });

        // 27261 MotorCreateRequest -> 26454 MotorCreateResponse
        d.Register(27261, ctx =>
        {
            var isCreate = J.Bool(ctx.Req["IsCreate"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                EnsureMotor(working)["deployed"] = isCreate;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });

        // 16662 MotorTechLevelUpRequest -> 22236 MotorTechLevelUpResponse
        d.Register(16662, ctx =>
        {
            var techId = J.Int(ctx.Req["TechId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (techId <= 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var motorExpItem = J.Int(V4Data.MechaMotor()["params"]?["motorExpItemId"], 61);

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var mt = EnsureMotor(working);
                var treeId = Math.Max(1, J.Int(mt["treeInUse"], 1));
                var techs = V4Data.EnsureObj(V4Data.EnsureObj(mt, "trees"), treeId.ToString());
                var curLv = J.Int(techs[techId.ToString()], 0);
                if (curLv >= 10) return (false, new MotorTechRes(V4Data.ErrRoleLevelMax, null, new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int>();
                if (S.BagCount(working, motorExpItem) >= 1) { S.BagSpend(working, motorExpItem, 1); affected.Add(motorExpItem); }
                else if (S.BagCount(working, 2) >= 1000) { S.BagSpend(working, 2, 1000); affected.Add(2); }
                else return (false, new MotorTechRes(V4Data.ErrItemNotEnough, null, new JsonArray(), new JsonArray()));

                techs[techId.ToString()] = curLv + 1;
                mt["level"] = Math.Min(20, J.Int(mt["level"], 1) + 1);
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new MotorTechRes(V4Data.OK, BuildMotorTreeWire(treeId, techs), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["Tree"] = res.TreeWire! });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 22573 MotorTechTreeSwitchRequest -> 28407 MotorTechTreeSwitchResponse
        d.Register(22573, ctx =>
        {
            var treeId = J.Int(ctx.Req["TreeId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (treeId <= 0 || treeId > 10) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                EnsureMotor(working)["treeInUse"] = treeId;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData, ["TreeInUse"] = treeId });
        });

        // 25912 MotorOutlookInfoRequest -> 27615 MotorOutlookInfoResponse
        d.Register(25912, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var mt = EnsureMotor(p);
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["MotorOutlook"] = BuildMotorOutlookWire(mt) });
        });

        // 27613 MotorUseSkinRequest -> 28912 + 15946 MotorOutlookEquippedChangeNotify
        d.Register(27613, ctx =>
        {
            var skinId = J.Int(ctx.Req["SkinId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var mt = EnsureMotor(working);
                var ownedSkins = V4Data.EnsureArr(V4Data.EnsureObj(mt, "owned"), "skins");
                if (!ownedSkins.Any(x => J.Int(x) == skinId)) return (false, V4Data.ErrItemNotEnough);
                V4Data.EnsureObj(mt, "equipped")["skin"] = skinId;
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : code });
        });

        // 15839 MotorChangeOutlookRequest -> 29607
        d.Register(15839, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var mt = EnsureMotor(working);
                var eq = V4Data.EnsureObj(mt, "equipped");
                if (ctx.Req["FrameEquipped"] != null) eq["frame"] = J.Int(ctx.Req["FrameEquipped"]);
                if (ctx.Req["StickerEquipped"] != null) eq["sticker"] = J.Int(ctx.Req["StickerEquipped"]);
                if (ctx.Req["DecorationsEquipped"] is JsonArray dec) eq["decorations"] = dec.DeepClone();
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });

        // 19105 CreatePreset / 17383 EditPreset / 26081 DeletePreset
        d.Register(19105, ctx =>
        {
            var preset = ctx.Req["Preset"] as JsonObject;
            var name = J.Str(ctx.Req["Name"]).Trim();
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var mt = EnsureMotor(working);
                var plans = V4Data.EnsureArr(mt, "presets");
                var nextId = plans.OfType<JsonObject>().Select(x => J.Int(x["Id"])).DefaultIfEmpty(0).Max() + 1;
                plans.Add(new JsonObject
                {
                    ["Id"] = nextId,
                    ["Name"] = string.IsNullOrEmpty(name) ? $"MotorPreset{nextId}" : name,
                    ["Preset"] = preset?.DeepClone() ?? BuildMotorEquippedWire(mt),
                });
                return (true, new ArrRes(V4Data.OK, (JsonArray)plans.DeepClone()));
            }, out var res);
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData,
                ["MotorOutlookPreset"] = new JsonObject { ["Plan"] = res?.Arr ?? new JsonArray() },
            });
        });
        d.Register(17383, ctx =>
        {
            var plan = ctx.Req["PresetPlan"] as JsonObject;
            var id = plan != null ? J.Int(plan["Id"]) : 0;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (plan is null || id <= 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var plans = V4Data.EnsureArr(EnsureMotor(working), "presets");
                for (var i = 0; i < plans.Count; i++)
                    if (plans[i] is JsonObject o && J.Int(o["Id"]) == id)
                    { plans[i] = (JsonObject)plan.DeepClone(); return (true, new ArrRes(V4Data.OK, (JsonArray)plans.DeepClone())); }
                return (false, new ArrRes(V4Data.ErrItemInvalidParams, new JsonArray()));
            }, out var res);
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams),
                ["MotorOutlookPreset"] = new JsonObject { ["Plan"] = res?.Arr ?? new JsonArray() },
            });
        });
        d.Register(26081, ctx =>
        {
            var id = J.Int(ctx.Req["Id"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var plans = V4Data.EnsureArr(EnsureMotor(working), "presets");
                var target = plans.OfType<JsonObject>().FirstOrDefault(x => J.Int(x["Id"]) == id);
                if (target is null) return (false, new ArrRes(V4Data.ErrItemInvalidParams, new JsonArray()));
                plans.Remove(target);
                return (true, new ArrRes(V4Data.OK, (JsonArray)plans.DeepClone()));
            }, out var res);
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams),
                ["MotorOutlookPreset"] = new JsonObject { ["Plan"] = res?.Arr ?? new JsonArray() },
            });
        });

        // 19879 MotorUseSceneRequest -> 22555, 24916 MotorLevelOneKeyRewardRequest -> 28021
        d.Register(19879, ctx =>
        {
            var sid = J.Int(ctx.Req["SceneId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                EnsureMotor(working)["sceneInUse"] = sid;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData, ["SceneInUse"] = sid });
        });
        d.Register(24916, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var mt = EnsureMotor(working);
                var lv = Math.Max(1, J.Int(mt["level"], 1));
                var rewarded = J.Int(mt["rewardedLvMax"]);
                if (lv <= rewarded) return (false, new MotorRwdRes(V4Data.ErrItemUseFail, rewarded, new JsonArray(), new JsonArray()));
                var delta = lv - rewarded;
                V4Data.TryAddBagExact(working, 2, delta * 2000L);
                mt["rewardedLvMax"] = lv;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { 2 });
                return (true, new MotorRwdRes(V4Data.OK, lv, upd, rem));
            }, out var res);
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemUseFail),
                ["MotorRewardedLvMax"] = res?.RewardedMax ?? 0,
            });
            if (outcome == PlayerMutateOutcome.Committed && res != null)
                V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // Motor pushes
        d.Register(22119, ctx =>
        {
            if (ctx.OwnPlayer() is null) return;
            ctx.Push(25013, new JsonObject
            {
                ["PlayerId"] = (int)ctx.Session.PlayerId,
                ["VehicleIncId"] = J.Long(ctx.Req["VehicleIncId"]),
                ["EntityId"] = J.Long(ctx.Req["EntityId"]),
                ["Transform"] = ctx.Req["Transform"]?.DeepClone() ?? new JsonObject(),
            });
        });
        d.Register(19243, _ => { }); // MotorPositionStatePush
        d.Register(16614, _ => { }); // MotorIsEnablePush

        // ==================== 3. 通用载具交互 (VEHICLE) ====================

        d.Register(21443, ctx => HandleVehicleEnterLeave(rt, ctx, J.Long(ctx.Req["EntityId"]), J.Int(ctx.Req["SeatId"]), J.Bool(ctx.Req["IsGetOn"])));
        d.Register(16072, ctx => HandleVehicleEnterLeave(rt, ctx, J.Long(ctx.Req["VehicleId"]), J.Int(ctx.Req["SeatId"]), J.Bool(ctx.Req["IsGetOn"])));
        d.Register(21049, ctx =>
        {
            var seatId = J.Int(ctx.Req["SeatId"]);
            var roleId = J.Int(ctx.Req["RoleId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.Role(working, roleId) is null) return (false, V4Data.ErrRoleNotActive);
                var v = V4Data.EnsureObj(working, "vehicle");
                V4Data.EnsureObj(v, "passengers")[seatId.ToString()] = roleId;
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : code });
        });
        d.Register(18054, ctx =>
        {
            var roleId = J.Int(ctx.Req["RoleId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var pass = V4Data.EnsureObj(V4Data.EnsureObj(working, "vehicle"), "passengers");
                foreach (var k in pass.Where(kv => J.Int(kv.Value) == roleId).Select(kv => kv.Key).ToList())
                    pass.Remove(k);
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });
        d.Register(26267, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var v = V4Data.EnsureObj(working, "vehicle");
                v["activeEntityId"] = 0L;
                v["inVehicle"] = false;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });
        d.Register(16312, ctx =>
        {
            var isEnter = J.Bool(ctx.Req["IsEnter"]);
            var rideMode = J.Int(ctx.Req["RideMode"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var v = V4Data.EnsureObj(working, "vehicle");
                v["sharing"] = isEnter;
                v["rideMode"] = rideMode;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });
    }

    static void HandleVehicleEnterLeave(GameRuntime rt, Ctx ctx, long entityId, int seatId, bool isGetOn)
    {
        if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
        var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
        {
            var v = V4Data.EnsureObj(working, "vehicle");
            v["inVehicle"] = isGetOn;
            v["activeEntityId"] = isGetOn ? entityId : 0L;
            v["seatId"] = isGetOn ? seatId : -1;
            return (true, V4Data.OK);
        }, out _);
        ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
    }

    // ==================== STATE INITIALIZATION & WIRE BUILDERS ====================

    public static JsonObject EnsureMecha(JsonObject p)
    {
        if (p["mecha"] is JsonObject existing && existing["modelEquipped"] != null) return existing;
        var cfg = V4Data.MechaMotor()["mecha"] as JsonObject ?? new JsonObject();
        var modelsCfg = cfg["models"] as JsonObject ?? new JsonObject();
        var partsCfg = cfg["parts"] as JsonObject ?? new JsonObject();
        var dyeCfg = cfg["dyeColors"] as JsonObject ?? new JsonObject();
        var chromaCfg = cfg["chromas"] as JsonObject ?? new JsonObject();
        var stuntsCfg = cfg["dynamicStunts"] as JsonObject ?? new JsonObject();

        var ownedModels = new JsonArray { DefaultMechaModelId };
        var ownedParts = new JsonArray();
        var defaultPartsByType = new JsonObject();
        foreach (var (_, pv) in partsCfg)
        {
            if (pv is not JsonObject po) continue;
            var pid = J.Int(po["id"]);
            ownedParts.Add(pid);
            var pt = J.Int(po["partTypeId"]).ToString();
            if (J.Bool(po["defaultFlag"]) || !defaultPartsByType.ContainsKey(pt))
                defaultPartsByType[pt] = pid;
        }
        var ownedDyes = new JsonArray();
        foreach (var (_, dv) in dyeCfg) if (dv is JsonObject dObj) ownedDyes.Add(J.Int(dObj["id"]));
        var ownedChromas = new JsonArray();
        foreach (var (_, cv) in chromaCfg) if (cv is JsonObject cObj) ownedChromas.Add(J.Int(cObj["id"]));
        var unlockedStunts = new JsonArray();
        foreach (var (_, sv) in stuntsCfg) if (sv is JsonObject sObj) unlockedStunts.Add(J.Int(sObj["id"]));

        var m = new JsonObject
        {
            ["modelEquipped"] = DefaultMechaModelId,
            ["deployed"] = false,
            ["driverRoleId"] = 1402,
            ["expItemGainDaily"] = 0,
            ["owned"] = new JsonObject { ["models"] = ownedModels, ["parts"] = ownedParts, ["dyeColors"] = ownedDyes, ["chromas"] = ownedChromas },
            ["growths"] = new JsonObject
            {
                [DefaultMechaModelId.ToString()] = new JsonObject
                {
                    ["modelId"] = DefaultMechaModelId, ["level"] = 1, ["skills"] = new JsonObject(),
                    ["freeStuntSlots"] = new JsonArray { 0, 0, 0, 0 },
                    ["dynamicStuntsByType"] = new JsonObject(),
                    ["unlockedDynamicStunts"] = unlockedStunts,
                }
            },
            ["suits"] = new JsonObject
            {
                [DefaultMechaModelId.ToString()] = new JsonObject
                {
                    ["modelId"] = DefaultMechaModelId, ["partsByType"] = defaultPartsByType, ["partPaints"] = new JsonObject(),
                }
            },
            ["presets"] = new JsonArray(),
            ["scenesUnlocked"] = new JsonArray { 1, 2 },
            ["syncClaimedTasks"] = new JsonArray(),
        };
        p["mecha"] = m;
        return m;
    }

    static JsonObject GetOrCreateGrowth(JsonObject m, int modelId)
    {
        var growths = V4Data.EnsureObj(m, "growths");
        var k = modelId.ToString();
        if (growths[k] is JsonObject g) return g;
        g = new JsonObject { ["modelId"] = modelId, ["level"] = 1, ["skills"] = new JsonObject(), ["freeStuntSlots"] = new JsonArray { 0, 0, 0, 0 }, ["dynamicStuntsByType"] = new JsonObject(), ["unlockedDynamicStunts"] = new JsonArray() };
        growths[k] = g;
        return g;
    }

    static JsonObject GetOrCreateSuit(JsonObject m, int modelId)
    {
        var suits = V4Data.EnsureObj(m, "suits");
        var k = modelId.ToString();
        if (suits[k] is JsonObject s) return s;
        s = new JsonObject { ["modelId"] = modelId, ["partsByType"] = new JsonObject(), ["partPaints"] = new JsonObject() };
        suits[k] = s;
        return s;
    }

    static JsonObject BuildMechaLevelPropWire(JsonObject? lvRow, int lv)
    {
        var bp = new JsonArray();
        if (lvRow?["growthProp"] is JsonArray gp)
            foreach (var pair in gp.OfType<JsonArray>())
                if (pair.Count >= 2) bp.Add(new JsonObject { ["Key"] = J.Int(pair[0]), ["Value"] = J.Int(pair[1]) });
        return new JsonObject { ["Level"] = lv, ["BaseProp"] = bp, ["AddProp"] = new JsonArray() };
    }

    static JsonArray BuildMechaGrowthListWire(JsonObject m)
    {
        var lvTables = V4Data.MechaMotor()["mecha"]?["levels"] as JsonObject ?? new JsonObject();
        var arr = new JsonArray();
        foreach (var (k, v) in V4Data.EnsureObj(m, "growths"))
        {
            if (v is not JsonObject g) continue;
            var mid = J.Int(g["modelId"], DefaultMechaModelId);
            var lv = Math.Max(1, J.Int(g["level"], 1));
            var skMap = new JsonObject();
            if (g["skills"] is JsonObject sk)
                foreach (var (skId, skLv) in sk) skMap[skId] = J.Int(skLv);
            var dynList = new JsonArray();
            if (g["dynamicStuntsByType"] is JsonObject ds)
                foreach (var (_, sv) in ds) if (J.Int(sv) > 0) dynList.Add(J.Int(sv));
            var lvProps = new JsonArray { BuildMechaLevelPropWire(lvTables[k]?[lv.ToString()] as JsonObject, lv) };
            arr.Add(new JsonObject
            {
                ["ModelId"] = mid,
                ["Level"] = lv,
                ["SkillLevels"] = skMap,
                ["LevelsProp"] = lvProps,
                ["AddProp"] = new JsonArray(),
                ["FreeStuntSlots"] = V4Data.EnsureArr(g, "freeStuntSlots").DeepClone(),
                ["DynamicStunts"] = dynList,
                ["UnlockedFreeStunts"] = new JsonArray(),
                ["UnlockedDynamicStunts"] = V4Data.EnsureArr(g, "unlockedDynamicStunts").DeepClone(),
            });
        }
        return arr;
    }

    static JsonObject BuildSuitWire(JsonObject m, int modelId)
    {
        var suit = GetOrCreateSuit(m, modelId);
        var parts = new JsonArray();
        foreach (var (_, pv) in V4Data.EnsureObj(suit, "partsByType"))
            if (J.Int(pv) > 0) parts.Add(J.Int(pv));
        var paints = new JsonArray();
        foreach (var (_, ppv) in V4Data.EnsureObj(suit, "partPaints"))
        {
            if (ppv is not JsonObject po) continue;
            var obj = new JsonObject { ["PartId"] = J.Int(po["partId"]) };
            if (po["zoneColors"] is JsonArray zc) obj["Dye"] = new JsonObject { ["ZoneColors"] = zc.DeepClone() };
            if (J.Int(po["chromaId"]) > 0) obj["Chroma"] = new JsonObject { ["ChromaId"] = J.Int(po["chromaId"]) };
            paints.Add(obj);
        }
        return new JsonObject { ["ModelId"] = modelId, ["Parts"] = parts, ["PartPaints"] = paints };
    }

    static JsonObject BuildMechaDiyWire(JsonObject m)
    {
        var suits = new JsonArray();
        foreach (var (k, _) in V4Data.EnsureObj(m, "suits"))
            if (int.TryParse(k, out var mid)) suits.Add(BuildSuitWire(m, mid));
        var own = V4Data.EnsureObj(m, "owned");
        return new JsonObject
        {
            ["ModelEquipped"] = J.Int(m["modelEquipped"], DefaultMechaModelId),
            ["Suits"] = suits,
            ["PresetPlans"] = V4Data.EnsureArr(m, "presets").DeepClone(),
            ["Owned"] = new JsonObject
            {
                ["ModelOwned"] = V4Data.EnsureArr(own, "models").DeepClone(),
                ["PartOwned"] = V4Data.EnsureArr(own, "parts").DeepClone(),
                ["DyeColorOwned"] = V4Data.EnsureArr(own, "dyeColors").DeepClone(),
                ["ChromaOwned"] = V4Data.EnsureArr(own, "chromas").DeepClone(),
            },
            ["SceneUnlocked"] = V4Data.EnsureArr(m, "scenesUnlocked").DeepClone(),
        };
    }

    public static JsonObject EnsureMotor(JsonObject p)
    {
        if (p["motor"] is JsonObject existing && existing["level"] != null) return existing;
        var skinsCfg = V4Data.MechaMotor()["motor"]?["skins"] as JsonObject ?? new JsonObject();
        var ownedSkins = new JsonArray();
        foreach (var (k, _) in skinsCfg) if (int.TryParse(k, out var sid)) ownedSkins.Add(sid);
        if (ownedSkins.Count == 0) ownedSkins.Add(DefaultMotorSkinId);

        var mt = new JsonObject
        {
            ["level"] = 1, ["exp"] = 0, ["rewardedLvMax"] = 0, ["treeInUse"] = 1, ["deployed"] = false, ["sceneInUse"] = 1,
            ["trees"] = new JsonObject { ["1"] = new JsonObject() },
            ["owned"] = new JsonObject { ["skins"] = ownedSkins, ["stickers"] = new JsonArray(), ["decorations"] = new JsonArray(), ["frames"] = new JsonArray() },
            ["equipped"] = new JsonObject { ["skin"] = DefaultMotorSkinId, ["sticker"] = 0, ["frame"] = 0, ["decorations"] = new JsonArray() },
            ["presets"] = new JsonArray(),
        };
        p["motor"] = mt;
        return mt;
    }

    static JsonObject BuildMotorTreeWire(int treeId, JsonObject techs)
    {
        var arr = new JsonArray();
        foreach (var (k, v) in techs)
            if (int.TryParse(k, out var tid))
                arr.Add(new JsonObject { ["Id"] = tid, ["Level"] = J.Int(v), ["Unlock"] = true });
        return new JsonObject { ["TreeId"] = treeId, ["Tech"] = arr };
    }

    static JsonObject BuildMotorWire(JsonObject mt)
    {
        var trees = new JsonArray();
        foreach (var (k, v) in V4Data.EnsureObj(mt, "trees"))
            if (int.TryParse(k, out var tid) && v is JsonObject to) trees.Add(BuildMotorTreeWire(tid, to));
        return new JsonObject
        {
            ["MotorLevel"] = Math.Max(1, J.Int(mt["level"], 1)),
            ["MotorExp"] = J.Int(mt["exp"]),
            ["MotorRewardedLvMax"] = J.Int(mt["rewardedLvMax"]),
            ["UnlockedTree"] = trees,
            ["TreeInUse"] = Math.Max(1, J.Int(mt["treeInUse"], 1)),
            ["TaskTrees"] = new JsonArray(),
        };
    }

    static JsonObject BuildMotorEquippedWire(JsonObject mt)
    {
        var eq = V4Data.EnsureObj(mt, "equipped");
        return new JsonObject
        {
            ["SkinEquipped"] = J.Int(eq["skin"], DefaultMotorSkinId),
            ["StickerEquipped"] = J.Int(eq["sticker"]),
            ["FrameEquipped"] = J.Int(eq["frame"]),
            ["DecorationsEquipped"] = V4Data.EnsureArr(eq, "decorations").DeepClone(),
        };
    }

    static JsonObject BuildMotorOutlookWire(JsonObject mt)
    {
        var own = V4Data.EnsureObj(mt, "owned");
        var eq = BuildMotorEquippedWire(mt);
        return new JsonObject
        {
            ["MotorOutlookOwned"] = new JsonObject
            {
                ["SkinOwned"] = V4Data.EnsureArr(own, "skins").DeepClone(),
                ["StickerOwned"] = V4Data.EnsureArr(own, "stickers").DeepClone(),
                ["DecorationsOwned"] = V4Data.EnsureArr(own, "decorations").DeepClone(),
                ["FrameOwned"] = V4Data.EnsureArr(own, "frames").DeepClone(),
            },
            ["MotorOutlookEquipped"] = eq,
            ["MotorOutlookPreset"] = new JsonObject { ["Plan"] = V4Data.EnsureArr(mt, "presets").DeepClone() },
            ["LatestMotorSkinSuit"] = eq.DeepClone(),
            ["SceneInUse"] = Math.Max(1, J.Int(mt["sceneInUse"], 1)),
        };
    }

    sealed record MechaLvRes(int Code, int Level, int Cost, JsonObject ItemMap, JsonObject LevelProp, JsonArray AllGrowths, JsonArray Updated, JsonArray Removed, int DailyGain);
    sealed record MechaSkillRes(int Code, int Level, JsonArray Updated, JsonArray Removed);
    sealed record ArrRes(int Code, JsonArray Arr);
    sealed record DiyRes(int Code, int ModelId, JsonObject? Suit);
    sealed record BagRes(int Code, JsonArray Updated, JsonArray Removed);
    sealed record MotorTechRes(int Code, JsonObject? TreeWire, JsonArray Updated, JsonArray Removed);
    sealed record MotorRwdRes(int Code, int RewardedMax, JsonArray Updated, JsonArray Removed);
}
