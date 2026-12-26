using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Official 4.0 LIVE Resonant Chain, Weapon Resonance, and Sonata Fetter Buff/PassiveSkill sync service.
/// Backed strictly by SHA-256 verified official 4.0.0 ConfigDBs:
/// - db_resonate_chain.db (596 BuffIds across 63 resonant chain groups / 378 nodes)
/// - db_buff.db (100% verified BuffId registry)
/// - db_PassiveSkill.db (verified PassiveSkill subset for CD/UI tracking)
/// - db_weapon.db :: weaponreson (109 weapon resonance buff groups across refine Lv1..5)
/// - db_phantom.db :: phantomfetter (39 Sonata fetter BuffId sets)
///
/// Protocol coverage (ProtocolData/candidate_4_0/protocol_final.proto):
/// - Pushes: 15673 AddSysBuffNotify, 23107 RemoveSysBuffNotify, 23599 UpdateSysBuffNotify,
///           25136 PassiveSkillNotify, 22793 PassiveSkillAddNotify, 21178 PassiveSkillRemoveNotify
/// - RPCs:   23839->15292 UpdatePlayerPassiveSkill, 17623->15793 PassiveSkillAdd,
///           19017->28409 PassiveSkillRemove, 25893->24748 ResonantChainOptionalLimit
/// Executor: Gemini Neon.
/// </summary>
public static class V4CombatBuffPassiveService
{
    public sealed record RoleActiveEffects(
        List<long> BuffIds,
        List<long> PassiveSkillIds);

    public static long RoleEntityId(long playerId, long roleId)
        => playerId * 100000L + roleId;

    public static int BuffServerId(long roleId, long buffId)
    {
        unchecked
        {
            uint hash = 2166136261u;
            ulong a = (ulong)roleId;
            ulong b = (ulong)buffId;
            for (int i = 0; i < 8; i++) { hash ^= (byte)(a >> (i * 8)); hash *= 16777619u; }
            for (int i = 0; i < 8; i++) { hash ^= (byte)(b >> (i * 8)); hash *= 16777619u; }
            int sid = (int)(hash & 0x7FFFFFFFu);
            return sid == 0 ? 1 : sid;
        }
    }

    static long NextMsgId(JsonObject player)
    {
        var next = J.Long(player["combatMsgSeq"], 0) + 1;
        player["combatMsgSeq"] = next;
        return next;
    }

    static JsonObject PassiveSkillCdRoot(JsonObject player)
        => V4Data.EnsureObj(player, "passiveSkillCds");

    static JsonObject ExtraPassiveRoot(JsonObject player)
        => V4Data.EnsureObj(player, "extraPassiveSkills");

