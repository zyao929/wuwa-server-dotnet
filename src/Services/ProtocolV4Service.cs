using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>WUWA_PROTOCOL=4.0 handlers backed by the reflected Aki.Protocol.dll schema and 4.0 ConfigDB catalog.</summary>
public static class ProtocolV4Service
{
    // Values verified by name in the 4.0 Aki.Protocol.ErrorCode enum.
    const int OK = 0, InvalidToken = 7, NoAccount = 26, GateCreate = 32;
    const int CreateCharacterFailed = 100004, CharacterAlreadyCreated = 1100205;
    const int ErrRoleNoConfig = 200005, ErrRoleNotActive = 200007, ErrRoleConfigNotRight = 200014, ErrRoleLevelMax = 200015;
    const int ErrRoleInvalidNameLength = 200019, ErrRoleExpInvalid = 200020;
    const int ErrRoleItemListEmpty = 200024, ErrRoleItemListCountOutRange = 200025, ErrRoleItemExpError = 200026, ErrRoleItemListNoEnough = 200030;
    const int ErrItemNotEnough = 200099, ErrItemInvalidParams = 200103, ErrItemUseFail = 200105, ErrPkgCapacityNotEnough = 200108;
    const int ErrSavePlayerData = 2600148;
    static JsonObject? _catalog;
    static JsonObject? _roleGrowth;
    static readonly object CatalogGate = new();

