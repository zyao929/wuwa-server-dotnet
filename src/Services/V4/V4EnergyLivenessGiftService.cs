using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// 4.0 LIVE Daily Core Loop:
/// - Energy / Waveplates (Id=5, 1/360s up to 240) + Crystal Storage (Id=6, 1/720s up to 480) + 2400 Charge Limit
///   backed by official db_common_param.db.
/// - Daily Liveness (5 tiers 20..100 -> drops 50002..50006, 31 official tasks) backed by db_daily_activity.db.
/// - Verified Item Direct Use (15964: Crystal Solvent 10800 -> +60 Waveplates; unverified items strictly rejected),
///   Gift Pack Opening (17468 + 22449: all 457 official packages Types 0..6 in db_giftpackage.db),
///   Official Item Exchange (19316/25066: db_item_exchange.db), and ExchangeReward Info (16638).
/// Executor: Gemini Neon.
/// </summary>
public static class V4EnergyLivenessGiftService
{
    public const int PowerItemId = 5;
    public const int StoreEnergyItemId = 6;
    public const int SolventItemId = 10800;

    // Core daily Liveness task IDs from official db_daily_activity.db :: livenesstask.
    public const int TaskDailyLogin = 100;
    public const int TaskDailyQuest = 101;
    public const int TaskClearDungeon = 102;
    public const int TaskUpgradePhantom = 107;
    public const int TaskTunePhantom = 108;
    public const int TaskUpgradeWeapon = 109;
    public const int TaskDefeatBoss = 110;
    public const int TaskUpgradeRole = 120;
    public const int TaskSpendWaveplates = 127;

    static readonly int[] ActiveDailyTaskIds =
    {
        100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 120, 127
    };

    static JsonObject EnergyCfg() => V4Data.DailyLoop()["energy"] as JsonObject ?? new JsonObject();
    static JsonObject LivenessCfg() => V4Data.DailyLoop()["liveness"] as JsonObject ?? new JsonObject();
    static JsonObject GiftsCfg() => V4Data.DailyLoop()["gifts"] as JsonObject ?? new JsonObject();
    static JsonObject ItemExchangeCfg() => V4Data.DailyLoop()["itemExchange"] as JsonObject ?? new JsonObject();
    static JsonObject ExchangeRewardCfg() => V4Data.DailyLoop()["exchangeRewards"] as JsonObject ?? new JsonObject();

    public static int RenewLimit => Math.Max(1, J.Int(EnergyCfg()["renewLimit"], 240));
    public static int RenewSpanSec => Math.Max(1, J.Int(EnergyCfg()["renewTimespanSec"], 360));
    public static int StoreLimit => Math.Max(1, J.Int(EnergyCfg()["storeLimit"], 480));
    public static int StoreSpanSec => Math.Max(1, J.Int(EnergyCfg()["storeTimespanSec"], 720));
    public static int ChargeLimit => Math.Max(RenewLimit, J.Int(EnergyCfg()["chargeLimit"], 2400));
    public static int SolventEnergyGain => Math.Max(1, J.Int(EnergyCfg()["solventEnergyGain"], 60));

    // ==================== ENERGY / WAVEPLATE CORE ====================

    /// <summary>Initializes (if missing) and deterministically advances Waveplate (5) and Crystal Storage (6) regen.</summary>
    public static bool EnsureAndRefreshEnergy(JsonObject working, long? overrideNowSec = null)
    {
        var nowSec = overrideNowSec ?? (S.NowMs() / 1000);
        var changed = false;
        if (working["energy"] is not JsonObject e)
        {
            e = new JsonObject
            {
                ["power"] = RenewLimit,
                ["powerLastRenewSec"] = nowSec,
                ["store"] = 0,
                ["storeLastRenewSec"] = nowSec,
            };
            working["energy"] = e;
            SyncEnergyBagMirrors(working, RenewLimit, 0);
            return true;
        }

        var power = Math.Max(0, J.Int(e["power"], RenewLimit));
        var powerLast = J.Long(e["powerLastRenewSec"], nowSec);
        var store = Math.Max(0, J.Int(e["store"], 0));
        var storeLast = J.Long(e["storeLastRenewSec"], nowSec);
        var origPower = power;
        var origStore = store;
        var origPowerLast = powerLast;
        var origStoreLast = storeLast;

        if (powerLast <= 0 || powerLast > nowSec) powerLast = nowSec;
        if (storeLast <= 0 || storeLast > nowSec) storeLast = nowSec;

        var renewCap = RenewLimit;
        var renewSpan = RenewSpanSec;
        var storeCap = StoreLimit;
        var storeSpan = StoreSpanSec;

        if (power < renewCap)
        {
            var elapsed = Math.Max(0L, nowSec - powerLast);
            var ticks = elapsed / renewSpan;
            if (ticks > 0)
            {
                var needToCap = renewCap - power;
                if (ticks < needToCap)
                {
                    power += (int)ticks;
                    powerLast += ticks * renewSpan;
                    storeLast = nowSec;
                }
                else
                {
                    var capTime = powerLast + (long)needToCap * renewSpan;
                    power = renewCap;
                    powerLast = nowSec;
                    // Rollover any remaining elapsed time after reaching 240 into Crystal Storage (1/720s up to 480).
                    var remElapsed = Math.Max(0L, nowSec - capTime);
                    var storeTicks = remElapsed / storeSpan;
                    if (store < storeCap && storeTicks > 0)
                    {
                        var addStore = (int)Math.Min(storeCap - store, storeTicks);
                        store += addStore;
                        storeLast = store >= storeCap ? nowSec : capTime + addStore * (long)storeSpan;
                    }
                    else
                    {
                        storeLast = capTime;
                    }
                }
            }
            else
            {
                storeLast = nowSec;
            }
        }
        else
        {
            // Already at or above 240: anchor Waveplate timer to now and regenerate Crystal Storage (6).
            powerLast = nowSec;
            if (store < storeCap)
            {
                var sElapsed = Math.Max(0L, nowSec - storeLast);
                var sTicks = sElapsed / storeSpan;
                if (sTicks > 0)
                {
                    var addStore = (int)Math.Min(storeCap - store, sTicks);
                    store += addStore;
                    storeLast = store >= storeCap ? nowSec : storeLast + addStore * (long)storeSpan;
                }
            }
            else
            {
                storeLast = nowSec;
            }
        }

        if (power != origPower || store != origStore || powerLast != origPowerLast || storeLast != origStoreLast)
        {
            e["power"] = power;
            e["powerLastRenewSec"] = powerLast;
            e["store"] = store;
            e["storeLastRenewSec"] = storeLast;
            SyncEnergyBagMirrors(working, power, store);
            changed = true;
        }
        return changed;
    }