    /// <summary>
    /// Computes the exact ordered, deduplicated official BuffIds and PassiveSkillIds currently active
    /// on a player's role from:
    /// 1) Unlocked Resonant Chain steps 1..chain (db_resonate_chain.db + db_buff.db + db_PassiveSkill.db)
    /// 2) Equipped Weapon Resonance at current refine level (db_weapon.db :: weaponreson)
    /// 3) Active distinct-species 2pc/5pc Sonata Fetters (db_phantom.db :: phantomfetter)
    /// 4) Any runtime passive skills added via 17623 PassiveSkillAddRequest
    /// </summary>
    public static RoleActiveEffects ComputeRoleActiveEffects(JsonObject player, long roleId)
    {
        var buffs = new List<long>();
        var buffSet = new HashSet<long>();
        var passives = new List<long>();
        var passiveSet = new HashSet<long>();

        void AddBuff(long bid) { if (bid > 0 && buffSet.Add(bid)) buffs.Add(bid); }
        void AddPassive(long psid) { if (psid > 0 && passiveSet.Add(psid)) passives.Add(psid); }

        var role = S.Role(player, roleId);
        if (role is null) return new RoleActiveEffects(buffs, passives);

        var cfg = V4Data.RoleStatsSkills();
        var rLink = cfg["roleLinks"]?[roleId.ToString()] as JsonObject;

        // 1. Unlocked Resonant Chain steps 1..chain
        var unlockedChain = Math.Clamp(J.Int(role["chain"], 0), 0, 6);
        if (unlockedChain > 0)
        {
            var chainGroupId = J.Int(rLink?["resonantChainGroupId"], (int)Math.Clamp(roleId, 0, int.MaxValue));
            if (cfg["resonantChains"]?[chainGroupId.ToString()] is JsonObject chainGroup)
            {
                for (int step = 1; step <= unlockedChain; step++)
                {
                    if (chainGroup[step.ToString()] is not JsonObject stepCfg) continue;
                    if (stepCfg["buffIds"] is JsonArray bArr)
                        foreach (var b in bArr) AddBuff(J.Long(b));
                    if (stepCfg["passiveSkillIds"] is JsonArray pArr)
                        foreach (var ps in pArr) AddPassive(J.Long(ps));
                }
            }
        }

        // 2. Equipped Weapon Resonance buffs at current refine level
        var eqWeapon = S.Weapons(player).Select(kv => kv.Value).OfType<JsonObject>()
            .FirstOrDefault(w => J.Long(w["roleId"]) == roleId);
        if (eqWeapon is not null)
        {
            var wid = J.Int(eqWeapon["weaponId"]);
            var refine = Math.Clamp(J.Int(eqWeapon["refine"], 1), 1, 5);
            var ws = cfg["weaponStats"]?[wid.ToString()] as JsonObject;
            var resonId = J.Int(ws?["resonId"], wid);
            if (cfg["weaponResonBuffs"]?[resonId.ToString()]?[refine.ToString()] is JsonObject wr)
            {
                if (wr["buffIds"] is JsonArray bArr)
                    foreach (var b in bArr) AddBuff(J.Long(b));
                if (wr["passiveSkillIds"] is JsonArray pArr)
                    foreach (var ps in pArr) AddPassive(J.Long(ps));
            }
        }

        // 3. Active distinct-species Sonata Fetter BuffIds
        var speciesByFetterGroup = new Dictionary<int, HashSet<int>>();
        foreach (var ph in V4Data.EnsureArr(player, "phantoms").OfType<JsonObject>())
        {
            if (J.Long(ph["roleId"]) != roleId || J.Int(ph["pos"]) is < 1 or > 5) continue;
            var phId = J.Int(ph["phantomId"]);
            var fgId = J.Int(ph["fetterGroupId"]);
            if (fgId > 0 && phId > 0)
            {
                if (!speciesByFetterGroup.TryGetValue(fgId, out var set))
                    speciesByFetterGroup[fgId] = set = new HashSet<int>();
                set.Add(phId);
            }
        }
        var fetterGroups = cfg["phantomFetterGroups"] as JsonObject ?? new JsonObject();
        var fetterBuffs = cfg["phantomFetterBuffs"] as JsonObject ?? new JsonObject();
        foreach (var (fgId, species) in speciesByFetterGroup)
        {
            if (fetterGroups[fgId.ToString()] is not JsonArray pairs) continue;
            foreach (var pair in pairs.OfType<JsonArray>())
            {
                if (pair.Count < 2) continue;
                var needCount = J.Int(pair[0]);
                var fetterId = J.Int(pair[1]);
                if (needCount <= 0 || species.Count < needCount) continue;
                if (fetterBuffs[fetterId.ToString()] is JsonObject fb)
                {
                    if (fb["buffIds"] is JsonArray bArr)
                        foreach (var b in bArr) AddBuff(J.Long(b));
                    if (fb["passiveSkillIds"] is JsonArray pArr)
                        foreach (var ps in pArr) AddPassive(J.Long(ps));
                }
            }
        }

        // 4. Runtime passive skills explicitly added via 17623 PassiveSkillAddRequest
        if (player["extraPassiveSkills"] is JsonObject extraRoot && extraRoot[roleId.ToString()] is JsonArray extraArr)
        {
            foreach (var x in extraArr) AddPassive(J.Long(x));
        }

        return new RoleActiveEffects(buffs, passives);
    }

    public static JsonObject BuildSysBuffInfo(long entityId, long roleId, long buffId, long msgId, int level = 1)
        => new()
        {
            ["ServerId"] = BuffServerId(roleId, buffId),
            ["BuffId"] = buffId,
            ["Level"] = Math.Max(1, level),
            ["MessageId"] = msgId,
            ["InstigatorId"] = entityId,
            ["Duration"] = -1.0f,
            ["StackCount"] = 1,
            ["ApplyType"] = 0,
            ["IsIterable"] = false,
        };