    static JsonObject Catalog()
    {
        lock (CatalogGate)
        {
            return _catalog ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "runtime_catalog.json"));
        }
    }

    static JsonObject RoleGrowth()
    {
        lock (CatalogGate)
        {
            return _roleGrowth ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "role_growth_4_0.json"));
        }
    }

    static long SlotsFor(long count, long maxStack)
    {
        if (count <= 0) return 0;
        var s = maxStack > 0 ? maxStack : 9999L;
        return (count + s - 1) / s;
    }

    static long CountNormalBagSlots(JsonObject p, JsonObject catalogItems, JsonObject expItemsCfg)
    {
        long total = 0;
        foreach (var (k, v) in S.Items(p))
        {
            if (!int.TryParse(k, out var id) || id <= 0) continue;
            var o = v as JsonObject;
            var cnt = o != null ? J.Long(o["count"]) : J.Long(v);
            if (cnt <= 0) continue;
            if (o != null && J.Long(o["endTime"]) > 0) continue;
            // ItemType == 0 are currencies (e.g. Shell Credit 2) and do not occupy normal bag slots.
            if (catalogItems[k] is JsonObject ci && J.Long(ci["type"]) == 0) continue;
            var maxStack = expItemsCfg[k] is JsonObject ei ? J.Long(ei["maxStackableNum"], 9999) : 9999L;
            total += SlotsFor(cnt, maxStack);
        }
        return total;
    }

    /// <summary>
    /// Adds exactly <paramref name="addCount"/> units to <paramref name="p"/> without silent truncation.
    /// Returns false if adding would exceed <paramref name="maxCapacity"/> or int32 wire bounds.
    /// </summary>
    static bool TryAddBagExact(JsonObject p, long itemId, long addCount, long maxCapacity)
    {
        if (addCount <= 0 || itemId <= 0 || maxCapacity <= 0) return false;
        var cap = Math.Min(maxCapacity, int.MaxValue);
        var items = S.Items(p);
        var key = itemId.ToString();
        long cur = 0;
        JsonObject? existingObj = null;
        if (items.TryGetPropertyValue(key, out var v) && v is not null)
        {
            existingObj = v as JsonObject;
            cur = existingObj != null ? J.Long(existingObj["count"]) : J.Long(v);
        }
        if (cur < 0 || addCount > cap - cur) return false;
        var nv = cur + addCount;
        if (existingObj != null) existingObj["count"] = nv;
        else items[key] = new JsonObject { ["count"] = nv, ["uniqId"] = Random.Shared.Next(100000, 999999), ["endTime"] = 0 };
        return S.BagCount(p, itemId) - cur == addCount;
    }

    static JsonArray RoleList(GameRuntime rt, JsonObject p)
    {
        var arr = new JsonArray();
        foreach (var (key, node) in S.Roles(p))
        {
            if (!long.TryParse(key, out var rid) || node is not JsonObject r) continue;
            arr.Add(V4Data.MakeRoleWire(p, rid, r));
        }
        return arr;
    }

    static JsonArray NormalItems(JsonObject p)
    {
        var arr = new JsonArray();
        foreach (var (k, v) in S.Items(p))
        {
            if (!int.TryParse(k, out var id) || id <= 0) continue;
            var o = v as JsonObject;
            var count = o != null ? J.Long(o["count"]) : J.Long(v);
            if (count <= 0) continue;
            if (o != null && J.Long(o["endTime"]) > 0) continue;
            arr.Add(new JsonObject { ["Id"] = id, ["Count"] = (int)Math.Min(count, int.MaxValue), ["ExpireTime"] = o != null ? J.Long(o["endTime"]) : 0 });
        }
        return arr;
    }

    static JsonArray TimedItems(JsonObject p)
    {
        var arr = new JsonArray();
        foreach (var (k, v) in S.Items(p))
        {
            if (!int.TryParse(k, out var id) || id <= 0 || v is not JsonObject o) continue;
            var count = J.Long(o["count"]); var end = J.Long(o["endTime"]);
            if (count <= 0 || end <= 0) continue;
            arr.Add(new JsonObject { ["Id"] = id, ["Count"] = (int)Math.Min(count, int.MaxValue), ["IncrId"] = J.Int(o["uniqId"]), ["ExpireTime"] = end });
        }
        return arr;
    }

    static JsonArray WeaponItems(JsonObject p)
    {
        var arr = new JsonArray();
        foreach (var (_, node) in S.Weapons(p))
        {
            if (node is not JsonObject w) continue;
            var item = new JsonObject
            {
                ["Id"] = J.Int(w["weaponId"]), ["IncrId"] = J.Int(w["incrId"]), ["WeaponLevel"] = J.Int(w["level"], 1),
                ["WeaponExp"] = J.Int(w["exp"]), ["WeaponBreach"] = J.Int(w["breach"]), ["WeaponResonLevel"] = J.Int(w["refine"], 1),
            };
            var role = J.Int(w["roleId"]); if (role != 0) item["RoleId"] = role;
            arr.Add(item);
        }
        return arr;
    }

    static void RestorePlayer(JsonObject target, JsonObject snapshot)
    {
        foreach (var key in target.Select(kv => kv.Key).ToList())
            if (!snapshot.ContainsKey(key)) target.Remove(key);
        foreach (var (key, val) in snapshot) target[key] = val?.DeepClone();
    }

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        d.Register(111, ctx =>
        {
            var key = RandomNumberGenerator.GetBytes(32);
            ctx.Respond(new JsonObject { ["Code"] = OK, ["Type"] = rt.EncryptType, ["Key"] = Convert.ToBase64String(key) });
            if (rt.EncryptType == 2) ctx.Session.Cipher = new SessionCipher(key);
        });

        d.Register(103, ctx =>
        {
            var token = J.Str(ctx.Req["Token"]);
            string? accountId = null;
            var rec = rt.Tokens.Resolve(token);
            if (rec != null) accountId = rec.UserId;
            else if (rt.DevMode && !string.IsNullOrEmpty(rt.DevToken) && token == rt.DevToken) accountId = rt.DevToken;
            if (string.IsNullOrEmpty(accountId))
            {
                ctx.Session.AccountId = null; ctx.Session.PlayerId = 0; ctx.Session.InGame = false;
                ctx.Respond(new JsonObject { ["Code"] = InvalidToken, ["ReconnectToken"] = "", ["Timestamp"] = S.NowMs(), ["Platform"] = "PC" });
                return;
            }
            ctx.Session.AccountId = accountId;
            var playerId = rt.Store.FindByAccount(accountId);
            ctx.Session.PlayerId = playerId ?? 0; ctx.Session.InGame = false;
            // Reconnect token is a real server-issued token (not the fixed dev token used for this login).
            var reconnectToken = rt.Tokens.Issue(accountId);
            ctx.Respond(new JsonObject { ["Code"] = OK, ["ReconnectToken"] = reconnectToken, ["Timestamp"] = S.NowMs(), ["Platform"] = "PC" });
        });

        d.Register(101, ctx =>
        {
            var name = J.Str(ctx.Req["Name"]).Trim(); var sex = J.Int(ctx.Req["Sex"]);
            if (name.Length < 2 || name.Length > 12) { ctx.Respond(new JsonObject { ["Code"] = ErrRoleInvalidNameLength, ["Name"] = name }); return; }
            var accountId = ctx.Session.AccountId;
            if (string.IsNullOrEmpty(accountId)) { ctx.Respond(new JsonObject { ["Code"] = NoAccount, ["Name"] = name }); return; }
            var outcome = rt.Store.TryCreateInitialized(accountId, name, sex, true, p =>
            {
                S.Roles(p)["1402"] = S.NewRole(1402);
                S.BagAdd(p, 50001, 100, rt.Config); S.BagAdd(p, 50002, 100, rt.Config);
                S.BagAdd(p, 50003, 1000, rt.Config); S.BagAdd(p, 2, 20000, rt.Config);
                var incr = S.NewWeaponIncrId(p);
                S.Weapons(p)[incr.ToString()] = new JsonObject { ["incrId"] = incr, ["weaponId"] = 21010013, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1 };
                V4GachaShopMailService.EnsureWelcomeMail(p);
                V4WorldDungeonSocialQuestService.EnsureInitialMainQuest(p);
                V4MechaMotorService.EnsureMecha(p);
                V4MechaMotorService.EnsureMotor(p);
                p["lastLoginAt"] = S.NowMs();
            }, out var p);
            if (outcome == PlayerCreateOutcome.NameTaken)
            { ctx.Respond(new JsonObject { ["Code"] = CreateCharacterFailed, ["Name"] = name }); return; }
            if (outcome == PlayerCreateOutcome.AccountExists)
            { ctx.Respond(new JsonObject { ["Code"] = CharacterAlreadyCreated, ["Name"] = name }); return; }
            if (outcome != PlayerCreateOutcome.Created || p is null)
            {
                var code = outcome == PlayerCreateOutcome.InitializationFailed ? CreateCharacterFailed : ErrSavePlayerData;
                ctx.Respond(new JsonObject { ["Code"] = code, ["Name"] = name });
                return;
            }
            ctx.Session.PlayerId = J.Long(p["playerId"]); ctx.Session.InGame = false;
            ctx.Respond(new JsonObject { ["Code"] = OK, ["Name"] = name, ["PlayerId"] = (int)J.Long(p["playerId"]), ["CreateTime"] = (int)(J.Long(p["createdAt"]) / 1000) });
            Log.Info($"[v4][101] created account={accountId} player={p["playerId"]} name={name}");
        });

        d.Register(105, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = GateCreate }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            p["lastLoginAt"] = S.NowMs();
            if (!rt.Store.Save(p))
            {
                RestorePlayer(p, snapshot);
                ctx.Respond(new JsonObject { ["Code"] = ErrSavePlayerData });
                return;
            }
            ctx.Session.InGame = true;
            ctx.Respond(new JsonObject { ["Code"] = OK, ["ClientWaitingMode"] = 0, ["ClientWaitingTime"] = 0, ["ClientAutoInInterval"] = 0 });
            ctx.Push(17182, new JsonObject { ["RoleList"] = RoleList(rt, p) });
            ctx.Push(21469, V4GachaShopMailService.BuildMailListNotify(p));
            foreach (var (qid, qbody) in V4WorldDungeonSocialQuestService.BuildQuestEnterPushes(p))
                ctx.Push(qid, qbody);
        });

        d.Register(107, ctx =>
        {
            var p = ctx.OwnPlayer(); var reqId = J.Long(ctx.Req["PlayerId"]); var token = J.Str(ctx.Req["ReconnectToken"]);
            var rec = rt.Tokens.Resolve(token); var devOk = rt.DevMode && token == rt.DevToken;
            var tokOk = string.IsNullOrEmpty(token) ? true : (devOk || (rec != null && rec.UserId == ctx.Session.AccountId));
            if (p is null || (reqId != 0 && reqId != ctx.Session.PlayerId) || !tokOk)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = NoAccount, ["Timestamp"] = S.NowMs() }); return; }
            ctx.Session.InGame = true;
            ctx.Respond(new JsonObject { ["ErrorCode"] = OK, ["LastRecvSeqNo"] = J.Int(ctx.Req["LastSvrSeqNo"]), ["Timestamp"] = S.NowMs(), ["IsPermittedSilentLogin"] = true });
            ctx.Push(17182, new JsonObject { ["RoleList"] = RoleList(rt, p) });
        });
        d.Register(1650, _ => { });

        d.Register(27989, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = OK, ["Info"] = new JsonObject
            {
                ["PlayerId"] = (int)J.Long(p["playerId"]), ["Name"] = J.Str(p["name"]), ["Level"] = J.Int(p["level"], 1),
                ["OriginWorldLevel"] = 1, ["CurWorldLevel"] = J.Int(p["worldLevel"], 1), ["Signature"] = "", ["Sex"] = J.Int(p["sex"]),
                ["LastOfflineTime"] = J.Long(p["lastLoginAt"]),
            }});
        });
        d.Register(20879, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Code"] = NoAccount }); return; }
            ctx.Respond(new JsonObject { ["Code"] = OK, ["RoleList"] = RoleList(rt, p) });
        });
        d.Register(18882, ctx =>
        {
            var p = ctx.OwnPlayer(); if (p is null) { ctx.Respond(new JsonObject { ["NormalItemList"] = new JsonArray() }); return; }
            ctx.Respond(new JsonObject { ["NormalItemList"] = NormalItems(p) });
        });
        d.Register(17800, ctx =>
        {
            var p = ctx.OwnPlayer(); if (p is null) { ctx.Respond(new JsonObject { ["ItemList"] = new JsonArray() }); return; }
            ctx.Respond(new JsonObject { ["ItemList"] = TimedItems(p) });
        });
        d.Register(25867, ctx =>
        {
            var p = ctx.OwnPlayer(); if (p is null) { ctx.Respond(new JsonObject { ["WeaponItemList"] = new JsonArray() }); return; }
            ctx.Respond(new JsonObject { ["WeaponItemList"] = WeaponItems(p) });
        });
        // 15964 ItemUseRequest -> 25131 ItemUseResponse (schema fields: ItemId=13, Count=8; no RoleId field).
        // Per 4.0 LIVE client/ConfigDB evidence, Role EXP items (43010001..43010004) have ShowUseButton=false and
        // are consumed via 22518 PbUpLevelRoleRequest. Unsupported items MUST be rejected with zero state mutation.
        d.Register(15964, ctx =>
        {
            var p = ctx.OwnPlayer(); var id = J.Long(ctx.Req["ItemId"]); var count = J.Long(ctx.Req["Count"]);
            if (p is null || id <= 0 || id > int.MaxValue || count <= 0 || count > int.MaxValue)
            { ctx.Respond(new JsonObject { ["ErrCode"] = ErrItemInvalidParams }); return; }
            var items = Catalog()["items"] as JsonObject;
            if (items is null || !items.ContainsKey(id.ToString()))
            { ctx.Respond(new JsonObject { ["ErrCode"] = ErrItemInvalidParams }); return; }
            var have = S.BagCount(p, id);
            if (have < count)
            { ctx.Respond(new JsonObject { ["ErrCode"] = ErrItemNotEnough }); return; }
            Log.Warn($"[v4][15964] rejected unsupported item use: player={ctx.Session.PlayerId} itemId={id} count={count} (no verified bag-direct 15964 effect enabled; role EXP items require 22518 PbUpLevelRoleRequest)");
            ctx.Respond(new JsonObject { ["ErrCode"] = ErrItemUseFail });
        });

        // 22518 PbUpLevelRoleRequest -> 23120 PbUpLevelRoleResponse + 20088 PbRoleExpNotify + 24142/19931 bag pushes.
        // Verified 4.0 LIVE vertical slice: consumes confirmed Role EXP items (43010001..43010004) & Shell Credits (2),
        // enforces rolelevelconsume EXP curve and rolebreach level caps, refunds overflow EXP potions into ItemMap,
        // and commits atomically via PlayerStore.TryUpdatePlayer.
        d.Register(22518, ctx =>
        {
            var roleId = J.Long(ctx.Req["RoleId"]);
            var safeRoleId = roleId is > 0 and <= int.MaxValue ? (int)roleId : 0;
            void Fail(int code, int level = 0, int exp = 0) =>
                ctx.Respond(new JsonObject { ["Code"] = code, ["RoleId"] = safeRoleId, ["Level"] = level, ["Exp"] = exp, ["ItemMap"] = new JsonObject() });

            var own = ctx.OwnPlayer();
            if (own is null) { Fail(NoAccount); return; }
            if (roleId <= 0 || roleId > int.MaxValue) { Fail(ErrItemInvalidParams); return; }

            var rawList = ctx.Req["ItemList"] as JsonArray;
            if (rawList is null || rawList.Count == 0) { Fail(ErrRoleItemListEmpty); return; }

            var growth = RoleGrowth();
            var catalogItems = Catalog()["items"] as JsonObject;
            var expItemsCfg = growth["roleExpItems"] as JsonObject;
            var rolesCfg = growth["roles"] as JsonObject;
            var curvesCfg = growth["levelCurves"] as JsonObject;
            var breachCapsCfg = growth["breachCaps"] as JsonObject;
            if (catalogItems is null || expItemsCfg is null || rolesCfg is null || curvesCfg is null || breachCapsCfg is null)
            { Fail(ErrRoleConfigNotRight); return; }

            var shellCreditId = J.Long(growth["shellCreditItemId"], 2);
            var expConvCount = J.Long(growth["expConversionCount"], 350);
            var expConvDiv = Math.Max(1L, J.Long(growth["expConversionDivisor"], 1000));

            var requested = new Dictionary<int, long>();
            long rawGainExp = 0;
            foreach (var entryNode in rawList)
            {
                if (entryNode is not JsonObject entry) { Fail(ErrItemInvalidParams); return; }
                var itemId = J.Long(entry["Key"]);
                var cnt = J.Long(entry["Value"]);
                if (itemId <= 0 || itemId > int.MaxValue || cnt <= 0 || cnt > int.MaxValue)
                { Fail(ErrItemInvalidParams); return; }
                var key = itemId.ToString();
                if (!catalogItems.ContainsKey(key))
                {
                    Log.Warn($"[v4][22518] rejected unknown itemId={itemId} player={ctx.Session.PlayerId} roleId={roleId}");
                    Fail(ErrItemInvalidParams);
                    return;
                }
                if (expItemsCfg[key] is not JsonObject expItemObj)
                {
                    Log.Warn($"[v4][22518] rejected non-exp/unsupported itemId={itemId} player={ctx.Session.PlayerId} roleId={roleId}");
                    Fail(ErrRoleItemExpError);
                    return;
                }
                var basicExp = J.Long(expItemObj["basicExp"]);
                if (basicExp <= 0) { Fail(ErrRoleItemExpError); return; }

                var prevCnt = requested.GetValueOrDefault((int)itemId);
                if (prevCnt > int.MaxValue - cnt) { Fail(ErrRoleItemListCountOutRange); return; }
                requested[(int)itemId] = prevCnt + cnt;

                try { rawGainExp = checked(rawGainExp + checked(cnt * basicExp)); }
                catch (OverflowException) { Fail(ErrRoleExpInvalid); return; }
            }
            if (requested.Count == 0 || rawGainExp <= 0) { Fail(ErrRoleItemListEmpty); return; }

            var sortedRefundItems = expItemsCfg
                .Select(kv => (
                    Id: int.Parse(kv.Key),
                    BasicExp: J.Long(kv.Value?["basicExp"]),
                    MaxStack: Math.Max(1L, J.Long(kv.Value?["maxStackableNum"], 9999)),
                    MaxCapacity: Math.Min((long)int.MaxValue, Math.Max(1L, J.Long(kv.Value?["maxCapacity"], 999999999)))
                ))
                .Where(x => x.BasicExp > 0)
                .OrderByDescending(x => x.BasicExp)
                .ToList();
            if (sortedRefundItems.Count == 0) { Fail(ErrRoleConfigNotRight); return; }
            var minBasicExp = sortedRefundItems[^1].BasicExp;
            var bagSlotCapacity = Math.Max(1L, J.Long(growth["bagSlotCapacity"], 200));

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                RoleUpResult Reject(int code, long lv = 0, long exp = 0) =>
                    new(code, (int)lv, (int)exp, new JsonObject(), new JsonArray(), new JsonArray(), 0, 0, 0);

                var role = S.Role(working, roleId);
                if (role is null)
                    return (false, Reject(ErrRoleNotActive));

                var curLevel = Math.Max(1L, J.Long(role["level"], 1));
                var curExp = Math.Max(0L, J.Long(role["exp"], 0));
                var breach = Math.Max(0L, J.Long(role["breach"], 0));

                if (rolesCfg[roleId.ToString()] is not JsonObject roleCfg)
                    return (false, Reject(ErrRoleNoConfig, curLevel, curExp));

                var roleMaxLevel = J.Long(roleCfg["maxLevel"]);
                var levelConsumeId = J.Long(roleCfg["levelConsumeId"]).ToString();
                var breachId = J.Long(roleCfg["breachId"]).ToString();

                if (breachCapsCfg[breachId] is not JsonObject breachMap
                    || breachMap[breach.ToString()] is null
                    || curvesCfg[levelConsumeId] is not JsonObject curve)
                    return (false, Reject(ErrRoleConfigNotRight, curLevel, curExp));

                var breachCap = J.Long(breachMap[breach.ToString()]);
                var effectiveCap = Math.Min(roleMaxLevel, breachCap);
                if (effectiveCap <= 0)
                    return (false, Reject(ErrRoleConfigNotRight, curLevel, curExp));

                if (curLevel >= effectiveCap)
                    return (false, Reject(ErrRoleLevelMax, curLevel, curExp));

                long expNeededToCap = 0;
                for (var lv = curLevel + 1; lv <= effectiveCap; lv++)
                {
                    var req = J.Long(curve[lv.ToString()]);
                    if (req <= 0)
                        return (false, Reject(ErrRoleConfigNotRight, curLevel, curExp));
                    expNeededToCap += req;
                }
                expNeededToCap -= curExp;
                if (expNeededToCap <= 0)
                    return (false, Reject(ErrRoleLevelMax, curLevel, curExp));

                foreach (var (itemId, needCnt) in requested)
                {
                    if (S.BagCount(working, itemId) < needCnt)
                        return (false, Reject(ErrRoleItemListNoEnough, curLevel, curExp));
                }

                var effectiveExp = Math.Min(rawGainExp, expNeededToCap);
                var overExp = rawGainExp - effectiveExp;
                var shellCost = (effectiveExp * expConvCount + expConvDiv - 1) / expConvDiv;
                if (shellCost > 0 && S.BagCount(working, shellCreditId) < shellCost)
                    return (false, Reject(ErrItemNotEnough, curLevel, curExp));

                var affectedItems = new SortedSet<int>();
                foreach (var (itemId, needCnt) in requested)
                {
                    S.BagSpend(working, itemId, needCnt);
                    affectedItems.Add(itemId);
                }
                if (shellCost > 0)
                {
                    S.BagSpend(working, shellCreditId, shellCost);
                    affectedItems.Add((int)shellCreditId);
                }

                long newLevel = curLevel;
                long newExp;
                if (effectiveExp >= expNeededToCap)
                {
                    newLevel = effectiveCap;
                    newExp = 0;
                }
                else
                {
                    newExp = curExp + effectiveExp;
                    while (newLevel < effectiveCap)
                    {
                        var req = J.Long(curve[(newLevel + 1).ToString()]);
                        if (req <= 0 || newExp < req) break;
                        newExp -= req;
                        newLevel++;
                    }
                }

                // Overflow EXP refund with real multi-stack + bag-slot capacity enforcement and zero silent truncation.
                // Official 4.0 LIVE rule (Aki.Game.dll RoleModel::CalculateExpBackItem IL 0000..0066):
                // greedy descending decomposition across RoleExpItem.BasicExp (20000->8000->3000->1000).
                // If a denomination hits MaxCapcity or bag_size slot capacity, remaining EXP rolls down to smaller
                // denominations; if refundable EXP (>= minBasicExp) still cannot fit, reject atomically (200108).
                var refundMap = new JsonObject();
                long refundedExp = 0;
                long rem = overExp;
                if (overExp > 0)
                {
                    var usedSlots = CountNormalBagSlots(working, catalogItems, expItemsCfg);
                    var freeSlots = bagSlotCapacity - usedSlots;

                    foreach (var ri in sortedRefundItems)
                    {
                        var wantCnt = rem / ri.BasicExp;
                        if (wantCnt <= 0) continue;

                        var curCnt = S.BagCount(working, ri.Id);
                        var capRoom = Math.Max(0L, ri.MaxCapacity - curCnt);
                        var curSlots = SlotsFor(curCnt, ri.MaxStack);
                        var partialRoom = curSlots * ri.MaxStack - curCnt;
                        long extraSlotRoom = 0;
                        if (freeSlots > 0)
                        {
                            // Overflow-safe multiplication bounded by capRoom.
                            extraSlotRoom = freeSlots >= (capRoom / ri.MaxStack) + 1
                                ? capRoom
                                : freeSlots * ri.MaxStack;
                        }
                        var slotRoom = partialRoom >= capRoom - extraSlotRoom ? capRoom : partialRoom + extraSlotRoom;
                        var maxAddable = Math.Min(capRoom, slotRoom);
                        var actualAdd = Math.Min(wantCnt, maxAddable);
                        if (actualAdd <= 0) continue;

                        var newSlots = SlotsFor(curCnt + actualAdd, ri.MaxStack);
                        var slotsDelta = newSlots - curSlots;
                        if (slotsDelta > Math.Max(0L, freeSlots))
                            return (false, Reject(ErrPkgCapacityNotEnough, curLevel, curExp));

                        if (!TryAddBagExact(working, ri.Id, actualAdd, ri.MaxCapacity))
                            return (false, Reject(ErrPkgCapacityNotEnough, curLevel, curExp));

                        freeSlots -= slotsDelta;
                        refundMap[ri.Id.ToString()] = (int)actualAdd;
                        rem -= actualAdd * ri.BasicExp;
                        refundedExp += actualAdd * ri.BasicExp;
                        affectedItems.Add(ri.Id);
                    }

                    // Explicit integrity verification:
                    // 1) Any unrefunded value >= minBasicExp (1000) means bag capacity/stack limits could not
                    //    accommodate all refundable potions -> atomically reject the whole operation.
                    if (rem >= minBasicExp)
                        return (false, Reject(ErrPkgCapacityNotEnough, curLevel, curExp));

                    // 2) Strict total EXP value conservation invariant:
                    //    rawGainExp == effectiveExp + refundedExp + discardedSubUnitExp (0 <= rem < minBasicExp).
                    if (rem < 0 || effectiveExp + refundedExp + rem != rawGainExp)
                        return (false, Reject(ErrRoleExpInvalid, curLevel, curExp));
                }

                role["level"] = newLevel;
                role["exp"] = newExp;
                role["breach"] = breach;

                var updatedItems = new JsonArray();
                var removedItems = new JsonArray();
                foreach (var aid in affectedItems)
                {
                    var remain = S.BagCount(working, aid);
                    if (remain <= 0) removedItems.Add(aid);
                    else updatedItems.Add(new JsonObject { ["Id"] = aid, ["Count"] = (int)Math.Min(remain, int.MaxValue) });
                }

                return (true, new RoleUpResult(OK, (int)newLevel, (int)newExp, refundMap, updatedItems, removedItems, overExp, refundedExp, rem));
            }, out var res);

            if (outcome == PlayerMutateOutcome.NotFound) { Fail(NoAccount); return; }
            if (outcome == PlayerMutateOutcome.SaveFailed)
            {
                var rLive = S.Role(own, roleId);
                Fail(ErrSavePlayerData, rLive != null ? J.Int(rLive["level"], 1) : 0, rLive != null ? J.Int(rLive["exp"]) : 0);
                return;
            }
            if (outcome != PlayerMutateOutcome.Committed || res is null)
            {
                var code = res?.Code ?? ErrItemInvalidParams;
                Log.Warn($"[v4][22518] rejected role level-up: player={ctx.Session.PlayerId} roleId={roleId} code={code}");
                Fail(code, res?.Level ?? 0, res?.Exp ?? 0);
                return;
            }

            if (res.DiscardedSubUnitExp > 0)
            {
                Log.Info($"[v4][22518] overflow sub-unit remainder discarded per Aki.Game.dll RoleModel::CalculateExpBackItem: player={ctx.Session.PlayerId} roleId={roleId} overExp={res.OverExp} refundedExp={res.RefundedExp} discardedSubUnitExp={res.DiscardedSubUnitExp} (< minBasicExp={minBasicExp})");
            }

            ctx.Respond(new JsonObject
            {
                ["Code"] = OK,
                ["RoleId"] = (int)roleId,
                ["Level"] = res.Level,
                ["Exp"] = res.Exp,
                ["ItemMap"] = res.RefundMap,
            });
            ctx.Push(20088, new JsonObject { ["RoleId"] = (int)roleId, ["Level"] = res.Level, ["Exp"] = res.Exp });
            if (res.UpdatedItems.Count > 0)
                ctx.Push(24142, new JsonObject { ["NormalItemList"] = res.UpdatedItems, ["NoTips"] = true });
            if (res.RemovedItems.Count > 0)
                ctx.Push(19931, new JsonObject { ["NormalItemIdList"] = res.RemovedItems });
        });

        V4RoleInventoryService.Register(rt);
        V4WeaponPhantomService.Register(rt);
        V4GachaShopMailService.Register(rt);
        V4WorldDungeonSocialQuestService.Register(rt);
        V4MechaMotorService.Register(rt);
    }

    sealed record RoleUpResult(int Code, int Level, int Exp, JsonObject RefundMap, JsonArray UpdatedItems, JsonArray RemovedItems, long OverExp, long RefundedExp, long DiscardedSubUnitExp);
}
