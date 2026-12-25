using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>Integration test through the real 4.0 Dispatcher + PbCodec + PlayerStore (no real client/network needed).</summary>
public static class V4SelfTest
{
    static int _ok, _fail;
    static void Check(bool cond, string name)
    {
        if (cond) { _ok++; Console.WriteLine($"ok   {name}"); }
        else { _fail++; Console.WriteLine($"FAIL {name}"); }
    }
    static long Num(JsonObject o, string k) => J.Long(o[k]);

    sealed class CallResult { public JsonObject Raw = new(); public JsonObject Wire = new(); public List<(int Id, JsonObject Body)> Pushes = new(); }

    static CallResult Call(GameRuntime rt, Session s, int reqId, JsonObject body)
    {
        var reqBytes = rt.Pb.Encode(reqId, body);
        var req = rt.Pb.Decode(reqId, reqBytes); // exercise the generated schema codec on the request
        var res = new CallResult();
        var rid = rt.Dispatcher.ResponseOf(reqId);
        var ctx = new Ctx { Session = s, MsgId = reqId, RpcId = 1, Req = req, D = rt.Dispatcher, Config = rt.Config, Store = rt.Store, Pb = rt.Pb, Tokens = rt.Tokens, Rt = rt };
        ctx.Respond = o => { res.Raw = (JsonObject)o.DeepClone(); res.Wire = rt.Pb.Decode(rid, rt.Pb.Encode(rid, o)); };
        ctx.Push = (id, o) => res.Pushes.Add((id, (JsonObject)o.DeepClone()));
        rt.Dispatcher.Dispatch(ctx);
        if (rid != 0) Check(res.Raw.Count > 0, $"msg {reqId}->{rid} produced encoded/decoded response");
        return res;
    }

    static bool HasItem(JsonObject listOwner, string arrayName, long id, long count)
    {
        if (listOwner[arrayName] is not JsonArray a) return false;
        return a.OfType<JsonObject>().Any(x => Num(x, "Id") == id && Num(x, "Count") == count);
    }