    static void SyncEnergyBagMirrors(JsonObject working, int power, int store)
    {
        var items = S.Items(working);
        items[PowerItemId.ToString()] = new JsonObject { ["count"] = (long)power, ["uniqId"] = PowerItemId, ["endTime"] = 0 };
        items[StoreEnergyItemId.ToString()] = new JsonObject { ["count"] = (long)store, ["uniqId"] = StoreEnergyItemId, ["endTime"] = 0 };
    }

    public static int GetPower(JsonObject p) => J.Int(p["energy"]?["power"], RenewLimit);
    public static int GetStoreEnergy(JsonObject p) => J.Int(p["energy"]?["store"], 0);

    public static JsonArray BuildEnergyInfoList(JsonObject p, IEnumerable<int>? requestedIds = null)
    {
        var e = p["energy"] as JsonObject;
        var nowSec = S.NowMs() / 1000;
        var power = J.Int(e?["power"], RenewLimit);
        var powerLast = (int)Math.Clamp(J.Long(e?["powerLastRenewSec"], nowSec), 0, int.MaxValue);
        var store = J.Int(e?["store"], 0);
        var storeLast = (int)Math.Clamp(J.Long(e?["storeLastRenewSec"], nowSec), 0, int.MaxValue);

        var filter = requestedIds?.Where(x => x > 0).Distinct().ToHashSet();
        var list = new JsonArray();
        if (filter is null || filter.Count == 0 || filter.Contains(PowerItemId))
            list.Add(new JsonObject { ["Id"] = PowerItemId, ["EnergyCount"] = power, ["LastRenewEnergyTime"] = powerLast });
        if (filter is null || filter.Count == 0 || filter.Contains(StoreEnergyItemId))
            list.Add(new JsonObject { ["Id"] = StoreEnergyItemId, ["EnergyCount"] = store, ["LastRenewEnergyTime"] = storeLast });
        return list;
    }

    public static JsonObject BuildEnergyUpdateNotify(JsonObject p) =>
        new() { ["UpdateInfoList"] = BuildEnergyInfoList(p) };

    public static bool TrySpendPower(JsonObject working, int amount, out int errCode, long? overrideNowSec = null)
    {
        errCode = V4Data.OK;
        if (amount <= 0) return true;
        var nowSec = overrideNowSec ?? (S.NowMs() / 1000);
        EnsureAndRefreshEnergy(working, nowSec);
        var e = V4Data.EnsureObj(working, "energy");
        var power = J.Int(e["power"], 0);
        var store = J.Int(e["store"], 0);
        if (power < amount)
        {
            errCode = V4Data.EnergyNotEnough;
            return false;
        }
        var wasAtOrAboveCap = power >= RenewLimit;
        var nextPower = power - amount;
        e["power"] = nextPower;
        if (wasAtOrAboveCap && nextPower < RenewLimit)
        {
            e["powerLastRenewSec"] = nowSec;
            e["storeLastRenewSec"] = nowSec;
        }
        SyncEnergyBagMirrors(working, nextPower, store);
        return true;
    }

    public static bool TryAddPower(JsonObject working, int amount, out int errCode, long? overrideNowSec = null)
    {
        errCode = V4Data.OK;
        if (amount <= 0) { errCode = V4Data.ErrItemInvalidParams; return false; }
        var nowSec = overrideNowSec ?? (S.NowMs() / 1000);
        EnsureAndRefreshEnergy(working, nowSec);
        var e = V4Data.EnsureObj(working, "energy");
        var power = J.Int(e["power"], 0);
        var store = J.Int(e["store"], 0);
        if ((long)power + amount > ChargeLimit)
        {
            errCode = V4Data.ErrEnergyMaxCharge;
            return false;
        }
        var wasBelowCap = power < RenewLimit;
        var nextPower = power + amount;
        e["power"] = nextPower;
        if (wasBelowCap && nextPower >= RenewLimit)
        {
            e["powerLastRenewSec"] = nowSec;
            e["storeLastRenewSec"] = nowSec;
        }
        SyncEnergyBagMirrors(working, nextPower, store);
        return true;
    }

