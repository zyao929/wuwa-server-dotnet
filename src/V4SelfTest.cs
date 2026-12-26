using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>Integration test through the real 4.0 Dispatcher + PbCodec + PlayerStore (no real client/network needed).</summary>
public static class V4SelfTest
{
    static int _ok, _fail;
    static readonly object CheckGate = new();
    static void Check(bool cond, string name)
    {
        lock (CheckGate)
        {
            if (cond) { _ok++; Console.WriteLine($"ok   {name}"); }
            else { _fail++; Console.WriteLine($"FAIL {name}"); }
        }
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

    static long NextIdOnDisk(string dir)
    {
        var f = Path.Combine(dir, "next_id.txt");
        return File.Exists(f) && long.TryParse(File.ReadAllText(f).Trim(), out var id) ? id : 0;
    }

    static int TempCount(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir, "*.tmp").Length : 0;

    static void WithTempDir(string prefix, Action<string> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "wuwa_v4_" + prefix + "_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { test(dir); }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    static void WithFreshRuntime(string prefix, Action<string, GameRuntime> test)
    {
        WithTempDir(prefix, dir =>
        {
            var old = Environment.GetEnvironmentVariable("WUWA_PLAYERS_DIR");
            Environment.SetEnvironmentVariable("WUWA_PLAYERS_DIR", dir);
            try { test(dir, new GameRuntime()); }
            finally { Environment.SetEnvironmentVariable("WUWA_PLAYERS_DIR", old); }
        });
    }

    static bool HasStarter(JsonObject saved)
    {
        return saved["roles"] is JsonObject roles && roles.ContainsKey("1402")
            && J.Long(saved["items"]?["50001"]?["count"]) == 100
            && J.Long(saved["items"]?["50002"]?["count"]) == 100
            && J.Long(saved["items"]?["50003"]?["count"]) == 1000
            && J.Long(saved["items"]?["2"]?["count"]) == 20000
            && saved["weapons"] is JsonObject weapons
            && weapons.Any(kv => kv.Value is JsonObject w && J.Long(w["weaponId"]) == 21010013);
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
        Check(rt.Dispatcher.ResponseOf(20879) == 20301 && rt.Dispatcher.ResponseOf(15964) == 25131 && rt.Dispatcher.ResponseOf(22518) == 23120, "4.0 netdef binds role/item/role-level-up request->response IDs");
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
        // R4-03: 15964 ItemUseRequest has no RoleId field and must reject unsupported/non-bag-usable items (e.g. gacha ticket 50001) without deduction.
        var unsupportedUse = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 50001, ["Count"] = 3 });
        Check(Num(unsupportedUse.Wire, "ErrCode") == 200105 && unsupportedUse.Pushes.Count == 0
            && J.Long(J.ReadObjFile(savePath)["items"]?["50001"]?["count"]) == 100,
            "R4-03 15964 rejects unsupported item 50001 (ErrItemUseFail=200105) with zero deduction and no push");
        var zeroUse = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 50001, ["Count"] = 0 });
        var neg = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 50001, ["Count"] = -1 });
        var tooMany = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 50001, ["Count"] = 101 });
        var unknown = Call(rt, session, 15964, new JsonObject { ["ItemId"] = 99999999, ["Count"] = 1 });
        Check(Num(zeroUse.Wire, "ErrCode") == 200103 && Num(neg.Wire, "ErrCode") == 200103 && Num(tooMany.Wire, "ErrCode") == 200099 && Num(unknown.Wire, "ErrCode") == 200103, "15964 rejects zero(200103), negative(200103), insufficient(200099), unknown item(200103) using 4.0 ErrorCode");
        Check(J.Long(J.ReadObjFile(savePath)["items"]?["50001"]?["count"]) == 100, "rejected 15964 uses did not mutate persisted count");
        var duplicate = Call(rt, session, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "Second" });
        Check(Num(duplicate.Wire, "Code") == 1100205, "101 second character rejected with 4.0 CharacterAlreadyCreated=1100205");
        // Fresh runtime simulates a server restart against the same save directory.
        var rt2 = new GameRuntime(); var s2 = new Session();
        var login2 = Call(rt2, s2, 103, new JsonObject { ["Token"] = "tok", ["AppVersion"] = "4.0.1" });
        var rtok2 = J.Str(login2.Wire["ReconnectToken"]);
        var enter2 = Call(rt2, s2, 105, new JsonObject());
        var bag2 = Call(rt2, s2, 18882, new JsonObject());
        var info2 = Call(rt2, s2, 27989, new JsonObject { ["Id"] = pid });
        Check(Num(login2.Wire, "Code") == 0 && s2.PlayerId == pid && Num(enter2.Wire, "Code") == 0 && HasItem(bag2.Wire, "NormalItemList", 50001, 100) && J.Str(info2.Wire["Info"]?["Name"]) == "RoverV4", "restart: re-login finds same player; starter inventory and profile survive from disk");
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

        // R4-01 + R4-03: inject Save failure on 22518 PbUpLevelRoleRequest (test fixture grants 5x43010001 first).
        var pForFail = rt2.Store.Get(pid)!;
        S.BagAdd(pForFail, 43010001, 5, rt2.Config);
        rt2.Store.Save(pForFail);
        var failUseSession = new Session { AccountId = "tok", PlayerId = pid, InGame = true };
        var expItemBefore = S.BagCount(pForFail, 43010001);
        var creditsBefore = S.BagCount(pForFail, 2);
        var roleLvBefore = J.Long(S.Role(pForFail, 1402)!["level"], 1);
        var roleExpBefore = J.Long(S.Role(pForFail, 1402)!["exp"]);
        rt2.Store.SaveFault = p => J.Long(p["playerId"]) == pid;
        var failUse = Call(rt2, failUseSession, 22518, new JsonObject
        {
            ["RoleId"] = 1402,
            ["ItemList"] = new JsonArray { new JsonObject { ["Key"] = 43010001, ["Value"] = 1 } },
        });
        rt2.Store.SaveFault = null;
        var memUse = rt2.Store.Get(pid)!;
        var diskUse = J.ReadObjFile(savePath);
        Check(Num(failUse.Wire, "Code") == 2600148 && failUse.Pushes.Count == 0
            && S.BagCount(memUse, 43010001) == expItemBefore && S.BagCount(memUse, 2) == creditsBefore
            && J.Long(S.Role(memUse, 1402)!["level"], 1) == roleLvBefore && J.Long(S.Role(memUse, 1402)!["exp"]) == roleExpBefore
            && S.BagCount(diskUse, 43010001) == expItemBefore && S.BagCount(diskUse, 2) == creditsBefore
            && J.Long(S.Role(diskUse, 1402)!["level"], 1) == roleLvBefore && J.Long(S.Role(diskUse, 1402)!["exp"]) == roleExpBefore,
            "R4-01/R4-03 22518 Save failure returns ErrSavePlayerData=2600148, no pushes, role & bag unchanged in memory and disk");
        Check(J.ToJson(memUse, true) == File.ReadAllText(savePath), "R4-01/R4-03 22518 Save failure leaves in-memory player identical to disk");

        var failCreateSession = new Session { AccountId = "create-save-fail" };
        var nextBeforeFailCreate = NextIdOnDisk(temp);
        rt2.Store.SaveFault = p => p["roles"] is JsonObject r && r.ContainsKey("1402");
        var failCreate = Call(rt2, failCreateSession, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "SaveFail" });
        rt2.Store.SaveFault = null;
        var failFile = Path.Combine(temp, nextBeforeFailCreate + ".json");
        Check(Num(failCreate.Wire, "Code") == 2600148 && Num(failCreate.Wire, "PlayerId") == 0
            && failCreate.Pushes.Count == 0 && failCreateSession.PlayerId == 0
            && rt2.Store.FindByAccount("create-save-fail") is null && !rt2.Store.NameExists("SaveFail")
            && !rt2.Store.AllIds.Contains(nextBeforeFailCreate)
            && !File.Exists(failFile) && NextIdOnDisk(temp) == nextBeforeFailCreate + 1 && TempCount(temp) == 0,
            "R4-02 101 Save failure leaves no base/partial player or account/name index; ID is reserved as documented gap");
        var afterFailRestart = new PlayerStore(temp);
        Check(afterFailRestart.FindByAccount("create-save-fail") is null && !afterFailRestart.NameExists("SaveFail")
            && !afterFailRestart.AllIds.Contains(nextBeforeFailCreate),
            "R4-02 restart after 101 Save failure discovers no incomplete character");
        try { Directory.Delete(temp, true); } catch { }
        RunAtomicCreateTests();
        RunRoleExpUseTests();
        Console.WriteLine($"[v4-selftest] {(_fail == 0 ? "PASS" : "FAIL")} passed={_ok} failed={_fail}");
        return _fail == 0 ? 0 : 1;
    }

    static void RunAtomicCreateTests()
    {
        WithFreshRuntime("r4_02_prewrite", (dir, rt) =>
        {
            var s = new Session { AccountId = "atomic-prewrite" };
            rt.Store.SaveFault = p => p["roles"] is JsonObject r && r.ContainsKey("1402");
            var res = Call(rt, s, 101, new JsonObject { ["Sex"] = 1, ["Name"] = "AtomicPre" });
            rt.Store.SaveFault = null;
            Check(Num(res.Wire, "Code") == 2600148 && Num(res.Wire, "PlayerId") == 0
                && rt.Store.AllIds.Count == 0 && rt.Store.FindByAccount("atomic-prewrite") is null && !rt.Store.NameExists("AtomicPre")
                && !File.Exists(Path.Combine(dir, "100000001.json"))
                && NextIdOnDisk(dir) == 100000002 && TempCount(dir) == 0,
                "R4-02 101 pre-commit Save failure leaves no player file/index and reserves ID 100000001 as gap");
            var restarted = new PlayerStore(dir);
            Check(restarted.AllIds.Count == 0 && restarted.FindByAccount("atomic-prewrite") is null
                && !restarted.NameExists("AtomicPre"),
                "R4-02 restart after pre-commit failure discovers no partial character");
            var outcome = restarted.TryCreateInitialized("restart-atomic", "RestartAtomic", 0, true,
                p => S.Roles(p)["1402"] = S.NewRole(1402), out var p2);
            Check(outcome == PlayerCreateOutcome.Created && p2 is not null && J.Long(p2["playerId"]) == 100000002
                && File.Exists(Path.Combine(dir, "100000002.json")) && restarted.AllIds.Count == 1,
                "R4-02 restart after gap creates player 100000002 without collision or reuse");
        });

        WithFreshRuntime("r4_02_commit", (dir, rt) =>
        {
            var s = new Session { AccountId = "atomic-commit" };
            rt.Store.SaveCommitFault = p => p["roles"] is JsonObject r && r.ContainsKey("1402");
            var res = Call(rt, s, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "AtomicCommit" });
            rt.Store.SaveCommitFault = null;
            Check(Num(res.Wire, "Code") == 2600148 && Num(res.Wire, "PlayerId") == 0
                && rt.Store.AllIds.Count == 0 && rt.Store.FindByAccount("atomic-commit") is null && !rt.Store.NameExists("AtomicCommit")
                && !File.Exists(Path.Combine(dir, "100000001.json"))
                && NextIdOnDisk(dir) == 100000002 && TempCount(dir) == 0,
                "R4-02 101 commit failure after temp write leaves no partial player, index, or temp file");
            var restarted = new PlayerStore(dir);
            Check(restarted.AllIds.Count == 0 && restarted.FindByAccount("atomic-commit") is null
                && !restarted.NameExists("AtomicCommit"),
                "R4-02 restart after commit failure discovers no incomplete character");
            var retry = Call(rt, s, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "AtomicCommit" });
            var retryPid = Num(retry.Wire, "PlayerId");
            var saved = retryPid > 0 && File.Exists(Path.Combine(dir, retryPid + ".json"))
                ? J.ReadObjFile(Path.Combine(dir, retryPid + ".json")) : new JsonObject();
            var loaded = new PlayerStore(dir);
            Check(Num(retry.Wire, "Code") == 0 && retryPid == 100000002 && HasStarter(saved)
                && loaded.AllIds.Count == 1 && loaded.FindByAccount("atomic-commit") == retryPid,
                "R4-02 retry after commit failure persists one complete player at reserved ID 100000002");
        });

        WithFreshRuntime("r4_02_nextid", (dir, rt) =>
        {
            var s = new Session { AccountId = "atomic-nextid" };
            rt.Store.NextIdFault = _ => true;
            var res = Call(rt, s, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "AtomicNextId" });
            rt.Store.NextIdFault = null;
            Check(Num(res.Wire, "Code") == 2600148 && Num(res.Wire, "PlayerId") == 0
                && rt.Store.AllIds.Count == 0 && rt.Store.FindByAccount("atomic-nextid") is null && !rt.Store.NameExists("AtomicNextId")
                && !File.Exists(Path.Combine(dir, "100000001.json")) && !File.Exists(Path.Combine(dir, "next_id.txt"))
                && TempCount(dir) == 0,
                "R4-02 next_id persistence failure leaves no player file/index and no next_id mutation");
            var restarted = new PlayerStore(dir);
            Check(restarted.AllIds.Count == 0 && restarted.FindByAccount("atomic-nextid") is null
                && !restarted.NameExists("AtomicNextId"),
                "R4-02 restart after next_id failure discovers no partial character");
            var retry = Call(rt, s, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "AtomicNextId" });
            var retryPid = Num(retry.Wire, "PlayerId");
            var saved = retryPid > 0 && File.Exists(Path.Combine(dir, retryPid + ".json"))
                ? J.ReadObjFile(Path.Combine(dir, retryPid + ".json")) : new JsonObject();
            var loaded = new PlayerStore(dir);
            Check(Num(retry.Wire, "Code") == 0 && retryPid == 100000001 && HasStarter(saved)
                && loaded.AllIds.Count == 1 && loaded.FindByAccount("atomic-nextid") == retryPid,
                "R4-02 retry after next_id failure creates complete player 100000001 without ID gap");
            var dupName = Call(rt, new Session { AccountId = "atomic-other" }, 101,
                new JsonObject { ["Sex"] = 0, ["Name"] = "AtomicNextId" });
            var dupAccount = Call(rt, new Session { AccountId = "atomic-nextid" }, 101,
                new JsonObject { ["Sex"] = 0, ["Name"] = "AtomicSecond" });
            Check(Num(dupName.Wire, "Code") == 100004 && Num(dupAccount.Wire, "Code") == 1100205
                && new PlayerStore(dir).AllIds.Count == 1,
                "R4-02 handler duplicate name=100004 and duplicate account=1100205 add no second player");
        });

        WithTempDir("r4_02_initializer", dir =>
        {
            var store = new PlayerStore(dir);
            var outcome = store.TryCreateInitialized("init-atomic", "InitAtomic", 0, true,
                _ => throw new InvalidOperationException("injected starter grant failure"), out var p);
            Check(outcome == PlayerCreateOutcome.InitializationFailed && p is null
                && store.AllIds.Count == 0 && store.FindByAccount("init-atomic") is null
                && !store.NameExists("InitAtomic") && !File.Exists(Path.Combine(dir, "100000001.json"))
                && !File.Exists(Path.Combine(dir, "next_id.txt")) && TempCount(dir) == 0,
                "R4-02 starter initialization failure leaves no player file, index, or next_id mutation");
            var restarted = new PlayerStore(dir);
            Check(restarted.AllIds.Count == 0 && restarted.FindByAccount("init-atomic") is null
                && !restarted.NameExists("InitAtomic"),
                "R4-02 restart after starter initialization failure discovers no partial character");
            var ok = restarted.TryCreateInitialized("init-atomic", "InitAtomic", 0, true,
                p2 => S.Roles(p2)["1402"] = S.NewRole(1402), out var p3);
            Check(ok == PlayerCreateOutcome.Created && p3 is not null && J.Long(p3["playerId"]) == 100000001
                && new PlayerStore(dir).FindByAccount("init-atomic") == 100000001,
                "R4-02 after initializer failure the next create reuses unallocated ID 100000001 safely");
        });

        WithTempDir("r4_02_concurrent_account", dir =>
        {
            var store = new PlayerStore(dir);
            var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
                store.TryCreateInitialized("same-account", "ConcurrentAccount" + i, 0, true,
                    p => S.Roles(p)["1402"] = S.NewRole(1402), out _))).ToArray();
            Task.WaitAll(tasks);
            var outcomes = tasks.Select(t => t.Result).ToList();
            Check(outcomes.Count(x => x == PlayerCreateOutcome.Created) == 1
                && outcomes.Count(x => x == PlayerCreateOutcome.AccountExists) == 7
                && store.AllIds.Count == 1 && Directory.GetFiles(dir, "*.json").Length == 1,
                "R4-02 concurrent same-account creates: one Created, seven AccountExists, one persisted file");
        });

        WithTempDir("r4_02_concurrent_name", dir =>
        {
            var store = new PlayerStore(dir);
            var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
                store.TryCreateInitialized("concurrent-account-" + i, "SameConcurrentName", 0, true,
                    p => S.Roles(p)["1402"] = S.NewRole(1402), out _))).ToArray();
            Task.WaitAll(tasks);
            var outcomes = tasks.Select(t => t.Result).ToList();
            Check(outcomes.Count(x => x == PlayerCreateOutcome.Created) == 1
                && outcomes.Count(x => x == PlayerCreateOutcome.NameTaken) == 7
                && store.AllIds.Count == 1 && Directory.GetFiles(dir, "*.json").Length == 1,
                "R4-02 concurrent duplicate-name creates: one Created, seven NameTaken, one persisted file");
        });

        WithTempDir("r4_02_temp_cleanup", dir =>
        {
            File.WriteAllText(Path.Combine(dir, "100000001.json.999.tmp"), "stale");
            File.WriteAllText(Path.Combine(dir, "next_id.txt.tmp"), "stale");
            var store = new PlayerStore(dir);
            Check(store.AllIds.Count == 0 && TempCount(dir) == 0 && !File.Exists(Path.Combine(dir, "next_id.txt")),
                "R4-02 startup cleanup removes stale player/next_id temp files");
        });
    }

    static JsonObject RoleUpReq(int roleId, params (int Id, int Count)[] items)
    {
        var list = new JsonArray();
        foreach (var (id, cnt) in items)
            list.Add(new JsonObject { ["Key"] = id, ["Value"] = cnt });
        return new JsonObject { ["RoleId"] = roleId, ["ItemList"] = list };
    }

    static bool HasPushRemoved(CallResult r, int itemId)
    {
        var body = r.Pushes.FirstOrDefault(x => x.Id == 19931).Body;
        if (body?["NormalItemIdList"] is not JsonArray arr) return false;
        return arr.Any(x => J.Long(x) == itemId);
    }

    static void RunRoleExpUseTests()
    {
        // R4-03 vertical slice: real GameRuntime + Pb.Encode/Decode + Dispatcher.Dispatch + PlayerStore.
        // Test fixture grants verified 4.0 LIVE Role EXP items (43010001..43010004) explicitly for testing;
        // production defaults in CreateCharacter are untouched.
        WithFreshRuntime("r4_03_vertical", (dir, rt) =>
        {
            var tokA = rt.Tokens.Issue("r403-acc-a");
            var sA = new Session();
            Check(Num(Call(rt, sA, 103, new JsonObject { ["Token"] = tokA }).Wire, "Code") == 0, "R4-03 login player A");
            var cA = Call(rt, sA, 101, new JsonObject { ["Sex"] = 1, ["Name"] = "ExpTesterA" });
            var pidA = Num(cA.Wire, "PlayerId");
            Check(Num(cA.Wire, "Code") == 0 && pidA > 0, "R4-03 create player A");
            Check(Num(Call(rt, sA, 105, new JsonObject()).Wire, "Code") == 0, "R4-03 enter game player A");

            // Second player B owns role 1501 (not owned by A) to test cross-player role ownership rejection.
            var tokB = rt.Tokens.Issue("r403-acc-b");
            var sB = new Session();
            Call(rt, sB, 103, new JsonObject { ["Token"] = tokB });
            var pidB = Num(Call(rt, sB, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "ExpTesterB" }).Wire, "PlayerId");
            var pB = rt.Store.Get(pidB)!;
            S.Roles(pB)["1501"] = S.NewRole(1501);
            rt.Store.Save(pB);

            // R4-03 test fixture: grant verified 4.0 LIVE Role EXP potions (43010001..43010004) to player A.
            var pA = rt.Store.Get(pidA)!;
            S.BagAdd(pA, 43010001, 5, rt.Config); // 1000 EXP each
            S.BagAdd(pA, 43010002, 5, rt.Config); // 3000 EXP each
            S.BagAdd(pA, 43010003, 5, rt.Config); // 8000 EXP each
            S.BagAdd(pA, 43010004, 3, rt.Config); // 20000 EXP each
            rt.Store.Save(pA);
            var savePathA = Path.Combine(dir, pidA + ".json");

            // 1) 15964 ItemUseRequest rejects Role EXP item 43010001 (ShowUseButton=false, no RoleId field) without deducting.
            var bad15964Exp = Call(rt, sA, 15964, new JsonObject { ["ItemId"] = 43010001, ["Count"] = 1 });
            Check(Num(bad15964Exp.Wire, "ErrCode") == 200105 && bad15964Exp.Pushes.Count == 0 && S.BagCount(pA, 43010001) == 5,
                "R4-03 15964 rejects role EXP item 43010001 (ErrItemUseFail=200105) without mutating bag");

            // 2) Single valid EXP potion: 1x43010001 (1000 EXP) on 1402 Lv1 Exp0 -> Lv3 Exp200, credits 20000 -> 19650 (350).
            var up1 = Call(rt, sA, 22518, RoleUpReq(1402, (43010001, 1)));
            var expPush1 = up1.Pushes.FirstOrDefault(x => x.Id == 20088).Body ?? new JsonObject();
            var bagPush1 = up1.Pushes.FirstOrDefault(x => x.Id == 24142).Body ?? new JsonObject();
            Check(Num(up1.Wire, "Code") == 0 && Num(up1.Wire, "RoleId") == 1402 && Num(up1.Wire, "Level") == 3 && Num(up1.Wire, "Exp") == 200
                && Num(expPush1, "RoleId") == 1402 && Num(expPush1, "Level") == 3 && Num(expPush1, "Exp") == 200
                && HasItem(bagPush1, "NormalItemList", 43010001, 4) && HasItem(bagPush1, "NormalItemList", 2, 19650),
                "R4-03 #1 valid 1x43010001: Lv1(0)->Lv3(200), 43010001 5->4, credits 20000->19650, 20088+24142 pushes valid");

            // 3) Invalid quantities: 0, negative, over-owned (single + split duplicates), empty list -> zero state change.
            var beforeInvalid = File.ReadAllText(savePathA);
            var qEmpty = Call(rt, sA, 22518, RoleUpReq(1402));
            var qZero = Call(rt, sA, 22518, RoleUpReq(1402, (43010001, 0)));
            var qNeg = Call(rt, sA, 22518, RoleUpReq(1402, (43010001, -2)));
            var qOver = Call(rt, sA, 22518, RoleUpReq(1402, (43010001, 5)));
            var qDupOver = Call(rt, sA, 22518, RoleUpReq(1402, (43010001, 3), (43010001, 2)));
            Check(Num(qEmpty.Wire, "Code") == 200024 && Num(qZero.Wire, "Code") == 200103 && Num(qNeg.Wire, "Code") == 200103
                && Num(qOver.Wire, "Code") == 200030 && Num(qDupOver.Wire, "Code") == 200030
                && qEmpty.Pushes.Count == 0 && qOver.Pushes.Count == 0 && File.ReadAllText(savePathA) == beforeInvalid,
                "R4-03 #2 rejects empty(200024), zero(200103), negative(200103), over-owned & duplicate-over-owned(200030) with zero mutation");

            // 4) Non-existent item, non-EXP item (50001 gacha ticket, 2 shell credit) -> zero state change.
            var iUnknown = Call(rt, sA, 22518, RoleUpReq(1402, (99999999, 1)));
            var iGacha = Call(rt, sA, 22518, RoleUpReq(1402, (50001, 1)));
            var iCredit = Call(rt, sA, 22518, RoleUpReq(1402, (2, 1)));
            Check(Num(iUnknown.Wire, "Code") == 200103 && Num(iGacha.Wire, "Code") == 200026 && Num(iCredit.Wire, "Code") == 200026
                && iGacha.Pushes.Count == 0 && File.ReadAllText(savePathA) == beforeInvalid,
                "R4-03 #3 rejects unknown item(200103) and non-EXP items 50001/2(200026) with zero mutation");

            // 5) Invalid RoleId, non-existent RoleId, unowned role belonging to player B -> zero state change.
            var rZero = Call(rt, sA, 22518, RoleUpReq(0, (43010001, 1)));
            var rNeg = Call(rt, sA, 22518, RoleUpReq(-10, (43010001, 1)));
            var rGhost = Call(rt, sA, 22518, RoleUpReq(999999, (43010001, 1)));
            var rOtherOwner = Call(rt, sA, 22518, RoleUpReq(1501, (43010001, 1)));
            Check(Num(rZero.Wire, "Code") == 200103 && Num(rNeg.Wire, "Code") == 200103
                && Num(rGhost.Wire, "Code") == 200007 && Num(rOtherOwner.Wire, "Code") == 200007
                && rOtherOwner.Pushes.Count == 0 && File.ReadAllText(savePathA) == beforeInvalid,
                "R4-03 #4 rejects invalid RoleId(200103), nonexistent & other-player RoleId 1501(200007) with zero mutation");

            // 6) Multi-item batch + duplicate aggregation + cross-level level-up:
            // Lv3(200) + [1x43010002 + 1x43010002 + 1x43010001] = 7000 EXP -> Lv10(1000), credits 19650 - 2450 = 17200.
            var upBatch = Call(rt, sA, 22518, RoleUpReq(1402, (43010002, 1), (43010002, 1), (43010001, 1)));
            Check(Num(upBatch.Wire, "Code") == 0 && Num(upBatch.Wire, "Level") == 10 && Num(upBatch.Wire, "Exp") == 1000
                && S.BagCount(pA, 43010001) == 3 && S.BagCount(pA, 43010002) == 3 && S.BagCount(pA, 2) == 17200,
                "R4-03 #6 multi-item batch + duplicate aggregation: Lv3(200)+7000->Lv10(1000), credits 19650->17200");

            // 7) Breakthrough gate (breach=0 cap=20) + overflow EXP potion refund (ItemMap):
            // From Lv10(1000), remaining to Lv20 = 25300 EXP (credits = 8855 -> 17200 - 8855 = 8345).
            // Feed 3x43010004 (60000 EXP): overExp=34700 -> refunds 1x43010004 + 1x43010003 + 2x43010002 (34000).
            var upCap = Call(rt, sA, 22518, RoleUpReq(1402, (43010004, 3)));
            var refundMap = upCap.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            Check(Num(upCap.Wire, "Code") == 0 && Num(upCap.Wire, "Level") == 20 && Num(upCap.Wire, "Exp") == 0
                && Num(refundMap, "43010004") == 1 && Num(refundMap, "43010003") == 1 && Num(refundMap, "43010002") == 2
                && S.BagCount(pA, 43010004) == 1 && S.BagCount(pA, 43010003) == 6 && S.BagCount(pA, 43010002) == 5
                && S.BagCount(pA, 2) == 8345,
                "R4-03 #5a breach=0 cap Lv20 reached with Exp=0, credits 17200->8345, overflow ItemMap={43010004:1,43010003:1,43010002:2}");

            // At breach=0 Lv20 cap, further EXP use MUST be rejected with ErrRoleLevelMax=200015 and zero deduction.
            var beforeCapReject = File.ReadAllText(savePathA);
            var atCap = Call(rt, sA, 22518, RoleUpReq(1402, (43010001, 1)));
            Check(Num(atCap.Wire, "Code") == 200015 && atCap.Pushes.Count == 0 && File.ReadAllText(savePathA) == beforeCapReject,
                "R4-03 #5b at breach=0 Lv20 gate rejects further EXP use (ErrRoleLevelMax=200015) with zero deduction");

            // 8) Restart persistence check: brand new GameRuntime + PlayerStore reads exact Level/Exp/Bag from disk.
            var rtRestart = new GameRuntime();
            var sRestart = new Session();
            var tokR = rtRestart.Tokens.Issue("r403-acc-a");
            Check(Num(Call(rtRestart, sRestart, 103, new JsonObject { ["Token"] = tokR }).Wire, "Code") == 0, "R4-03 #9 restart re-login");
            Check(Num(Call(rtRestart, sRestart, 105, new JsonObject()).Wire, "Code") == 0, "R4-03 #9 restart enter game");
            var rolesAfter = Call(rtRestart, sRestart, 20879, new JsonObject());
            var r0 = (rolesAfter.Wire["RoleList"] as JsonArray)?[0] as JsonObject ?? new JsonObject();
            var bagAfter = Call(rtRestart, sRestart, 18882, new JsonObject());
            Check(Num(r0, "RoleId") == 1402 && Num(r0, "Level") == 20 && Num(r0, "Exp") == 0
                && HasItem(bagAfter.Wire, "NormalItemList", 43010001, 3)
                && HasItem(bagAfter.Wire, "NormalItemList", 43010002, 5)
                && HasItem(bagAfter.Wire, "NormalItemList", 43010003, 6)
                && HasItem(bagAfter.Wire, "NormalItemList", 43010004, 1)
                && HasItem(bagAfter.Wire, "NormalItemList", 2, 8345),
                "R4-03 #9 restart preserves role Lv20(0), refunded potions, and credits 8345 identically");

            // 9) Breakthrough breach=1 unlocks cap to Lv40; Lv20(0) + 1x43010003(8000) -> Lv21(3700), credits 8345 - 2800 = 5545.
            var pR = rtRestart.Store.Get(pidA)!;
            S.Role(pR, 1402)!["breach"] = 1;
            rtRestart.Store.Save(pR);
            var upAfterBreach = Call(rtRestart, sRestart, 22518, RoleUpReq(1402, (43010003, 1)));
            Check(Num(upAfterBreach.Wire, "Code") == 0 && Num(upAfterBreach.Wire, "Level") == 21 && Num(upAfterBreach.Wire, "Exp") == 3700
                && S.BagCount(pR, 43010003) == 5 && S.BagCount(pR, 2) == 5545,
                "R4-03 #5c breach=1 unlocks Lv20->40: +8000 EXP -> Lv21(3700), credits 8345->5545");

            // Insufficient Shell Credits (need 7000 for 20000 EXP, have 5545) -> ErrItemNotEnough=200099, zero mutation.
            var beforeNoCredits = File.ReadAllText(savePathA);
            var noCreds = Call(rtRestart, sRestart, 22518, RoleUpReq(1402, (43010004, 1)));
            Check(Num(noCreds.Wire, "Code") == 200099 && noCreds.Pushes.Count == 0 && File.ReadAllText(savePathA) == beforeNoCredits,
                "R4-03 #5d insufficient Shell Credits rejected (ErrItemNotEnough=200099) with zero mutation");

            // Max level (breach=6, Lv90): rejected with ErrRoleLevelMax=200015, zero mutation.
            S.Role(pR, 1402)!["breach"] = 6;
            S.Role(pR, 1402)!["level"] = 90;
            S.Role(pR, 1402)!["exp"] = 0;
            rtRestart.Store.Save(pR);
            var beforeMax = File.ReadAllText(savePathA);
            var atMax = Call(rtRestart, sRestart, 22518, RoleUpReq(1402, (43010001, 1)));
            Check(Num(atMax.Wire, "Code") == 200015 && atMax.Pushes.Count == 0 && File.ReadAllText(savePathA) == beforeMax,
                "R4-03 #5e max level Lv90 (breach=6) rejects EXP use (ErrRoleLevelMax=200015) with zero mutation");
        });

        // R4-03 #8: SaveCommitFault (after temp file write, before atomic rename) must keep memory & disk untouched and clean temp files.
        WithFreshRuntime("r4_03_commit_fault", (dir, rt) =>
        {
            var tok = rt.Tokens.Issue("r403-fault");
            var s = new Session();
            Call(rt, s, 103, new JsonObject { ["Token"] = tok });
            var pid = Num(Call(rt, s, 101, new JsonObject { ["Sex"] = 0, ["Name"] = "FaultRole" }).Wire, "PlayerId");
            var p = rt.Store.Get(pid)!;
            S.BagAdd(p, 43010001, 1, rt.Config);
            rt.Store.Save(p);
            var savePath = Path.Combine(dir, pid + ".json");
            var beforeDisk = File.ReadAllText(savePath);

            rt.Store.SaveCommitFault = x => J.Long(x["playerId"]) == pid;
            var res = Call(rt, s, 22518, RoleUpReq(1402, (43010001, 1)));
            rt.Store.SaveCommitFault = null;
            Check(Num(res.Wire, "Code") == 2600148 && res.Pushes.Count == 0
                && S.BagCount(p, 43010001) == 1 && S.BagCount(p, 2) == 20000
                && J.Long(S.Role(p, 1402)!["level"], 1) == 1 && J.Long(S.Role(p, 1402)!["exp"]) == 0
                && File.ReadAllText(savePath) == beforeDisk && J.ToJson(p, true) == beforeDisk && TempCount(dir) == 0,
                "R4-03 #8 SaveCommitFault leaves role & bag untouched in memory and disk with zero .tmp files");
        });

        // R4-03 #7: Concurrent race — 8 threads compete for a single 43010001 item via real Dispatcher.Dispatch;
        // exactly 1 must succeed (with 19931 remove push) and 7 must fail (200030), zero double-spend.
        WithFreshRuntime("r4_03_concurrent", (dir, rt) =>
        {
            var tok = rt.Tokens.Issue("r403-race");
            var sInit = new Session();
            Call(rt, sInit, 103, new JsonObject { ["Token"] = tok });
            var pid = Num(Call(rt, sInit, 101, new JsonObject { ["Sex"] = 1, ["Name"] = "RaceRole" }).Wire, "PlayerId");
            var p = rt.Store.Get(pid)!;
            S.BagAdd(p, 43010001, 1, rt.Config);
            rt.Store.Save(p);
            var savePath = Path.Combine(dir, pid + ".json");

            using var barrier = new Barrier(8);
            var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                var s = new Session { AccountId = "r403-race", PlayerId = pid, InGame = true };
                barrier.SignalAndWait();
                return Call(rt, s, 22518, RoleUpReq(1402, (43010001, 1)));
            })).ToArray();
            Task.WaitAll(tasks);

            var results = tasks.Select(t => t.Result).ToList();
            var winners = results.Where(r => Num(r.Wire, "Code") == 0).ToList();
            var losers = results.Where(r => Num(r.Wire, "Code") == 200030).ToList();
            var disk = J.ReadObjFile(savePath);
            Check(winners.Count == 1 && losers.Count == 7
                && HasPushRemoved(winners[0], 43010001)
                && S.BagCount(p, 43010001) == 0 && S.BagCount(p, 2) == 19650
                && J.Long(S.Role(p, 1402)!["level"], 1) == 3 && J.Long(S.Role(p, 1402)!["exp"]) == 200
                && S.BagCount(disk, 43010001) == 0 && S.BagCount(disk, 2) == 19650
                && J.Long(S.Role(disk, 1402)!["level"], 1) == 3 && J.Long(S.Role(disk, 1402)!["exp"]) == 200
                && J.ToJson(p, true) == File.ReadAllText(savePath),
                "R4-03 #7 8-way concurrent race on 1x43010001: exactly 1 succeeds (with 19931 remove push), 7 fail (200030), zero double-spend");
        });
    }
}
