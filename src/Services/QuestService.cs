using System.Text.Json.Nodes;

namespace Wuwa;

/// <summary>
/// Quest system following the 3.8 client contract:
///   QuestController.js pushes: 18320 login list, 29359 can-accept, 24184 pre-show, 25205 state update,
///   17785 finish list, 19285 red-dot list, 22612/29677 range-fail warning, 26304 give-up notify, 16030/28873 focus.
///   GeneralLogicTree notifications: 16786 create trees, 23007 node status, 22070 child-quest status, 28831 remove trees.
///   Requests: 21759 submit node, 17608 submit awake/load node, 26774 track, plus focus/give-up/tree requests.
/// Quest content comes from Tables/db_QuestData/questdata.csv and Tables/db_QuestNodeData/questnodedata.csv;
/// reward packages come from data/drop_rewards.json extracted from the official db_drop.sqlite droppackage blobs.
/// </summary>
public static class QuestService
{
    public const int OK = 0;
    // Client protocol hTs
    public const int Q_INACTIVE = 0, Q_READY = 1, Q_PROGRESS = 2, Q_FINISHED = 3, Q_DELETED = 4;
    // Client protocol BNs (node status)
    public const int N_NOT = 0, N_BEFORE = 1, N_ACTIVE = 2, N_COMPLETING = 3, N_SUCCESS = 4, N_FAILED = 5, N_SUSPEND = 6, N_DESTROY = 7;
    // Client protocol FNs (ChildQuest node status)
    public const int C_NOT = 0, C_ENTER = 1, C_ENTER_ACTION = 2, C_PROGRESS = 3, C_FINISHED = 4, C_FINISH_ACTION = 5, C_FAIL = 6;
    // GeneralLogicTree error codes from Core_Define_Net/Protocol.js
    public const int ERR_TREE_NOT_FOUND = 600067;
    public const int ERR_NODE_NOT_FIND = 500032;
    public const int ERR_NODE_NOT_ACTIVE = 500033;
    // 3.8 client Protocol.js sneak/QuestFailed errors used by 15909.
    public const int ERR_SNEAK_NODE_NOT_EXIST = 1000049;
    public const int ERR_SNEAK_NOT_FAILED_NODE = 1000050;
    public const int ERR_TREE_NOT_ROLLBACK = 500047;

    public sealed class QuestDef
    {
        public int Id;
        public int Type;
        public string Distribute = "";
        public string Key = "";
        public string TidName = "";
        public int RewardId;
        public bool AutoTrack;
        public int DungeonId;
        public int ChapterId;
        public bool HideInTaskList;
        public JsonArray Conditions = new();
        public JsonObject Raw = new();
    }

    public sealed class NodeDef
    {
        public int Id;
        public int QuestId;
        public int Parent;
        public string Type = "";
        public string CondType = "";
        public JsonObject Raw = new();
    }

    public sealed class PushItem
    {
        public int Id;
        public JsonObject Body;
        public PushItem(int id, JsonObject body) { Id = id; Body = body; }
    }

    private static readonly object CfgGate = new();
    private static Dictionary<int, QuestDef>? _defs;
    private static Dictionary<int, Dictionary<int, NodeDef>>? _nodes;
    private static Dictionary<int, Dictionary<int, List<int>>>? _children;
    private static Dictionary<int, List<JsonObject>>? _defsByType;
    private static Dictionary<long, List<(long ItemId, long Count)>>? _rewards;
    private static HashSet<int> _provisionTypes = new() { 1 };
    private static bool _cfgLoaded;

    public static void SetConfig(GameConfig cfg)
    {
        lock (CfgGate)
        {
            if (_cfgLoaded) return;
            _cfgLoaded = true;
            _defs = new Dictionary<int, QuestDef>();
            _nodes = new Dictionary<int, Dictionary<int, NodeDef>>();
            _children = new Dictionary<int, Dictionary<int, List<int>>>();
            _defsByType = new Dictionary<int, List<JsonObject>>();
            foreach (var row in cfg.Load("questdata"))
            {
                var qid = J.Int(row["QuestId"] ?? row["__key__"]);
                if (qid == 0) continue;
                JsonObject? d = null;
                try { d = JsonNode.Parse(J.Str(row["Data"])) as JsonObject; } catch { }
                if (d is null) continue;
                var def = new QuestDef
                {
                    Id = qid,
                    Type = J.Int(d["Type"]),
                    Distribute = J.Str(d["DistributeType"]),
                    Key = J.Str(d["Key"]),
                    TidName = J.Str(d["TidName"]),
                    RewardId = J.Int(d["RewardId"]),
                    AutoTrack = J.Bool(d["IsAutoTrack"]),
                    DungeonId = J.Int(d["DungeonId"]),
                    ChapterId = J.Int(d["ChapterId"]),
                    HideInTaskList = J.Bool(d["IsHideInTaskList"]),
                    Conditions = (d["ProvideType"] as JsonObject)?["Conditions"] as JsonArray ?? new JsonArray(),
                    Raw = d,
                };
                _defs[qid] = def;
                if (!_defsByType.TryGetValue(def.Type, out var ls)) _defsByType[def.Type] = ls = new List<JsonObject>();
                ls.Add(d);
            }
            foreach (var row in cfg.Load("questnodedata"))
            {
                var key = J.Str(row["Key"] ?? row["__key__"]);
                var us = key.IndexOf('_');
                if (us <= 0) continue;
                if (!int.TryParse(key.AsSpan(0, us), out var qid)) continue;
                if (!int.TryParse(key.AsSpan(us + 1), out var nid)) continue;
                JsonObject? d;
                try { d = JsonNode.Parse(J.Str(row["Data"])) as JsonObject; } catch { continue; }
                if (d is null) continue;
                var nd = new NodeDef
                {
                    Id = nid, QuestId = qid, Parent = J.Int(d["ParentNodeId"]),
                    Type = J.Str(d["Type"]), Raw = d,
                };
                nd.CondType = (d["Condition"] as JsonObject) is { } c ? J.Str(c["Type"]) : "";
                if (!_nodes.TryGetValue(qid, out var map)) _nodes[qid] = map = new Dictionary<int, NodeDef>();
                map[nid] = nd;
                if (!_children.TryGetValue(qid, out var cm)) _children[qid] = cm = new Dictionary<int, List<int>>();
                if (!cm.TryGetValue(nd.Parent, out var ls)) cm[nd.Parent] = ls = new List<int>();
                ls.Add(nd.Id);
            }
            foreach (var cm in _children.Values)
                foreach (var ls in cm.Values) ls.Sort();
            // data/quest_config.json: provisionTypes override
            var cf = Path.Combine(Paths.DataDir, "quest_config.json");
            if (File.Exists(cf))
            {
                try
                {
                    var o = J.ReadObjFile(cf);
                    if (o["provisionTypes"] is JsonArray pt && pt.Count > 0)
                        _provisionTypes = pt.Select(x => J.Int(x)).Where(x => x > 0).ToHashSet();
                }
                catch (Exception e) { Log.Warn($"[quest] quest_config.json: {e.Message}"); }
            }
            // reward packages: audit v2 is {"packages":{"<rewardId>":{"items":[[itemId,count],...],...}}};
            // legacy layout is {"<rewardId>":[[itemId,count],...]}. Direct DropPreview items only;
            // absent DicIntInt.value() is 0 per official client reader, and GrantReward skips count<=0.
            _rewards = new Dictionary<long, List<(long, long)>>();
            var rf = Path.Combine(Paths.DataDir, "drop_rewards.json");
            if (File.Exists(rf))
            {
                try
                {
                    var o = J.ReadObjFile(rf);
                    JsonObject? packages = o["packages"] as JsonObject;
                    void AddReward(string key, JsonNode? node)
                    {
                        JsonArray? arr = node as JsonArray ?? (node as JsonObject)?["items"] as JsonArray;
                        if (arr is null) return;
                        var ls = new List<(long, long)>();
                        foreach (var it in arr)
                        {
                            if (it is JsonArray pair && pair.Count >= 2)
                                ls.Add((J.Long(pair[0]), J.Long(pair[1])));
                        }
                        if (ls.Count > 0 && long.TryParse(key, out var rid)) _rewards[rid] = ls;
                    }
                    if (packages is not null)
                    {
                        foreach (var (k, v) in packages) AddReward(k, v);
                    }
                    else
                    {
                        foreach (var (k, v) in o) AddReward(k, v);
                    }
                }
                catch (Exception e) { Log.Warn($"[quest] drop_rewards.json: {e.Message}"); }
            }
        }
    }

