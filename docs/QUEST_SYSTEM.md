# 任务系统（按 3.8 客户端契约还原）

> 对应客户端：`Game_Module/QuestNew/Controller/QuestController.js`、`Controller/QuestTrackAssistant.js`、`Model/QuestModel.js`、`Model/Quest/Quest.js`、`Game_Module/GeneralLogicTree/**`；协议字段来自 `ProtocolData/protocol_final.proto` / `protocol_schema.json`；错误码与枚举来自客户端 `Core_Define_Net/Protocol.js`；任务内容来自 `Tables/db_QuestData/questdata.csv`（1930 条）与 `Tables/db_QuestNodeData/questnodedata.csv`（27157 个节点）；奖励包来自官方 `db_drop.db` 的 `droppackage` 字段（提取为 `data/drop_rewards.json`）。

## 1. 协议面

### 任务状态（QuestController）
| 方向 | msgId | 字段/说明 |
|---|---|---|
| S→C 推送 | 18320 | `JBs: [{B5n: questId, H6n: state}]`：登录/进世界时下发活动任务列表 |
| S→C 推送 | 25205 | `{B5n, Y4n}`：单任务状态变化（0 未激活 / 1 可接 / 2 进行中 / 3 已完成 / 4 已删除） |
| S→C 推送 | 17785 | `B5n[]`：完成列表（客户端 `AddFinishedQuest` 并尝试切换追踪） |
| S→C 推送 | 25995 | `B5n`：服务器通知追踪指定任务 |
| S→C 推送 | 28873 | `{x9n, eH1}`：专注任务变化（`x9n=1 Proto_Inherit` 时不走加载遮罩） |
| S→C 推送 | 29359 | `B5n[]`：可接任务列表 |
| S→C 推送 | 24184 | `B5n[]`：提前显示任务 |
| S→C 推送 | 19285 | `B5n[]`：红点任务列表 |
| C→S | 26774 → 15680 | `l1s {B5n, fHn (1 追踪/2 取消), gHn}` → `_1s {BEs}` |
| C→S | 25878 → 28806 | 回响任务追踪 `hM0` → `lM0` |
| C→S | 16174 → 22593 | 设置专注任务 `W91 {B5n}` → `Q91 {Q4n}` |
| C→S | 15853 → 28253 | 取消专注任务 `K91 {B5n}` → `X91 {Q4n}` |
| C→S | 25258 → 23033 | 接受专注等待任务 `z91 {B5n}` → `J91 {Q4n}` |
| C→S | 23749 → 15892 | 设置专注依赖条件 `g6u {p6u}` → `C6u {Q4n}` |
| C→S | 28280 → 29563 | 任务红点 `O1s {B5n, gHn}` → `k1s {BEs}` |
| C→S | 27030 → 19178 | 放弃任务确认 `gg_ {B5n}` → `pg_ {Q4n}` |
| C→S | 17217 → 21194 | 回响任务接取/推进 `rx0 {LM0}` → `ox0 {BEs}` |
| C→S | 19428 → 21885 | 回响 NPC 移动结束 `f1s` → `v1s {BEs}` |
| C→S | 23000 → 24175 | 任务资源确认 `Zs1 {a2s[]}` → `ea1 {BEs}` |

