using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>WUWA_PROTOCOL=4.0 handlers backed by the reflected Aki.Protocol.dll schema and 4.0 ConfigDB catalog.</summary>
public static class ProtocolV4Service
{
    // Values verified by name in the 4.0 Aki.Protocol.ErrorCode enum.
    const int OK = 0, InvalidToken = 7, NoAccount = 26, GateCreate = 32;
    const int CreateCharacterFailed = 100004, CharacterAlreadyCreated = 1100205;
    const int ErrRoleInvalidNameLength = 200019, ErrItemNotEnough = 200099, ErrItemInvalidParams = 200103;
    const int ErrSavePlayerData = 2600148;
    static JsonObject? _catalog;
    static readonly object CatalogGate = new();

    static JsonObject Catalog()
    {
        lock (CatalogGate)
        {
            return _catalog ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "runtime_catalog.json"));
        }
    }

    static JsonArray RoleList(GameRuntime rt, JsonObject p)
    {
        var arr = new JsonArray();
        foreach (var (key, node) in S.Roles(p))
        {
            if (!long.TryParse(key, out var rid) || node is not JsonObject r) continue;
            arr.Add(new JsonObject
            {
                ["RoleId"] = (int)rid, ["Name"] = "", ["Level"] = J.Int(r["level"], 1), ["Exp"] = J.Int(r["exp"]),
                ["Breakthrough"] = J.Int(r["breach"]), ["Star"] = J.Int(r["chain"]), ["Favor"] = 0, ["CreateTime"] = J.Int(p["createdAt"]),
            });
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
        d.Register(15964, ctx =>
        {
            var p = ctx.OwnPlayer(); var id = J.Long(ctx.Req["ItemId"]); var count = J.Long(ctx.Req["Count"]);
            if (p is null || id <= 0 || id > int.MaxValue || count <= 0 || count > int.MaxValue)
            { ctx.Respond(new JsonObject { ["ErrCode"] = ErrItemInvalidParams }); return; }
            var items = Catalog()["items"] as JsonObject;
            if (items is null || !items.ContainsKey(id.ToString())) { ctx.Respond(new JsonObject { ["ErrCode"] = ErrItemInvalidParams }); return; }
            var have = S.BagCount(p, id);
            if (have < count) { ctx.Respond(new JsonObject { ["ErrCode"] = ErrItemNotEnough }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            S.BagSpend(p, id, count);
            if (!rt.Store.Save(p))
            {
                RestorePlayer(p, snapshot);
                ctx.Respond(new JsonObject { ["ErrCode"] = ErrSavePlayerData });
                return;
            }
            var remain = S.BagCount(p, id);
            ctx.Respond(new JsonObject { ["ErrCode"] = OK });
            if (remain <= 0)
                ctx.Push(19931, new JsonObject { ["NormalItemIdList"] = new JsonArray { (int)id } });
            else
                ctx.Push(24142, new JsonObject { ["NormalItemList"] = new JsonArray { new JsonObject { ["Id"] = (int)id, ["Count"] = (int)remain } }, ["NoTips"] = true });
        });
    }
}