    public static QuestDef? Def(int questId) => _defs != null && _defs.TryGetValue(questId, out var d) ? d : null;
    public static NodeDef? Node(int questId, int nodeId) => _nodes != null && _nodes.TryGetValue(questId, out var m) && m.TryGetValue(nodeId, out var n) ? n : null;
    public static Dictionary<int, NodeDef>? NodeMap(int questId) => _nodes != null && _nodes.TryGetValue(questId, out var m) ? m : null;
    private static List<int> Children(int questId, int nodeId)
        => _children != null && _children.TryGetValue(questId, out var cm) && cm.TryGetValue(nodeId, out var ls) ? ls : new List<int>();
    private static int RootId(int questId)
    {
        if (_nodes == null || !_nodes.TryGetValue(questId, out var m)) return 0;
        foreach (var (id, n) in m) if (n.Parent == 0) return id;
        return 0;
    }

    // ---------------- state helpers ----------------

    private static JsonObject Root(JsonObject p)
    {
        if (p["quests"] is not JsonObject q) { q = new JsonObject(); p["quests"] = q; }
        if (q["states"] is not JsonObject) q["states"] = new JsonObject();
        if (q["trees"] is not JsonObject) q["trees"] = new JsonObject();
        if (q["finishedChild"] is not JsonArray) q["finishedChild"] = new JsonArray();
        if (q["redDots"] is not JsonObject) q["redDots"] = new JsonObject();
        if (q["trackSeq"] is not JsonObject) q["trackSeq"] = new JsonObject();
        if (q["nextTreeId"] is null) q["nextTreeId"] = 1000;
        if (q["tracked"] is null) q["tracked"] = 0;
        if (q["focus"] is null) q["focus"] = 0;
        if (q["deter"] is null) q["deter"] = false;
        return q;
    }
    private static JsonObject States(JsonObject p) => (JsonObject)Root(p)["states"]!;
    private static JsonObject Trees(JsonObject p) => (JsonObject)Root(p)["trees"]!;
    public static int StateOf(JsonObject p, int qid)
    {
        var st = States(p);
        return st.TryGetPropertyValue(qid.ToString(), out var v) ? J.Int(v) : 0;
    }
    private static void SetState(JsonObject p, int qid, int state) => States(p)[qid.ToString()] = state;
    private static bool ChildFinished(JsonObject p, int qid, int cid)
    {
        if (StateOf(p, qid) == Q_FINISHED) return true;
        var fc = Root(p)["finishedChild"] as JsonArray;
        if (fc is null) return false;
        var key = $"{qid}:{cid}";
        foreach (var x in fc) if (J.Str(x) == key) return true;
        return false;
    }
    private static void MarkChildFinished(JsonObject p, int qid, int cid)
    {
        var fc = (JsonArray)Root(p)["finishedChild"]!;
        var key = $"{qid}:{cid}";
        foreach (var x in fc) if (J.Str(x) == key) return;
        if (fc.Count > 2000) fc.RemoveAt(0);
        fc.Add(key);
    }

    // ---------------- provide-condition evaluation ----------------
    // Official ProvideType conditions use QuestData JSON. We evaluate the ones that can be answered
    // by this server (PreQuest / PreChildQuest / Item). Conditions owned by systems not yet implemented
    // (ExploreLevel etc.) are treated as satisfied; see docs/QUEST_SYSTEM.md.

    private static bool ProvideCondition(JsonObject p, JsonObject c)
    {
        switch (J.Str(c["Type"]))
        {
            case "PreQuest":
                return StateOf(p, J.Int(c["PreQuest"])) == Q_FINISHED;
            case "PreChildQuest":
                if (c["PreChildQuest"] is JsonObject pc)
                    return ChildFinished(p, J.Int(pc["QuestId"]), J.Int(pc["ChildQuestId"]));
                return false;
            case "Item":
                if (c["Items"] is JsonArray arr)
                {
                    foreach (var it in arr)
                    {
                        if (it is not JsonObject io) continue;
                        var need = J.Long(io["Count"], 1);
                        if (S.BagCount(p, J.Long(io["ItemId"])) < need) return false;
                    }
                }
                return true;
            default:
                return true; // subsystem condition owned by a not-yet-implemented system
        }
    }