    public static JsonObject BuildAddSysBuffNotify(JsonObject player, long roleId, IReadOnlyList<long> buffIds)
    {
        var pid = J.Long(player["playerId"]);
        var entityId = RoleEntityId(pid, roleId);
        var arr = new JsonArray();
        var roleLv = Math.Max(1, J.Int(S.Role(player, roleId)?["level"], 1));
        foreach (var bid in buffIds)
            arr.Add(BuildSysBuffInfo(entityId, roleId, bid, NextMsgId(player), roleLv));
        return new JsonObject
        {
            ["EntityId"] = entityId,
            ["BuffInfos"] = arr,
        };
    }

    public static JsonObject BuildUpdateSysBuffNotify(JsonObject player, long roleId, IReadOnlyList<long> buffIds)
    {
        var pid = J.Long(player["playerId"]);
        var entityId = RoleEntityId(pid, roleId);
        var arr = new JsonArray();
        var roleLv = Math.Max(1, J.Int(S.Role(player, roleId)?["level"], 1));
        foreach (var bid in buffIds)
            arr.Add(BuildSysBuffInfo(entityId, roleId, bid, NextMsgId(player), roleLv));
        return new JsonObject
        {
            ["EntityId"] = entityId,
            ["BuffInfos"] = arr,
        };
    }

    public static JsonObject BuildRemoveSysBuffNotify(long playerId, long roleId, IReadOnlyList<long> buffIds)
    {
        var entityId = RoleEntityId(playerId, roleId);
        var ids = new JsonArray();
        foreach (var bid in buffIds)
            ids.Add(BuffServerId(roleId, bid));
        return new JsonObject
        {
            ["EntityId"] = entityId,
            ["Ids"] = ids,
        };
    }

    public static JsonObject BuildPassiveSkillNotify(JsonObject player)
    {
        var cdRoot = player["passiveSkillCds"] as JsonObject;
        var list = new JsonArray();
        foreach (var (rk, _) in S.Roles(player))
        {
            if (!long.TryParse(rk, out var roleId) || roleId <= 0) continue;
            var eff = ComputeRoleActiveEffects(player, roleId);
            if (eff.PassiveSkillIds.Count == 0) continue;
            var roleCds = cdRoot?[rk] as JsonObject;
            var pList = new JsonArray();
            foreach (var psid in eff.PassiveSkillIds)
            {
                pList.Add(new JsonObject
                {
                    ["SkillId"] = psid,
                    ["SkillCdEndTime"] = J.Long(roleCds?[psid.ToString()], 0),
                });
            }
            list.Add(new JsonObject
            {
                ["RoleId"] = (int)Math.Clamp(roleId, 0, int.MaxValue),
                ["PassiveSkillInfoList"] = pList,
            });
        }
        return new JsonObject { ["RolePassiveSkillInfoList"] = list };
    }

    public static JsonObject BuildPassiveSkillAddNotify(JsonObject player, long roleId, IReadOnlyList<long> skillIds)
    {
        var pid = J.Long(player["playerId"]);
        var entityId = RoleEntityId(pid, roleId);
        var list = new JsonArray();
        foreach (var psid in skillIds)
        {
            list.Add(new JsonObject
            {
                ["CombatCommon"] = new JsonObject
                {
                    ["MessageId"] = NextMsgId(player),
                    ["EntityId"] = entityId,
                    ["IsServerRequest"] = true,
                },
                ["SkillId"] = psid,
            });
        }
        return new JsonObject
        {
            ["EntityId"] = entityId,
            ["PassiveSkillItemPbList"] = list,
        };
    }

    public static JsonObject BuildPassiveSkillRemoveNotify(long playerId, long roleId, IReadOnlyList<long> skillIds)
    {
        var arr = new JsonArray();
        foreach (var psid in skillIds) arr.Add(psid);
        return new JsonObject
        {
            ["SkillIdList"] = arr,
            ["EntityId"] = RoleEntityId(playerId, roleId),
        };
    }