    public static bool TryConvertStoreToPower(JsonObject working, int amount, out int errCode, long? overrideNowSec = null)
    {
        errCode = V4Data.OK;
        if (amount <= 0) { errCode = V4Data.ErrItemInvalidParams; return false; }
        var nowSec = overrideNowSec ?? (S.NowMs() / 1000);
        EnsureAndRefreshEnergy(working, nowSec);
        var e = V4Data.EnsureObj(working, "energy");
        var power = J.Int(e["power"], 0);
        var store = J.Int(e["store"], 0);
        if (store < amount)
        {
            errCode = V4Data.StoreEnergyNotEnough;
            return false;
        }
        if ((long)power + amount > ChargeLimit)
        {
            errCode = V4Data.ErrEnergyMaxCharge;
            return false;
        }
        var wasAtStoreCap = store >= StoreLimit;
        var nextStore = store - amount;
        var nextPower = power + amount;
        e["store"] = nextStore;
        e["power"] = nextPower;
        if (wasAtStoreCap && nextStore < StoreLimit)
            e["storeLastRenewSec"] = nowSec;
        if (nextPower >= RenewLimit)
            e["powerLastRenewSec"] = nowSec;
        SyncEnergyBagMirrors(working, nextPower, nextStore);
        return true;
    }

    // ==================== DAILY LIVENESS CORE (db_daily_activity.db) ====================

    static (string DayKey, long DayEndSec) ComputeDailyWindow(long nowSec)
    {
        // Official Wuthering Waves daily reset is 04:00 UTC+8 (= 20:00 UTC previous day).
        var utcPlus8 = DateTimeOffset.FromUnixTimeSeconds(nowSec).ToOffset(TimeSpan.FromHours(8));
        var shifted = utcPlus8.AddHours(-4);
        var dayStart = new DateTimeOffset(shifted.Year, shifted.Month, shifted.Day, 4, 0, 0, TimeSpan.FromHours(8));
        var dayEnd = dayStart.AddDays(1);
        return ($"{shifted.Year:D4}-{shifted.Month:D2}-{shifted.Day:D2}", dayEnd.ToUnixTimeSeconds());
    }

    static int DefaultTargetForTask(int taskId) => taskId == TaskSpendWaveplates ? 180 : 1;

    public static bool EnsureAndRefreshLiveness(JsonObject working, bool markDailyLogin = false, long? overrideNowSec = null)
    {
        var nowSec = overrideNowSec ?? (S.NowMs() / 1000);
        var (dayKey, dayEnd) = ComputeDailyWindow(nowSec);
        var changed = false;

        var lv = working["liveness"] as JsonObject;
        if (lv is null || J.Str(lv["dayKey"]) != dayKey)
        {
            var tasks = new JsonObject();
            var cfgTasks = LivenessCfg()["tasks"] as JsonObject ?? new JsonObject();
            foreach (var tid in ActiveDailyTaskIds)
            {
                if (!cfgTasks.ContainsKey(tid.ToString())) continue;
                var target = DefaultTargetForTask(tid);
                tasks[tid.ToString()] = new JsonObject
                {
                    ["current"] = 0,
                    ["target"] = target,
                    ["finished"] = false,
                    ["taken"] = false,
                };
            }
            lv = new JsonObject
            {
                ["dayKey"] = dayKey,
                ["dayEnd"] = dayEnd,
                ["count"] = 0,
                ["rewardedTiers"] = new JsonArray(),
                ["tasks"] = tasks,
            };
            working["liveness"] = lv;
            changed = true;
        }
        else if (J.Long(lv["dayEnd"]) != dayEnd)
        {
            lv["dayEnd"] = dayEnd;
            changed = true;
        }

        if (markDailyLogin && RecordLivenessProgress(working, TaskDailyLogin, 1))
            changed = true;

        return changed;
    }

    /// <summary>Advances a daily Liveness task inside a working player mutation. Returns true if task progress changed.</summary>
    public static bool RecordLivenessProgress(JsonObject working, int taskId, int delta)
    {
        if (delta <= 0) return false;
        EnsureAndRefreshLiveness(working);
        var lv = V4Data.EnsureObj(working, "liveness");
        var tasks = V4Data.EnsureObj(lv, "tasks");
        var key = taskId.ToString();
        if (tasks[key] is not JsonObject t)
        {
            var cfgTasks = LivenessCfg()["tasks"] as JsonObject;
            if (cfgTasks is null || !cfgTasks.ContainsKey(key)) return false;
            t = new JsonObject { ["current"] = 0, ["target"] = DefaultTargetForTask(taskId), ["finished"] = false, ["taken"] = false };
            tasks[key] = t;
        }
        var target = Math.Max(1, J.Int(t["target"], DefaultTargetForTask(taskId)));
        var cur = Math.Max(0, J.Int(t["current"]));
        if (cur >= target && J.Bool(t["finished"])) return false;
        var next = Math.Min(target, cur + delta);
        t["current"] = next;
        t["finished"] = next >= target;
        return true;
    }

