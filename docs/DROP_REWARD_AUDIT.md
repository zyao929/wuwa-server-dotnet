# 3.8 官方掉落奖励包审计（droppackage / DropPlan / DropGroup / DropUnit）

审计日期：2026-12-19。数据源：`3.8` 官方 `out_pc/ConfigDB44/db_drop.db` 及官方客户端 3.8 的配置类源码（`Core/Define/Config/*.js`）；交叉校验使用官方 3.7 BinData JSON（`DropPackage/DropPlan/DropGroup/DropShowPlan`，来自公开下载的 3.7 BinData 包）。

## 1. 结构证据（非猜测）

| 表 | 官方字段（客户端生成类/原始结构） | 原始二进制证据 |
|---|---|---|
| DropPackage | `Id:int32@4, ShowBg:bool@6, Title:string@8, DropPlan:int32@10, DropPreview:vector<DicIntInt>@12`（`DropPackage.js`） | 7511 行全部成功解析，vtable 字段 0..4；`DicIntInt={key@4,value@6}`，`value()` 缺失返回 **0** |
| DropPlan | `Id:int32@4`（`DropPlan.js`，**只有 Id**） | 5 行（Id=1..5），每行 vtable 仅字段 0；无任何指向分组/单元的字段 |
| DropGroup | `UnitId@4, GroupId@6, MinNum@8, MaxNum@10, Interval@12, DropShowPlan@14(默认1)`（`DropGroup.js`） | 13348 行、4781 个 GroupId；全部行解析成功，字段数 4/5/6，无额外字段 |
| DropShowPlan | `Id@4, Force[]@6, Angle[]@8, VerticalAngle[]@10, ShowBg@12, ShowTime@14, ShowCout@16, Adsorption@18`（`DropShowPlan.js`） | 11 行；DropGroup.DropShowPlan 全部 1..11 可命中 |
| dropunit（服务端原始结构） | `Id` 主键 + 16 字节 `{itemId:int32, minNum:int32, maxNum:int32, flag:int32}` | 3229 行全部长度 16；由 `export_dropunit.py`、原 Node `combat.js` 与逐行字节解出；非 FlatBuffer 表，客户端无对应 Config 类 |

结论：旧脚本把 DropPackage 第 4 个 vtable 字段（即 `DropPreview`）当成“唯一物品数组”是对字段 4 的正确解码，但**没有解析 `DropPlan`（字段 3）**；本次已解析并证明 **DropPlan 表只有 Id 一列，不包含任何可以继续遍历的引用字段**。官方 3.7 的 `DropPlan.json` 也全部是 `{"Id": 1..5}`，交叉验证一致。

## 2. 四张表的真实交叉引用（实测）

- `DropPackage.DropPlan → DropPlan.Id`：7511/7511 命中（值只有 1、2、4）；**DropPlan 无出边**。
- `DropPackage.DropPreview`：**6192** 个包向量非空；**1319** 个包向量为空。
- `DropPackage.DropPreview` 条目字段 1 缺失：**1323** 个包至少有一条缺失；按官方 `DicIntInt.value()` 读法值为 **0**。全部条目都显式写值的包恰为 **4869** 个。
  - 因此 **4869 与 6192 的差异 = 1323 个“有预览条目、但部分条目 value 字段省略（值为 0）”的包**；4869 + 1323 = 6192。旧 JSON 把缺失值默认成 1 是解码偏差，本次改为保留 **0**。
