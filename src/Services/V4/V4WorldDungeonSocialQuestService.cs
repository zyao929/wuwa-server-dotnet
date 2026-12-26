using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// 4.0 LIVE World/Formation/Teleport/Explore, Instance Dungeon (db_instance_dungeon.db),
/// Social (Friends/Chat/BattlePass), and Main Quest progression aligned with 3.8.
/// Executor: Gemini Neon.
/// </summary>
public static class V4WorldDungeonSocialQuestService
{
    public const int MainQuest1 = 139000025;
    public const int MainQuest2 = 139000026;

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // ==================== FORMATION & WORLD ====================

        static JsonArray BuildFormationsWire(JsonObject p)
        {
            var fObj = V4Data.EnsureObj(p, "formations");
            var curId = Math.Max(1, J.Int(fObj["currentId"], 1));
            var list = V4Data.EnsureArr(fObj, "list");
            if (list.Count == 0)
            {
                list.Add(new JsonObject { ["id"] = 1, ["curRole"] = 1402, ["roles"] = new JsonArray { 1402 }, ["name"] = "Team 1" });
            }
            var outArr = new JsonArray();
            foreach (var f in list.OfType<JsonObject>())
            {
                var fid = J.Int(f["id"], 1);
                var rids = new JsonArray();
                foreach (var r in V4Data.EnsureArr(f, "roles")) rids.Add(J.Int(r));
                outArr.Add(new JsonObject
                {
                    ["FormationId"] = fid,
                    ["CurRole"] = J.Int(f["curRole"], rids.Count > 0 ? J.Int(rids[0]) : 1402),
                    ["RoleIds"] = rids,
                    ["IsCurrent"] = fid == curId,
                    ["Name"] = J.Str(f["name"], $"Team {fid}"),
                });
            }
            return outArr;
        }