    /// <summary>
    /// Emits EnterGame/Reconnect initial PassiveSkillNotify (25136) and AddSysBuffNotify (15673)
    /// for all owned roles that have active official chain/weapon/fetter buffs.
    /// </summary>
    public static void EmitEnterGameSync(Ctx ctx, JsonObject player)
    {
        ctx.Push(25136, BuildPassiveSkillNotify(player));
        foreach (var (rk, _) in S.Roles(player))
        {
            if (!long.TryParse(rk, out var roleId) || roleId <= 0) continue;
            var eff = ComputeRoleActiveEffects(player, roleId);
            if (eff.BuffIds.Count > 0)
                ctx.Push(15673, BuildAddSysBuffNotify(player, roleId, eff.BuffIds));
        }
    }

    /// <summary>
    /// Emits incremental SysBuff (23107/15673) and PassiveSkill (21178/22793/25136) notifications
    /// when a role's active Resonant Chain, Weapon, or Echo Sonata buffs change.
    /// </summary>
    public static void EmitRoleEffectDelta(Ctx ctx, JsonObject player, long roleId, RoleActiveEffects before)
    {
        if (roleId <= 0 || S.Role(player, roleId) is null) return;
        var after = ComputeRoleActiveEffects(player, roleId);
        var pid = J.Long(player["playerId"]);

        var beforeBuffSet = new HashSet<long>(before.BuffIds);
        var afterBuffSet = new HashSet<long>(after.BuffIds);
        var removedBuffs = before.BuffIds.Where(b => !afterBuffSet.Contains(b)).ToList();
        var addedBuffs = after.BuffIds.Where(b => !beforeBuffSet.Contains(b)).ToList();

        if (removedBuffs.Count > 0)
            ctx.Push(23107, BuildRemoveSysBuffNotify(pid, roleId, removedBuffs));
        if (addedBuffs.Count > 0)
            ctx.Push(15673, BuildAddSysBuffNotify(player, roleId, addedBuffs));

        var beforePsSet = new HashSet<long>(before.PassiveSkillIds);
        var afterPsSet = new HashSet<long>(after.PassiveSkillIds);
        var removedPs = before.PassiveSkillIds.Where(s => !afterPsSet.Contains(s)).ToList();
        var addedPs = after.PassiveSkillIds.Where(s => !beforePsSet.Contains(s)).ToList();

        if (removedPs.Count > 0)
            ctx.Push(21178, BuildPassiveSkillRemoveNotify(pid, roleId, removedPs));
        if (addedPs.Count > 0)
            ctx.Push(22793, BuildPassiveSkillAddNotify(player, roleId, addedPs));
        if (removedPs.Count > 0 || addedPs.Count > 0)
            ctx.Push(25136, BuildPassiveSkillNotify(player));
    }

    static long ResolveOwnedRoleByEntityId(JsonObject player, long entityId)
    {
        var pid = J.Long(player["playerId"]);
        foreach (var (rk, _) in S.Roles(player))
        {
            if (!long.TryParse(rk, out var rid) || rid <= 0) continue;
            if (RoleEntityId(pid, rid) == entityId || rid == entityId) return rid;
        }
        return 0;
    }

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;