    private static bool ProvideOk(JsonObject p, QuestDef def)
    {
        foreach (var cn in def.Conditions)
            if (cn is JsonObject c && !ProvideCondition(p, c)) return false;
        return true;
    }

    // ---------------- tree serialization ----------------

    private static JsonObject NodesOf(JsonObject tree)
    {
        if (tree["nodes"] is not JsonObject o) { o = new JsonObject(); tree["nodes"] = o; }
        return o;
    }
    private static JsonObject ChildOf(JsonObject tree)
    {
        if (tree["child"] is not JsonObject o) { o = new JsonObject(); tree["child"] = o; }
        return o;
    }
    private static int NodeStatus(JsonObject tree, int nid)
        => NodesOf(tree).TryGetPropertyValue(nid.ToString(), out var v) ? J.Int(v) : N_NOT;
    private static void SetNodeStatus(JsonObject tree, int nid, int status) => NodesOf(tree)[nid.ToString()] = status;
    private static int ChildStatus(JsonObject tree, int nid)
        => ChildOf(tree).TryGetPropertyValue(nid.ToString(), out var v) ? J.Int(v) : C_NOT;
    private static void SetChildStatus(JsonObject tree, int nid, int status) => ChildOf(tree)[nid.ToString()] = status;
    private static long TreeId(JsonObject tree) => J.Long(tree["treeId"]);
    private static int Owner(JsonObject tree) => J.Int(tree["owner"]);
    private static void PushNode(JsonObject tree, List<PushItem> pushes, int nid, int status)
        => pushes.Add(new PushItem(23007, new JsonObject
        {
            ["b5n"] = nid, ["H6n"] = status, ["C9n"] = TreeId(tree), ["d9n"] = Owner(tree),
        }));
    private static void PushChild(JsonObject tree, List<PushItem> pushes, int nid, int status)
        => pushes.Add(new PushItem(22070, new JsonObject
        {
            ["b5n"] = nid, ["H6n"] = status, ["C9n"] = TreeId(tree), ["d9n"] = Owner(tree),
        }));

    private static JsonObject TreeToDEs(int questId, JsonObject tree)
    {
        var aEs = new JsonObject();
        var nodes = NodesOf(tree);
        var child = ChildOf(tree);
        foreach (var (k, v) in nodes)
        {
            if (!int.TryParse(k, out var nid)) continue;
            var st = J.Int(v);
            if (st == N_NOT) continue;
            var qns = new JsonObject { ["H6n"] = st };
            var nd = Node(questId, nid);
            if (nd != null && nd.Type == "ChildQuest")
            {
                var cs = child.TryGetPropertyValue(k, out var cv) ? J.Int(cv) : (st == N_ACTIVE ? C_PROGRESS : C_NOT);
                qns["nEs"] = new JsonObject { ["H6n"] = cs };
            }
            aEs[k] = qns;
        }
        return new JsonObject
        {
            ["d9n"] = Owner(tree), ["C9n"] = TreeId(tree), ["hps"] = 1, ["sEs"] = questId,
            ["aEs"] = aEs, ["lEs"] = new JsonArray(), ["_Es"] = 0, ["uEs"] = new JsonArray(), ["hK_"] = new JsonArray(), ["J61"] = 0,
        };
    }

    private static PushItem CreateTreesPush(List<JsonObject> trees, List<int> questIds)
    {
        var cEs = new JsonArray();
        for (var i = 0; i < trees.Count; i++) cEs.Add(TreeToDEs(questIds[i], trees[i]));
        return new PushItem(16786, new JsonObject { ["cEs"] = cEs });
    }

    // ---------------- tree engine ----------------

    private static void ActivateNode(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int nid, List<PushItem> pushes)
    {
        var nd = Node(questId, nid);
        if (nd is null) return;
        var cur = NodeStatus(tree, nid);
        if (cur == N_ACTIVE || cur == N_SUCCESS || cur == N_FAILED || cur == N_DESTROY) return;
        SetNodeStatus(tree, nid, N_ACTIVE);
        PushNode(tree, pushes, nid, N_ACTIVE);
        switch (nd.Type)
        {
            case "ChildQuest":
                SetChildStatus(tree, nid, C_PROGRESS);
                PushChild(tree, pushes, nid, C_PROGRESS);
                break;
            case "Sequence":
                AdvanceSequence(cfg, p, questId, tree, nid, pushes);
                break;
            case "ParallelSelect":
                ActivateParallel(cfg, p, questId, tree, nid, pushes);
                break;
            case "AlwaysFalse":
                ActivateAlwaysFalse(cfg, p, questId, tree, nid, pushes);
                break;
            case "AlwaysTrue":
                CompleteNode(cfg, p, questId, tree, nid, true, pushes);
                break;
            case "QuestSucceed":
                CompleteNode(cfg, p, questId, tree, nid, true, pushes);
                break;
            case "QuestFailed":
                CompleteNode(cfg, p, questId, tree, nid, false, pushes);
                break;
            case "Action":
                CompleteNode(cfg, p, questId, tree, nid, true, pushes);
                break;
            case "Condition":
                if (NodeConditionOk(p, nd, true)) CompleteNode(cfg, p, questId, tree, nid, true, pushes);
                break;
            case "ConditionSelector":
                ActivateConditionSelector(cfg, p, questId, tree, nid, pushes);
                break;
            case "Repeater":
                {
                    var kids = Children(questId, nid);
                    if (kids.Count == 0) { CompleteNode(cfg, p, questId, tree, nid, true, pushes); break; }
                    var first = kids.FirstOrDefault(k => NodeStatus(tree, k) == N_NOT);
                    if (first != 0) ActivateNode(cfg, p, questId, tree, first, pushes);
                    else CompleteNode(cfg, p, questId, tree, nid, true, pushes);
                    break;
                }
            default:
                Log.Warn($"[quest] unknown node type '{nd.Type}' quest={questId} node={nid}; failing node");
                CompleteNode(cfg, p, questId, tree, nid, false, pushes);
                break;
        }
    }