### 行为树（GeneralLogicTree）
| 方向 | msgId | 字段/说明 |
|---|---|---|
| S→C 推送 | 16786 | `cEs: _DEs[]`：创建行为树（`d9n` owner、`C9n` treeId、`hps=1`（任务）、`sEs` questId、`aEs` map<nodeId, qNs{H6n, nEs{H6n}}>、`lEs/uEs/hK_`） |
| S→C 推送 | 23007 | `iJn {b5n, H6n, C9n, d9n}`：节点状态（BNs：0 未激活 / 1 BeforeActivate / 2 激活 / 3 完成中 / 4 成功 / 5 失败 / 6 暂停 / 7 销毁） |
| S→C 推送 | 22070 | `tJn {b5n, H6n, C9n, d9n}`：ChildQuest 子节点状态（FNs：0 未激活 / 1 进入 / 2 进入行为中 / 3 进行中 / 4 已完成 / 5 完成行为 / 6 失败） |
| S→C 推送 | 28831 | `dEs: int64[]`：移除行为树 |
| S→C 推送 | 27863 / 25834 / 21488 / 29172 / 26088 / 26092 / 18266 | 计时器、变量、进度、占用、回退准备/回退通知（接口已保留，主流程暂未全部驱动） |
| C→S | 21759 → 21283 | 提交 ChildQuest 节点 `rJn {d9n, C9n, b5n}` → `oJn {C9n, BEs, b5n, d9n}` |
| C→S | 17608 → 16025 | 提交 AwakeAndLoadEntity 条件节点 `Rf_` → `Af_ {Q4n}` |
| C→S | 15909 → 27480 | 失败节点上报 `IJn` → `TJn {BEs}` |
| C→S | 29936 → 19981 | 失败节点放弃 `bJn` → `BJn {BEs}` |
| C→S | 18051 → 22791 | 请求放弃失败节点 `fJn` → `vJn {BEs}` |

错误码（客户端 `Protocol.js`）：`500032` TreeNodeNotFind、`500033` TreeNodeNotActive、`600067` BehaviorTreeNotFound、`500044` TreeNotFailedNode；提交节点时客户端对 `500033` 特殊忽略提示。

## 2. 服务端实现（`src/Services/QuestService.cs`）

- **任务数据**：启动时解析 `questdata.csv`（Id/Type/DistributeType/TidName/RewardId/IsAutoTrack/DungeonId/ProvideType.Conditions）与 `questnodedata.csv`（`Data` JSON 的 Type/Id/ParentNodeId/Condition/Actions/Slots 等），按 `ParentNodeId` 构建节点树。
- **玩家存档**（`p.quests`）：
  - `states`: `{questId: 0|1|2|3|4}`
  - `trees`: `{questId: {treeId, owner, nodes:{nodeId: BNs}, child:{nodeId: FNs}, sel:{node,child}}}`
  - `nextTreeId`、`tracked`、`focus`、`deter`、`finishedChild: ["questId:nodeId"]`、`redDots`
  - 全部随玩家存档原子保存；重启后原 `treeId` 与节点状态不变，`16786` 用 `aEs` 恢复活动节点。
- **任务接取（Propel/Provision）**：
  - `data/quest_config.json` 的 `provisionTypes` 控制自动接取范围，默认 `[1]`（主线）。官方主线链起点 `139000025`（ProvideType 为空、DistributeType=System）自动进入进行中（state 2），后续任务由 `PreQuest` 严格解锁。
  - `DistributeType=System` 自动接取并创建行为树；其它类型设为可接（state 1）。
  - 条件评估：`PreQuest`（前置任务完成=state 3）、`PreChildQuest`（指定子节点完成）、`Item`（背包数量）严格校验；`ExploreLevel / OpenDate / PreLevelPlay / SystemState / PreDungeon / Gender` 所属系统尚未实现，按宽松处理视为满足（见 docs 边界）。
- **行为树引擎**（服务端权威）：
  - `Sequence`：按 NodeId 顺序执行子节点，`QuestSucceed/QuestFailed` 作为终止标记最后执行。
  - `ParallelSelect`：并行激活全部子节点，成功数达到 `Count`（默认 1）即成功，并销毁其余活动子节点。
  - `AlwaysFalse`：激活其子节点，全部结束后该节点以“失败”结算（作为 ParallelSelect 中的附加/可选项容器）。
  - `AlwaysTrue` / `Action` / `QuestSucceed` / `QuestFailed`：激活即结算（`Action` 的服务端动作参数暂只记录，不执行）。
  - `ChildQuest`：激活时下发节点状态 `2` + 子任务状态 `3 Progress`；客户端命中条件后经 `21759`（或 `17608`）提交，服务端置 `4 Finished` 并推进父节点。
  - `Condition`：用条件列表即时评估（未知条件宽松为真），`WaitUntilTrue` 的等待重评估暂未实现。
  - `ConditionSelector`：读取 `Slots[i].Condition`（与 `Slots[i].Node.Id` 对应），选首个满足条件的子节点；无匹配时回退第一个。
  - `Repeater`：执行首个未完成子节点；子节点完成后本节点成功（不循环）。
  - 递归推进依赖关系、失败/完成向上冒泡；未激活/不存在节点返回官方错误码。
