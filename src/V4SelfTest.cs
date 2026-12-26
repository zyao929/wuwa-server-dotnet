using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>Integration test through the real 4.0 Dispatcher + PbCodec + PlayerStore (no real client/network needed).</summary>
public static partial class V4SelfTest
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
        RunRoleExpRefundRemediationTests();
        RunV4ParityAndVehicleTests();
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

            // 9) Boundary-only fixture (NOT playable breakthrough; 4.0 PbOverRoleRequest is unimplemented):
            // Directly sets breach=1 in save JSON solely to verify Lv20->40 curve cap gating.
            var pR = rtRestart.Store.Get(pidA)!;
            S.Role(pR, 1402)!["breach"] = 1;
            rtRestart.Store.Save(pR);
            var upAfterBreach = Call(rtRestart, sRestart, 22518, RoleUpReq(1402, (43010003, 1)));
            Check(Num(upAfterBreach.Wire, "Code") == 0 && Num(upAfterBreach.Wire, "Level") == 21 && Num(upAfterBreach.Wire, "Exp") == 3700
                && S.BagCount(pR, 43010003) == 5 && S.BagCount(pR, 2) == 5545,
                "R4-03 #5c [boundary fixture breach=1] Lv20->40 cap gate: +8000 EXP -> Lv21(3700), credits 8345->5545");

            // Insufficient Shell Credits (need 7000 for 20000 EXP, have 5545) -> ErrItemNotEnough=200099, zero mutation.
            var beforeNoCredits = File.ReadAllText(savePathA);
            var noCreds = Call(rtRestart, sRestart, 22518, RoleUpReq(1402, (43010004, 1)));
            Check(Num(noCreds.Wire, "Code") == 200099 && noCreds.Pushes.Count == 0 && File.ReadAllText(savePathA) == beforeNoCredits,
                "R4-03 #5d insufficient Shell Credits rejected (ErrItemNotEnough=200099) with zero mutation");

            // Boundary-only fixture (breach=6, Lv90): rejected with ErrRoleLevelMax=200015, zero mutation.
            S.Role(pR, 1402)!["breach"] = 6;
            S.Role(pR, 1402)!["level"] = 90;
            S.Role(pR, 1402)!["exp"] = 0;
            rtRestart.Store.Save(pR);
            var beforeMax = File.ReadAllText(savePathA);
            var atMax = Call(rtRestart, sRestart, 22518, RoleUpReq(1402, (43010001, 1)));
            Check(Num(atMax.Wire, "Code") == 200015 && atMax.Pushes.Count == 0 && File.ReadAllText(savePathA) == beforeMax,
                "R4-03 #5e [boundary fixture breach=6] max level Lv90 rejects EXP use (ErrRoleLevelMax=200015) with zero mutation");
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
                && ((res.Wire["ItemMap"] as JsonObject)?.Count ?? 0) == 0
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
                && ((winners[0].Wire["ItemMap"] as JsonObject)?.Count ?? 0) == 0
                && losers.All(r => r.Pushes.Count == 0 && ((r.Wire["ItemMap"] as JsonObject)?.Count ?? 0) == 0)
                && HasPushRemoved(winners[0], 43010001)
                && S.BagCount(p, 43010001) == 0 && S.BagCount(p, 2) == 19650
                && J.Long(S.Role(p, 1402)!["level"], 1) == 3 && J.Long(S.Role(p, 1402)!["exp"]) == 200
                && S.BagCount(disk, 43010001) == 0 && S.BagCount(disk, 2) == 19650
                && J.Long(S.Role(disk, 1402)!["level"], 1) == 3 && J.Long(S.Role(disk, 1402)!["exp"]) == 200
                && J.ToJson(p, true) == File.ReadAllText(savePath),
                "R4-03 #7 8-way concurrent race on 1x43010001: 1 succeeds (19931 remove, empty ItemMap), 7 fail (200030), disk+mem identical");
        });
    }

    static void SetBagCount(JsonObject p, int itemId, long count)
    {
        var items = S.Items(p);
        var key = itemId.ToString();
        if (count <= 0) { items.Remove(key); return; }
        if (items[key] is JsonObject o) o["count"] = count;
        else items[key] = new JsonObject { ["count"] = count, ["uniqId"] = Random.Shared.Next(100000, 999999), ["endTime"] = 0 };
    }

    static readonly (int Id, long BasicExp)[] RoleExpTiers =
    {
        (43010004, 20000),
        (43010003, 8000),
        (43010002, 3000),
        (43010001, 1000),
    };

    static bool VerifyRefundParityAndConservation(
        JsonObject beforeDisk, JsonObject afterDisk, JsonObject afterLive, string savePath,
        JsonObject itemMap, Dictionary<int, long> spent,
        long expectedRefundedExp, long expectedCreditsAfter, long expectedLv, long expectedExp)
    {
        // 1) ItemMap must contain only positive counts of valid Role EXP item IDs.
        var validIds = new HashSet<string> { "43010001", "43010002", "43010003", "43010004" };
        foreach (var (k, v) in itemMap)
            if (!validIds.Contains(k) || J.Long(v) <= 0) return false;

        // 2) For every EXP denomination, persisted disk & live count MUST equal: before - spent + ItemMap[id].
        long totalRefundedExp = 0;
        foreach (var (id, basicExp) in RoleExpTiers)
        {
            var before = S.BagCount(beforeDisk, id);
            var used = spent.GetValueOrDefault(id);
            var refunded = Num(itemMap, id.ToString());
            var expectedAfter = before - used + refunded;
            if (S.BagCount(afterDisk, id) != expectedAfter || S.BagCount(afterLive, id) != expectedAfter)
                return false;
            totalRefundedExp += refunded * basicExp;
        }
        if (totalRefundedExp != expectedRefundedExp) return false;

        // 3) Role level/exp, Shell Credits, and exact memory==disk JSON equality.
        var rDisk = S.Role(afterDisk, 1402);
        var rLive = S.Role(afterLive, 1402);
        if (rDisk is null || rLive is null) return false;
        if (J.Long(rDisk["level"], 1) != expectedLv || J.Long(rDisk["exp"]) != expectedExp) return false;
        if (J.Long(rLive["level"], 1) != expectedLv || J.Long(rLive["exp"]) != expectedExp) return false;
        if (S.BagCount(afterDisk, 2) != expectedCreditsAfter || S.BagCount(afterLive, 2) != expectedCreditsAfter) return false;
        return J.ToJson(afterLive, true) == File.ReadAllText(savePath);
    }

    static List<int> PickFillerNormalCatalogIds(int count)
    {
        var catalog = J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "runtime_catalog.json"));
        var items = catalog["items"] as JsonObject ?? new JsonObject();
        var excluded = new HashSet<int> { 2, 50001, 50002, 50003, 43010001, 43010002, 43010003, 43010004 };
        var res = new List<int>(count);
        foreach (var (k, v) in items)
        {
            if (res.Count >= count) break;
            if (!int.TryParse(k, out var id) || excluded.Contains(id)) continue;
            if (v is JsonObject o && J.Long(o["type"]) == 0) continue; // skip currencies
            res.Add(id);
        }
        return res;
    }

    static (Session S, long Pid, JsonObject Player, string SavePath) NewV4Player(GameRuntime rt, string dir, string acc, string name)
    {
        var tok = rt.Tokens.Issue(acc);
        var s = new Session();
        Call(rt, s, 103, new JsonObject { ["Token"] = tok });
        var pid = Num(Call(rt, s, 101, new JsonObject { ["Sex"] = 1, ["Name"] = name }).Wire, "PlayerId");
        Call(rt, s, 105, new JsonObject());
        var p = rt.Store.Get(pid)!;
        return (s, pid, p, Path.Combine(dir, pid + ".json"));
    }

    /// <summary>
    /// R4-03 Independent Audit Remediation Suite:
    /// Verifies exact ItemMap == persisted bag delta parity, MaxCapcity &amp; MaxStackableNum enforcement,
    /// multi-slot spill, bag_size=200 capacity rejection atomicity, sub-1000 remainder rule,
    /// multi-denomination exact conservation (rem==0), and SaveCommitFault rollback on refund-producing upgrades.
    /// </summary>
    static void RunRoleExpRefundRemediationTests()
    {
        var fillerIds = PickFillerNormalCatalogIds(196);
        Check(fillerIds.Count == 196, "R4-03-REM fixture loaded 196 distinct non-currency normal catalog items");

        // Case 1a: Refund target 43010004 at MaxCapcity=999999999 (0 room) -> rolls down 20000 EXP cleanly into 43010003/02/01.
        WithFreshRuntime("r4_03_rem_1a_maxcap_full", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "rem-1a", "RemMaxCapA");
            S.Role(p, 1402)!["level"] = 19; S.Role(p, 1402)!["exp"] = 900; S.Role(p, 1402)!["breach"] = 0; // need 3000 -> Lv20, credits=1050
            SetBagCount(p, 43010004, 999999999);
            SetBagCount(p, 43010003, 5);
            SetBagCount(p, 43010002, 5);
            SetBagCount(p, 43010001, 5);
            rt.Store.Save(p);
            var beforeDisk = J.ReadObjFile(savePath);

            // Feed 2x43010003(16000) + 1x43010002(3000) + 4x43010001(4000) = 23000 -> effective=3000, over=20000.
            // 43010004 is full -> rolls down to 2x43010003 + 1x43010002 + 1x43010001 = 20000, rem=0.
            var res = Call(rt, s, 22518, RoleUpReq(1402, (43010003, 2), (43010002, 1), (43010001, 4)));
            var itemMap = res.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var afterDisk = J.ReadObjFile(savePath);
            var spent = new Dictionary<int, long> { [43010003] = 2, [43010002] = 1, [43010001] = 4 };
            Check(Num(res.Wire, "Code") == 0 && Num(res.Wire, "Level") == 20 && Num(res.Wire, "Exp") == 0
                && !itemMap.ContainsKey("43010004")
                && Num(itemMap, "43010003") == 2 && Num(itemMap, "43010002") == 1 && Num(itemMap, "43010001") == 1
                && VerifyRefundParityAndConservation(beforeDisk, afterDisk, p, savePath, itemMap, spent, 20000, 18950, 20, 0),
                "R4-03-REM #1a target 43010004 at MaxCapcity=999999999: omitted from ItemMap, rolls down 20000 EXP with 1-to-1 disk parity");
        });

        // Case 1b: Refund target 43010004 at MaxCapcity-1 (999999998, only 1 room) with overExp=40000 (wants 2x43010004).
        // Must refund EXACTLY 1x43010004 (never claim 2!) and roll down remaining 20000 into 43010003/02/01.
        WithFreshRuntime("r4_03_rem_1b_maxcap_partial", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "rem-1b", "RemMaxCapB");
            S.Role(p, 1402)!["level"] = 19; S.Role(p, 1402)!["exp"] = 900; S.Role(p, 1402)!["breach"] = 0; // need 3000, credits=1050
            SetBagCount(p, 43010004, 999999998);
            SetBagCount(p, 43010003, 10);
            SetBagCount(p, 43010002, 5);
            SetBagCount(p, 43010001, 5);
            rt.Store.Save(p);
            var beforeDisk = J.ReadObjFile(savePath);

            // Feed 5x43010003(40000) + 1x43010002(3000) = 43000 -> effective=3000, over=40000.
            var res = Call(rt, s, 22518, RoleUpReq(1402, (43010003, 5), (43010002, 1)));
            var itemMap = res.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var afterDisk = J.ReadObjFile(savePath);
            var spent = new Dictionary<int, long> { [43010003] = 5, [43010002] = 1 };
            Check(Num(res.Wire, "Code") == 0 && Num(res.Wire, "Level") == 20 && Num(res.Wire, "Exp") == 0
                && Num(itemMap, "43010004") == 1 && Num(itemMap, "43010003") == 2 && Num(itemMap, "43010002") == 1 && Num(itemMap, "43010001") == 1
                && S.BagCount(afterDisk, 43010004) == 999999999
                && VerifyRefundParityAndConservation(beforeDisk, afterDisk, p, savePath, itemMap, spent, 40000, 18950, 20, 0),
                "R4-03-REM #1b target 43010004 at 999999998: ItemMap reports exact 1 (not 2), rolls down 20000 EXP, disk+mem 100% conserved");
        });

        // Case 1c: Target stack 43010004 at MaxStackableNum=9999 with bag_size=200/200 full (0 free slots) ->
        // cannot open a 2nd stack for 43010004, so rolls down into existing partial stacks of 43010003/02/01 (slotsDelta=0).
        WithFreshRuntime("r4_03_rem_1c_stack_cap_full_bag", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "rem-1c", "RemStackCap");
            S.Role(p, 1402)!["level"] = 19; S.Role(p, 1402)!["exp"] = 900; S.Role(p, 1402)!["breach"] = 0; // need 3000, credits=1050
            // 3 starter normal items (50001/50002/50003) + 4 EXP items + 193 filler items = 200/200 normal slots.
            for (var i = 0; i < 193; i++) SetBagCount(p, fillerIds[i], 1);
            SetBagCount(p, 43010004, 9999); // full single stack, partialRoom=0
            SetBagCount(p, 43010003, 5);    // existing partial stack
            SetBagCount(p, 43010002, 5);    // existing partial stack
            SetBagCount(p, 43010001, 5);    // existing partial stack
            rt.Store.Save(p);
            var beforeDisk = J.ReadObjFile(savePath);

            // Feed 4x43010003(32000): 43010003 drops 5->1 (still 1 slot -> 200/200 used), overExp=29000.
            // 43010004 cannot add (stack 9999 full & freeSlots=0) -> rolls down to 3x43010003 + 1x43010002 + 2x43010001 = 29000.
            var res = Call(rt, s, 22518, RoleUpReq(1402, (43010003, 4)));
            var itemMap = res.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var afterDisk = J.ReadObjFile(savePath);
            var spent = new Dictionary<int, long> { [43010003] = 4 };
            Check(Num(res.Wire, "Code") == 0 && Num(res.Wire, "Level") == 20 && Num(res.Wire, "Exp") == 0
                && !itemMap.ContainsKey("43010004")
                && Num(itemMap, "43010003") == 3 && Num(itemMap, "43010002") == 1 && Num(itemMap, "43010001") == 2
                && S.BagCount(afterDisk, 43010004) == 9999
                && VerifyRefundParityAndConservation(beforeDisk, afterDisk, p, savePath, itemMap, spent, 29000, 18950, 20, 0),
                "R4-03-REM #1c stack at MaxStackableNum=9999 with 200/200 slots full: rolls down 29000 EXP into existing partial stacks");
        });

        // Case 2: Multi-stack / multi-slot spill across MaxStackableNum=9999 (9998+2=10000 and 9999+2=10001) + restart persistence.
        WithFreshRuntime("r4_03_rem_2_multistack", (dir, rt) =>
        {
            // 2a: 43010003 = 9998 (partialRoom=1) + 2 refund -> 10000 (crosses 9999 into 2nd slot) + 1x43010001 (new slot).
            var (sA, _, pA, savePathA) = NewV4Player(rt, dir, "rem-2a", "RemMultiA");
            S.Role(pA, 1402)!["level"] = 19; S.Role(pA, 1402)!["exp"] = 900; S.Role(pA, 1402)!["breach"] = 0;
            SetBagCount(pA, 43010004, 2);
            SetBagCount(pA, 43010003, 9998);
            rt.Store.Save(pA);
            var beforeA = J.ReadObjFile(savePathA);

            var resA = Call(rt, sA, 22518, RoleUpReq(1402, (43010004, 1))); // overExp=17000 -> 2x43010003 + 1x43010001
            var mapA = resA.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var pushA = resA.Pushes.FirstOrDefault(x => x.Id == 24142).Body ?? new JsonObject();
            var afterA = J.ReadObjFile(savePathA);
            var spentA = new Dictionary<int, long> { [43010004] = 1 };
            Check(Num(resA.Wire, "Code") == 0
                && Num(mapA, "43010003") == 2 && Num(mapA, "43010001") == 1 && mapA.Count == 2
                && HasItem(pushA, "NormalItemList", 43010003, 10000) && HasItem(pushA, "NormalItemList", 43010001, 1)
                && VerifyRefundParityAndConservation(beforeA, afterA, pA, savePathA, mapA, spentA, 17000, 18950, 20, 0),
                "R4-03-REM #2a multi-stack boundary cross 9998+2=10000 (2 slots) + 43010001=1: ItemMap, 24142 push, and disk exact");

            // 2b: 43010003 = 9999 (full stack, partialRoom=0) + 2 refund -> 10001 (allocates 2nd stack) + restart read-back.
            var (sB, _, pB, savePathB) = NewV4Player(rt, dir, "rem-2b", "RemMultiB");
            S.Role(pB, 1402)!["level"] = 19; S.Role(pB, 1402)!["exp"] = 900; S.Role(pB, 1402)!["breach"] = 0;
            SetBagCount(pB, 43010004, 2);
            SetBagCount(pB, 43010003, 9999);
            rt.Store.Save(pB);
            var beforeB = J.ReadObjFile(savePathB);

            var resB = Call(rt, sB, 22518, RoleUpReq(1402, (43010004, 1)));
            var mapB = resB.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var pushB = resB.Pushes.FirstOrDefault(x => x.Id == 24142).Body ?? new JsonObject();
            var afterB = J.ReadObjFile(savePathB);
            var spentB = new Dictionary<int, long> { [43010004] = 1 };
            Check(Num(resB.Wire, "Code") == 0
                && Num(mapB, "43010003") == 2 && Num(mapB, "43010001") == 1 && mapB.Count == 2
                && HasItem(pushB, "NormalItemList", 43010003, 10001) && HasItem(pushB, "NormalItemList", 43010001, 1)
                && VerifyRefundParityAndConservation(beforeB, afterB, pB, savePathB, mapB, spentB, 17000, 18950, 20, 0),
                "R4-03-REM #2b full stack 9999+2=10001 spills to 2nd stack + 43010001=1: ItemMap, 24142 push, and disk exact");

            // Fresh GameRuntime restart verifies multi-stack 10000 and 10001 persist across process restart.
            var rtRe = new GameRuntime();
            var sReA = new Session();
            Call(rtRe, sReA, 103, new JsonObject { ["Token"] = rtRe.Tokens.Issue("rem-2a") });
            Call(rtRe, sReA, 105, new JsonObject());
            var bagReA = Call(rtRe, sReA, 18882, new JsonObject());
            var sReB = new Session();
            Call(rtRe, sReB, 103, new JsonObject { ["Token"] = rtRe.Tokens.Issue("rem-2b") });
            Call(rtRe, sReB, 105, new JsonObject());
            var bagReB = Call(rtRe, sReB, 18882, new JsonObject());
            Check(HasItem(bagReA.Wire, "NormalItemList", 43010003, 10000) && HasItem(bagReA.Wire, "NormalItemList", 43010001, 1)
                && HasItem(bagReB.Wire, "NormalItemList", 43010003, 10001) && HasItem(bagReB.Wire, "NormalItemList", 43010001, 1),
                "R4-03-REM #2c restart preserves multi-stack counts 10000 and 10001 identically via 18882");
        });

        // Case 3: Insufficient bag space -> atomic ErrPkgCapacityNotEnough=200108, zero partial consume / upgrade / refund.
        WithFreshRuntime("r4_03_rem_3_bag_full", (dir, rt) =>
        {
            // 3a: 200/200 slots full (0 free slots); overExp=17000 needs new slots for 43010003 & 43010001 -> atomic reject 200108.
            var (sA, _, pA, savePathA) = NewV4Player(rt, dir, "rem-3a", "RemBagFullA");
            S.Role(pA, 1402)!["level"] = 19; S.Role(pA, 1402)!["exp"] = 900; S.Role(pA, 1402)!["breach"] = 0;
            // 3 starter normal items + 196 filler items + 1 slot for 43010004 (count=2) = 200/200 slots.
            for (var i = 0; i < 196; i++) SetBagCount(pA, fillerIds[i], 1);
            SetBagCount(pA, 43010004, 2);
            rt.Store.Save(pA);
            var beforeRawA = File.ReadAllText(savePathA);

            var resA = Call(rt, sA, 22518, RoleUpReq(1402, (43010004, 1)));
            var diskA = J.ReadObjFile(savePathA);
            Check(Num(resA.Wire, "Code") == 200108 && resA.Pushes.Count == 0
                && ((resA.Wire["ItemMap"] as JsonObject)?.Count ?? 0) == 0
                && J.Long(S.Role(diskA, 1402)!["level"], 1) == 19 && J.Long(S.Role(diskA, 1402)!["exp"]) == 900
                && S.BagCount(diskA, 43010004) == 2 && S.BagCount(diskA, 43010003) == 0 && S.BagCount(diskA, 43010001) == 0
                && S.BagCount(diskA, 2) == 20000
                && File.ReadAllText(savePathA) == beforeRawA && J.ToJson(pA, true) == beforeRawA,
                "R4-03-REM #3a bag 200/200 full rejects with ErrPkgCapacityNotEnough=200108, zero partial consume/level-up/refund");

            // 3b: 199/200 slots (1 free slot): 2x43010003 fits first slot, but remaining 1x43010001 needs 2nd slot ->
            // entire transaction MUST roll back atomically (no partial 43010003=2 left behind!).
            var (sB, _, pB, savePathB) = NewV4Player(rt, dir, "rem-3b", "RemBagFullB");
            S.Role(pB, 1402)!["level"] = 19; S.Role(pB, 1402)!["exp"] = 900; S.Role(pB, 1402)!["breach"] = 0;
            for (var i = 0; i < 195; i++) SetBagCount(pB, fillerIds[i], 1); // 3 + 195 + 1 = 199/200 slots
            SetBagCount(pB, 43010004, 2);
            rt.Store.Save(pB);
            var beforeRawB = File.ReadAllText(savePathB);

            var resB = Call(rt, sB, 22518, RoleUpReq(1402, (43010004, 1)));
            var diskB = J.ReadObjFile(savePathB);
            Check(Num(resB.Wire, "Code") == 200108 && resB.Pushes.Count == 0
                && ((resB.Wire["ItemMap"] as JsonObject)?.Count ?? 0) == 0
                && J.Long(S.Role(diskB, 1402)!["level"], 1) == 19 && J.Long(S.Role(diskB, 1402)!["exp"]) == 900
                && S.BagCount(diskB, 43010004) == 2 && S.BagCount(diskB, 43010003) == 0 && S.BagCount(diskB, 43010001) == 0
                && S.BagCount(diskB, 2) == 20000
                && File.ReadAllText(savePathB) == beforeRawB && J.ToJson(pB, true) == beforeRawB,
                "R4-03-REM #3b bag 199/200 (fits 1st refund tier, fails 2nd): atomic rollback 200108, zero partial refund/consume");

            // 3c: All 4 denominations at MaxCapcity=999999999 -> overExp=17000 cannot fit any denomination -> atomic reject 200108.
            var (sC, _, pC, savePathC) = NewV4Player(rt, dir, "rem-3c", "RemBagFullC");
            S.Role(pC, 1402)!["level"] = 19; S.Role(pC, 1402)!["exp"] = 900; S.Role(pC, 1402)!["breach"] = 0;
            SetBagCount(pC, 43010004, 999999999);
            SetBagCount(pC, 43010003, 999999999);
            SetBagCount(pC, 43010002, 999999999);
            SetBagCount(pC, 43010001, 999999999);
            rt.Store.Save(pC);
            var beforeRawC = File.ReadAllText(savePathC);

            var resC = Call(rt, sC, 22518, RoleUpReq(1402, (43010004, 1)));
            var diskC = J.ReadObjFile(savePathC);
            Check(Num(resC.Wire, "Code") == 200108 && resC.Pushes.Count == 0
                && ((resC.Wire["ItemMap"] as JsonObject)?.Count ?? 0) == 0
                && J.Long(S.Role(diskC, 1402)!["level"], 1) == 19 && J.Long(S.Role(diskC, 1402)!["exp"]) == 900
                && S.BagCount(diskC, 43010004) == 999999999 && S.BagCount(diskC, 43010003) == 999999999
                && S.BagCount(diskC, 43010002) == 999999999 && S.BagCount(diskC, 43010001) == 999999999
                && S.BagCount(diskC, 2) == 20000
                && File.ReadAllText(savePathC) == beforeRawC && J.ToJson(pC, true) == beforeRawC,
                "R4-03-REM #3c all 4 EXP tiers at MaxCapcity=999999999: atomic reject 200108, zero state mutation");
        });

        // Case 4: Non-zero sub-unit remainder (0 < rem < 1000) per Aki.Game.dll RoleModel::CalculateExpBackItem:
        // Explicitly verifies rawGainExp == effectiveExp + refundedExp + rem (0 < rem < 1000) with exact persisted parity.
        WithFreshRuntime("r4_03_rem_4_subunit_rem", (dir, rt) =>
        {
            // 4a: Pure sub-unit overflow: Lv19(600) needs 3300 EXP (credits=ceil(3300*350/1000)=1155); feed 4x43010001(4000) ->
            // effective=3300, over=700 (< 1000), ItemMap={}, rem=700, 4000 == 3300 + 0 + 700.
            var (sA, _, pA, savePathA) = NewV4Player(rt, dir, "rem-4a", "RemSubUnitA");
            S.Role(pA, 1402)!["level"] = 19; S.Role(pA, 1402)!["exp"] = 600; S.Role(pA, 1402)!["breach"] = 0;
            SetBagCount(pA, 43010001, 5);
            rt.Store.Save(pA);
            var beforeA = J.ReadObjFile(savePathA);

            var resA = Call(rt, sA, 22518, RoleUpReq(1402, (43010001, 4)));
            var mapA = resA.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var afterA = J.ReadObjFile(savePathA);
            var spentA = new Dictionary<int, long> { [43010001] = 4 };
            Check(Num(resA.Wire, "Code") == 0 && mapA.Count == 0
                && (4000L == 3300L + 0L + 700L)
                && VerifyRefundParityAndConservation(beforeA, afterA, pA, savePathA, mapA, spentA, 0, 18845, 20, 0),
                "R4-03-REM #4a pure sub-unit overflow 700 (<1000): ItemMap={}, credits 20000->18845, conservation 4000=3300+0+700");

            // 4b: Mixed overflow: Lv10(1000) needs 25300 EXP (credits=8855); feed 3x43010004(60000) ->
            // over=34700 -> refunded=34000 (1x43010004+1x43010003+2x43010002), rem=700, 60000 == 25300 + 34000 + 700.
            var (sB, _, pB, savePathB) = NewV4Player(rt, dir, "rem-4b", "RemSubUnitB");
            S.Role(pB, 1402)!["level"] = 10; S.Role(pB, 1402)!["exp"] = 1000; S.Role(pB, 1402)!["breach"] = 0;
            SetBagCount(pB, 43010004, 3);
            rt.Store.Save(pB);
            var beforeB = J.ReadObjFile(savePathB);

            var resB = Call(rt, sB, 22518, RoleUpReq(1402, (43010004, 3)));
            var mapB = resB.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var afterB = J.ReadObjFile(savePathB);
            var spentB = new Dictionary<int, long> { [43010004] = 3 };
            Check(Num(resB.Wire, "Code") == 0 && mapB.Count == 3
                && Num(mapB, "43010004") == 1 && Num(mapB, "43010003") == 1 && Num(mapB, "43010002") == 2
                && (60000L == 25300L + 34000L + 700L)
                && VerifyRefundParityAndConservation(beforeB, afterB, pB, savePathB, mapB, spentB, 34000, 11145, 20, 0),
                "R4-03-REM #4b mixed overflow 34700: refunds 34000 (exact disk parity), explicit sub-unit rem=700, 60000=25300+34000+700");
        });

        // Case 5: Multi-denomination combination covering ALL 4 refund tiers with exact rem == 0 (100% value conservation) + restart.
        WithFreshRuntime("r4_03_rem_5_multidenom_exact", (dir, rt) =>
        {
            var (s, _, p, savePath) = NewV4Player(rt, dir, "rem-5", "RemMultiD");
            S.Role(p, 1402)!["level"] = 19; S.Role(p, 1402)!["exp"] = 900; S.Role(p, 1402)!["breach"] = 0; // need 3000, credits=1050
            SetBagCount(p, 43010004, 2);
            SetBagCount(p, 43010003, 3);
            SetBagCount(p, 43010002, 4);
            SetBagCount(p, 43010001, 5);
            rt.Store.Save(p);
            var beforeDisk = J.ReadObjFile(savePath);

            // Feed 1x43010004(20000)+1x43010003(8000)+2x43010002(6000)+1x43010001(1000)=35000 -> effective=3000, over=32000.
            // Expected refund = 1x43010004(20000) + 1x43010003(8000) + 1x43010002(3000) + 1x43010001(1000) = 32000 (rem == 0).
            var res = Call(rt, s, 22518, RoleUpReq(1402, (43010004, 1), (43010003, 1), (43010002, 2), (43010001, 1)));
            var itemMap = res.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var expPush = res.Pushes.FirstOrDefault(x => x.Id == 20088).Body ?? new JsonObject();
            var bagPush = res.Pushes.FirstOrDefault(x => x.Id == 24142).Body ?? new JsonObject();
            var afterDisk = J.ReadObjFile(savePath);
            var spent = new Dictionary<int, long> { [43010004] = 1, [43010003] = 1, [43010002] = 2, [43010001] = 1 };
            Check(Num(res.Wire, "Code") == 0 && itemMap.Count == 4
                && Num(itemMap, "43010004") == 1 && Num(itemMap, "43010003") == 1 && Num(itemMap, "43010002") == 1 && Num(itemMap, "43010001") == 1
                && Num(expPush, "Level") == 20 && Num(expPush, "Exp") == 0
                && HasItem(bagPush, "NormalItemList", 43010004, 2) && HasItem(bagPush, "NormalItemList", 43010003, 3)
                && HasItem(bagPush, "NormalItemList", 43010002, 3) && HasItem(bagPush, "NormalItemList", 43010001, 5)
                && HasItem(bagPush, "NormalItemList", 2, 18950)
                && VerifyRefundParityAndConservation(beforeDisk, afterDisk, p, savePath, itemMap, spent, 32000, 18950, 20, 0),
                "R4-03-REM #5 4-tier multi-denomination refund (32000 EXP, rem=0): 100% value conserved across ItemMap, pushes, disk+mem");

            var rtRe = new GameRuntime();
            var sRe = new Session();
            Call(rtRe, sRe, 103, new JsonObject { ["Token"] = rtRe.Tokens.Issue("rem-5") });
            Call(rtRe, sRe, 105, new JsonObject());
            var bagRe = Call(rtRe, sRe, 18882, new JsonObject());
            var rolesRe = Call(rtRe, sRe, 20879, new JsonObject());
            var r0 = (rolesRe.Wire["RoleList"] as JsonArray)?[0] as JsonObject ?? new JsonObject();
            Check(Num(r0, "Level") == 20 && Num(r0, "Exp") == 0
                && HasItem(bagRe.Wire, "NormalItemList", 43010004, 2) && HasItem(bagRe.Wire, "NormalItemList", 43010003, 3)
                && HasItem(bagRe.Wire, "NormalItemList", 43010002, 3) && HasItem(bagRe.Wire, "NormalItemList", 43010001, 5)
                && HasItem(bagRe.Wire, "NormalItemList", 2, 18950),
                "R4-03-REM #5b restart preserves exact 4-tier refund state and Lv20(0)");
        });

        // Case 6: SaveCommitFault injected on a refund-producing 4-tier level-up -> full atomic rollback + clean retry.
        WithFreshRuntime("r4_03_rem_6_refund_commit_fault", (dir, rt) =>
        {
            var (s, pid, p, savePath) = NewV4Player(rt, dir, "rem-6", "RemFault");
            S.Role(p, 1402)!["level"] = 19; S.Role(p, 1402)!["exp"] = 900; S.Role(p, 1402)!["breach"] = 0;
            SetBagCount(p, 43010004, 2);
            SetBagCount(p, 43010003, 3);
            SetBagCount(p, 43010002, 4);
            SetBagCount(p, 43010001, 5);
            rt.Store.Save(p);
            var beforeRaw = File.ReadAllText(savePath);
            var beforeDisk = J.ReadObjFile(savePath);

            rt.Store.SaveCommitFault = x => J.Long(x["playerId"]) == pid;
            var failed = Call(rt, s, 22518, RoleUpReq(1402, (43010004, 1), (43010003, 1), (43010002, 2), (43010001, 1)));
            rt.Store.SaveCommitFault = null;
            var diskAfterFail = J.ReadObjFile(savePath);
            Check(Num(failed.Wire, "Code") == 2600148 && failed.Pushes.Count == 0
                && ((failed.Wire["ItemMap"] as JsonObject)?.Count ?? 0) == 0 && TempCount(dir) == 0
                && J.Long(S.Role(diskAfterFail, 1402)!["level"], 1) == 19 && J.Long(S.Role(diskAfterFail, 1402)!["exp"]) == 900
                && S.BagCount(diskAfterFail, 43010004) == 2 && S.BagCount(diskAfterFail, 43010003) == 3
                && S.BagCount(diskAfterFail, 43010002) == 4 && S.BagCount(diskAfterFail, 43010001) == 5
                && S.BagCount(diskAfterFail, 2) == 20000
                && File.ReadAllText(savePath) == beforeRaw && J.ToJson(p, true) == beforeRaw,
                "R4-03-REM #6a SaveCommitFault on 4-tier refund upgrade: full atomic rollback (role, consumed, credits, refunds, 0 .tmp)");

            // After clearing fault, retrying the exact same request succeeds cleanly with full conservation.
            var retry = Call(rt, s, 22518, RoleUpReq(1402, (43010004, 1), (43010003, 1), (43010002, 2), (43010001, 1)));
            var retryMap = retry.Wire["ItemMap"] as JsonObject ?? new JsonObject();
            var diskAfterRetry = J.ReadObjFile(savePath);
            var spent = new Dictionary<int, long> { [43010004] = 1, [43010003] = 1, [43010002] = 2, [43010001] = 1 };
            Check(Num(retry.Wire, "Code") == 0 && retryMap.Count == 4
                && Num(retryMap, "43010004") == 1 && Num(retryMap, "43010003") == 1 && Num(retryMap, "43010002") == 1 && Num(retryMap, "43010001") == 1
                && VerifyRefundParityAndConservation(beforeDisk, diskAfterRetry, p, savePath, retryMap, spent, 32000, 18950, 20, 0),
                "R4-03-REM #6b retry after SaveCommitFault succeeds cleanly with exact 4-tier refund & persisted parity");
        });
    }
}