    private static bool NodeConditionOk(JsonObject p, NodeDef nd, bool lenient)
    {
        if (nd.Raw["Condition"] is JsonObject cond)
        {
            if (cond["Conditions"] is JsonArray arr)
            {
                foreach (var cn in arr)
                    if (cn is JsonObject c && !ProvideCondition(p, c)) return false;
                return true;
            }
        }
        return lenient;
    }

    private static void AdvanceSequence(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int parentId, List<PushItem> pushes)
    {
        if (NodeStatus(tree, parentId) != N_ACTIVE) return;
        var kids = Children(questId, parentId);
        // only one active child in a Sequence
        foreach (var k in kids)
            if (NodeStatus(tree, k) == N_ACTIVE || NodeStatus(tree, k) == N_COMPLETING) return;
        var nonTerminal = kids.Where(k => Node(questId, k)?.Type is not ("QuestSucceed" or "QuestFailed")).ToList();
        var terminal = kids.Where(k => Node(questId, k)?.Type is "QuestSucceed" or "QuestFailed").ToList();
        foreach (var k in nonTerminal)
        {
            var st = NodeStatus(tree, k);
            if (st == N_SUCCESS) continue;
            if (st == N_FAILED || st == N_DESTROY) { CompleteNode(cfg, p, questId, tree, parentId, false, pushes); return; }
            ActivateNode(cfg, p, questId, tree, k, pushes);
            return;
        }
        // all non-terminal children succeeded -> run terminal marker(s)
        foreach (var k in terminal)
        {
            var st = NodeStatus(tree, k);
            if (st == N_SUCCESS) { CompleteNode(cfg, p, questId, tree, parentId, true, pushes); return; }
            if (st == N_FAILED) { CompleteNode(cfg, p, questId, tree, parentId, false, pushes); return; }
            if (st == N_DESTROY) continue;
            ActivateNode(cfg, p, questId, tree, k, pushes);
            return;
        }
        CompleteNode(cfg, p, questId, tree, parentId, true, pushes);
    }

    private static void ActivateParallel(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int parentId, List<PushItem> pushes)
    {
        var kids = Children(questId, parentId);
        if (kids.Count == 0) { CompleteNode(cfg, p, questId, tree, parentId, true, pushes); return; }
        foreach (var k in kids)
        {
            if (NodeStatus(tree, parentId) != N_ACTIVE) break;
            if (NodeStatus(tree, k) == N_NOT) ActivateNode(cfg, p, questId, tree, k, pushes);
        }
        CheckParallel(cfg, p, questId, tree, parentId, pushes);
    }

    private static void CheckParallel(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int parentId, List<PushItem> pushes)
    {
        if (NodeStatus(tree, parentId) != N_ACTIVE) return;
        var nd = Node(questId, parentId);
        var kids = Children(questId, parentId);
        var need = Math.Max(1, J.Int(nd?.Raw["Count"], 1));
        var succ = kids.Count(k => NodeStatus(tree, k) == N_SUCCESS);
        if (succ >= need)
        {
            foreach (var k in kids)
            {
                var st = NodeStatus(tree, k);
                if (st == N_ACTIVE || st == N_COMPLETING || st == N_BEFORE)
                {
                    SetNodeStatus(tree, k, N_DESTROY);
                    PushNode(tree, pushes, k, N_DESTROY);
                    var kd = Node(questId, k);
                    if (kd?.Type == "ChildQuest") { SetChildStatus(tree, k, C_NOT); PushChild(tree, pushes, k, C_NOT); }
                }
            }
            CompleteNode(cfg, p, questId, tree, parentId, true, pushes);
            return;
        }
        var pending = kids.Any(k => NodeStatus(tree, k) is N_ACTIVE or N_COMPLETING or N_BEFORE or N_NOT);
        if (!pending) CompleteNode(cfg, p, questId, tree, parentId, false, pushes);
    }

    private static void ActivateAlwaysFalse(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int parentId, List<PushItem> pushes)
    {
        var kids = Children(questId, parentId);
        if (kids.Count == 0) { CompleteNode(cfg, p, questId, tree, parentId, false, pushes); return; }
        foreach (var k in kids)
        {
            if (NodeStatus(tree, parentId) != N_ACTIVE) break;
            if (NodeStatus(tree, k) == N_NOT) ActivateNode(cfg, p, questId, tree, k, pushes);
        }
        CheckAlwaysFalse(cfg, p, questId, tree, parentId, pushes);
    }

    private static void CheckAlwaysFalse(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int parentId, List<PushItem> pushes)
    {
        if (NodeStatus(tree, parentId) != N_ACTIVE) return;
        var kids = Children(questId, parentId);
        var pending = kids.Any(k => NodeStatus(tree, k) is N_ACTIVE or N_COMPLETING or N_BEFORE or N_NOT);
        if (!pending) CompleteNode(cfg, p, questId, tree, parentId, false, pushes);
    }

    private static void ActivateConditionSelector(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int parentId, List<PushItem> pushes)
    {
        var kids = Children(questId, parentId);
        if (kids.Count == 0) { CompleteNode(cfg, p, questId, tree, parentId, true, pushes); return; }
        var nd = Node(questId, parentId);
        // Slots list carries per-slot Condition; each slot's inline Node.Id matches a child node id.
        var slotCond = new Dictionary<int, JsonObject>();
        if (nd?.Raw["Slots"] is JsonArray slots)
        {
            foreach (var sn in slots)
            {
                if (sn is not JsonObject so) continue;
                if (so["Node"] is JsonObject node && so["Condition"] is JsonObject cond)
                {
                    var cid = J.Int(node["Id"]);
                    if (cid > 0) slotCond[cid] = cond;
                }
            }
        }
        int chosen = 0;
        foreach (var k in kids)
        {
            if (slotCond.TryGetValue(k, out var cond))
            {
                if (SlotConditionOk(p, cond)) { chosen = k; break; }
            }
            else { chosen = k; break; }
        }
        if (chosen == 0) chosen = kids[0];
        tree["sel"] = new JsonObject { ["node"] = parentId, ["child"] = chosen };
        ActivateNode(cfg, p, questId, tree, chosen, pushes);
    }