- `DropPackage.Id → DropGroup.GroupId`：仅 346 个组（974 行）同号，属于**候选连接**而非全量外键；1319 个空预览包中 111 个有同号组，1208 个没有。
- `DropPlan.Id → DropGroup.GroupId`：`1..5` 恰好在 DropGroup 中各有 1 个组（UnitId 1678..1682），但 DropPlan 行中没有任何字段记录该关系，不能证明是官方语义。
- `DropGroup.UnitId → dropunit.Id`：仅 **29 / 13348**（0.22%）命中；`DropGroup.GroupId → dropunit.Id` 仅 4 个命中。**不能把 UnitId 当作 dropunit.Id 的稳定外键**。
- `DropGroup.UnitId → DropPackage.Id`：776 / 13348 命中；在 111 个同号空包组的 434 个成员中命中 73 个。
- `data/dropunit.json`（3229 条）：对应 `dropunit` 表；其中 itemId 命中 iteminfo 1882、weaponconf 252、其余 1095 属于其它 ID 域（如 3000xxxx 等，iteminfo/weapon 表均无）；min/max 非法数量 0；flag 分布 0:3209、1:19、100:1。
- `DropGroup` 数量范围：`MinNum..MaxNum`，无权重字段（`probabilityWeightField=false`）；`13348` 个成员行中 `MinNum/MaxNum` 全部合法（min>0, max>=min）；DropGroup 无权重/概率列，是否为“全成员必出”或“随机抽 N 个”无法只靠该表确定，已作为诊断项记录。

## 3. 递归解析与状态（全部 7511 个包）

`scripts/export_drop_rewards.py` 输出 `data/drop_rewards.json`（schema `drop_rewards.audit.v2`），每个包保留原始 `id`、`dropPlan`、`preview`、`items`、`source`、`status`、可选 `group` 候选链，并包含完整 `tables.dropPlan/dropShowPlan/dropGroup/dropUnit` 与 `diagnostics`。

| 状态 | 数量 | 含义 |
|---|---:|---|
| `fixed_preview` | 6192 | `DropPreview` 非空，官方固定预览奖励（`items` = 原始 [itemId,value] 列表，value 缺失为 0） |
| `empty_no_group` | 1208 | `DropPreview` 为空且无同号 DropGroup 候选（空预览中占 1208/1319；**未发现可递归路径，但不等同于已证明服务端绝对无奖励**） |
| `group_candidate_resolved` | 10 | 空预览 + 同号 DropGroup 候选，所有成员可由 UnitId→DropPackage.Id 递归解析到嵌套包预览（如 71401 → 3016×4） |
| `group_candidate_unresolved` | 101 | 空预览 + 同号 DropGroup 候选，但成员 UnitId 既不在 dropunit.Id、也不在 DropPackage.Id（或形成循环） |
| `parse_error` | 0 | 二进制解析失败（包/组/单元全部 0 失败） |

候选递归规则（明确标注为**候选，尚未确认**，不混入 `items` 固定奖励）：
1. 仅在 `DropPreview` 为空时，尝试 `DropGroup.GroupId == DropPackage.Id`；
2. 成员 `UnitId` 先按 `dropunit.Id` 解析（带 min/max 数量范围），否则按 `DropPackage.Id` 递归；嵌套包带自己的预览或继续递归同号组；深度/路径做环检测；
3. 无权重字段，数量按成员 `MinNum..MaxNum` 保留范围；重复 itemId 在 `resolvedItems` 中按路径保留，不静默覆盖；
4. 诊断结果：`parseFailures=0`、`invalidQuantities=0`、DropPlan/DropShowPlan 缺失引用 0；若按假设外键检查，`DropGroup.UnitId→dropunit.Id` 缺 13319 条、`DropGroup.UnitId→DropPackage.Id` 缺 12572 条，候选组成员在 dropunit+DropPackage 中直接找不到的 361 个（另有 57 个命中 DropPackage 但目标包自身无固定预览，合计 418 个未产出候选物品）；**循环引用 57 条**（如 9030001 → 同号组 → 成员 UnitId=9030001 → 自身）。111 个候选组共 434 个成员，其中 16 个嵌套包、0 个 dropunit、418 个未产出候选物品。

## 4. 所有任务 RewardId 核查（questdata.csv 1930 行）