        // 23839 UpdatePlayerPassiveSkillRequest -> 15292 UpdatePlayerPassiveSkillResponse
        // Persists client-reported passive skill cooldown end times for active role passive skills.
        d.Register(23839, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.NoAccount }); return; }
            var roleId = J.Long(ctx.Req["RoleId"]);
            var skillId = J.Long(ctx.Req["PassiveSkillId"]);
            var cdEnd = J.Long(ctx.Req["CdEndTime"]);
            if (roleId <= 0 || skillId <= 0 || cdEnd < 0)
            { ctx.Respond(new JsonObject { ["ErrCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                if (S.Role(working, roleId) is null) return (false, V4Data.ErrRoleNotActive);
                var eff = ComputeRoleActiveEffects(working, roleId);
                if (!eff.PassiveSkillIds.Contains(skillId))
                    return (false, V4Data.ErrConfSkillNotExist);
                var roleCds = V4Data.EnsureObj(PassiveSkillCdRoot(working), roleId.ToString());
                roleCds[skillId.ToString()] = cdEnd;
                return (true, V4Data.OK);
            }, out var code);

            ctx.Respond(new JsonObject { ["ErrCode"] = outcome == PlayerMutateOutcome.Committed ? V4Data.OK : (outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : code) });
        });

        // 17623 PassiveSkillAddRequest -> 15793 PassiveSkillAddResponse (+ 22793 PassiveSkillAddNotify)
        d.Register(17623, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var targetEntityId = J.Long(ctx.Req["TargetEntityId"]);
            var skillId = J.Long(ctx.Req["PassiveSkillId"]);
            if (targetEntityId <= 0 || skillId <= 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var roleId = ResolveOwnedRoleByEntityId(working, targetEntityId);
                if (roleId <= 0) return (false, (Code: V4Data.ErrRoleNotActive, RoleId: 0L));
                var arr = V4Data.EnsureArr(ExtraPassiveRoot(working), roleId.ToString());
                if (!arr.Any(x => J.Long(x) == skillId)) arr.Add(skillId);
                return (true, (Code: V4Data.OK, RoleId: roleId));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : res.Code }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK });
            if (ctx.OwnPlayer() is JsonObject latest)
                ctx.Push(22793, BuildPassiveSkillAddNotify(latest, res.RoleId, new[] { skillId }));
        });

        // 19017 PassiveSkillRemoveRequest -> 28409 PassiveSkillRemoveResponse (+ 21178 PassiveSkillRemoveNotify)
        d.Register(19017, ctx =>
        {
            if (ctx.OwnPlayer() is null) { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.NoAccount }); return; }
            var targetEntityId = J.Long(ctx.Req["TargetEntityId"]);
            var skillId = J.Long(ctx.Req["PassiveSkillId"]);
            if (targetEntityId <= 0 || skillId <= 0)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.ErrItemInvalidParams }); return; }

            var outcome = rt.Store.TryUpdatePlayer(ctx.Session.PlayerId, working =>
            {
                var roleId = ResolveOwnedRoleByEntityId(working, targetEntityId);
                if (roleId <= 0) return (false, (Code: V4Data.ErrRoleNotActive, RoleId: 0L));
                var arr = V4Data.EnsureArr(ExtraPassiveRoot(working), roleId.ToString());
                for (int i = arr.Count - 1; i >= 0; i--)
                    if (J.Long(arr[i]) == skillId) arr.RemoveAt(i);
                return (true, (Code: V4Data.OK, RoleId: roleId));
            }, out var res);

            if (outcome != PlayerMutateOutcome.Committed)
            { ctx.Respond(new JsonObject { ["ErrorCode"] = outcome == PlayerMutateOutcome.SaveFailed ? V4Data.ErrSavePlayerData : res.Code }); return; }

            ctx.Respond(new JsonObject { ["ErrorCode"] = V4Data.OK });
            ctx.Push(21178, BuildPassiveSkillRemoveNotify(ctx.Session.PlayerId, res.RoleId, new[] { skillId }));
        });

        // 25893 ResonantChainOptionalLimitRequest -> 24748 ResonantChainOptionalLimitResponse
        // Reports owned official Waveband item counts (from db_resonate_chain.db) and the official 6-step limit.
        d.Register(25893, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Infos"] = new JsonArray(), ["Limit"] = 6 }); return; }
            var wavebandIds = new SortedSet<int>();
            if (V4Data.RoleStatsSkills()["resonantChains"] is JsonObject chains)
            {
                foreach (var (_, grpObj) in chains)
                {
                    if (grpObj is not JsonObject grp) continue;
                    if (grp["1"]?["consume"] is JsonArray cons)
                        foreach (var pair in cons.OfType<JsonArray>())
                            if (pair.Count >= 1 && J.Int(pair[0]) > 0) wavebandIds.Add(J.Int(pair[0]));
                }
            }
            var infos = new JsonArray();
            foreach (var wid in wavebandIds)
            {
                var cnt = S.BagCount(p, wid);
                if (cnt > 0)
                    infos.Add(new JsonObject { ["ItemId"] = wid, ["Count"] = (int)Math.Min(cnt, int.MaxValue) });
            }
            ctx.Respond(new JsonObject { ["Infos"] = infos, ["Limit"] = 6 });
        });
    }
}