    public static JsonObject BuildLivenessInfoWire(JsonObject p)
    {
        var lv = p["liveness"] as JsonObject;
        var rewarded = new JsonArray();
        if (lv?["rewardedTiers"] is JsonArray rt)
            foreach (var n in rt) rewarded.Add(J.Int(n));

        var tasksWire = new JsonArray();
        if (lv?["tasks"] is JsonObject tasks)
        {
            foreach (var (k, v) in tasks.OrderBy(kv => int.TryParse(kv.Key, out var n) ? n : int.MaxValue))
            {
                if (!int.TryParse(k, out var tid) || v is not JsonObject t) continue;
                tasksWire.Add(new JsonObject
                {
                    ["Id"] = tid,
                    ["Current"] = J.Int(t["current"]),
                    ["Target"] = Math.Max(1, J.Int(t["target"], DefaultTargetForTask(tid))),
                    ["IsFinished"] = J.Bool(t["finished"]),
                    ["IsTaken"] = J.Bool(t["taken"]),
                    ["IsConditionUnlock"] = true,
                });
            }
        }

        return new JsonObject
        {
            ["LivenessCount"] = J.Int(lv?["count"]),
            ["RewardedLiveness"] = rewarded,
            ["Tasks"] = tasksWire,
            ["DayEnd"] = J.Long(lv?["dayEnd"], ComputeDailyWindow(S.NowMs() / 1000).DayEndSec),
            ["AreaId"] = 1,
        };
    }

    public static JsonObject BuildLivenessUpdateNotify(JsonObject p) =>
        new() { ["LivenessInfo"] = BuildLivenessInfoWire(p) };

    // ==================== GIFT PACKAGE HELPERS (db_giftpackage.db) ====================

    static List<(int Id, long Count)> ParseKvPairs(JsonArray? arr)
    {
        var res = new List<(int, long)>();
        if (arr is null) return res;
        foreach (var n in arr)
            if (n is JsonArray pair && pair.Count >= 2 && J.Int(pair[0]) > 0 && J.Long(pair[1]) > 0)
                res.Add((J.Int(pair[0]), J.Long(pair[1])));
        return res;
    }

    static int PickWeightedIndex(List<(int Id, long Count)> content, List<(int Id, long Weight)> weights)
    {
        if (content.Count <= 1) return 0;
        var wMap = new Dictionary<int, long>();
        foreach (var (id, w) in weights) if (w > 0) wMap[id] = w;
        long total = 0;
        var wArr = new long[content.Count];
        for (var i = 0; i < content.Count; i++)
        {
            var w = wMap.TryGetValue(content[i].Id, out var found) ? found : 100L;
            wArr[i] = w;
            total += w;
        }
        if (total <= 0) return Random.Shared.Next(content.Count);
        var roll = Random.Shared.NextInt64(total);
        long acc = 0;
        for (var i = 0; i < content.Count; i++)
        {
            acc += wArr[i];
            if (roll < acc) return i;
        }
        return content.Count - 1;
    }

    // ==================== HANDLER REGISTRATION ====================

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // 16179 EnergySyncRequest -> 23716 EnergySyncResponse
        d.Register(16179, ctx =>
        {
            if (ctx.OwnPlayer() is null)
            { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount, ["SyncInfoList"] = new JsonArray() }); return; }