- 有 RewardId 的任务 **892** 个，引用 **386** 个不同奖励包，**全部存在**（无缺失 RewardId 包）。
- 其中 **174** 个任务的 14 个 RewardId 包 `DropPreview` 为空；**其余 718 个任务均为非空固定预览**。
  - 旧说法更正：不是“174 个任务引用 1319 个包”；1319 是**全库空预览包总数**，174 个任务实际只引用 **14** 个空预览包。
  - 14 个空包：`1001`（161 个任务：113 个 Type 100 测试 + 2 个 Type 7 引导 + 46 个 Type 11 隐藏）、`1004`、`45001`、`45078`~`45085`（8 个）、`62009`、`5180204`、`5180205`。
  - 14 个包状态：`1001` = `group_candidate_unresolved`（同号组 1001 有 5 个成员 UnitId 1..5，但在 dropunit/包 ID 中均找不到）；其余 13 个 = `empty_no_group`。**均未在固定 `items` 中硬编码，未宣称是“真正无奖励”**。

按任务类型对比（`questAudit.byQuestType`，`[总数, 非空固定预览, 空预览, 不同空包数]`）：

| Type | 类型 | 统计 |
|---:|---|---|
| 1 | 主线 Main | 84，84 固定，0 空 |
| 2 | 支线 Branch | 286，275 固定，11 空（10 个不同包：1004/45078..45085/62009） |
| 3 | 伴星 Role | 14，14 固定，0 空 |
| 4 | 日常 Daily | 105，105 固定，0 空 |
| 7 | 引导 Guide | 52，50 固定，2 空（包 1001，1 个不同包） |
| 9 | POI | 59，59 固定，0 空 |
| 10 | 活动 Activity | 91，90 固定，1 空（包 45001） |
| 11 | 隐藏 Hidden | 54，7 固定，47 空（包 1001/5180204/5180205） |
| 14 | 春节邀请 | 5，5 固定 |
| 15 | 回响 Recall | 26，26 固定 |
| 16 | 联动 Linkage | 2，2 固定 |
| 17 | POI2 | 1，1 固定 |
| 100 | 测试 Test | 113，0 固定，113 空（包 1001） |

主线 84 个带奖励任务全部是 `fixed_preview`，奖励样本 20110、20810 与官方 `DropPreview` 精确一致（与 3.7 官方 BinData 同项同值）；但**其他类型空预览包的奖励链路仍未确认**，因此任务奖励系统不能宣称“全部完整”。

## 5. 回归测试

`python3 scripts/test_drop_rewards.py`（**40 通过 / 0 失败**，含重跑 `export_drop_rewards.py` 与原始 db 逐包比对，可选 3.7 官方 JSON 对照）：
- 结构/计数/4869 vs 6192 归因、DropPlan 仅 Id、DropGroup/dropunit 引用统计、候选递归、环、缺失引用、非法数量；
- 样本 20110/20810、缺失值默认 0（5110102 item19、3016 item43020014）；
- questdata 全量 892/386、174/14、各类型统计；
- 重新导出结果与提交 JSON 完全一致。

## 6. 未确认边界（必须保留）

1. `DropPlan` 的 1..5 只是被引用的 5 行 Id，表内无出边；**DropPlan 无法递归到 DropGroup/DropUnit**（这是官方二进制事实）。
2. `DropGroup.UnitId` 与 `dropunit.Id` 不构成稳定外键（29/13348）；`DropGroup.GroupId == DropPackage.Id` 仅是 346/4781 组重合，不能证明官方用该连接发奖。
3. 1319 个空预览包中：1208 个无同号组、111 个有候选但只有 10 个能被候选规则完全解析；**在官方服务端源码/运行验证确认前，不将 174 个任务的 14 个空包写成“确定无奖励”或“已完整还原”**。
4. `DropGroup` 无概率权重字段；数量范围 `MinNum..MaxNum` 已保留，概率分组/选择规则待官方服务端确认。
