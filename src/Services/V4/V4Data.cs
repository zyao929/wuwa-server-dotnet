using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Shared 4.0 LIVE ConfigDB loaders, verified ErrorCode constants, and atomic bag/item/role helpers.
/// Executor: Gemini Neon.
/// </summary>
public static class V4Data
{
    // Verified 4.0 Aki.Protocol.ErrorCode enum values.
    public const int OK = 0, InvalidToken = 7, NoAccount = 26, GateCreate = 32;
    public const int CreateCharacterFailed = 100004, CharacterAlreadyCreated = 1100205;
    public const int ErrWeaponBreachLimit = 200002, ErrWeaponConsumeInvalid = 200003;
    public const int ErrRoleNoConfig = 200005, ErrRoleNotActive = 200007, ErrRoleConfigNotRight = 200014, ErrRoleLevelMax = 200015;
    public const int ErrRoleInvalidNameLength = 200019, ErrRoleExpInvalid = 200020;
    public const int ErrRoleItemListEmpty = 200024, ErrRoleItemListCountOutRange = 200025, ErrRoleItemExpError = 200026, ErrRoleItemListNoEnough = 200030;
    public const int ErrRoleGetSkillByIdFailed = 200031, ErrRolSkillNodeType = 200033, ErrRolSkillNodeTypeActive = 200034, ErrRolSkillNodeTypeUlock = 200035, ErrRolSkillPointsNotEnough = 200036;
    public const int ErrItemNotEnough = 200099, ErrItemInvalidParams = 200103, ErrItemUseFail = 200105, ErrExchangeRewardCostItemNotEnough = 200106, ExchangeRewardSuccess = 200107, ErrPkgCapacityNotEnough = 200108;
    public const int ErrGiftOptionalCount = 200109, ErrGiftOptionalNotExists = 200110, ErrGiftNotExists = 200111, ErrEnergyMaxCharge = 200122;
    public const int ErrCookingFormulaNotFound = 200131, ErrCookingCount = 200132, ErrCookingProcessNotFound = 200133, ErrCookingLevelNotFound = 200134, ErrCookingLevelLimt = 200135;
    public const int ErrForgeCountLimit = 200158, ErrForgeLocked = 200159, ErrForgeConfigNotFound = 200160, ErrForgeUnlocked = 200161;
    public const int ErrSynthesisConfigNotFound = 200163, ErrSynthesisCountLimit = 200164, ErrSynthesisLocked = 200165, ErrSynthesisLevelNotFound = 200166, ErrSynthesisLevelLimit = 200167, ErrSynthesisCannotUnlock = 200168, ErrSynthesisUnlocked = 200169;
    public const int ErrLivenessFuncNotOpen = 200217, ErrLivenessTaskNotFound = 200218, ErrLivenessTaskDataNotFound = 200219, ErrLivenessTaskNotFinish = 200220, ErrLivenessTaskRewarded = 200221, ErrLivenessRewardNotFound = 200222, ErrLivenessGoalNotReach = 200223, ErrLivenessRewardParam = 200224, ErrLivenessTaskRewardParam = 200225;
    public const int ErrGiftPackType = 200264, ErrGiftPackUseLimit = 200265;
    public const int ErrWeaponConfigNotFound = 200289, ErrCannotDestroyPhantom = 200296, ErrCannotDestroyWeaponForm = 200297;
    public const int ErrCookLimitCount = 200304, ErrForgeLimitCount = 200306, ErrSynthesisLimitCount = 200308;
    public const int ErrCookFormulaUnlocked = 200323, ErrForgeFormulaUnlocked = 200324, ErrSynthesisFormulaUnlocked = 200325;
    public const int ErrMultiInstExchangeCountErr = 200432, ErrRoleSkillLevel = 200701;
    public const int ErrCurRoleNotInFormation = 300024;
    public const int ErrMailNotFound = 400004, ErrMailAlreadyRead = 400005, ErrMailNoAttachment = 400007, ErrMailAttachmentIsGet = 400008, ErrMailAttachmentNotGet = 400009, ErrMailNotRead = 400010;
    public const int ErrMailFavoriteCannotDelete = 1900390;
    public const int ErrAlreadyOnFriendList = 400045, ErrAlreadyOnFriendApplyList = 400047, ErrFriendApplyNotExists = 400048, ErrCanNotFriendApplySelf = 400052;
    public const int EnergyOverFlow = 1100410, EnergyNotEnough = 1100411, StoreEnergyNotEnough = 1100412;
    public const int ErrGachaConfigNotFound = 1400009, ErrItemExchangeTotalTimesLimit = 1400021, ErrConfSkillNotExist = 1700021;
    public const int InstPlayExchangeRewardNotExist = 2000004;
    public const int MaterialReplaceNoTargetConfig = 2500076, MaterialReplaceNoConsumeConfig = 2500077, MaterialReplaceNoSameGroup = 2500078, MaterialReplaceErrConsumeNum = 2500079;
    public const int ErrSavePlayerData = 2600148;
    public const int ErrSynthesisBatchItemNotSupport = 3000003, ErrSynthesisBatchItemCntNotMatch = 3000005, ErrSynthesisBatchItemReapeat = 3000006;
    public const int MaterialReplaceTargetMismatch = 3000228, MaterialReplaceNoExchangeParamConfig = 3000229;
    public const int ErrMechaAlreadyExist = 3500000, ErrMechaConfig = 3500001, ErrMechaCanNotBeDriver = 3500003, ErrMechaInvalidDriverId = 3500004, ErrInvalidMecha = 3500006;