        // 24960 GetFormationDataRequest -> 21423 GetFormationDataResponse
        d.Register(24960, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["Formations"] = new JsonArray() }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["Formations"] = BuildFormationsWire(p) });
        });

        // 18936 UpdateFormationRequest -> 23734 UpdateFormationResponse
        d.Register(18936, ctx =>
        {
            var reqArr = ctx.Req["Formations"] as JsonArray;
            var reqF = reqArr?.OfType<JsonObject>().FirstOrDefault();
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (reqF is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var fid = Math.Clamp(J.Int(reqF["FormationId"], 1), 1, 10);
            var rawRoles = reqF["RoleIds"] as JsonArray ?? new JsonArray();
            var roleIds = rawRoles.Select(x => J.Int(x)).Where(x => x > 0).Distinct().Take(3).ToList();
            if (roleIds.Count == 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }
            var curRole = J.Int(reqF["CurRole"], roleIds[0]);
            if (!roleIds.Contains(curRole)) curRole = roleIds[0];

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                foreach (var rid in roleIds)
                    if (S.Role(working, rid) is null)
                        return (false, new FormRes(V4Data.ErrRoleNotActive, null));
                var fObj = V4Data.EnsureObj(working, "formations");
                var list = V4Data.EnsureArr(fObj, "list");
                var existing = list.OfType<JsonObject>().FirstOrDefault(x => J.Int(x["id"]) == fid);
                var rArr = new JsonArray(); foreach (var r in roleIds) rArr.Add(r);
                if (existing is null)
                {
                    existing = new JsonObject { ["id"] = fid, ["curRole"] = curRole, ["roles"] = rArr, ["name"] = J.Str(reqF["Name"], $"Team {fid}") };
                    list.Add(existing);
                }
                else
                {
                    existing["curRole"] = curRole;
                    existing["roles"] = rArr;
                    if (!string.IsNullOrWhiteSpace(J.Str(reqF["Name"]))) existing["name"] = J.Str(reqF["Name"]);
                }
                if (J.Bool(reqF["IsCurrent"])) fObj["currentId"] = fid;
                var wire = new JsonObject
                {
                    ["FormationId"] = fid, ["CurRole"] = curRole, ["RoleIds"] = rArr.DeepClone(),
                    ["IsCurrent"] = fid == J.Int(fObj["currentId"], 1), ["Name"] = J.Str(existing["name"]),
                };
                return (true, new FormRes(V4Data.OK, wire));
            }, out var res);

            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams),
                ["Formation"] = res?.Wire ?? new JsonObject(),
            });
        });

        // 15950 FormationSwitchCurrentRequest -> 26600, 18347 FormationSwitchRoleRequest -> 29303
        d.Register(15950, ctx =>
        {
            var id = Math.Clamp(J.Int(ctx.Req["Id"], 1), 1, 10);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                V4Data.EnsureObj(working, "formations")["currentId"] = id;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData, ["CurrentId"] = id });
        });
        d.Register(18347, ctx =>
        {
            var idx = J.Int(ctx.Req["RoleIndex"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var fObj = V4Data.EnsureObj(working, "formations");
                var curId = J.Int(fObj["currentId"], 1);
                var list = V4Data.EnsureArr(fObj, "list");
                var cur = list.OfType<JsonObject>().FirstOrDefault(x => J.Int(x["id"]) == curId);
                var roles = cur?["roles"] as JsonArray;
                if (roles is null || idx < 0 || idx >= roles.Count) return (false, (Code: V4Data.ErrCurRoleNotInFormation, RoleId: 0L));
                var nextRoleId = J.Long(roles[idx]);
                cur!["curRole"] = (int)nextRoleId;
                return (true, (Code: V4Data.OK, RoleId: nextRoleId));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : res.Code, ["RoleIndex"] = idx });
            if (outcome == PlayerMutateOutcome.Committed && res.RoleId > 0 && ctx.OwnPlayer() is JsonObject liveP)
            {
                var eff = V4CombatBuffPassiveService.ComputeRoleActiveEffects(liveP, res.RoleId);
                if (eff.BuffIds.Count > 0)
                    ctx.Push(23599, V4CombatBuffPassiveService.BuildUpdateSysBuffNotify(liveP, res.RoleId, eff.BuffIds));
            }
        });

        // 17916 ExploreProgressRequest, 23390 TeleportDataRequest, 16664 TeleportToTargetRequest, 29520 SeamlessTeleportRequest
        d.Register(17916, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["AreaProgress"] = new JsonArray() }); return; }
            var arr = new JsonArray();
            if (ctx.Req["AreaIds"] is JsonArray aids)
                foreach (var a in aids) arr.Add(new JsonObject { ["AreaId"] = J.Int(a), ["ExplorePercent"] = 0, ["ExploreProgress"] = new JsonArray() });
            ctx.Respond(new JsonObject { ["AreaProgress"] = arr });
        });
        d.Register(23390, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount, ["Ids"] = new JsonArray() }); return; }
            ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.OK, ["Ids"] = V4Data.EnsureArr(p, "teleports").DeepClone() });
        });
        d.Register(16664, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                working["teleportCount"] = J.Long(working["teleportCount"]) + 1;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });
        d.Register(29520, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.OK });
        });
        d.Register(19725, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var orig = Math.Max(1, J.Int(working["worldLevel"], 1));
                var cur = Math.Max(1, orig - 1);
                working["curWorldLevel"] = cur;
                return (true, (orig, cur));
            }, out var wl);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData, ["OriginWorldLevel"] = wl.orig, ["CurWorldLevel"] = wl.cur });
        });
        d.Register(17978, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var orig = Math.Max(1, J.Int(working["worldLevel"], 1));
                working["curWorldLevel"] = orig;
                return (true, orig);
            }, out var origWl);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData, ["OriginWorldLevel"] = origWl, ["CurWorldLevel"] = origWl });
        });

        // ==================== INSTANCE DUNGEON (4.0 db_instance_dungeon.db) ====================

        // 28178 EnterInstRequest -> 28871 EnterInstResponse
        d.Register(28178, ctx =>
        {
            var instId = J.Int(ctx.Req["InstanceId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var dungeons = V4Data.Gameplay()["dungeons"] as JsonObject ?? new JsonObject();
            var dungToEx = V4Data.DailyLoop()["exchangeRewards"]?["dungeonToExchangeReward"] as JsonObject ?? new JsonObject();
            if (instId <= 0 || (dungeons[instId.ToString()] is null && dungToEx[instId.ToString()] is null))
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var dObj = V4Data.EnsureObj(working, "dungeon");
                dObj["activeInstId"] = instId;
                dObj["enteredAt"] = S.NowMs();
                dObj["rewardClaimed"] = false;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });

        // 18837 GetInstExchangeRewardRequest -> 23958 + 26493 InstSettleNotify + 15434 EnergyUpdateNotify + 23955 ExchangeRewardInfoNotify.
        // Enforces official 4.0 db_exchangereward.db Waveplate costs (ItemId=5), MultiExchangeCount (1 or 2), shared/max limits,
        // and SOL3 Phase (world level) drop package resolution; non-exchange story dungeons retain first/repeat drop without Waveplate cost.
        d.Register(18837, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var reqCount = J.Int(ctx.Req["ExchangeCount"], 1);
            if (reqCount == 0) reqCount = 1;
            if (reqCount < 1 || reqCount > 2)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrMultiInstExchangeCountErr }); return; }

            var dungeons = V4Data.Gameplay()["dungeons"] as JsonObject ?? new JsonObject();
            var exCfgRoot = V4Data.DailyLoop()["exchangeRewards"] as JsonObject ?? new JsonObject();
            var dungToEx = exCfgRoot["dungeonToExchangeReward"] as JsonObject ?? new JsonObject();
            var exRewards = exCfgRoot["rewards"] as JsonObject ?? new JsonObject();
            var exShared = exCfgRoot["shared"] as JsonObject ?? new JsonObject();

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var dObj = V4Data.EnsureObj(working, "dungeon");
                var activeId = J.Int(dObj["activeInstId"]);
                if (activeId <= 0 || J.Bool(dObj["rewardClaimed"]))
                    return (false, new InstRes(V4Data.ErrItemUseFail, new JsonObject(), 1, new JsonArray(), new JsonArray(), null, null, null));

                var cleared = V4Data.EnsureArr(dObj, "cleared");
                var isFirst = !cleared.Any(x => J.Int(x) == activeId);
                var dcfg = dungeons[activeId.ToString()] as JsonObject;
                var affected = new SortedSet<int>();
                JsonObject? energyPush = null;
                JsonObject? exRewardNotify = null;
                int waveplatesSpent = 0;

                int dropId = 0;
                int exId = J.Int(dungToEx[activeId.ToString()]);
                if (exId > 0 && exRewards[exId.ToString()] is JsonObject er)
                {
                    var sharedId = J.Int(er["sharedId"]);
                    var maxCount = J.Int(er["maxCount"]);
                    var exState = V4Data.EnsureObj(working, "exchangeRewards");
                    var sharedCounts = V4Data.EnsureObj(exState, "shared");
                    var rewardCounts = V4Data.EnsureObj(exState, "rewards");

                    if (sharedId > 0 && exShared[sharedId.ToString()] is JsonObject shCfg)
                    {
                        var shLimit = J.Int(shCfg["maxCount"]);
                        var used = J.Int(sharedCounts[sharedId.ToString()]);
                        if (shLimit > 0 && used + reqCount > shLimit)
                            return (false, new InstRes(V4Data.ErrItemUseFail, new JsonObject(), reqCount, new JsonArray(), new JsonArray(), null, null, null));
                    }
                    if (maxCount > 0)
                    {
                        var used = J.Int(rewardCounts[exId.ToString()]);
                        if (used + reqCount > maxCount)
                            return (false, new InstRes(V4Data.ErrItemUseFail, new JsonObject(), reqCount, new JsonArray(), new JsonArray(), null, null, null));
                    }

                    // Validate & deduct official costs (Waveplate Id=5 from live Energy; other currencies from bag).
                    var bagCosts = new List<(int ItemId, long Count)>();
                    int powerNeed = 0;
                    if (er["cost"] is JsonArray costArr)
                    {
                        foreach (var cNode in costArr.OfType<JsonArray>())
                        {
                            if (cNode.Count < 2) continue;
                            var cid = J.Int(cNode[0]);
                            var cnum = J.Long(cNode[1]) * reqCount;
                            if (cid <= 0 || cnum <= 0) continue;
                            if (cid == V4EnergyLivenessGiftService.PowerItemId) powerNeed += (int)Math.Min(cnum, int.MaxValue);
                            else bagCosts.Add((cid, cnum));
                        }
                    }

                    foreach (var (cid, cnum) in bagCosts)
                        if (S.BagCount(working, cid) < cnum)
                            return (false, new InstRes(V4Data.ErrExchangeRewardCostItemNotEnough, new JsonObject(), reqCount, new JsonArray(), new JsonArray(), null, null, null));

                    if (powerNeed > 0)
                    {
                        if (!V4EnergyLivenessGiftService.TrySpendPower(working, powerNeed, out var eCode))
                            return (false, new InstRes(eCode, new JsonObject(), reqCount, new JsonArray(), new JsonArray(), null, null, null));
                        waveplatesSpent = powerNeed;
                        energyPush = V4EnergyLivenessGiftService.BuildEnergyUpdateNotify(working);
                    }
                    foreach (var (cid, cnum) in bagCosts) { S.BagSpend(working, cid, cnum); affected.Add(cid); }

                    // Resolve dropId by player's current SOL3 Phase (worldLevel, falling back to closest <= curWl or first entry).
                    var curWl = Math.Max(1, J.Int(working["curWorldLevel"], J.Int(working["worldLevel"], 1)));
                    if (er["rewardByWorldLevel"] is JsonArray rwArr && rwArr.Count > 0)
                    {
                        int bestWl = -1;
                        foreach (var pair in rwArr.OfType<JsonArray>())
                        {
                            if (pair.Count < 2) continue;
                            var wl = J.Int(pair[0]);
                            var did = J.Int(pair[1]);
                            if (did <= 0) continue;
                            if (dropId <= 0) dropId = did;
                            if (wl <= curWl && wl >= bestWl) { bestWl = wl; dropId = did; }
                        }
                    }

                    var newExCnt = J.Int(rewardCounts[exId.ToString()]) + reqCount;
                    rewardCounts[exId.ToString()] = newExCnt;
                    if (sharedId > 0) sharedCounts[sharedId.ToString()] = J.Int(sharedCounts[sharedId.ToString()]) + reqCount;
                    exRewardNotify = new JsonObject { ["ExchangeRewardId"] = exId, ["Count"] = newExCnt };
                }
                else
                {
                    dropId = isFirst ? J.Int(dcfg?["firstReward"]) : J.Int(dcfg?["repeatReward"]);
                    if (dropId <= 0) dropId = J.Int(dcfg?["reward"]);
                    if (dropId <= 0) dropId = J.Int(dcfg?["exchangeReward"]);
                }

                var granted = V4Data.GrantDropPackage(working, dropId, affected, reqCount);
                if (granted.Count == 0)
                {
                    var baseCredits = (isFirst ? 5000L : 2000L) * reqCount;
                    V4Data.TryAddBagExact(working, 2, baseCredits);
                    affected.Add(2);
                    granted.Add((2, baseCredits));
                }
                if (isFirst) cleared.Add(activeId);
                dObj["rewardClaimed"] = true;

                // Advance daily Liveness tasks (102 Clear Resource/Challenge Dungeon, 127 Consume Waveplates).
                var lvChanged = V4EnergyLivenessGiftService.RecordLivenessProgress(working, V4EnergyLivenessGiftService.TaskClearDungeon, 1);
                if (waveplatesSpent > 0)
                    lvChanged |= V4EnergyLivenessGiftService.RecordLivenessProgress(working, V4EnergyLivenessGiftService.TaskSpendWaveplates, waveplatesSpent);
                var livenessPush = lvChanged ? V4EnergyLivenessGiftService.BuildLivenessUpdateNotify(working) : null;

                var rewardItemList = new JsonArray();
                foreach (var (iid, cnt) in granted)
                    rewardItemList.Add(new JsonObject { ["ItemId"] = iid, ["Count"] = (int)Math.Min(cnt, int.MaxValue) });
                var rewardMap = new JsonObject { ["1"] = new JsonObject { ["ItemList"] = rewardItemList } };
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new InstRes(V4Data.OK, rewardMap, reqCount, upd, rem, energyPush, exRewardNotify, livenessPush));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemUseFail) }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK });
            ctx.Push(26493, new JsonObject { ["IsSuccess"] = true, ["RewardItems"] = res.RewardMap, ["Magnification"] = res.Magnification });
            if (res.EnergyPush is not null) ctx.Push(15434, res.EnergyPush);
            if (res.ExchangeRewardNotify is not null) ctx.Push(23955, res.ExchangeRewardNotify);
            if (res.LivenessPush is not null) ctx.Push(28216, res.LivenessPush);
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 28048 LeaveInstRequest -> 22285, 21886 SingleInstRechallengeRequest -> 20505
        d.Register(28048, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var dObj = V4Data.EnsureObj(working, "dungeon");
                dObj["activeInstId"] = 0;
                dObj["rewardClaimed"] = false;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });
        d.Register(21886, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var dObj = V4Data.EnsureObj(working, "dungeon");
                if (J.Int(dObj["activeInstId"]) <= 0) return (false, V4Data.ErrItemUseFail);
                dObj["rewardClaimed"] = false;
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : code });
        });

        // ==================== SOCIAL (Friends / Chat / BattlePass) ====================

        d.Register(29759, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["FriendInfoList"] = new JsonArray() }); return; }
            var fl = new JsonArray();
            foreach (var f in V4Data.EnsureArr(p, "friends").OfType<JsonObject>())
            {
                var fid = J.Int(f["id"]);
                var target = rt.Store.Get(fid);
                fl.Add(new JsonObject
                {
                    ["Info"] = new JsonObject
                    {
                        ["PlayerId"] = fid,
                        ["Name"] = target != null ? J.Str(target["name"], $"Player{fid}") : J.Str(f["name"], $"Player{fid}"),
                        ["Level"] = target != null ? J.Int(target["level"], 1) : 1,
                        ["OriginWorldLevel"] = 1, ["CurWorldLevel"] = 1,
                    },
                    ["Remark"] = J.Str(f["remark"]),
                });
            }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["FriendInfoList"] = fl, ["FriendApplyList"] = new JsonArray() });
        });
        d.Register(17077, ctx =>
        {
            var targetId = J.Int(ctx.Req["Id"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (targetId <= 0 || targetId == ctx.Session.PlayerId) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrCanNotFriendApplySelf }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var arr = V4Data.EnsureArr(working, "friends");
                if (arr.OfType<JsonObject>().Any(x => J.Int(x["id"]) == targetId)) return (false, V4Data.ErrAlreadyOnFriendList);
                arr.Add(new JsonObject { ["id"] = targetId, ["name"] = $"Player{targetId}", ["remark"] = "" });
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : code });
        });
        d.Register(21887, ctx =>
        {
            var targetId = J.Int(ctx.Req["Id"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var arr = V4Data.EnsureArr(working, "friends");
                var f = arr.OfType<JsonObject>().FirstOrDefault(x => J.Int(x["id"]) == targetId);
                if (f is null) return (false, V4Data.ErrFriendApplyNotExists);
                arr.Remove(f);
                return (true, V4Data.OK);
            }, out var code);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : code });
        });
        d.Register(16839, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK });
        });
        d.Register(16178, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var now = S.NowMs() / 1000;
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = V4Data.OK,
                ["BattlePass"] = new JsonObject
                {
                    ["InTimeRange"] = true, ["Id"] = 40, ["Level"] = Math.Max(1, J.Int(p["bpLevel"], 1)),
                    ["Exp"] = J.Int(p["bpExp"]), ["BeginTime"] = now - 86400, ["EndTime"] = now + 86400 * 42, ["HadEnter"] = true,
                },
            });
        });

        // ==================== QUEST (4.0 Main Quest Chain 139000025 -> 139000026) ====================

        // 28263 QuestTreeInfoRequest -> 26568 + pushes 26332/23933/20496/16168
        d.Register(28263, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                EnsureInitialMainQuest(working);
                return (true, BuildQuestEnterPushes(working));
            }, out var pushes);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
            if (pushes != null) foreach (var (pid, body) in pushes) ctx.Push(pid, body);
        });

        // 18135 SubmitNodeRequest -> 25865 SubmitNodeResponse (advances active quest tree node; completes 139000025 -> auto-accepts 139000026 + rewards).
        d.Register(18135, ctx =>
        {
            var treeIncId = J.Long(ctx.Req["TreeIncId"]);
            var treeOwnerId = J.Int(ctx.Req["TreeOwnerId"]);
            var nodeId = J.Int(ctx.Req["NodeId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorId"] = V4Data.NoAccount }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                EnsureInitialMainQuest(working);
                var qObj = V4Data.EnsureObj(working, "questsV4");
                var trees = V4Data.EnsureObj(qObj, "trees");
                var states = V4Data.EnsureObj(qObj, "states");
                var hit = trees.FirstOrDefault(kv => kv.Value is JsonObject to && J.Long(to["treeIncId"]) == treeIncId);
                if (hit.Value is not JsonObject tree)
                    return (false, new QuestRes(V4Data.ErrItemInvalidParams, new List<(int, JsonObject)>(), new JsonArray(), new JsonArray()));

                var qid = int.Parse(hit.Key);
                var activeNode = J.Int(tree["activeNode"], 2);
                if (nodeId != activeNode)
                    return (false, new QuestRes(V4Data.ErrItemInvalidParams, new List<(int, JsonObject)>(), new JsonArray(), new JsonArray()));

                var pushes = new List<(int, JsonObject)>();
                var affected = new SortedSet<int>();
                var maxNode = J.Int(tree["maxNode"], 2);
                if (activeNode < maxNode)
                {
                    tree["activeNode"] = activeNode + 1;
                    pushes.Add((20496, new JsonObject { ["TreeInfos"] = new JsonArray { BuildTreeWire(qid, tree) } }));
                }
                else
                {
                    // Quest completed!
                    states[qid.ToString()] = 3; // Finish
                    trees.Remove(qid.ToString());
                    pushes.Add((18240, new JsonObject { ["QuestId"] = qid, ["State"] = 3 }));
                    pushes.Add((19654, new JsonObject { ["TreeIncIds"] = new JsonArray { treeIncId } }));

                    // Official drop package 20110 for 139000025 (from 4.0 drop_rewards.json) + fallback credits
                    var granted = V4Data.GrantDropPackage(working, qid == MainQuest1 ? 20110 : 0, affected);
                    if (granted.Count == 0) { V4Data.TryAddBagExact(working, 2, 10000); affected.Add(2); }

                    // Auto-chain MainQuest1 -> MainQuest2
                    if (qid == MainQuest1 && J.Int(states[MainQuest2.ToString()]) == 0)
                    {
                        states[MainQuest2.ToString()] = 2;
                        var nextTree = NewQuestTree(qObj, MainQuest2, 2);
                        trees[MainQuest2.ToString()] = nextTree;
                        qObj["tracked"] = MainQuest2;
                        pushes.Add((18240, new JsonObject { ["QuestId"] = MainQuest2, ["State"] = 2 }));
                        pushes.Add((20496, new JsonObject { ["TreeInfos"] = new JsonArray { BuildTreeWire(MainQuest2, nextTree) } }));
                        pushes.Add((16168, new JsonObject { ["QuestIds"] = new JsonArray { MainQuest2 } }));
                    }
                    pushes.Add((23933, BuildFinishListWire(states)));
                }
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new QuestRes(V4Data.OK, pushes, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorId"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["TreeIncId"] = treeIncId, ["TreeOwnerId"] = treeOwnerId, ["NodeId"] = nodeId }); return; }

            ctx.Respond(new JsonObject { ["ErrorId"] = V4Data.OK, ["TreeIncId"] = treeIncId, ["TreeOwnerId"] = treeOwnerId, ["NodeId"] = nodeId });
            foreach (var (pid, body) in res.Pushes) ctx.Push(pid, body);
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 23670 QuestReadyForGiveUpRequest -> 22689, 21613 QuestRedDotRequest -> 20515, 25674 QuestActionRequest -> 16674
        d.Register(23670, ctx =>
        {
            var qid = J.Int(ctx.Req["QuestId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var qObj = V4Data.EnsureObj(working, "questsV4");
                var states = V4Data.EnsureObj(qObj, "states");
                var trees = V4Data.EnsureObj(qObj, "trees");
                if (J.Int(states[qid.ToString()]) != 2)
                    return (false, new QuestRes(V4Data.ErrItemInvalidParams, new List<(int, JsonObject)>(), new JsonArray(), new JsonArray()));
                states[qid.ToString()] = 4; // Delete/Abandoned
                var pushes = new List<(int, JsonObject)> { (18240, new JsonObject { ["QuestId"] = qid, ["State"] = 4 }) };
                if (trees[qid.ToString()] is JsonObject tr)
                {
                    var tid = J.Long(tr["treeIncId"]);
                    trees.Remove(qid.ToString());
                    pushes.Add((19654, new JsonObject { ["TreeIncIds"] = new JsonArray { tid } }));
                }
                return (true, new QuestRes(V4Data.OK, pushes, new JsonArray(), new JsonArray()));
            }, out var res);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrItemInvalidParams) });
            if (res != null) foreach (var (pid, body) in res.Pushes) ctx.Push(pid, body);
        });
        d.Register(21613, ctx => ctx.Respond(new JsonObject { ["ErrorId"] = ctx.OwnPlayer() != null ? V4Data.OK : V4Data.NoAccount }));
        d.Register(25674, ctx => ctx.Respond(new JsonObject { ["ErrorId"] = ctx.OwnPlayer() != null ? V4Data.OK : V4Data.NoAccount }));
    }

    public static void EnsureInitialMainQuest(JsonObject p)
    {
        var qObj = V4Data.EnsureObj(p, "questsV4");
        var states = V4Data.EnsureObj(qObj, "states");
        if (states.Count > 0) return;
        states[MainQuest1.ToString()] = 2; // Progress
        var trees = V4Data.EnsureObj(qObj, "trees");
        trees[MainQuest1.ToString()] = NewQuestTree(qObj, MainQuest1, 2);
        qObj["tracked"] = MainQuest1;
    }

    static JsonObject NewQuestTree(JsonObject qObj, int qid, int maxNode)
    {
        var nextTid = J.Long(qObj["nextTreeId"], 1001);
        qObj["nextTreeId"] = nextTid + 1;
        return new JsonObject { ["treeIncId"] = nextTid, ["questId"] = qid, ["activeNode"] = 2, ["maxNode"] = maxNode };
    }

    static JsonObject BuildTreeWire(int qid, JsonObject tree)
    {
        var activeNode = J.Int(tree["activeNode"], 2);
        var nodes = new JsonObject
        {
            ["1"] = new JsonObject { ["Status"] = 2 },
            [activeNode.ToString()] = new JsonObject { ["Status"] = 2, ["ChildQuestNodeInfo"] = new JsonObject { ["Status"] = 3 } },
        };
        return new JsonObject
        {
            ["TreeOwnerId"] = qid,
            ["TreeIncId"] = J.Long(tree["treeIncId"]),
            ["BtType"] = 1, // Quest
            ["Nodes"] = nodes,
        };
    }

    static JsonObject BuildFinishListWire(JsonObject states)
    {
        var fin = new JsonArray();
        foreach (var (k, v) in states)
            if (int.TryParse(k, out var qid) && J.Int(v) == 3) fin.Add(qid);
        return new JsonObject { ["QuestId"] = fin };
    }

    public static List<(int MsgId, JsonObject Body)> BuildQuestEnterPushes(JsonObject p)
    {
        EnsureInitialMainQuest(p);
        var qObj = V4Data.EnsureObj(p, "questsV4");
        var states = V4Data.EnsureObj(qObj, "states");
        var trees = V4Data.EnsureObj(qObj, "trees");
        var qArr = new JsonArray();
        foreach (var (k, v) in states)
            if (int.TryParse(k, out var qid))
                qArr.Add(new JsonObject { ["QuestId"] = qid, ["Status"] = J.Int(v) });
        var tArr = new JsonArray();
        foreach (var (k, v) in trees)
            if (int.TryParse(k, out var qid) && v is JsonObject to)
                tArr.Add(BuildTreeWire(qid, to));

        var pushes = new List<(int, JsonObject)>
        {
            (26332, new JsonObject { ["Quests"] = qArr }),
            (23933, BuildFinishListWire(states)),
        };
        if (tArr.Count > 0) pushes.Add((20496, new JsonObject { ["TreeInfos"] = tArr }));
        var tracked = J.Int(qObj["tracked"]);
        if (tracked > 0) pushes.Add((16168, new JsonObject { ["QuestIds"] = new JsonArray { tracked } }));
        return pushes;
    }

    sealed record FormRes(int Code, JsonObject? Wire);
    sealed record InstRes(int Code, JsonObject RewardMap, int Magnification, JsonArray Updated, JsonArray Removed, JsonObject? EnergyPush, JsonObject? ExchangeRewardNotify, JsonObject? LivenessPush);
    sealed record QuestRes(int Code, List<(int MsgId, JsonObject Body)> Pushes, JsonArray Updated, JsonArray Removed);
}