- **任务完成**：根节点成功 → 任务 state 3；推送 `25205`、`17785`、`28831`；读取 `RewardId` 对应的官方奖励包（`data/drop_rewards.json`，由 `db_drop.db` 的 `droppackage` flatbuffer 直接解析）：
  - 物品 → `S.BagAdd`；堆叠溢出 → 通过邮件系统（`MailService.Send`，官方文案 `Mail_400037_*`）补发并推送 `21273`；
  - 武器（命中 `weaponconf`）→ 按 `S.NewWeaponIncrId` 入 `p.weapons`；
  - 角色（命中 `roleinfo`）→ 入队/重复转共鸣链；
  - 推送完成后自动调用 Provision，按 `PreQuest` 自动接取下一条主线。
- **其它请求**：追踪/取消（26774/25878）、专注模式（16174/15853/25258/23749 及 28873 推送）、红点（28280 存 `redDots`）、放弃任务（27030 → state 4 + 删树 + 25205/28831）。
- **进入世界/重连**：`105` 后 260ms 下发 `BuildSnapshot`（18320 活动列表 + 16786 全部活动树 + 17785 完成列表 + 25995 当前追踪 + 28873 专注）；`107` 重连同步同样快照。

## 3. 回归（`scripts/quest_regression.py`）

生产默认模式（h5n=2 AES，隔离存档）：

- Phase 1（`scripts/quest_check.js`）：**17 / 17**
  - 进世界 18320 含 139000025(state 2)；16786 含根 Sequence 与首个活动 ChildQuest；25995 自动追踪。
  - 21759 未知树 → 600067；非 ChildQuest → 500032。
  - 由 21759 驱动官方主线树 `139000025`（89 个节点）走完 46 次提交，期间单一并发错误为 ParallelSelect 成功后已销毁子节点的重复提交（客户端正常不会提交）。
  - 完成推送 `25205 Y4n=3`、`17785` 含 139000025、`28831` 移除 treeId。
  - 自动接取下一主线 `139000026`（25205 Y4n=2 + 16786 创建树）。
  - 官方奖励包 `20110` 精确入包：`[1×1000, 3×100, 43010002×10, 43020002×7, 2×40000]`。
  - 追踪/取消追踪、专注设置/取消、专注条件、红点请求。
- Phase 2（`scripts/quest_restart_check.js`）：**6 / 6**
  - 杀进程重启后 18320 恢复 139000026(state 2)、17785 恢复 139000025、16786 使用同一 treeId 与活动节点。
  - 17608 提交活动节点成功推进（Q4n=0 + 22070 Finished）。
  - 27030 放弃任务成功（25205 Y4n=4 + 28831 移除树），旧树提交返回 600067。
  - 存档 `states={139000025:3, 139000026:4}`、`trees` 已清空。

## 4. 与官服契约的边界（如实标注）

