using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// 4.0 LIVE Gacha (db_gacha.db), Shop &amp; MonthCard (db_shop.db), and Mail (atomic Read/Claim/Favorite/Delete + Pushes).
/// Executor: Gemini Neon.
/// </summary>
public static class V4GachaShopMailService
{
    static readonly int[] FiveStarRoles = { 1104, 1203, 1301, 1302, 1404, 1503 };
    static readonly int[] FourStarRoles = { 1102, 1103, 1202, 1204, 1303, 1402, 1403, 1501, 1502, 1601 };
    static readonly int[] ThreeStarWeapons = { 21010013, 21020013, 21030013, 21040013, 21050013 };

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // ==================== GACHA (4.0 db_gacha.db) ====================

        // 24769 GachaInfoRequest -> 24599 GachaInfoResponse
        d.Register(24769, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["GachaInfos"] = new JsonArray() }); return; }
            var gachas = V4Data.Gameplay()["gachas"] as JsonObject ?? new JsonObject();
            var gState = V4Data.EnsureObj(p, "gacha");
            var byPool = V4Data.EnsureObj(gState, "byPool");
            var list = new JsonArray();
            var now = S.NowMs() / 1000;
            foreach (var (k, v) in gachas.Take(32))
            {
                if (v is not JsonObject g) continue;
                var gid = J.Int(g["id"]);
                var pools = g["pools"] as JsonArray ?? new JsonArray();
                var defaultPool = pools.Count > 0 ? J.Int(pools[0]) : gid;
                var usePool = J.Int(V4Data.EnsureObj(gState, "usePool")[k], defaultPool);
                var poolArr = new JsonArray();
                foreach (var pidNode in pools.Take(4))
                {
                    poolArr.Add(new JsonObject
                    {
                        ["Id"] = J.Int(pidNode), ["BeginTime"] = now - 86400, ["EndTime"] = now + 86400 * 365,
                        ["Title"] = $"Gacha_{gid}", ["SummaryDescribe"] = "4.0 LIVE Pool",
                    });
                }
                list.Add(new JsonObject
                {
                    ["Id"] = gid,
                    ["TodayTimes"] = J.Int(byPool[k]),
                    ["TotalTimes"] = J.Int(byPool[k]),
                    ["ItemId"] = gid <= 5 ? 50001 : 50002,
                    ["UsePoolId"] = usePool,
                    ["Pools"] = poolArr,
                    ["BeginTime"] = now - 86400,
                    ["EndTime"] = now + 86400 * 365,
                    ["DailyLimitTimes"] = 1000,
                    ["TotalLimitTimes"] = 0,
                    ["GachaConsumes"] = new JsonArray
                    {
                        new JsonObject { ["Times"] = 1, ["Consume"] = 1 },
                        new JsonObject { ["Times"] = 10, ["Consume"] = 10 },
                    },
                });
            }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["DailyTotalLeftTimes"] = 1000, ["GachaInfos"] = list, ["RecordId"] = p["playerId"]?.ToString() ?? "" });
        });

        // 22753 GachaPoolDetailRequest -> 29972 GachaPoolDetailResponse
        d.Register(22753, ctx =>
        {
            var poolId = J.Int(ctx.Req["PoolId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var r5 = new JsonArray(); foreach (var id in FiveStarRoles) r5.Add(new JsonObject { ["ItemId"] = id, ["IsUp"] = id == FiveStarRoles[0] });
            var r4 = new JsonArray(); foreach (var id in FourStarRoles) r4.Add(new JsonObject { ["ItemId"] = id, ["IsUp"] = false });
            var w3 = new JsonArray(); foreach (var id in ThreeStarWeapons) w3.Add(new JsonObject { ["ItemId"] = id, ["IsUp"] = false });
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = V4Data.OK,
                ["Detail"] = new JsonObject
                {
                    ["Detail"] = $"Pool {poolId}",
                    ["FiveStarRoleList"] = r5, ["FourStarRoleList"] = r4, ["ThreeStarWeaponList"] = w3,
                    ["FiveStarTitle"] = "5-Star", ["FourStarTitle"] = "4-Star", ["ThreeStarTitle"] = "3-Star",
                },
            });
        });

        // 18382 GachaUsePoolRequest -> 26770 GachaUsePoolResponse
        d.Register(18382, ctx =>
        {
            var gid = J.Int(ctx.Req["GachaId"]);
            var pid = J.Int(ctx.Req["PoolId"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var gachas = V4Data.Gameplay()["gachas"] as JsonObject ?? new JsonObject();
            if (gachas[gid.ToString()] is not JsonObject g)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrGachaConfigNotFound }); return; }
            var pools = g["pools"] as JsonArray ?? new JsonArray();
            if (pools.Count > 0 && !pools.Any(x => J.Int(x) == pid))
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrGachaConfigNotFound }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var gState = V4Data.EnsureObj(working, "gacha");
                V4Data.EnsureObj(gState, "usePool")[gid.ToString()] = pid;
                return (true, V4Data.OK);
            }, out _);
            ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : V4Data.ErrSavePlayerData });
        });

        // 15674 GachaRequest -> 24377 GachaResponse (1 or 10 pull, pity 80 / 4-star pity 10, atomic commit).
        d.Register(15674, ctx =>
        {
            var gid = J.Int(ctx.Req["GachaId"]);
            var times = J.Int(ctx.Req["GachaTimes"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["GachaResults"] = new JsonArray() }); return; }
            if (times != 1 && times != 10) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["GachaResults"] = new JsonArray() }); return; }
            var gachas = V4Data.Gameplay()["gachas"] as JsonObject ?? new JsonObject();
            if (gachas[gid.ToString()] is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrGachaConfigNotFound, ["GachaResults"] = new JsonArray() }); return; }
            var costItem = gid <= 5 ? 50001 : 50002;

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.BagCount(working, costItem) < times)
                    return (false, new GachaRes(V4Data.ErrItemNotEnough, new JsonArray(), new JsonArray(), new JsonArray(), new JsonArray()));
                S.BagSpend(working, costItem, times);
                var affected = new SortedSet<int> { costItem };
                var addedWeapons = new JsonArray();
                var gState = V4Data.EnsureObj(working, "gacha");
                var pity5 = J.Int(gState["pity5"]);
                var pity4 = J.Int(gState["pity4"]);
                var results = new JsonArray();
                var roles = S.Roles(working);
                var weapons = S.Weapons(working);

                for (var i = 0; i < times; i++)
                {
                    pity5++; pity4++;
                    var roll = Random.Shared.NextDouble();
                    int itemId;
                    bool isRole = false;
                    var p5Rate = pity5 >= 80 ? 1.0 : (pity5 >= 66 ? 0.008 + (pity5 - 65) * 0.07 : 0.008);
                    if (roll < p5Rate)
                    {
                        pity5 = 0; pity4 = 0;
                        itemId = FiveStarRoles[Random.Shared.Next(FiveStarRoles.Length)];
                        isRole = true;
                    }
                    else if (pity4 >= 10 || roll < p5Rate + 0.06)
                    {
                        pity4 = 0;
                        itemId = FourStarRoles[Random.Shared.Next(FourStarRoles.Length)];
                        isRole = true;
                    }
                    else
                    {
                        itemId = ThreeStarWeapons[Random.Shared.Next(ThreeStarWeapons.Length)];
                    }

                    var extra = new JsonArray();
                    if (isRole)
                    {
                        var rk = itemId.ToString();
                        if (roles.ContainsKey(rk) && roles[rk] is JsonObject)
                        {
                            var rcCfg = V4Data.RoleStatsSkills();
                            var cGrp = J.Int(rcCfg["roleLinks"]?[rk]?["resonantChainGroupId"], itemId);
                            var wbId = J.Int((rcCfg["resonantChains"]?[cGrp.ToString()]?["1"]?["consume"] as JsonArray)?[0]?[0]);
                            if (wbId > 0)
                            {
                                V4Data.TryAddBagExact(working, wbId, 1);
                                affected.Add(wbId);
                                extra.Add(new JsonObject { ["ItemId"] = wbId, ["ItemCount"] = 1 });
                            }
                            else
                            {
                                V4Data.TryAddBagExact(working, 50003, 20);
                                affected.Add(50003);
                                extra.Add(new JsonObject { ["ItemId"] = 50003, ["ItemCount"] = 20 });
                            }
                        }
                        else roles[rk] = S.NewRole(itemId);
                    }
                    else
                    {
                        var incr = S.NewWeaponIncrId(working);
                        var w = new JsonObject { ["incrId"] = incr, ["weaponId"] = itemId, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1 };
                        weapons[incr.ToString()] = w;
                        addedWeapons.Add(V4Data.MakeWeaponWire(w));
                    }

                    results.Add(new JsonObject
                    {
                        ["GachaReward"] = new JsonObject { ["ItemId"] = itemId, ["ItemCount"] = 1 },
                        ["ExtraRewards"] = extra,
                        ["BottomExtraReward"] = new JsonArray(),
                        ["TransformRewards"] = new JsonArray(),
                    });
                }

                gState["pity5"] = pity5;
                gState["pity4"] = pity4;
                gState["total"] = J.Long(gState["total"]) + times;
                var byPool = V4Data.EnsureObj(gState, "byPool");
                byPool[gid.ToString()] = J.Long(byPool[gid.ToString()]) + times;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new GachaRes(V4Data.OK, results, upd, rem, addedWeapons));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["GachaResults"] = new JsonArray() }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["GachaResults"] = res.Results });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
            if (res.AddedWeapons.Count > 0)
                ctx.Push(26478, new JsonObject { ["AddFromRole"] = false, ["WeaponItemList"] = res.AddedWeapons, ["Reason"] = 1 });
        });

        // ==================== SHOP & MONTH CARD (4.0 db_shop.db) ====================

        // 20590 ShopInfoRequest -> 29662 ShopInfoResponse
        d.Register(20590, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["ShopList"] = new JsonArray() }); return; }
            var shops = V4Data.Gameplay()["shops"] as JsonObject ?? new JsonObject();
            var bought = V4Data.EnsureObj(p, "shopBought");
            var shopList = new JsonArray();
            var now = (uint)(S.NowMs() / 1000);
            foreach (var (sk, sv) in shops)
            {
                if (sv is not JsonObject sh) continue;
                var itemArr = new JsonArray();
                if (sh["items"] is JsonArray items)
                {
                    foreach (var it in items.OfType<JsonObject>())
                    {
                        var gid = J.Int(it["id"]);
                        var moneyList = new JsonArray();
                        if (it["price"] is JsonArray pr)
                            foreach (var pair in pr.OfType<JsonArray>())
                                if (pair.Count >= 2)
                                    moneyList.Add(new JsonObject { ["MoneyId"] = J.Int(pair[0]), ["MoneyNum"] = J.Int(pair[1]) });
                        itemArr.Add(new JsonObject
                        {
                            ["Id"] = gid,
                            ["BoughtCount"] = J.Int(bought[$"{sk}:{gid}"]),
                            ["Lock"] = false,
                            ["ItemId"] = J.Int(it["itemId"]),
                            ["ItemNum"] = Math.Max(1, J.Int(it["itemNum"], 1)),
                            ["MoneyList"] = moneyList,
                            ["LimitNum"] = J.Int(it["limitNum"]),
                            ["SortIndex"] = J.Int(it["sort"]),
                        });
                    }
                }
                shopList.Add(new JsonObject { ["ShopId"] = J.Int(sh["id"]), ["UpdateTime"] = now, ["ItemInfoList"] = itemArr });
            }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["VersionStr"] = "4.0", ["ShopList"] = shopList });
        });

        // 20138 ShopBuyRequest -> 27283 ShopBuyResponse (validates ShopId, GoodsId, LimitNum, official Price, atomic commit).
        d.Register(20138, ctx =>
        {
            var shopId = J.Int(ctx.Req["ShopId"]);
            var goodsId = J.Int(ctx.Req["Id"]);
            var num = J.Int(ctx.Req["Num"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            if (shopId <= 0 || goodsId <= 0 || num <= 0 || num > 999)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["ShopId"] = shopId, ["Id"] = goodsId }); return; }

            var shops = V4Data.Gameplay()["shops"] as JsonObject ?? new JsonObject();
            if (shops[shopId.ToString()] is not JsonObject sh || sh["items"] is not JsonArray items)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["ShopId"] = shopId, ["Id"] = goodsId }); return; }
            var goods = items.OfType<JsonObject>().FirstOrDefault(x => J.Int(x["id"]) == goodsId);
            if (goods is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["ShopId"] = shopId, ["Id"] = goodsId }); return; }

            var itemId = J.Int(goods["itemId"]);
            var itemNum = Math.Max(1, J.Int(goods["itemNum"], 1));
            var limitNum = J.Int(goods["limitNum"]);
            var prices = new List<(int MoneyId, long MoneyNum)>();
            if (goods["price"] is JsonArray pr)
                foreach (var pair in pr.OfType<JsonArray>())
                    if (pair.Count >= 2 && J.Int(pair[0]) > 0 && J.Long(pair[1]) > 0)
                        prices.Add((J.Int(pair[0]), J.Long(pair[1])));
            if (itemId <= 0 || prices.Count == 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["ShopId"] = shopId, ["Id"] = goodsId }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var bought = V4Data.EnsureObj(working, "shopBought");
                var bk = $"{shopId}:{goodsId}";
                var already = J.Int(bought[bk]);
                if (limitNum > 0 && already + num > limitNum)
                    return (false, new ShopBuyRes(V4Data.ErrItemUseFail, already, new JsonArray(), new JsonArray(), null));

                var affected = new SortedSet<int>();
                JsonObject? energyPush = null;

                // Official 4.0 Waveplate refill shops:
                // Shop 6 (goods 10..15): Astrite (3) -> 60 Waveplates (5)
                // Shop 7 (goods 16): Crystal Solvent (10800) -> 60 Waveplates (5)
                // Shop 7 (goods 17, OverPowerShopItem): Crystal Storage (6) -> 1 Waveplate (5) per unit
                if (itemId == V4EnergyLivenessGiftService.PowerItemId)
                {
                    var isStoreConvert = prices.Count == 1 && prices[0].MoneyId == V4EnergyLivenessGiftService.StoreEnergyItemId;
                    if (isStoreConvert)
                    {
                        var convAmt = checked((int)(prices[0].MoneyNum * num));
                        if (!V4EnergyLivenessGiftService.TryConvertStoreToPower(working, convAmt, out var eCode))
                            return (false, new ShopBuyRes(eCode, already, new JsonArray(), new JsonArray(), null));
                    }
                    else
                    {
                        foreach (var (mid, mnum) in prices)
                            if (S.BagCount(working, mid) < mnum * num)
                                return (false, new ShopBuyRes(V4Data.ErrItemNotEnough, already, new JsonArray(), new JsonArray(), null));
                        var addPower = (long)itemNum * num;
                        if (addPower <= 0 || addPower > V4EnergyLivenessGiftService.ChargeLimit)
                            return (false, new ShopBuyRes(V4Data.ErrEnergyMaxCharge, already, new JsonArray(), new JsonArray(), null));
                        if (!V4EnergyLivenessGiftService.TryAddPower(working, (int)addPower, out var eCode))
                            return (false, new ShopBuyRes(eCode, already, new JsonArray(), new JsonArray(), null));
                        foreach (var (mid, mnum) in prices) { S.BagSpend(working, mid, mnum * num); affected.Add(mid); }
                    }
                    energyPush = V4EnergyLivenessGiftService.BuildEnergyUpdateNotify(working);
                }
                else
                {
                    foreach (var (mid, mnum) in prices)
                        if (S.BagCount(working, mid) < mnum * num)
                            return (false, new ShopBuyRes(V4Data.ErrItemNotEnough, already, new JsonArray(), new JsonArray(), null));
                    foreach (var (mid, mnum) in prices) { S.BagSpend(working, mid, mnum * num); affected.Add(mid); }
                    if (!V4Data.TryAddBagExact(working, itemId, (long)itemNum * num))
                        return (false, new ShopBuyRes(V4Data.ErrPkgCapacityNotEnough, already, new JsonArray(), new JsonArray(), null));
                    affected.Add(itemId);
                }

                var nowBought = already + num;
                bought[bk] = nowBought;
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new ShopBuyRes(V4Data.OK, nowBought, upd, rem, energyPush));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrItemInvalidParams), ["ShopId"] = shopId, ["Id"] = goodsId, ["BoughtCount"] = res?.Bought ?? 0 }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["ShopId"] = shopId, ["Id"] = goodsId, ["BoughtCount"] = res.Bought });
            if (res.EnergyPush is not null) ctx.Push(15434, res.EnergyPush);
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 25033 PayShopInfoRequest, 17574 PayShopBuyRequest (disabled/read-only like 3.8), 17398 MonthCardRequest
        d.Register(25033, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["Version"] = "4.0", ["Infos"] = new JsonArray() });
        });
        d.Register(17574, ctx =>
        {
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemUseFail, ["Id"] = J.Int(ctx.Req["Id"]), ["Count"] = 0 });
        });
        d.Register(17398, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["Days"] = J.Int(p["monthCardDays"]), ["IsDailyGot"] = J.Bool(p["monthCardGot"]) });
        });

        // ==================== MAIL (4.0 exact IDs + atomic persistence) ====================

        // 18676 MailReadRequest -> 16001 MailReadResponse
        d.Register(18676, ctx =>
        {
            var mailId = J.Str(ctx.Req["Id"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["Id"] = mailId }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var mail = FindMail(working, mailId);
                if (mail is null) return (false, new MailOpRes(V4Data.ErrMailNotFound, 0, 0, 0));
                var st = J.Int(mail["state"]);
                if ((st & 1) != 0) return (false, new MailOpRes(V4Data.ErrMailAlreadyRead, st, J.Long(mail["readTime"]), J.Long(mail["expiryTime"])));
                var now = S.NowMs() / 1000;
                st |= 1;
                mail["state"] = st;
                mail["readTime"] = now;
                return (true, new MailOpRes(V4Data.OK, st, now, J.Long(mail["expiryTime"])));
            }, out var res);
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrMailNotFound)),
                ["Id"] = mailId, ["State"] = res?.State ?? 0, ["ReadTime"] = res?.ReadTime ?? 0, ["ExpiryTime"] = res?.ExpiryTime ?? 0,
            });
        });

        // 22282 MailGetAttachmentRequest -> 19182 MailGetAttachmentResponse (all-or-nothing, requires read, idempotent).
        d.Register(22282, ctx =>
        {
            var rawIds = ctx.Req["MailIds"] as JsonArray;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["SuccessIdMap"] = new JsonObject() }); return; }
            var ids = rawIds?.Select(x => J.Str(x)).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList() ?? new List<string>();
            if (ids.Count == 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["SuccessIdMap"] = new JsonObject() }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var mails = new List<JsonObject>();
                foreach (var mid in ids)
                {
                    var m = FindMail(working, mid);
                    if (m is null) return (false, new MailClaimRes(V4Data.ErrMailNotFound, new JsonObject(), new JsonArray(), new JsonArray()));
                    var st = J.Int(m["state"]);
                    if ((st & 1) == 0) return (false, new MailClaimRes(V4Data.ErrMailNotRead, new JsonObject(), new JsonArray(), new JsonArray()));
                    var atts = m["attachments"] as JsonArray;
                    if (atts is null || atts.Count == 0) return (false, new MailClaimRes(V4Data.ErrMailNoAttachment, new JsonObject(), new JsonArray(), new JsonArray()));
                    if ((st & 2) != 0) return (false, new MailClaimRes(V4Data.ErrMailAttachmentIsGet, new JsonObject(), new JsonArray(), new JsonArray()));
                    mails.Add(m);
                }

                var affected = new SortedSet<int>();
                var successMap = new JsonObject();
                foreach (var m in mails)
                {
                    foreach (var a in (m["attachments"] as JsonArray)!.OfType<JsonObject>())
                    {
                        var iid = J.Int(a["id"]);
                        var cnt = J.Long(a["count"]);
                        if (iid <= 0 || cnt <= 0) continue;
                        if (!V4Data.TryAddBagExact(working, iid, cnt))
                            return (false, new MailClaimRes(V4Data.ErrPkgCapacityNotEnough, new JsonObject(), new JsonArray(), new JsonArray()));
                        affected.Add(iid);
                    }
                    var st = J.Int(m["state"]) | 2;
                    m["state"] = st;
                    successMap[J.Str(m["id"])] = st;
                }
                var (upd, rem) = V4Data.BuildBagDeltaPushes(working, affected);
                return (true, new MailClaimRes(V4Data.OK, successMap, upd, rem));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed || res is null)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrMailNotFound), ["SuccessIdMap"] = new JsonObject() }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK, ["SuccessIdMap"] = res.SuccessMap });
            V4Data.EmitBagDeltaPushes(ctx, res.Updated, res.Removed);
        });

        // 25889 MailFavoriteRequest -> 24045 MailFavoriteResponse
        d.Register(25889, ctx =>
        {
            var mailId = J.Str(ctx.Req["Id"]);
            var isFav = J.Bool(ctx.Req["IsFavorite"]);
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["Id"] = mailId }); return; }
            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var m = FindMail(working, mailId);
                if (m is null) return (false, new MailOpRes(V4Data.ErrMailNotFound, 0, 0, 0));
                var st = J.Int(m["state"]);
                st = isFav ? (st | 4) : (st & ~4);
                m["state"] = st;
                return (true, new MailOpRes(V4Data.OK, st, J.Long(m["readTime"]), J.Long(m["expiryTime"])));
            }, out var res);
            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (res?.Code ?? V4Data.ErrMailNotFound),
                ["Id"] = mailId, ["State"] = res?.State ?? 0, ["ExpiryTime"] = res?.ExpiryTime ?? 0,
            });
        });

        // 27716 MailDeleteRequest -> 28819 MailDeleteResponse (requires read + claimed + not favorite; atomic).
        d.Register(27716, ctx =>
        {
            var rawIds = ctx.Req["MailIds"] as JsonArray;
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount, ["SuccessIds"] = new JsonArray() }); return; }
            var ids = rawIds?.Select(x => J.Str(x)).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList() ?? new List<string>();
            if (ids.Count == 0) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams, ["SuccessIds"] = new JsonArray() }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var list = V4Data.EnsureArr(working, "mails");
                var toRemove = new List<JsonObject>();
                foreach (var mid in ids)
                {
                    var m = FindMail(working, mid);
                    if (m is null) return (false, new MailDelRes(V4Data.ErrMailNotFound, new JsonArray()));
                    var st = J.Int(m["state"]);
                    if ((st & 4) != 0) return (false, new MailDelRes(V4Data.ErrMailFavoriteCannotDelete, new JsonArray()));
                    if ((st & 1) == 0) return (false, new MailDelRes(V4Data.ErrMailNotRead, new JsonArray()));
                    var atts = m["attachments"] as JsonArray;
                    if (atts != null && atts.Count > 0 && (st & 2) == 0)
                        return (false, new MailDelRes(V4Data.ErrMailAttachmentNotGet, new JsonArray()));
                    toRemove.Add(m);
                }
                var okIds = new JsonArray();
                foreach (var m in toRemove) { okIds.Add(J.Str(m["id"])); list.Remove(m); }
                return (true, new MailDelRes(V4Data.OK, okIds));
            }, out var res);

            ctx.Respond(new JsonObject
            {
                ["ErrorCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : (res?.Code ?? V4Data.ErrMailNotFound)),
                ["SuccessIds"] = res?.Ids ?? new JsonArray(),
            });
        });
    }

    public static void EnsureWelcomeMail(JsonObject p)
    {
        var list = V4Data.EnsureArr(p, "mails");
        if (list.Count > 0) return;
        var now = S.NowMs() / 1000;
        list.Add(new JsonObject
        {
            ["id"] = "4000001",
            ["title"] = "Welcome to 4.0 LIVE",
            ["content"] = "Starter welcome package.",
            ["sender"] = "System",
            ["receivedTime"] = now,
            ["readTime"] = 0L,
            ["expiryTime"] = now + 86400L * 30,
            ["state"] = 0,
            ["attachments"] = new JsonArray { new JsonObject { ["id"] = 2, ["count"] = 20000 } },
        });
    }

    public static JsonObject BuildMailListNotify(JsonObject p)
    {
        var arr = new JsonArray();
        foreach (var m in V4Data.EnsureArr(p, "mails").OfType<JsonObject>())
        {
            var atts = new JsonArray();
            if (m["attachments"] is JsonArray ma)
                foreach (var a in ma.OfType<JsonObject>())
                    atts.Add(new JsonObject { ["Id"] = J.Int(a["id"]), ["Count"] = J.Int(a["count"]) });
            arr.Add(new JsonObject
            {
                ["Id"] = J.Str(m["id"]),
                ["ReceivedTime"] = J.Long(m["receivedTime"]),
                ["ReadTime"] = J.Long(m["readTime"]),
                ["State"] = J.Int(m["state"]),
                ["Title"] = J.Str(m["title"]),
                ["Content"] = J.Str(m["content"]),
                ["Sender"] = J.Str(m["sender"]),
                ["ExpiryTime"] = J.Long(m["expiryTime"]),
                ["Attachments"] = atts,
            });
        }
        return new JsonObject { ["MailInfos"] = arr };
    }

    static JsonObject? FindMail(JsonObject p, string id) =>
        V4Data.EnsureArr(p, "mails").OfType<JsonObject>().FirstOrDefault(x => J.Str(x["id"]) == id);

    sealed record GachaRes(int Code, JsonArray Results, JsonArray Updated, JsonArray Removed, JsonArray AddedWeapons);
    sealed record ShopBuyRes(int Code, int Bought, JsonArray Updated, JsonArray Removed, JsonObject? EnergyPush);
    sealed record MailOpRes(int Code, int State, long ReadTime, long ExpiryTime);
    sealed record MailClaimRes(int Code, JsonObject SuccessMap, JsonArray Updated, JsonArray Removed);
    sealed record MailDelRes(int Code, JsonArray Ids);
}