    public static int Run()
    {
        var temp = Path.Combine(Path.GetTempPath(), "wuwa_v4_selftest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        Environment.SetEnvironmentVariable("WUWA_PROTOCOL", "4.0");
        Environment.SetEnvironmentVariable("WUWA_DEV_MODE", "1");
        Environment.SetEnvironmentVariable("WUWA_DEV_TOKEN", "tok");
        Environment.SetEnvironmentVariable("WUWA_ENCRYPT_TYPE", "0");
        Environment.SetEnvironmentVariable("WUWA_PLAYERS_DIR", temp);
        Environment.SetEnvironmentVariable("WUWA_QUIET", "1");
        Console.WriteLine($"[v4-selftest] temp players={temp}");
        var rt = new GameRuntime();
        Check(rt.ProtocolV4, "WUWA_PROTOCOL=4.0 selects v4 profile");
        Check(rt.Pb.Messages.Count == 4145 && rt.Pb.Types.Count == 5910, "4.0 PbSchema loaded: 4145 message IDs / 5910 types");
        Check(rt.Dispatcher.ResponseOf(20879) == 20301 && rt.Dispatcher.ResponseOf(15964) == 25131, "4.0 netdef binds role/item request->response IDs");
        var session = new Session();

        var pk = Call(rt, session, 111, new JsonObject { ["IsLogin"] = true, ["TraceId"] = "selftest" });
        Check(Num(pk.Wire, "Code") == 0 && Num(pk.Wire, "Type") == 0 && J.Str(pk.Wire["Key"]).Length == 44, "111 ProtoKey returns Code/Type/32-byte base64 Key under 4.0 field names");
        var badLogin = Call(rt, session, 103, new JsonObject { ["Token"] = "invalid-token", ["AppVersion"] = "4.0.1" });
        Check(Num(badLogin.Wire, "Code") == 7, "103 invalid token rejected with 4.0 ErrorCode.InvalidToken=7");
        var login = Call(rt, session, 103, new JsonObject { ["Token"] = "tok", ["AppVersion"] = "4.0.1", ["ResourceVersion"] = "4.0.0" });
        var reconnectToken = J.Str(login.Wire["ReconnectToken"]);
        Check(Num(login.Wire, "Code") == 0 && reconnectToken.Length > 0 && session.AccountId == "tok" && session.PlayerId == 0, "103 valid token authenticates account; new player has no role yet");
        var create = Call(rt, session, 101, new JsonObject { ["Sex"] = 1, ["Name"] = "RoverV4" });
        long pid = Num(create.Wire, "PlayerId");
        Check(Num(create.Wire, "Code") == 0 && pid == 100000001 && Num(create.Wire, "CreateTime") > 0, "101 creates player 100000001 with CreateTime");
        var savePath = Path.Combine(temp, pid + ".json");
        var saved = J.ReadObjFile(savePath);
        Check(J.Str(saved["name"]) == "RoverV4" && J.Long(saved["items"]?["50001"]?["count"]) == 100 && saved["roles"]?["1402"] != null, "101 persisted starter role + items atomically to new save");
        var enter = Call(rt, session, 105, new JsonObject { ["Mode"] = 0 });
        Check(Num(enter.Wire, "Code") == 0 && session.InGame && enter.Pushes.Any(p => p.Id == 17182 && p.Body["RoleList"] is JsonArray), "105 enters game, persists session, pushes 17182 role list");
        Check(J.Long(J.ReadObjFile(savePath)["lastLoginAt"]) > 0, "105 persisted lastLoginAt");
        var info = Call(rt, session, 27989, new JsonObject { ["Id"] = pid });
        Check(Num(info.Wire, "ErrorCode") == 0 && J.Str(info.Wire["Info"]?["Name"]) == "RoverV4" && J.Long(info.Wire["Info"]?["PlayerId"]) == pid && J.Long(info.Wire["Info"]?["CurWorldLevel"]) == 1, "27989 returns persisted PlayerDetails (PlayerId/Name/world level)");
        var roles = Call(rt, session, 20879, new JsonObject());
        var rl = roles.Wire["RoleList"] as JsonArray;
        Check(Num(roles.Wire, "Code") == 0 && rl != null && rl.Count == 1 && J.Long(rl[0]?["RoleId"]) == 1402 && J.Long(rl[0]?["Level"]) == 1, "20879 returns real persisted roleInfo list (starter 1402 Lv1)");
        var bag = Call(rt, session, 18882, new JsonObject());
        Check(bag.Wire["NormalItemList"] is JsonArray && HasItem(bag.Wire, "NormalItemList", 50001, 100) && HasItem(bag.Wire, "NormalItemList", 2, 20000), "18882 NormalItem list matches persisted starter inventory");
        var timed = Call(rt, session, 17800, new JsonObject());
        Check(timed.Wire["ItemList"] is JsonArray, "17800 ValidTimeItem response decodes with 4.0 schema");
        var weapons = Call(rt, session, 25867, new JsonObject());
        var wList = weapons.Wire["WeaponItemList"] as JsonArray;
        Check(wList != null && wList.Count == 1 && J.Long(wList[0]?["Id"]) == 21010013 && J.Long(wList[0]?["WeaponLevel"]) == 1, "25867 returns persisted starter weapon with real IncrId/levels");
        var use = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 50001, ["Count"] = 3 });
        Check(Num(use.Wire, "ErrCode") == 0 && HasItem(use.Pushes.FirstOrDefault(x => x.Id == 24142).Body ?? new JsonObject(), "NormalItemList", 50001, 97), "15964 consumes 3x50001, responds Success and pushes NormalItemUpdateNotify count=97");
        Check(J.Long(J.ReadObjFile(savePath)["items"]?["50001"]?["count"]) == 97, "15964 persisted 50001 count 100 -> 97 on disk");
        var after = Call(rt, session, 18882, new JsonObject());
        Check(HasItem(after.Wire, "NormalItemList", 50001, 97), "18882 after use reports persisted count=97");
        var neg = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 50001, ["Count"] = -1 });
        var tooMany = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 50001, ["Count"] = 98 });
        var unknown = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 99999999, ["Count"] = 1 });
        Check(Num(neg.Wire, "ErrCode") == 200103 && Num(tooMany.Wire, "ErrCode") == 200099 && Num(unknown.Wire, "ErrCode") == 200103, "15964 rejects negative(200103), insufficient(200099), unknown item(200103) using 4.0 ErrorCode");
        Check(J.Long(J.ReadObjFile(savePath)["items"]?["50001"]?["count"]) == 97, "rejected uses did not mutate persisted count");
        var duplicate = Call(rt, session, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "Second" });
        Check(Num(duplicate.Wire, "Code") == 1100205, "101 second character rejected with 4.0 CharacterAlreadyCreated=1100205");
        // Fresh runtime simulates a server restart against the same save directory.
        var rt2 = new GameRuntime(); var s2 = new Session();
        var login2 = Call(rt2, s2, 103, new JsonObject { ["Token"] = "tok", ["AppVersion"] = "4.0.1" });
        var rtok2 = J.Str(login2.Wire["ReconnectToken"]);
        var enter2 = Call(rt2, s2, 105, new JsonObject());
        var bag2 = Call(rt2, s2, 18882, new JsonObject());
        var info2 = Call(rt2, s2, 27989, new JsonObject { ["Id"] = pid });
        Check(Num(login2.Wire, "Code") == 0 && s2.PlayerId == pid && Num(enter2.Wire, "Code") == 0 && HasItem(bag2.Wire, "NormalItemList", 50001, 97) && J.Str(info2.Wire["Info"]?["Name"]) == "RoverV4", "restart: re-login finds same player; item count 97 and profile survive from disk");
        var recon = Call(rt2, s2, 107, new JsonObject { ["PlayerId"] = pid, ["LastSvrSeqNo"] = 7, ["ReconnectToken"] = rtok2 });
        Check(Num(recon.Wire, "ErrorCode") == 0 && s2.InGame && Num(recon.Wire, "LastRecvSeqNo") == 7 && recon.Pushes.Any(p => p.Id == 17182), "107 reconnect accepts issued token + bound PlayerId and resyncs roles");
        var badRecon = Call(rt2, s2, 107, new JsonObject { ["PlayerId"] = pid, ["ReconnectToken"] = "wrong" });
        Check(Num(badRecon.Wire, "ErrorCode") == 26, "107 reconnect rejects wrong token with 4.0 ErrorCode 26");

        // R4-01: inject failures inside the real PlayerStore.Save path; handlers must roll back and report failure.
        var failEnterSession = new Session { AccountId = "tok", PlayerId = pid, InGame = false };
        var lastLoginBefore = J.Long(rt2.Store.Get(pid)!["lastLoginAt"]);
        rt2.Store.SaveFault = p => J.Long(p["playerId"]) == pid;
        var failEnter = Call(rt2, failEnterSession, 105, new JsonObject());
        rt2.Store.SaveFault = null;
        var mem105 = rt2.Store.Get(pid)!;
        Check(Num(failEnter.Wire, "Code") == 2600148 && failEnter.Pushes.Count == 0 && !failEnterSession.InGame
            && J.Long(mem105["lastLoginAt"]) == lastLoginBefore
            && J.Long(J.ReadObjFile(savePath)["lastLoginAt"]) == lastLoginBefore,
            "R4-01 105 Save failure returns ErrSavePlayerData=2600148, no 17182 push/InGame, lastLoginAt rolled back");
        Check(J.ToJson(mem105, true) == File.ReadAllText(savePath), "R4-01 105 Save failure leaves in-memory player identical to disk");

        var failUseSession = new Session { AccountId = "tok", PlayerId = pid, InGame = true };
        var itemBefore = J.Long(rt2.Store.Get(pid)!["items"]?["50001"]?["count"]);
        rt2.Store.SaveFault = p => J.Long(p["playerId"]) == pid;
        var failUse = Call(rt2, failUseSession, 15964, new JsonObject { ["ItemId"] = 50001, ["Count"] = 3 });
        rt2.Store.SaveFault = null;
        var memUse = rt2.Store.Get(pid)!;
        Check(Num(failUse.Wire, "ErrCode") == 2600148 && failUse.Pushes.Count == 0
            && J.Long(memUse["items"]?["50001"]?["count"]) == itemBefore
            && J.Long(J.ReadObjFile(savePath)["items"]?["50001"]?["count"]) == itemBefore,
            "R4-01 15964 Save failure returns ErrSavePlayerData=2600148, no item push, count rolled back");
        Check(J.ToJson(memUse, true) == File.ReadAllText(savePath), "R4-01 15964 Save failure leaves in-memory player identical to disk");

        var failCreateSession = new Session { AccountId = "create-save-fail" };
        rt2.Store.SaveFault = p => p["roles"] is JsonObject r && r.ContainsKey("1402");
        var failCreate = Call(rt2, failCreateSession, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "SaveFail" });
        rt2.Store.SaveFault = null;
        var failPid = rt2.Store.FindByAccount("create-save-fail") ?? 0;
        var failMem = failPid > 0 ? rt2.Store.Get(failPid) : null;
        var failDiskPath = Path.Combine(temp, failPid + ".json");
        Check(Num(failCreate.Wire, "Code") == 2600148 && Num(failCreate.Wire, "PlayerId") == 0
            && failCreate.Pushes.Count == 0 && failCreateSession.PlayerId == 0
            && failPid > 0 && failMem is not null && File.Exists(failDiskPath)
            && failMem["roles"] is JsonObject fr && fr.Count == 0
            && failMem["items"] is JsonObject fi && fi.Count == 0
            && failMem["weapons"] is JsonObject fw && fw.Count == 0
            && J.Long(J.ReadObjFile(failDiskPath)["lastLoginAt"]) == 0,
            "R4-01 101 final Save failure returns ErrSavePlayerData=2600148, no success session, starter grants rolled back");
        Check(failMem is not null && J.ToJson(failMem, true) == File.ReadAllText(failDiskPath), "R4-01 101 final Save failure leaves base in-memory player identical to disk");
        Console.WriteLine($"[v4-selftest] {(_fail == 0 ? "PASS" : "FAIL")} passed={_ok} failed={_fail}");
        try { Directory.Delete(temp, true); } catch { }
        return _fail == 0 ? 0 : 1;
    }
}