    private static bool SlotConditionOk(JsonObject p, JsonObject cond)
    {
        if (cond["Conditions"] is JsonArray arr)
        {
            foreach (var cn in arr)
                if (cn is JsonObject c && !ProvideCondition(p, c)) return false;
        }
        return true;
    }

    private static void CompleteNode(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int nid, bool ok, List<PushItem> pushes)
    {
        var st = NodeStatus(tree, nid);
        if (st == N_SUCCESS || st == N_FAILED || st == N_DESTROY) return;
        SetNodeStatus(tree, nid, ok ? N_SUCCESS : N_FAILED);
        PushNode(tree, pushes, nid, ok ? N_SUCCESS : N_FAILED);
        var nd = Node(questId, nid);
        if (nd?.Type == "ChildQuest")
        {
            SetChildStatus(tree, nid, ok ? C_FINISHED : C_FAIL);
            PushChild(tree, pushes, nid, ok ? C_FINISHED : C_FAIL);
            if (ok) MarkChildFinished(p, questId, nid);
        }
        Propagate(cfg, p, questId, tree, nid, ok, pushes);
    }

    private static void Propagate(GameConfig cfg, JsonObject p, int questId, JsonObject tree, int childId, bool ok, List<PushItem> pushes)
    {
        var nd = Node(questId, childId);
        if (nd is null) return;
        var parentId = nd.Parent;
        if (parentId == 0)
        {
            if (ok) FinishQuest(cfg, p, questId, tree, pushes);
            else FailQuest(cfg, p, questId, tree, pushes);
            return;
        }
        if (NodeStatus(tree, parentId) != N_ACTIVE) return;
        var pd = Node(questId, parentId);
        switch (pd?.Type)
        {
            case "Sequence":
                if (!ok) { CompleteNode(cfg, p, questId, tree, parentId, false, pushes); return; }
                AdvanceSequence(cfg, p, questId, tree, parentId, pushes);
                break;
            case "ParallelSelect":
                CheckParallel(cfg, p, questId, tree, parentId, pushes);
                break;
            case "AlwaysFalse":
                // AlwaysFalse reports failure once all children are settled, regardless of child results.
                CheckAlwaysFalse(cfg, p, questId, tree, parentId, pushes);
                break;
            case "Repeater":
                CompleteNode(cfg, p, questId, tree, parentId, ok, pushes);
                break;
            case "ConditionSelector":
                CompleteNode(cfg, p, questId, tree, parentId, ok, pushes);
                break;
            default:
                CompleteNode(cfg, p, questId, tree, parentId, ok, pushes);
                break;
        }
    }

    private static void FailQuest(GameConfig cfg, JsonObject p, int questId, JsonObject tree, List<PushItem> pushes)
    {
        var trees = Trees(p);
        trees.Remove(questId.ToString());
        SetState(p, questId, Q_DELETED);
        pushes.Add(new PushItem(25205, new JsonObject { ["B5n"] = questId, ["Y4n"] = Q_DELETED }));
        pushes.Add(new PushItem(28831, new JsonObject { ["dEs"] = new JsonArray { TreeId(tree) } }));
    }

    private static void FinishQuest(GameConfig cfg, JsonObject p, int questId, JsonObject tree, List<PushItem> pushes)
    {
        var trees = Trees(p);
        trees.Remove(questId.ToString());
        SetState(p, questId, Q_FINISHED);
        var q = Root(p);
        if (J.Int(q["tracked"]) == questId) q["tracked"] = 0;
        pushes.Add(new PushItem(25205, new JsonObject { ["B5n"] = questId, ["Y4n"] = Q_FINISHED }));
        pushes.Add(new PushItem(17785, new JsonObject { ["B5n"] = new JsonArray { questId } }));
        pushes.Add(new PushItem(28831, new JsonObject { ["dEs"] = new JsonArray { TreeId(tree) } }));
        GrantReward(cfg, p, questId, pushes);
    }

    private static void GrantReward(GameConfig cfg, JsonObject p, int questId, List<PushItem> pushes)
    {
        var def = Def(questId);
        if (def is null || def.RewardId <= 0) return;
        if (_rewards is null || !_rewards.TryGetValue(def.RewardId, out var items) || items.Count == 0)
        {
            Log.Warn($"[quest] reward {def.RewardId} for quest {questId} has no direct item package");
            return;
        }
        var overflow = new JsonArray();
        foreach (var (itemId, count) in items)
        {
            if (count <= 0) continue;
            // Official reward packages may contain weapons / roles, not just bag items.
            if (cfg.ById("weaponconf", itemId) is { } wconf)
            {
                var weapons = S.Weapons(p);
                for (var i = 0; i < count; i++)
                {
                    var incr = S.NewWeaponIncrId(p);
                    weapons[incr.ToString()] = new JsonObject
                    {
                        ["incrId"] = incr, ["weaponId"] = itemId, ["level"] = 1, ["exp"] = 0, ["breach"] = 0, ["refine"] = 1,
                    };
                }
                continue;
            }
            if (cfg.ById("roleinfo", itemId) is { } rinfo)
            {
                var roles = S.Roles(p);
                for (var i = 0; i < count; i++)
                {
                    if (roles[itemId.ToString()] is JsonObject owned)
                    {
                        var chain = J.Long(owned["chain"]);
                        if (chain < 6) owned["chain"] = chain + 1;
                        else S.BagAdd(p, 50003, 20, cfg);
                    }
                    else roles[itemId.ToString()] = S.NewRole(itemId);
                }
                continue;
            }
            var info = cfg.ById("iteminfo", itemId);
            if (info is null) { Log.Warn($"[quest] reward item {itemId} not in iteminfo/weaponconf/roleinfo (quest {questId})"); continue; }
            var stack = J.Long(info["MaxStackableNum"]);
            if (stack <= 0) stack = 999999;
            var cur = S.BagCount(p, itemId);
            var can = Math.Max(0, stack - cur);
            var add = Math.Min(count, can);
            if (add > 0) S.BagAdd(p, itemId, add, cfg);
            var left = count - add;
            if (left > 0) overflow.Add(new JsonObject { ["s5n"] = itemId, ["m9n"] = left });
        }
        if (overflow.Count > 0)
        {
            var spec = new JsonObject
            {
                ["configId"] = 400037, ["level"] = 1, ["attachments"] = overflow,
                ["expireSeconds"] = 30L * 24 * 3600, ["sender"] = "《鸣潮》项目组",
            };
            var mail = MailService.Send(p, spec, out var err);
            if (mail != null) pushes.Add(new PushItem(21273, new JsonObject { ["hbs"] = MailService.ToL5s(mail), ["x9n"] = MailService.ADD_REASON_OFFLINE_EVENT }));
            else Log.Warn($"[quest] overflow mail failed quest={questId} err={err}");
        }
    }