    static readonly object Gate = new();
    static JsonObject? _catalog;
    static JsonObject? _roleGrowth;
    static JsonObject? _gameplay;
    static JsonObject? _mechaMotor;
    static JsonObject? _dailyLoop;
    static JsonObject? _roleStatsSkills;
    static JsonObject? _craft;
    static JsonObject? _dropRewards;
    static JsonObject? _exchangeCosts;
    static JsonObject? _phantomCosts;

    public static JsonObject Catalog() { lock (Gate) return _catalog ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "runtime_catalog.json")); }
    public static JsonObject RoleGrowth() { lock (Gate) return _roleGrowth ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "role_growth_4_0.json")); }
    public static JsonObject Gameplay() { lock (Gate) return _gameplay ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "v4_gameplay_tables.json")); }
    public static JsonObject MechaMotor() { lock (Gate) return _mechaMotor ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "mecha_motor_4_0.json")); }
    public static JsonObject DailyLoop() { lock (Gate) return _dailyLoop ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "daily_loop_4_0.json")); }
    public static JsonObject RoleStatsSkills() { lock (Gate) return _roleStatsSkills ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "role_stats_skills_4_0.json")); }
    public static JsonObject Craft() { lock (Gate) return _craft ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "craft_4_0.json")); }
    public static JsonObject DropRewards() { lock (Gate) return _dropRewards ??= J.ReadObjFile(Path.Combine(Paths.DataDir, "candidate_4_0", "drop_rewards.json")); }
    public static JsonObject ExchangeCosts() { lock (Gate) return _exchangeCosts ??= ReadOptional(Path.Combine(Paths.DataDir, "exchange_costs.json")); }
    public static JsonObject PhantomCosts() { lock (Gate) return _phantomCosts ??= ReadOptional(Path.Combine(Paths.DataDir, "phantom_costs.json")); }

    static JsonObject ReadOptional(string path) => File.Exists(path) ? J.ReadObjFile(path) : new JsonObject();

    public static JsonObject EnsureObj(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject o) return o;
        o = new JsonObject();
        parent[key] = o;
        return o;
    }

    public static JsonArray EnsureArr(JsonObject parent, string key)
    {
        if (parent[key] is JsonArray a) return a;
        a = new JsonArray();
        parent[key] = a;
        return a;
    }

    public static bool TryAddBagExact(JsonObject p, long itemId, long addCount, long maxCapacity = 999999999)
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

    public static (JsonArray Updated, JsonArray Removed) BuildBagDeltaPushes(JsonObject p, IEnumerable<int> affectedIds)
    {
        var updated = new JsonArray();
        var removed = new JsonArray();
        foreach (var aid in affectedIds.Distinct().OrderBy(x => x))
        {
            var remain = S.BagCount(p, aid);
            if (remain <= 0) removed.Add(aid);
            else updated.Add(new JsonObject { ["Id"] = aid, ["Count"] = (int)Math.Min(remain, int.MaxValue) });
        }
        return (updated, removed);
    }

    public static void EmitBagDeltaPushes(Ctx ctx, JsonArray updated, JsonArray removed)
    {
        if (updated.Count > 0)
            ctx.Push(24142, new JsonObject { ["NormalItemList"] = updated, ["NoTips"] = true });
        if (removed.Count > 0)
            ctx.Push(19931, new JsonObject { ["NormalItemIdList"] = removed });
    }

    public static int NewPhantomIncrId(JsonObject p)
    {
        var next = J.Int(p["nextPhantomIncrId"], 10000);
        var list = EnsureArr(p, "phantoms");
        foreach (var n in list)
            if (n is JsonObject o) next = Math.Max(next, J.Int(o["incrId"]) + 1);
        p["nextPhantomIncrId"] = next + 1;
        return next;
    }

    public static JsonArray BuildSkillNodeStateWire(long roleId, JsonObject r)
    {
        var arr = new JsonArray();
        var cfg = RoleStatsSkills();
        var rLink = cfg["roleLinks"]?[roleId.ToString()] as JsonObject;
        var treeGroup = J.Int(rLink?["skillTreeGroupId"], (int)Math.Clamp(roleId, 0, int.MaxValue));
        var trees = cfg["skillTrees"] as JsonObject ?? new JsonObject();
        var active = r["skillNodes"] as JsonObject;

        foreach (var (_, v) in trees)
        {
            if (v is not JsonObject node || J.Int(node["nodeGroup"]) != treeGroup) continue;
            var nid = J.Int(node["id"]);
            var ntype = J.Int(node["nodeType"]);
            var skillId = J.Int(node["skillId"]);
            // Root active combat skill nodes (NodeType 1/2 with no parents) are active by default on every Resonator.
            var parents = node["parents"] as JsonArray;
            var defaultActive = (ntype is 1 or 2) && (parents is null || parents.Count == 0);
            var isActive = defaultActive || (active != null && J.Bool(active[nid.ToString()]));
            arr.Add(new JsonObject
            {
                ["SkillNodeId"] = nid,
                ["IsActive"] = isActive,
                ["SkillId"] = skillId,
            });
        }
        return arr;
    }

    public static JsonObject MakeRoleWire(JsonObject p, long rid, JsonObject r)
    {
        var skillsArr = new JsonArray();
        if (r["skills"] is JsonObject sk)
            foreach (var (k, v) in sk)
                if (int.TryParse(k, out var sid))
                    skillsArr.Add(new JsonObject { ["Key"] = sid, ["Value"] = J.Int(v, 1) });
        var stats = V4RoleStatCalculator.Compute(p, rid);
        return new JsonObject
        {
            ["RoleId"] = (int)rid,
            ["Name"] = "",
            ["Level"] = J.Int(r["level"], 1),
            ["Exp"] = J.Int(r["exp"]),
            ["Breakthrough"] = J.Int(r["breach"]),
            ["Skills"] = skillsArr,
            ["SkillNodeState"] = BuildSkillNodeStateWire(rid, r),
            ["Star"] = J.Int(r["chain"]),
            ["ResonantChainGroupIndex"] = J.Int(r["chain"]),
            ["Favor"] = J.Int(r["favor"]),
            ["SkinId"] = J.Int(r["skinId"]),
            ["BaseProp"] = stats.BaseProp,
            ["AddProp"] = stats.AddProp,
            ["CreateTime"] = (uint)Math.Max(0, J.Long(p["createdAt"]) / 1000),
        };
    }

    public static JsonArray ComputeRoleProps(long roleId, int level, int breach)
    {
        // Delegates strictly to official 4.0 db_property.db baseproperty * rolepropertygrowth.
        var temp = new JsonObject
        {
            ["roles"] = new JsonObject { [roleId.ToString()] = new JsonObject { ["level"] = level, ["breach"] = breach } },
        };
        return V4RoleStatCalculator.Compute(temp, roleId).BaseProp;
    }

    public static JsonObject MakePhantomWire(JsonObject ph)
    {
        var mainProps = new JsonArray();
        if (ph["mainProps"] is JsonArray mp)
            foreach (var n in mp)
                if (n is JsonObject o)
                    mainProps.Add(new JsonObject { ["PhantomPropId"] = J.Int(o["propId"]), ["Value"] = J.Int(o["val"]) });
        var subProps = new JsonArray();
        if (ph["subProps"] is JsonArray sp)
            foreach (var n in sp)
                if (n is JsonObject o)
                    subProps.Add(new JsonObject { ["PhantomPropId"] = J.Int(o["propId"]), ["Value"] = J.Int(o["val"]) });
        return new JsonObject
        {
            ["Id"] = J.Int(ph["phantomId"]),
            ["IncrId"] = J.Int(ph["incrId"]),
            ["FuncValue"] = J.Int(ph["funcValue"]),
            ["PhantomLevel"] = J.Int(ph["level"]),
            ["PhantomExp"] = J.Int(ph["exp"]),
            ["PhantomMainProp"] = mainProps,
            ["PhantomSubProp"] = subProps,
            ["FetterGroupId"] = J.Int(ph["fetterGroupId"]),
            ["SkinId"] = J.Int(ph["skinId"]),
            ["StackCount"] = Math.Max(1, J.Int(ph["stackCount"], 1)),
            ["AddTime"] = J.Long(ph["addTime"], S.NowMs() / 1000),
        };
    }

    public static JsonObject MakeWeaponWire(JsonObject w)
    {
        var item = new JsonObject
        {
            ["Id"] = J.Int(w["weaponId"]),
            ["IncrId"] = J.Int(w["incrId"]),
            ["WeaponLevel"] = J.Int(w["level"], 1),
            ["WeaponExp"] = J.Int(w["exp"]),
            ["WeaponBreach"] = J.Int(w["breach"]),
            ["WeaponResonLevel"] = J.Int(w["refine"], 1),
            ["FuncValue"] = J.Int(w["funcValue"]),
        };
        var role = J.Int(w["roleId"]);
        if (role != 0) item["RoleId"] = role;
        return item;
    }

    /// <summary>Mints a real 4.0 Phantom/Echo instance into working["phantoms"] backed by db_phantom.db metadata.</summary>
    public static JsonObject MintPhantom(JsonObject working, int phantomId)
    {
        var phConf = Gameplay()["phantoms"]?[phantomId.ToString()] as JsonObject;
        var fetterGroupId = 0;
        if (phConf?["fetterGroups"] is JsonArray fg && fg.Count > 0)
            fetterGroupId = J.Int(fg[Random.Shared.Next(fg.Count)]);
        var incrId = NewPhantomIncrId(working);
        var ph = new JsonObject
        {
            ["incrId"] = incrId,
            ["phantomId"] = phantomId,
            ["level"] = 0,
            ["exp"] = 0,
            ["funcValue"] = 0,
            ["fetterGroupId"] = fetterGroupId,
            ["skinId"] = 0,
            ["stackCount"] = 1,
            ["addTime"] = S.NowMs() / 1000,
            ["mainProps"] = new JsonArray { new JsonObject { ["propId"] = 1, ["val"] = 100 } },
            ["subProps"] = new JsonArray(),
        };
        EnsureArr(working, "phantoms").Add(ph);
        return ph;
    }

    /// <summary>
    /// Grants rewards from 4.0 drop_rewards.json into working player state (supports both [itemId, count] array pairs
    /// and {id, count} objects, multiplied by multiplier). Returns list of granted (itemId, count).
    /// </summary>
    public static List<(int ItemId, long Count)> GrantDropPackage(JsonObject working, int dropId, SortedSet<int> affectedItems, int multiplier = 1)
    {
        var granted = new List<(int, long)>();
        if (dropId <= 0 || multiplier <= 0) return granted;
        var dr = DropRewards();
        var pkgs = dr["packages"] as JsonObject ?? dr;
        if (pkgs[dropId.ToString()] is not JsonObject pkg) return granted;
        var rewards = pkg["items"] as JsonArray ?? pkg["rewards"] as JsonArray ?? pkg["preview"] as JsonArray;
        if (rewards is null) return granted;
        foreach (var node in rewards)
        {
            int iid = 0;
            long baseCnt = 0;
            if (node is JsonArray pair && pair.Count >= 2)
            {
                iid = J.Int(pair[0]);
                baseCnt = J.Long(pair[1]);
            }
            else if (node is JsonObject r)
            {
                iid = J.Int(r["id"] ?? r["itemId"]);
                baseCnt = J.Long(r["count"] ?? r["num"], 1);
            }
            if (iid <= 0 || baseCnt <= 0) continue;
            var cnt = baseCnt * multiplier;
            if (iid == 1)
            {
                // Union EXP (ItemId = 1): accumulate on player exp + mirror in bag so client sees reward.
                working["exp"] = J.Long(working["exp"]) + cnt;
            }
            if (TryAddBagExact(working, iid, cnt))
            {
                affectedItems.Add(iid);
                granted.Add((iid, cnt));
            }
        }
        return granted;
    }
}