            var reqIds = new List<int>();
            if (ctx.Req["Ids"] is JsonArray idsArr)
                foreach (var n in idsArr)
                {
                    var id = J.Int(n);
                    if (id > 0) reqIds.Add(id);
                }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var changed = EnsureAndRefreshEnergy(working);
                var wire = BuildEnergyInfoList(working, reqIds);
                return (changed, wire);
            }, out var list);

            if (outcome == PlayerMutateOutcome.SaveFailed)
            { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrSavePlayerData, ["SyncInfoList"] = new JsonArray() }); return; }

            ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.OK, ["SyncInfoList"] = list ?? BuildEnergyInfoList(ctx.OwnPlayer()!, reqIds) });
        });

        // 20713 LivenessRequest -> 22390 LivenessResponse
        d.Register(20713, ctx =>
        {
            if (ctx.OwnPlayer() is null)
            { ctx.Respond(new JsonObject { ["LivenessInfo"] = new JsonObject() }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var changed = EnsureAndRefreshLiveness(working);
                return (changed, BuildLivenessInfoWire(working));
            }, out var wire);

            ctx.Respond(new JsonObject { ["LivenessInfo"] = wire ?? BuildLivenessInfoWire(ctx.OwnPlayer()!) });
        });

        // 18666 LivenessTaskTakeRequest -> 17331 LivenessTaskTakeResponse + 17062 + 28216
        d.Register(18666, ctx =>
        {
            if (ctx.OwnPlayer() is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["TaskIds"] = new JsonArray() }); return; }

            var reqTaskIds = (ctx.Req["TaskIds"] as JsonArray)?.Select(x => J.Int(x)).Where(x => x > 0).Distinct().ToList() ?? new List<int>();
            if (reqTaskIds.Count == 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrLivenessTaskRewardParam, ["TaskIds"] = new JsonArray() }); return; }

            var cfgTasks = LivenessCfg()["tasks"] as JsonObject ?? new JsonObject();
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                EnsureAndRefreshLiveness(working);
                var lv = V4Data.EnsureObj(working, "liveness");
                var tasks = V4Data.EnsureObj(lv, "tasks");

                var pointsToAdd = 0;
                foreach (var tid in reqTaskIds)
                {
                    var tk = tid.ToString();
                    if (cfgTasks[tk] is not JsonObject ctask)
                        return (false, new LivenessTaskRes(V4Data.ErrLivenessTaskNotFound, new JsonArray(), 0, new JsonObject()));
                    if (tasks[tk] is not JsonObject tState)
                        return (false, new LivenessTaskRes(V4Data.ErrLivenessTaskDataNotFound, new JsonArray(), 0, new JsonObject()));
                    if (!J.Bool(tState["finished"]))
                        return (false, new LivenessTaskRes(V4Data.ErrLivenessTaskNotFinish, new JsonArray(), 0, new JsonObject()));
                    if (J.Bool(tState["taken"]))
                        return (false, new LivenessTaskRes(V4Data.ErrLivenessTaskRewarded, new JsonArray(), 0, new JsonObject()));
                    pointsToAdd += Math.Max(0, J.Int(ctask["points"], 20));
                }

                var takenArr = new JsonArray();
                foreach (var tid in reqTaskIds)
                {
                    tasks[tid.ToString()]!["taken"] = true;
                    takenArr.Add(tid);
                }
                var newCount = J.Int(lv["count"]) + pointsToAdd;
                lv["count"] = newCount;
                return (true, new LivenessTaskRes(V4Data.OK, takenArr, newCount, BuildLivenessInfoWire(working)));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            {
                var code = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrLivenessTaskRewardParam);
                ctx.Respond(new JsonObject { ["ErrorCode"] = code, ["TaskIds"] = new JsonArray() });
                return;
            }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["TaskIds"] = res.TakenIds });
            ctx.Push(17062, new JsonObject { ["LivenessCount"] = res.LivenessCount });
            ctx.Push(28216, new JsonObject { ["LivenessInfo"] = res.LivenessInfo });
        });

        // 20597 LivenessTakeRequest -> 19798 LivenessTakeResponse + 28216 + 24142/19931
        d.Register(20597, ctx =>
        {
            if (ctx.OwnPlayer() is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["Ids"] = new JsonArray() }); return; }

            var reqIds = (ctx.Req["Ids"] as JsonArray)?.Select(x => J.Int(x)).Where(x => x > 0).Distinct().ToList() ?? new List<int>();
            if (reqIds.Count == 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrLivenessRewardParam, ["Ids"] = new JsonArray() }); return; }

            var tiersArr = LivenessCfg()["tiers"] as JsonArray ?? new JsonArray();
            var tierById = new Dictionary<int, (int Goal, int DropId)>();
            foreach (var n in tiersArr.OfType<JsonObject>())
                tierById[J.Int(n["id"])] = (J.Int(n["goal"]), J.Int(n["dropId"]));

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                EnsureAndRefreshLiveness(working);
                var lv = V4Data.EnsureObj(working, "liveness");
                var curCount = J.Int(lv["count"]);
                var rewarded = V4Data.EnsureArr(lv, "rewardedTiers");
                var rewardedSet = rewarded.Select(x => J.Int(x)).ToHashSet();

                foreach (var id in reqIds)
                {
                    if (!tierById.TryGetValue(id, out var tier))
                        return (false, new LivenessTierRes(V4Data.ErrLivenessRewardNotFound, new JsonArray(), new JsonObject(), new JsonArray(), new JsonArray()));
                    if (rewardedSet.Contains(id))
                        return (false, new LivenessTierRes(V4Data.ErrLivenessTaskRewarded, new JsonArray(), new JsonObject(), new JsonArray(), new JsonArray()));
                    if (curCount < tier.Goal)
                        return (false, new LivenessTierRes(V4Data.ErrLivenessGoalNotReach, new JsonArray(), new JsonObject(), new JsonArray(), new JsonArray()));
                }

                var affected = new SortedSet<int>();
                var claimedArr = new JsonArray();
                foreach (var id in reqIds)
                {
                    var (_, dropId) = tierById[id];
                    V4Data.GrantDropPackage(working, dropId, affected);
                    rewarded.Add(id);
                    claimedArr.Add(id);
                }

                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new LivenessTierRes(V4Data.OK, claimedArr, BuildLivenessInfoWire(working), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            {
                var code = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrLivenessRewardParam);
                ctx.Respond(new JsonObject { ["ErrorCode"] = code, ["Ids"] = new JsonArray() });
                return;
            }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["Ids"] = res.ClaimedIds });
            ctx.Push(28216, new JsonObject { ["LivenessInfo"] = res.LivenessInfo });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 15964 ItemUseRequest -> 25131 ItemUseResponse + 15434 EnergyUpdateNotify + 24142/19931
        // Verified official 4.0 direct-use effect: Crystal Solvent (10800, ShowUseButton=true) restores 60 Waveplates each
        // up to charge_energy_limit (2400). Role EXP items (43010001..04) and all unverified items remain strictly rejected
        // with ErrItemUseFail (200105) and zero state mutation (preserving R4-03 audit invariants).
        d.Register(15964, ctx =>
        {
            var p = ctx.OwnPlayer();
            var id = J.Long(ctx.Req["ItemId"]);
            var count = J.Long(ctx.Req["Count"]);
            if (p is null || id <= 0 || id > int.MaxValue || count <= 0 || count > int.MaxValue)
            { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemInvalidParams }); return; }

            var catalogItems = V4Data.Catalog()["items"] as JsonObject;
            if (catalogItems is null || !catalogItems.ContainsKey(id.ToString()))
            { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemInvalidParams }); return; }

            if (S.BagCount(p, id) < count)
            { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemNotEnough }); return; }

            if (id != SolventItemId)
            {
                Log.Warn($"[v4][15964] rejected unsupported item use: player={ctx.Session.PlayerId} itemId={id} count={count} (only verified 10800 Crystal Solvent supported on 15964; role EXP requires 22518; gifts require 17468)");
                ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemUseFail });
                return;
            }

            if (count > ChargeLimit / SolventEnergyGain + 1)
            { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrEnergyMaxCharge }); return; }

            var addPower = (int)(count * SolventEnergyGain);
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.BagCount(working, SolventItemId) < count)
                    return (false, new ItemUseRes(V4Data.ErrItemNotEnough, null, new JsonArray(), new JsonArray()));
                if (!TryAddPower(working, addPower, out var eCode))
                    return (false, new ItemUseRes(eCode, null, new JsonArray(), new JsonArray()));
                S.BagSpend(working, SolventItemId, count);
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, new[] { SolventItemId });
                return (true, new ItemUseRes(V4Data.OK, BuildEnergyUpdateNotify(working), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            {
                var code = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemUseFail);
                ctx.Respond(new JsonObject { ["ErrCode"] = code });
                return;
            }

            ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.OK });
            if (res.EnergyPush is not null) ctx.Push(15434, res.EnergyPush);
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 17468 ItemGiftUseRequest -> 18369 ItemGiftUseResponse + 27892 ItemGiftUseNotify + bag/weapon/phantom pushes.
        // Backed by all 457 official 4.0 gift packages (Types 0..6) in db_giftpackage.db and 510 item mappings in db_item.db.
        d.Register(17468, ctx =>
        {
            var p = ctx.OwnPlayer();
            var itemId = J.Int(ctx.Req["ItemId"]);
            var count = J.Long(ctx.Req["Count"]);
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["Infos"] = new JsonArray() }); return; }
            if (itemId <= 0 || count <= 0 || count > 999)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["Infos"] = new JsonArray() }); return; }
            if (S.BagCount(p, itemId) < count)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemNotEnough, ["Infos"] = new JsonArray() }); return; }

            var gifts = GiftsCfg();
            var itemToGift = gifts["itemToGift"] as JsonObject;
            var packages = gifts["packages"] as JsonObject;
            if (itemToGift is null || packages is null || itemToGift[itemId.ToString()] is null)
            {
                // Unverified/non-gift item strictly rejected with zero deduction.
                ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemUseFail, ["Infos"] = new JsonArray() });
                return;
            }
            var giftId = J.Int(itemToGift[itemId.ToString()]);
            if (packages[giftId.ToString()] is not JsonObject pkg)
            {
                ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrGiftNotExists, ["Infos"] = new JsonArray() });
                return;
            }

            var gType = J.Int(pkg["type"]);
            var availNum = Math.Max(1, J.Int(pkg["availableNum"], 1));
            var content = ParseKvPairs(pkg["content"] as JsonArray);
            var weights = ParseKvPairs(pkg["weights"] as JsonArray);
            if (content.Count == 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrGiftNotExists, ["Infos"] = new JsonArray() }); return; }

            var selectedIds = (ctx.Req["SelectedId"] as JsonArray)?.Select(x => J.Int(x)).Where(x => x > 0).ToList() ?? new List<int>();

            // Build exact grant plan before touching state.
            var grants = new List<(int Id, long Count, bool IsEcho)>();
            if (gType == 0)
            {
                // Type 0: Fixed Gift Pack — grant every item in content * count.
                foreach (var (rid, rcnt) in content)
                    grants.Add((rid, rcnt * count, false));
            }
            else if (gType is 1 or 3 or 5 or 6)
            {
                // Optional / Self-Select packs (Type 1 item/weapon, Type 3 Echo, Type 5 role/mat, Type 6 chain)
                if (selectedIds.Count != availNum)
                { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrGiftOptionalCount, ["Infos"] = new JsonArray() }); return; }
                var contentMap = new Dictionary<int, long>();
                foreach (var (rid, rcnt) in content) contentMap[rid] = rcnt;
                foreach (var sid in selectedIds)
                {
                    if (!contentMap.TryGetValue(sid, out var rcnt))
                    { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrGiftOptionalNotExists, ["Infos"] = new JsonArray() }); return; }
                    grants.Add((sid, rcnt * count, gType == 3));
                }
            }
            else if (gType is 2 or 4)
            {
                // Weighted Random packs (Type 2 random item, Type 4 random Echo e.g. Liveness 100 box 50000063 -> gift 1013)
                var draws = (int)Math.Min(count * availNum, 200);
                for (var i = 0; i < draws; i++)
                {
                    var idx = PickWeightedIndex(content, weights);
                    var (rid, rcnt) = content[idx];
                    grants.Add((rid, rcnt, gType == 4));
                }
            }
            else
            {
                ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrGiftPackType, ["Infos"] = new JsonArray() });
                return;
            }

            var weaponConfs = V4Data.Gameplay()["weapons"] as JsonObject ?? new JsonObject();
            var roleConfs = V4Data.RoleGrowth()["roles"] as JsonObject ?? new JsonObject();
            var phantomConfs = V4Data.Gameplay()["phantoms"] as JsonObject ?? new JsonObject();

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.BagCount(working, itemId) < count)
                    return (false, new GiftUseRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray(), new JsonArray(), new JsonArray(), new JsonArray()));

                S.BagSpend(working, itemId, count);
                var affected = new SortedSet<int> { itemId };
                var infos = new JsonArray();
                var addedWeapons = new JsonArray();
                var addedPhantoms = new JsonArray();

                foreach (var (rid, rcnt, isEchoFlag) in grants)
                {
                    var rKey = rid.ToString();
                    if (isEchoFlag || phantomConfs.ContainsKey(rKey))
                    {
                        var mintCnt = (int)Math.Min(rcnt, 50);
                        for (var k = 0; k < mintCnt; k++)
                        {
                            var ph = V4Data.MintPhantom(working, rid);
                            addedPhantoms.Add(V4Data.MakePhantomWire(ph));
                            infos.Add(new JsonObject { ["Id"] = rid, ["Count"] = 1, ["IncrId"] = J.Int(ph["incrId"]) });
                        }
                    }
                    else if (weaponConfs.ContainsKey(rKey))
                    {
                        var mintCnt = (int)Math.Min(rcnt, 50);
                        var weapons = S.Weapons(working);
                        for (var k = 0; k < mintCnt; k++)
                        {
                            var incr = S.NewWeaponIncrId(working);
                            var w = new JsonObject { ["incrId"] = incr, ["weaponId"] = rid, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1, ["funcValue"] = 0 };
                            weapons[incr.ToString()] = w;
                            addedWeapons.Add(V4Data.MakeWeaponWire(w));
                            infos.Add(new JsonObject { ["Id"] = rid, ["Count"] = 1, ["IncrId"] = incr });
                        }
                    }
                    else if (roleConfs.ContainsKey(rKey))
                    {
                        var roles = S.Roles(working);
                        if (roles[rKey] is JsonObject existingRole)
                        {
                            var ch = J.Int(existingRole["chain"]);
                            if (ch < 6) existingRole["chain"] = ch + 1;
                            else { V4Data.TryAddBagExact(working, 50003, 20); affected.Add(50003); }
                        }
                        else roles[rKey] = S.NewRole(rid);
                        infos.Add(new JsonObject { ["Id"] = rid, ["Count"] = (int)Math.Min(rcnt, int.MaxValue), ["IncrId"] = 0 });
                    }
                    else
                    {
                        if (!V4Data.TryAddBagExact(working, rid, rcnt))
                            return (false, new GiftUseRes(V4Data.ErrPkgCapacityNotEnough, new JsonArray(), new JsonArray(), new JsonArray(), new JsonArray(), new JsonArray()));
                        affected.Add(rid);
                        infos.Add(new JsonObject { ["Id"] = rid, ["Count"] = (int)Math.Min(rcnt, int.MaxValue), ["IncrId"] = 0 });
                    }
                }

                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new GiftUseRes(V4Data.OK, infos, upd, rem, addedWeapons, addedPhantoms));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            {
                var code = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemUseFail);
                ctx.Respond(new JsonObject { ["ErrorCode"] = code, ["Infos"] = new JsonArray() });
                return;
            }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["Infos"] = res.Infos });
            ctx.Push(27892, new JsonObject { ["Id"] = itemId, ["Infos"] = (JsonArray)res.Infos.DeepClone() });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (res.AddedWeapons.Count > 0)
                ctx.Push(26478, new JsonObject { ["AddFromRole"] = false, ["WeaponItemList"] = res.AddedWeapons, ["Reason"] = 1 });
            if (res.AddedPhantoms.Count > 0)
                ctx.Push(19009, new JsonObject { ["Reason"] = 1, ["PhantomItemList"] = res.AddedPhantoms });
        });

        // 22449 GiftPackPreviewRequest -> 28954 GiftPackPreviewResponse
        d.Register(22449, ctx =>
        {
            var gid = J.Int(ctx.Req["GiftPackId"]);
            var previewMap = new JsonObject();
            var pkg = GiftsCfg()["packages"]?[gid.ToString()] as JsonObject;
            if (pkg is not null && J.Int(pkg["type"]) is 3 or 4)
            {
                var content = ParseKvPairs(pkg["content"] as JsonArray);
                foreach (var (phId, _) in content.Take(20))
                {
                    var phConf = V4Data.Gameplay()["phantoms"]?[phId.ToString()] as JsonObject;
                    var fg = (phConf?["fetterGroups"] as JsonArray)?.Count > 0 ? J.Int((phConf["fetterGroups"] as JsonArray)![0]) : 0;
                    previewMap[phId.ToString()] = new JsonObject
                    {
                        ["Id"] = phId,
                        ["IncrId"] = 0,
                        ["PhantomLevel"] = 0,
                        ["FetterGroupId"] = fg,
                        ["StackCount"] = 1,
                    };
                }
            }
            ctx.Respond(new JsonObject { ["PhantomPreview"] = previewMap });
        });

        // 16638 ExchangeRewardInfoRequest -> 26788 ExchangeRewardInfoResponse
        d.Register(16638, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["SharedDict"] = new JsonObject(), ["ExchangeRewardDict"] = new JsonObject() }); return; }
            var exState = V4Data.EnsureObj(p, "exchangeRewards");
            var sharedMap = new JsonObject();
            if (exState["shared"] is JsonObject sh)
                foreach (var (k, v) in sh) sharedMap[k] = J.Int(v);
            var rewardMap = new JsonObject();
            if (exState["rewards"] is JsonObject rw)
                foreach (var (k, v) in rw) rewardMap[k] = J.Int(v);
            ctx.Respond(new JsonObject { ["SharedDict"] = sharedMap, ["ExchangeRewardDict"] = rewardMap });
        });

        // 19316 ItemExchangeInfoRequest -> 26283 ItemExchangeInfoResponse
        // Merges official 4.0 db_item_exchange.db entries with optional data/exchange_costs.json overrides.
        d.Register(19316, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ItemExchangeInfos"] = new JsonArray() }); return; }
            var rec = V4Data.EnsureObj(p, "exchangeCounts");
            var seen = new HashSet<int>();
            var arr = new JsonArray();

            foreach (var (k, _) in ItemExchangeCfg())
            {
                if (!int.TryParse(k, out var iid) || !seen.Add(iid)) continue;
                arr.Add(new JsonObject
                {
                    ["ItemId"] = iid,
                    ["TodayTimes"] = J.Int(rec[k]),
                    ["TotalTimes"] = J.Int(rec[k]),
                    ["DailyLimit"] = 0,
                    ["TotalLimit"] = 0,
                });
            }
            foreach (var (k, v) in V4Data.ExchangeCosts())
            {
                if (!int.TryParse(k, out var iid) || v is not JsonObject o || !seen.Add(iid)) continue;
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

        // 25066 ItemExchangeRequest -> 23721 ItemExchangeResponse (official db_item_exchange.db + optional exchange_costs.json).
        d.Register(25066, ctx =>
        {
            var itemId = J.Int(ctx.Req["ItemId"]);
            var times = J.Long(ctx.Req["ExchangeTimes"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (itemId <= 0 || times <= 0 || times > 1000)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["ItemId"] = itemId, ["ItemCount"] = 0 }); return; }

            var costs = new List<(int CostItem, long CostCount)>();
            long gainEach = 0;
            if (V4Data.ExchangeCosts()[itemId.ToString()] is JsonObject customDef)
            {
                var ci = J.Int(customDef["costItem"]);
                var cc = J.Long(customDef["costCount"]);
                gainEach = Math.Max(1L, J.Long(customDef["gainCount"], 1));
                if (ci > 0 && cc > 0) costs.Add((ci, cc));
            }
            else if (ItemExchangeCfg()[itemId.ToString()] is JsonArray officialTiers && officialTiers.Count > 0 && officialTiers[0] is JsonObject tier)
            {
                gainEach = Math.Max(1L, J.Long(tier["gainCount"], 1));
                foreach (var (ci, cc) in ParseKvPairs(tier["cost"] as JsonArray))
                    costs.Add((ci, cc));
            }

            if (costs.Count == 0 || gainEach <= 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemUseFail, ["ItemId"] = itemId, ["ItemCount"] = 0 }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                foreach (var (ci, cc) in costs)
                    if (S.BagCount(working, ci) < cc * times)
                        return (false, new ItemExchangeRes(V4Data.ErrItemNotEnough, 0, new JsonArray(), new JsonArray()));

                var affected = new SortedSet<int> { itemId };
                foreach (var (ci, cc) in costs) { S.BagSpend(working, ci, cc * times); affected.Add(ci); }
                var totalGain = gainEach * times;
                if (!V4Data.TryAddBagExact(working, itemId, totalGain))
                    return (false, new ItemExchangeRes(V4Data.ErrPkgCapacityNotEnough, 0, new JsonArray(), new JsonArray()));
                var rec = V4Data.EnsureObj(working, "exchangeCounts");
                rec[itemId.ToString()] = J.Long(rec[itemId.ToString()]) + times;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new ItemExchangeRes(V4Data.OK, (int)Math.Min(totalGain, int.MaxValue), upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            {
                var code = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemUseFail);
                ctx.Respond(new JsonObject { ["ErrorCode"] = code, ["ItemId"] = itemId, ["ItemCount"] = 0 });
                return;
            }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["ItemId"] = itemId, ["ItemCount"] = res.Gain });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });
    }

    sealed record LivenessTaskRes(int Code, JsonArray TakenIds, int LivenessCount, JsonObject LivenessInfo);
    sealed record LivenessTierRes(int Code, JsonArray ClaimedIds, JsonObject LivenessInfo, JsonArray Updated, JsonArray Removed);
    sealed record ItemUseRes(int Code, JsonObject? EnergyPush, JsonArray Updated, JsonArray Removed);
    sealed record GiftUseRes(int Code, JsonArray Infos, JsonArray Updated, JsonArray Removed, JsonArray AddedWeapons, JsonArray AddedPhantoms);
    sealed record ItemExchangeRes(int Code, int Gain, JsonArray Updated, JsonArray Removed);
}