    // ---------------- tree creation / provisioning ----------------

    private static bool StartTree(GameConfig cfg, JsonObject p, int questId, QuestDef def, List<PushItem> pushes)
    {
        var trees = Trees(p);
        if (trees.ContainsKey(questId.ToString())) return true;
        var rootId = RootId(questId);
        if (rootId == 0)
        {
            Log.Warn($"[quest] quest {questId} has no root node (RootId missing); not starting");
            return false;
        }
        var q = Root(p);
        long id = J.Long(q["nextTreeId"]) + 1;
        q["nextTreeId"] = id;
        var tree = new JsonObject
        {
            ["treeId"] = id, ["owner"] = def.DungeonId, ["nodes"] = new JsonObject(),
            ["child"] = new JsonObject(),
        };
        trees[questId.ToString()] = tree;
        SetState(p, questId, Q_PROGRESS);
        var local = new List<PushItem>();
        ActivateNode(cfg, p, questId, tree, rootId, local);
        var stillThere = trees.TryGetPropertyValue(questId.ToString(), out var cur) && ReferenceEquals(cur, tree);
        pushes.Add(new PushItem(25205, new JsonObject { ["B5n"] = questId, ["Y4n"] = Q_PROGRESS }));
        if (stillThere)
        {
            pushes.Add(CreateTreesPush(new List<JsonObject> { tree }, new List<int> { questId }));
            pushes.AddRange(local);
            if (def.AutoTrack && J.Int(q["tracked"]) == 0) q["tracked"] = questId;
        }
        return true;
    }

    public static List<PushItem> Provision(GameConfig cfg, JsonObject p, bool recordStatePushes)
    {
        var pushes = new List<PushItem>();
        if (_defs is null) return pushes;
        for (var pass = 0; pass < 20; pass++)
        {
            var changed = false;
            foreach (var def in _defs.Values.OrderBy(d => d.Id))
            {
                if (!_provisionTypes.Contains(def.Type)) continue;
                if (StateOf(p, def.Id) != Q_INACTIVE) continue;
                if (!ProvideOk(p, def)) continue;
                changed = true;
                if (def.Distribute == "System")
                {
                    var local = new List<PushItem>();
                    StartTree(cfg, p, def.Id, def, local);
                    if (recordStatePushes) pushes.AddRange(local);
                    if (StateOf(p, def.Id) == Q_FINISHED && recordStatePushes) pushes.AddRange(local);
                }
                else
                {
                    SetState(p, def.Id, Q_READY);
                    if (recordStatePushes) pushes.Add(new PushItem(25205, new JsonObject { ["B5n"] = def.Id, ["Y4n"] = Q_READY }));
                }
            }
            if (!changed) break;
        }
        return pushes;
    }

    public static List<PushItem> BuildSnapshot(GameConfig cfg, JsonObject p)
    {
        Provision(cfg, p, false);
        var pushes = new List<PushItem>();
        var trees = new List<JsonObject>();
        var treeQids = new List<int>();
        var jbs = new JsonArray();
        var finished = new JsonArray();
        foreach (var def in _defs!.Values.OrderBy(d => d.Id))
        {
            var st = StateOf(p, def.Id);
            if (st == Q_READY || st == Q_PROGRESS)
            {
                jbs.Add(new JsonObject { ["B5n"] = def.Id, ["H6n"] = st });
                if (st == Q_PROGRESS && Trees(p)[def.Id.ToString()] is JsonObject tr)
                {
                    trees.Add(tr); treeQids.Add(def.Id);
                }
            }
            else if (st == Q_FINISHED) finished.Add(def.Id);
        }
        // push create trees before per-quest state? list first, then trees, then finish list
        pushes.Add(new PushItem(18320, new JsonObject { ["JBs"] = jbs }));
        if (trees.Count > 0) pushes.Add(CreateTreesPush(trees, treeQids));
        if (finished.Count > 0) pushes.Add(new PushItem(17785, new JsonObject { ["B5n"] = finished }));
        var q = Root(p);
        var tracked = J.Int(q["tracked"]);
        if (tracked > 0) pushes.Add(new PushItem(25995, new JsonObject { ["B5n"] = tracked }));
        var focus = J.Int(q["focus"]);
        if (focus > 0) pushes.Add(new PushItem(28873, new JsonObject { ["x9n"] = 1, ["eH1"] = focus }));
        return pushes;
    }

    // ---------------- handler helpers ----------------

    private static JsonObject? TreeByTreeId(JsonObject p, long treeId, out int questId, out JsonObject? tree)
    {
        questId = 0; tree = null;
        var trees = Trees(p);
        foreach (var (k, v) in trees)
        {
            if (v is JsonObject t && J.Long(t["treeId"]) == treeId)
            {
                int.TryParse(k, out questId);
                tree = t;
                return t;
            }
        }
        return null;
    }

    private static void Flush(Ctx ctx, List<PushItem> pushes)
    {
        foreach (var pi in pushes)
        {
            try { ctx.Push(pi.Id, pi.Body); }
            catch (Exception e) { Log.Warn($"[quest] push {pi.Id} failed: {e.Message}"); }
        }
    }

    private static void Save(GameRuntime rt, JsonObject p) { try { rt.Store.Save(p); } catch (Exception e) { Log.Warn($"[quest] save: {e.Message}"); } }