1. **只默认接取主线（Type 1）**：`data/quest_config.json` 的 `provisionTypes` 默认 `[1]`；支线、伴星、引导、POI、日常、活动、隐藏、测试、回响、联动等类型需对应系统或把类型加入配置后才会被 Provision。
2. **未实现子系统的条件按宽松处理**：`ExploreLevel / OpenDate / PreLevelPlay / SystemState / PreDungeon / Gender` 视为满足；`PreQuest / PreChildQuest / Item` 严格评估。`ExploreLevel` 尚无探索等级来源（当前 16184 只读配表）。
3. **客户端模拟/未驱动部分**：真实客户端由 `ChildQuest` 本地玩法条件（`ReachArea/Kill/PlayFlow/DoInteract/...`）触发 `21759`/`17608`；本仓库回归用协议客户端模拟提交验证服务端状态机。`PlayFlow` 剧情播放、`DoInteract` 交互、`Kill` 怪物、`ReachArea` 等条件评估仍由客户端完成，服务端未独立计算。
4. **节点类型近似语义**：`AlwaysFalse`、`ParallelSelect`、`ConditionSelector`、`Repeater`、`Action`、`Condition` 按 `questnodedata` 实际数据形态实现近似语义（详见 §2）；`Action` 的 `AwakeEntity/CommonTip` 等动作参数只记录未执行；`Condition.WaitUntilTrue` 未做周期重评估；`Repeater` 不循环。
5. **行为树其余通知**：计时器（27863/25834）、进度（21488）、占用（29172）、回退（26088/26092/18266）、回退请求（23225）、计时器信息（19327）、计时结束（28680）等已预留/部分实现，主链路未全部驱动。
6. **奖励包（2026-12-19 重新审计）**：详见 `docs/DROP_REWARD_AUDIT.md`，导出格式升级为 `drop_rewards.audit.v2`（记录来源/状态/诊断与完整 `DropPlan/DropGroup/DropUnit` 表）。
   - 官方 `DropPackage` 5 个字段：`Id, ShowBg, Title, DropPlan, DropPreview`；`DropPreview` 非空 **6192** 包，空向量 **1319** 包（全部 7511 包均已解析，失败 0）。
   - `DicIntInt.value()` 缺失官方读法为 **0**：**1323** 个包存在缺失 value 的条目；全部条目显式写值的包为 **4869** 个，4869 + 1323 = 6192（旧文档 4869/6192 差异原因；旧 JSON 曾把缺失值误写成 1）。
   - `DropPlan` 表只有 `Id`（1..5）没有其它字段，`DropPackage.DropPlan → DropPlan.Id` 7511/7511 命中但**无出边**；因此不能从 DropPlan 递归到分组。
   - 1319 个空预览包分三类：`empty_no_group` **1208**（空预览且无同号 DropGroup 候选）、`group_candidate_unresolved` **101**（有同号 DropGroup 但成员 UnitId 在 dropunit/DropPackage 中找不到或成环）、`group_candidate_resolved` **10**（仅候选规则 UnitId→DropPackage.Id 可递归解析到嵌套包预览，尚待服务端确认）。`DropGroup.UnitId → dropunit.Id` 仅 29/13348 命中，不是稳定外键；`DropGroup` 无权重字段。
   - **任务奖励核对**：questdata 中 892 个任务引用 386 个包全部存在；174 个任务引用的空预览包只有 **14 个不同包**（不是 1319 个）：`1001`（161 个任务，状态 group_candidate_unresolved）、`1004`、`45001`、`45078..45085`、`62009`、`5180204`、`5180205`（后 13 个 empty_no_group）。按类型：主线 84 个全部固定预览；支线 286 个中 11 个空；伴星 14 全固定；日常 105 全固定；引导 52 中 2 空；活动 91 中 1 空；隐藏 54 中 47 空；测试 113 全空；POI/春节邀请/回响/联动/POI2 全固定。
   - **未确认前不把 14 个空包写成“真正无奖励”**：它们在 `items` 中保持为空、状态为上述候选/空组状态；主线奖励 20110/20810 等固定预览已与官方 DropPreview 精确核对并保留。`QuestService` 仍只发 `items` 固定预览；0 值条目按官方 `value()=0` 跳过。
7. **持久化**：任务树状态、已完成子任务、追踪/专注、红点全部写入玩家存档；`107` 重连与重登均重建。
8. **未纳入**：支线/日常/周常/成就/活动任务（各自依赖的系统未实现）、服务器任务重置、任务分支动态选择条件（`SystemState` 等）、回响任务（Type 15）的完整行为树。