    private static void RestorePlayer(JsonObject target, JsonObject snapshot)
    {
        foreach (var key in target.Select(kv => kv.Key).ToList())
            if (!snapshot.ContainsKey(key)) target.Remove(key);
        foreach (var (key, val) in snapshot) target[key] = val?.DeepClone();
    }

    private static bool Commit(GameRuntime rt, JsonObject p, JsonObject snapshot)
    {
        if (rt.Store.Save(p)) return true;
        RestorePlayer(p, snapshot);
        return false;
    }

    private static bool ValidSubmit(JsonObject p, int questId, JsonObject tr, NodeDef nd, out int err)
    {
        err = OK;
        if (StateOf(p, questId) != Q_PROGRESS) { err = ERR_TREE_NOT_FOUND; return false; }
        if (nd.Parent != 0)
        {
            var parent = Node(questId, nd.Parent);
            if (parent is null || NodeStatus(tr, nd.Parent) != N_ACTIVE) { err = ERR_NODE_NOT_ACTIVE; return false; }
        }
        return true;
    }

    public static void Register(GameRuntime rt)
    {
        var d = rt.Dispatcher;
        var cfg = rt.Config;
        SetConfig(cfg);

        // 21759 submit a ChildQuest node -> 21283 {C9n,BEs,b5n,d9n}
        d.Register(21759, ctx =>
        {
            var treeId = J.Long(ctx.Req["C9n"]);
            var nodeId = J.Int(ctx.Req["b5n"]);
            var owner = J.Int(ctx.Req["d9n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["BEs"] = 1, ["C9n"] = treeId, ["b5n"] = nodeId, ["d9n"] = owner }); return; }
            var tree = TreeByTreeId(p, treeId, out var questId, out var tr);
            if (tree is null || tr is null) { ctx.Respond(new JsonObject { ["BEs"] = ERR_TREE_NOT_FOUND, ["C9n"] = treeId, ["b5n"] = nodeId, ["d9n"] = owner }); return; }
            var nd = Node(questId, nodeId);
            if (nd is null) { ctx.Respond(new JsonObject { ["BEs"] = ERR_NODE_NOT_FIND, ["C9n"] = treeId, ["b5n"] = nodeId, ["d9n"] = owner }); return; }
            if (NodeStatus(tr, nodeId) != N_ACTIVE) { ctx.Respond(new JsonObject { ["BEs"] = ERR_NODE_NOT_ACTIVE, ["C9n"] = treeId, ["b5n"] = nodeId, ["d9n"] = owner }); return; }
            if (nd.Type != "ChildQuest") { ctx.Respond(new JsonObject { ["BEs"] = ERR_NODE_NOT_FIND, ["C9n"] = treeId, ["b5n"] = nodeId, ["d9n"] = owner }); return; }
            if (!ValidSubmit(p, questId, tr, nd, out var verr))
            { ctx.Respond(new JsonObject { ["BEs"] = verr, ["C9n"] = treeId, ["b5n"] = nodeId, ["d9n"] = owner }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            var pushes = new List<PushItem>();
            CompleteNode(cfg, p, questId, tr, nodeId, true, pushes);
            if (!Trees(p).ContainsKey(questId.ToString()))
                pushes.AddRange(Provision(cfg, p, true));
            if (!rt.Store.Save(p))
            {
                RestorePlayer(p, snapshot);
                ctx.Respond(new JsonObject { ["BEs"] = 1, ["C9n"] = treeId, ["b5n"] = nodeId, ["d9n"] = owner });
                return;
            }
            ctx.Respond(new JsonObject { ["BEs"] = OK, ["C9n"] = treeId, ["b5n"] = nodeId, ["d9n"] = owner });
            Flush(ctx, pushes);
        });

        // 17608 RequestSubmitAwakeAndLoadEntityNode -> 16025 {Q4n}
        d.Register(17608, ctx =>
        {
            var treeId = J.Long(ctx.Req["C9n"]);
            var nodeId = J.Int(ctx.Req["b5n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            TreeByTreeId(p, treeId, out var questId, out var tr);
            if (tr is null) { ctx.Respond(new JsonObject { ["Q4n"] = ERR_TREE_NOT_FOUND }); return; }
            var nd = Node(questId, nodeId);
            if (nd is null || NodeStatus(tr, nodeId) != N_ACTIVE) { ctx.Respond(new JsonObject { ["Q4n"] = ERR_NODE_NOT_ACTIVE }); return; }
            if (nd.Type != "ChildQuest") { ctx.Respond(new JsonObject { ["Q4n"] = ERR_NODE_NOT_FIND }); return; }
            if (!ValidSubmit(p, questId, tr, nd, out var verr)) { ctx.Respond(new JsonObject { ["Q4n"] = verr }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            var pushes = new List<PushItem>();
            CompleteNode(cfg, p, questId, tr, nodeId, true, pushes);
            if (!Trees(p).ContainsKey(questId.ToString())) pushes.AddRange(Provision(cfg, p, true));
            if (!Commit(rt, p, snapshot)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = OK });
            Flush(ctx, pushes);
        });

        // 26774 track quest -> 15680 {BEs}; 25878 recall track -> 28806 {BEs}
        void TrackHandler(Ctx ctx, JsonObject resp, string qidField)
        {
            var qid = J.Int(ctx.Req[qidField]);
            var mode = J.Int(ctx.Req["fHn"]); // 1=track, 2=untrack
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(resp); return; }
            var st = StateOf(p, qid);
            if (st == Q_INACTIVE || st == Q_DELETED) { resp["BEs"] = 1; ctx.Respond(resp); return; }
            var snapshot = (JsonObject)p.DeepClone();
            var q = Root(p);
            if (mode == 1)
            {
                q["tracked"] = qid;
                q["trackSeq"] = new JsonObject { ["questId"] = qid, ["seq"] = ctx.Req["gHn"]?.DeepClone() };
            }
            else if (J.Int(q["tracked"]) == qid) q["tracked"] = 0;
            if (!Commit(rt, p, snapshot)) { resp["BEs"] = 1; ctx.Respond(resp); return; }
            resp["BEs"] = OK;
            ctx.Respond(resp);
        }
        d.Register(26774, ctx => TrackHandler(ctx, new JsonObject(), "B5n"));
        d.Register(25878, ctx => TrackHandler(ctx, new JsonObject(), "LM0"));

        // 16174 set focus mode -> 22593 {Q4n}; 15853 cancel -> 28253; 25258 accept focus wait -> 23033; 23749 deter -> 15892
        d.Register(16174, ctx =>
        {
            var qid = J.Int(ctx.Req["B5n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var st = StateOf(p, qid);
            if (st != Q_PROGRESS && st != Q_READY) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            Root(p)["focus"] = qid;
            if (!Commit(rt, p, snapshot)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = OK });
            ctx.Push(28873, new JsonObject { ["x9n"] = 1, ["eH1"] = qid });
        });
        d.Register(15853, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            Root(p)["focus"] = 0;
            if (!Commit(rt, p, snapshot)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = OK });
            ctx.Push(28873, new JsonObject { ["x9n"] = 1, ["eH1"] = 0 });
        });
        d.Register(25258, ctx =>
        {
            var qid = J.Int(ctx.Req["B5n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var def = Def(qid);
            if (def is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var st = StateOf(p, qid);
            var focus = J.Int(Root(p)["focus"]);
            if (focus != 0 && focus != qid) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            var pushes = new List<PushItem>();
            if (st == Q_READY) startAgain(cfg, p, qid, def, pushes);
            else if (st != Q_PROGRESS) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            if (!Commit(rt, p, snapshot)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = OK });
            Flush(ctx, pushes);
        });
        d.Register(23749, ctx =>
        {
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            Root(p)["deter"] = J.Bool(ctx.Req["p6u"]);
            if (!Commit(rt, p, snapshot)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = OK });
        });

        // 28280 red dot request -> 29563 {BEs}
        d.Register(28280, ctx =>
        {
            var p = ctx.OwnPlayer();
            var qid = J.Int(ctx.Req["B5n"]);
            if (p is null) { ctx.Respond(new JsonObject { ["BEs"] = 1 }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            var rd = (JsonObject)Root(p)["redDots"]!;
            rd[qid.ToString()] = J.Int(ctx.Req["gHn"]) != 0;
            if (!Commit(rt, p, snapshot)) { ctx.Respond(new JsonObject { ["BEs"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["BEs"] = OK });
        });

        // 27030 confirm give-up -> 19178 {Q4n}
        d.Register(27030, ctx =>
        {
            var qid = J.Int(ctx.Req["B5n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var st = StateOf(p, qid);
            if (st != Q_PROGRESS) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            var snapshot = (JsonObject)p.DeepClone();
            var pushes = new List<PushItem>();
            var trees = Trees(p);
            if (trees.TryGetPropertyValue(qid.ToString(), out var tv) && tv is JsonObject tr)
            {
                pushes.Add(new PushItem(28831, new JsonObject { ["dEs"] = new JsonArray { TreeId(tr) } }));
                trees.Remove(qid.ToString());
            }
            SetState(p, qid, Q_DELETED);
            pushes.Add(new PushItem(25205, new JsonObject { ["B5n"] = qid, ["Y4n"] = Q_DELETED }));
            if (J.Int(Root(p)["tracked"]) == qid) Root(p)["tracked"] = 0;
            if (!Commit(rt, p, snapshot)) { ctx.Respond(new JsonObject { ["Q4n"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["Q4n"] = OK });
            Flush(ctx, pushes);
        });

        // recall quest / misc tree requests: respond like official success
        d.Register(17217, ctx => ctx.Respond(new JsonObject { ["BEs"] = OK }));
        d.Register(19428, ctx => ctx.Respond(new JsonObject { ["BEs"] = OK }));
        d.Register(23000, ctx => ctx.Respond(new JsonObject { ["BEs"] = OK }));
        // 15909 IJn{d9n,C9n,b5n,g9n} -> 27480 TJn{BEs}: QuestFailed node sneak/found state report.
        // Official client QuestFailedBehaviorNode only sends this for its QuestFailed node with g9n bool.
        d.Register(15909, ctx =>
        {
            var treeId = J.Long(ctx.Req["C9n"]);
            var nodeId = J.Int(ctx.Req["b5n"]);
            var g9n = J.Bool(ctx.Req["g9n"]);
            var p = ctx.OwnPlayer();
            if (p is null) { ctx.Respond(new JsonObject { ["BEs"] = 1 }); return; }
            TreeByTreeId(p, treeId, out var qid, out var tr);
            if (tr is null) { ctx.Respond(new JsonObject { ["BEs"] = ERR_TREE_NOT_FOUND }); return; }
            var nd = Node(qid, nodeId);
            if (nd is null) { ctx.Respond(new JsonObject { ["BEs"] = ERR_SNEAK_NODE_NOT_EXIST }); return; }
            if (nd.Type != "QuestFailed") { ctx.Respond(new JsonObject { ["BEs"] = ERR_SNEAK_NOT_FAILED_NODE }); return; }
            if (!ValidSubmit(p, qid, tr, nd, out var verr))
            {
                ctx.Respond(new JsonObject { ["BEs"] = ERR_SNEAK_NOT_FAILED_NODE });
                return;
            }
            var snapshot = (JsonObject)p.DeepClone();
            var sneak = tr["sneak"] as JsonObject ?? (JsonObject)(tr["sneak"] = new JsonObject());
            sneak[nodeId.ToString()] = g9n;
            if (!Commit(rt, p, snapshot)) { ctx.Respond(new JsonObject { ["BEs"] = 1 }); return; }
            ctx.Respond(new JsonObject { ["BEs"] = OK });
        });
        d.Register(29936, ctx => ctx.Respond(new JsonObject { ["BEs"] = OK }));
        d.Register(18051, ctx => ctx.Respond(new JsonObject { ["BEs"] = OK }));
    }

    /// <summary>Start a quest that was in state Ready (focus-wait accept): promote to in-progress and build its tree.</summary>
    private static void startAgain(GameConfig cfg, JsonObject p, int qid, QuestDef def, List<PushItem> pushes)
    {
        // reuse StartTree but it forces state=PROGRESS
        StateReset(p, qid);
        StartTree(cfg, p, qid, def, pushes);
    }
    private static void StateReset(JsonObject p, int qid)
    {
        var st = States(p);
        st.Remove(qid.ToString());
    }
}
